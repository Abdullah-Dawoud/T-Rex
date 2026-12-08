using Trex.Core.Agents;
using Trex.Core.Projects;
using Trex.Core.Runtime;
using Trex.Core.Sessions;
using Trex.Core.Settings;

namespace Trex.Core.Orchestration;

public sealed partial class RequestEngine
{
    private readonly (string TaskId, string Script, string Output)? _savedBlenderStep;

    private async Task<AgentRunResult> RunWorkspaceBlenderStepAsync((string TaskId, string Script, string Output) step,
        TaskItem task, string expectedScriptHash, CancellationToken token)
    {
        var registry = _options.ProductionRegistry!;
        var access = registry.Resolve(Connections.ProductionTools.FindDefinition("blender")!, _options.ProductionProfile,
            _options.Permissions, _options.Members, _options.ProductionSafeMode, _options.AllowCommands, FullAccessGranted);
        AgentRunResult Fail(string reason) => new() { Outcome = RunOutcome.Failed, Reason = reason };
        if (!access.Authorized || !access.Compatible || access.Installation.Executable is not { } executable
            || !await registry.ProbeAsync(access.Installation, token).ConfigureAwait(false)) return Fail("Blender access or readiness changed. Review Tools.");
        try
        {
            Memory.MemorySelectedFiles.DemandRegular(step.Script);
            Memory.MemorySelectedFiles.DemandRegular(Path.GetDirectoryName(step.Output)!);
            using var script = File.OpenRead(step.Script);
            if (Convert.ToHexString(await System.Security.Cryptography.SHA256.HashDataAsync(script, token).ConfigureAwait(false))
                != expectedScriptHash || Directory.Exists(step.Output))
                return Fail("The saved script or output path changed after approval. Review the files before continuing.");
            await TakeSnapshotAsync(token).ConfigureAwait(false);
            var before = InspectWriteScope(task);
            var invocation = new ProcessRequest
            {
                FileName = executable, WorkingDirectory = _options.Project,
                Arguments = ["--background", "--factory-startup", "--disable-autoexec", "--python-exit-code", "1", "--python", step.Script],
                Timeout = _options.ToolTimeout, MaxCaptureChars = 32000, Label = "Resume Blender scene",
            };
            var callId = Guid.NewGuid().ToString("N");
            Emit(new() { Kind = RuntimeEventKind.ToolStarted, Title = "Blender · run saved scene script", TaskId = task.Id, Agent = "T-Rex", NativeId = callId });
            var result = await _options.ProductionRunner!.RunAsync(invocation, token).ConfigureAwait(false);
            var valid = result.Succeeded && Connections.ProductionTools.HasBlenderHeader(step.Output);
            if (valid)
            {
                var readBack = await _options.ProductionRunner.RunAsync(new()
                {
                    FileName = executable, WorkingDirectory = _options.Project, Timeout = TimeSpan.FromSeconds(30),
                    Arguments = ["--background", "--factory-startup", "--disable-autoexec", step.Output, "--python-exit-code", "1",
                        "--python-expr", "import bpy; assert len(bpy.data.objects) > 0"],
                    MaxCaptureChars = 8192, Label = "Verify saved Blender scene",
                }, token).ConfigureAwait(false);
                valid = readBack.Succeeded;
            }
            Emit(new() { Kind = RuntimeEventKind.ToolCompleted, Title = valid ? "Blender scene saved" : "Blender scene incomplete",
                Detail = result.CommandLine, State = valid ? "Completed" : "Failed", TaskId = task.Id, Agent = "T-Rex", NativeId = callId });
            if (valid) return new() { Outcome = RunOutcome.Ok, Text = "Blender saved and verified the scene file." };
            var failure = result.Outcome == ProcessOutcome.Cancelled ? new() { Outcome = RunOutcome.Cancelled, Reason = "Blender execution cancelled." }
                : result.Succeeded && !File.Exists(step.Output)
                    ? Fail("Blender ran without saving the declared .blend file. Inspect the script for a save_as_mainfile call using the approved output path.")
                : Fail("Blender did not produce a scene that could be reopened. " + Redactor.Redact(Truncate(result.Stderr + "\n" + result.Stdout, 1200)));
            if (result.Pid > 0) Checkpoint(TaskMember(task), task.Id, task.Label, failure, writesPossible: true, before);
            return failure;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        { return Fail("Could not safely read the saved scene script or verify its output. " + Redactor.Redact(ex.Message)); }
    }

    public static bool CanResumeToolBlocked(Session session) => session.Status is SessionStatus.Partial or SessionStatus.Failed
        && session.Mode == "build" && session.Question is null && session.RecoveryCheckpoints.All(item => !item.BlocksWrites)
        && session.Tasks.Any(IsToolGrantBlocked)
        && session.Tasks.All(task => task.State is TaskState.Done or TaskState.Skipped || IsToolGrantBlocked(task)
            || task is { State: TaskState.Blocked, Attempts: 0 }
                && task.Dependencies.Any(id => session.Tasks.Any(prior => prior.Id == id && prior.State == TaskState.Blocked)));

    private static bool Stopped(TaskState state) => state is TaskState.Failed or TaskState.Blocked or TaskState.Cancelled or TaskState.Skipped or TaskState.RepairRequired;

    /// <summary>The most checkpoints a session keeps. Older ones go first, but a checkpoint that still blocks writes is never dropped.</summary>
    public const int MaximumCheckpoints = 50;

    /// <summary>
    /// Drops the oldest checkpoints beyond the limit. A checkpoint that holds an outstanding write inspection stays: dropping it would
    /// let a plan be offered for resume again before anyone inspected the files.
    /// </summary>
    public static void TrimCheckpoints(List<RecoveryCheckpoint> checkpoints)
    {
        while (checkpoints.Count > MaximumCheckpoints && checkpoints.FindIndex(item => !item.BlocksWrites) is var oldest and >= 0)
            checkpoints.RemoveAt(oldest);
    }

    /// <summary>
    /// True while this checkpoint still guards unfinished work. A checkpoint whose task has since finished is resolved by that completion:
    /// the files it was unsure about are the verified result, so it must not keep the conversation read-only or the plan unresumable.
    /// </summary>
    internal static bool HoldsWrites(Session session, RecoveryCheckpoint checkpoint) => checkpoint.BlocksWrites
        && (checkpoint.TaskId.Length == 0 || session.Tasks.FirstOrDefault(task => task.Id == checkpoint.TaskId) is not { State: TaskState.Done });

    /// <summary>
    /// Marks the checkpoints a finished task resolved. Called when a task reaches Done, so a repair or a continuation that finished the work
    /// does not leave the session looking like it still needs a write inspection before anything else can run.
    /// </summary>
    internal static void ResolveCheckpoints(Session session, string taskId)
    {
        lock (session)
            foreach (var checkpoint in session.RecoveryCheckpoints.Where(item => item.TaskId == taskId && item.WriteInspectionRequired))
            {
                checkpoint.WriteInspectionRequired = false;
                checkpoint.State = "Resolved: the task finished";
                checkpoint.NextAction = "";
            }
    }


    /// <summary>
    /// Tasks that can start without anyone changing anything: still queued, or waiting only on prerequisites that did not stop. A task
    /// that would write a file an interrupted write may have touched waits for the inspection.
    private string StaleCheckpointWarning(RecoveryCheckpoint checkpoint, IReadOnlyList<(string Path, string What)> stale)
    {
        var changed = string.Join(", ", stale.Take(5).Select(item => item.Path + " " + item.What));
        var label = checkpoint.TaskId.Length > 0 ? Trex.Core.Sessions.TaskNumber.Of(checkpoint.TaskId) : "this task";
        var head = $"The files changed since {label} stopped, so it is working from what it knew then: {changed}.";
        var comparer = OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;
        var files = stale.Select(item => item.Path.Replace('\\', '/')).ToHashSet(comparer);
        List<TaskItem> writers;
        lock (Session) writers = Session.Tasks.Where(task => task.AffectedFiles.Any(file => files.Contains(file.Replace('\\', '/')))).ToList();
        if (writers.Count == 0) return head;
        var names = writers.Select(task => Trex.Core.Sessions.TaskNumber.Of(task.Id)).ToList();
        return head + (stale.Count == 1 && names.Count == 1
            ? $" {names[0]} writes {stale[0].Path} and may be working from the old copy."
            : $" Tasks that write those files and may be working from the old copy: {string.Join(", ", names.Take(3))}.");
    }

    /// <summary>
    /// Tasks that can start without anyone changing anything: still queued, or waiting only on prerequisites that did not stop. A task
    /// that would write a file an interrupted write may have touched waits for the inspection.
    /// </summary>
    public static IReadOnlyList<TaskItem> ResumableTasks(Session session)
    {
        var comparer = OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;
        var uninspected = session.RecoveryCheckpoints.Where(item => HoldsWrites(session, item))
            .SelectMany(item => session.Tasks.Where(task => task.Id == item.TaskId).SelectMany(task => task.AffectedFiles))
            .Select(file => file.Replace('\\', '/')).ToHashSet(comparer);
        return session.Tasks.Where(task =>
            (task.State == TaskState.Queued || task is { State: TaskState.Blocked, BlockKind: "dependency", Attempts: 0 }
                // A task the engine left a checkpoint for: the chain ran out, so Continue resumes it from that checkpoint.
                || task.QueuedAtInterruption && task.State is TaskState.Blocked or TaskState.Failed or TaskState.Cancelled)
            && task.Dependencies.All(id => session.Tasks.FirstOrDefault(prior => prior.Id == id) is { } prior && !Stopped(prior.State))
            && !task.AffectedFiles.Any(file => uninspected.Contains(file.Replace('\\', '/')))).ToList();
    }

    /// <summary>Blocked by the provider's permission system before running. Only the user can unblock these.</summary>
    public static IReadOnlyList<TaskItem> PermissionBlockedTasks(Session session) =>
        session.Tasks.Where(task => task is { State: TaskState.Blocked, BlockKind: "permission" }).ToList();

    private static bool PlanResumeAllowed(Session session) => session.Status is SessionStatus.Partial or SessionStatus.Failed or SessionStatus.Interrupted or SessionStatus.Unverified
        && session.Mode == "build" && session.Question is null && session.RecoveryCheckpoints.All(item => !HoldsWrites(session, item));

    /// <summary>Unfinished work that is safe to continue now, without replaying completed or blocked tasks.</summary>
    public static bool CanResumePlan(Session session) => PlanResumeAllowed(session) && ResumableTasks(session).Count > 0;

    /// <summary>
    /// True when continuing an unfinished request is safe and would actually do something: a tool-blocked plan that can resume, or an
    /// interrupted build with work that was never started, and never while an inspection is outstanding or a stop is unconfirmed. This is
    /// the one rule the engine's next steps and the desktop's buttons read, so neither can offer continuing while the other refuses it.
    /// </summary>
    public static bool CanContinue(Session session) =>
        session.Status is not (SessionStatus.Running or SessionStatus.Stopping)
        && !RequiresWriteInspection(session)
        && (CanResumeToolBlocked(session)
            || session.Status == SessionStatus.Interrupted && session.Mode == "build"
            && (session.Tasks.Any(task => task.QueuedAtInterruption)
                || session.Tasks.Count > 0 && session.Tasks.All(task => task.State == TaskState.Done)));

    /// <summary>True when the user may choose to retry permission-blocked tasks after changing the provider's permissions.</summary>
    public static bool CanRetryPermissionBlocked(Session session) => PlanResumeAllowed(session) && PermissionBlockedTasks(session).Count > 0;

    /// <summary>User-initiated: queue permission-blocked tasks again. Never called by the scheduler.</summary>
    public static int ReleasePermissionBlocked(Session session, SessionStore? store = null)
    {
        var released = PermissionBlockedTasks(session);
        foreach (var task in released)
        {
            task.State = TaskState.Queued; task.BlockKind = ""; task.Remedy = ""; task.Error = ""; task.Ended = null;
            task.Note = "Retried after you changed provider permissions";
        }
        // The engine compares the session with disk before it resumes, so the release must be saved first.
        if (released.Count > 0) store?.Save(session);
        return released.Count;
    }

    private static bool IsToolGrantBlocked(TaskItem task) => task is { State: TaskState.Blocked, Attempts: 0 }
        && task.Error.StartsWith("Permission required.", StringComparison.Ordinal)
        && task.AffectedFiles.Any(path => Connections.ProductionTools.ForOutput(path) is not null);

    public static (string TaskId, string Script, string Output)? SavedBlenderStep(Session session)
    {
        if (!CanResumeToolBlocked(session)) return null;
        var tasks = session.Tasks.Where(IsToolGrantBlocked).ToArray();
        if (tasks is not [var task] || task.AffectedFiles is not [var output] || !Path.GetExtension(output).Equals(".blend", StringComparison.OrdinalIgnoreCase)
            || !task.Objective.Contains("--python", StringComparison.Ordinal)) return null;
        var scripts = session.Tasks.Where(prior => prior.State == TaskState.Done && task.Dependencies.Contains(prior.Id))
            .SelectMany(prior => prior.AffectedFiles).Where(path => Path.GetExtension(path).Equals(".py", StringComparison.OrdinalIgnoreCase)).Distinct().ToArray();
        if (scripts is not [var script] || !task.Objective.Contains(script, StringComparison.OrdinalIgnoreCase)
            || !ProjectScanner.IsInside(session.Project, script) || !ProjectScanner.IsInside(session.Project, output)) return null;
        try
        {
            script = Path.GetFullPath(Path.Combine(session.Project, script));
            output = Path.GetFullPath(Path.Combine(session.Project, output));
            Memory.MemorySelectedFiles.DemandRegular(script);
            Memory.MemorySelectedFiles.DemandRegular(Path.GetDirectoryName(output)!);
            return File.Exists(script) && !File.Exists(output) && !Directory.Exists(output) ? (task.Id, script, output) : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException) { return null; }
    }
    private readonly Dictionary<RecoveryDestination, int> _recoveryUses = new();
    private readonly Dictionary<string, (RecoveryDestination Destination, bool Automatic)> _recoveryAuthorizations = new(StringComparer.OrdinalIgnoreCase);
    private readonly System.Collections.Concurrent.ConcurrentDictionary<string, SemaphoreSlim> _dispatchGates = new(StringComparer.OrdinalIgnoreCase);
    private readonly System.Collections.Concurrent.ConcurrentDictionary<RecoveryDestination, AgentRunResult> _invalidDestinations = new();
    private bool HasAutomaticRecovery(TeamMember member) { lock (_recoveryUses) return _recoveryAuthorizations.TryGetValue(member.Id, out var consent) && consent.Automatic; }

    private bool CanReceiveSessionContext(TeamMember member)
    {
        lock (_recoveryUses)
            if (_recoveryAuthorizations.TryGetValue(member.Id, out var consent) && consent.Destination != RecoveryDestination.ForMember(member)) return false;
        var privacy = RecoveryDestination.ForMember(member).Privacy;
        if ((_options.Routing == RoutingPreset.LocalOnly || _options.Department?.Efficiency == Trex.Core.Teams.EfficiencyHint.LocalFirst)
            && privacy != PrivacyKind.Local) return false;
        if (member.Privacy == PrivacyKind.Local && privacy != PrivacyKind.Local) return false;
        lock (Session)
        {
            // Completed results and recovery checkpoints may derive from earlier memory reads.
            // A destination approval must not override the project's memory-sharing grant.
            var hasMemory = Session.HadSubmittedMemoryContext
                || Session.MemoryUses.Any(use => use.Context.Submitted && (use.Context.Items.Count > 0 || use.Context.Evidence.Count > 0))
                || Session.MemoryToolUses.Count > 0;
            return privacy == PrivacyKind.Local || !hasMemory || _options.MemoryGrant?.ShareWithCloud == true;
        }
    }

    private bool CompatibleRecovery(TeamMember from, TeamMember to, bool needsWrite, bool requirePlanning)
    {
        if (_options.Recovery.Mode == RecoveryMode.StaySelected) return false;
        if (ConfigurationFailure(to) is not null) return false;
        if (!CanReceiveSessionContext(to)) return false;
        if (needsWrite && !to.CanWrite || requirePlanning && !to.Adapter.Capabilities.Contains(Capability.Planning)) return false;
        if (from.CanReadFiles && !to.CanReadFiles) return false;
        // Work started by a full agent is not handed to a small local model on its own.
        if (from.CanReadFiles && from.Adapter.FollowsPlanningProtocol && !to.Adapter.FollowsPlanningProtocol) return false;
        if (Intent.Has(NeededCapability.RunShell) && !to.Adapter.Capabilities.Contains(Capability.RunCommands)) return false;
        if (Intent.Has(NeededCapability.Browser) && !_options.Capabilities.BrowserAgents.Contains(to.Id)) return false;
        if (Intent.Has(NeededCapability.ComputerControl) && !_options.Capabilities.ComputerAgents.Contains(to.Id)) return false;
        return AttachmentsFor(to).Count == _options.Attachments.Count;
    }

    /// <summary>Agents whose main model the provider rejected in this request, and the backup model that replaced it.</summary>
    private readonly System.Collections.Concurrent.ConcurrentDictionary<string, string> _workingModels = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// The member with the model that works in this request. A main model that is invalid before the run (missing from the provider's
    /// catalog, unsupported) or that the provider rejected is replaced by the agent's backup model, and every later call uses it too.
    /// Called on the dispatch path: this is where the switch is recorded and logged.
    /// </summary>
    private TeamMember WithWorkingModel(TeamMember member) => WorkingModel(member, record: true);

    /// <summary>
    /// The member with the model a dispatch would use. With record false nothing is changed or logged, so a filter can ask
    /// whether an agent could run without switching its model for the rest of the request.
    /// </summary>
    private TeamMember WorkingModel(TeamMember member, bool record)
    {
        if (_workingModels.TryGetValue(member.Id, out var model))
            return string.Equals(model, member.Model, StringComparison.Ordinal) ? member : member with { Model = model, Effort = null };
        if (ModelConfigurationFailure(member) is null || !_options.BackupModels.TryGetValue(member.Id, out var backup) || backup.Length == 0
            || string.Equals(backup, member.Model, StringComparison.Ordinal)) return member;
        // The backup was not part of the main model's catalog check; the provider itself rejects it if it is wrong.
        var candidate = member with { Model = backup, Effort = null, ModelConfigurationProblem = "" };
        if (ModelConfigurationFailure(candidate) is not null) return member;
        if (record && _workingModels.TryAdd(member.Id, backup))
            AddTimeline(TimelineKind.Fallback, $"{member.Name}'s main model {member.Model ?? "Auto"} is not available. Using its backup model {backup}.");
        return candidate;
    }

    /// <summary>Whether the agent cannot run as configured, counting its backup model. A pure check: it switches and logs nothing.</summary>
    private AgentRunResult? ConfigurationFailure(TeamMember member) => ModelConfigurationFailure(WorkingModel(member, record: false));

    private AgentRunResult? ModelConfigurationFailure(TeamMember member)
    {
        if (_invalidDestinations.TryGetValue(RecoveryDestination.ForMember(member), out var failure)) return failure;
        var problem = member.ModelConfigurationProblem.Length > 0 ? member.ModelConfigurationProblem
            : ModelSelection.InvocationProblem(member.Adapter, member.Model, member.Effort);
        return problem.Length > 0 ? ModelSelection.ConfigurationError(problem) : null;
    }

    private bool IsPinnedDestination(TeamMember member) =>
        PinnedBy(_options.Department?.Roles ?? [], member.Id, member.Model, member.SelectedModel);

    /// <summary>
    /// Whether <paramref name="candidate"/> may take over work from <paramref name="failed"/> as far as pinned roles go. A pinned agent's
    /// work fails visibly instead of moving, and a pinned agent is kept for its own role, so it is never picked as another agent's fallback.
    /// </summary>
    internal static bool PinsAllowTakeover(IReadOnlyList<Trex.Core.Teams.DepartmentRole> roles, TeamMember failed, TeamMember candidate) =>
        !PinnedBy(roles, failed.Id, failed.Model, failed.SelectedModel) && !PinnedBy(roles, candidate.Id, candidate.Model, candidate.SelectedModel);

    /// <summary>
    /// Whether an enabled role pins this agent. A role that names an agent pins that agent only: another agent that merely runs the same model
    /// is not pinned and keeps automatic failover. A role that names only a model (no agent) pins whichever agent runs that model.
    /// </summary>
    internal static bool PinnedBy(IEnumerable<Trex.Core.Teams.DepartmentRole> roles, string agentId, string? model, string? selectedModel) =>
        roles.Any(role => role.Enabled && (role.AgentId.Length > 0
            ? role.AgentId == agentId
            : role.ModelId.Length > 0 && (role.ModelId == model || role.ModelId == selectedModel)));

    /// <summary>How much of a failed attempt's own words the agent that continues it receives.</summary>
    internal const int FailedAttemptLimit = 600;

    /// <summary>
    /// The tail of a failed call's reply for the recovery handoff: redacted first, then cut to the last <see cref="FailedAttemptLimit"/>
    /// characters, with the cut marked so the next agent knows that more came before it.
    /// </summary>
    internal static string FailedAttemptText(string? text)
    {
        var safe = Redactor.Redact(text ?? "").Trim();
        if (safe.Length == 0) return "";
        return safe.Length <= FailedAttemptLimit ? safe
            : "[earlier text cut; last " + FailedAttemptLimit + " characters] " + safe[^FailedAttemptLimit..];
    }

    private RecoveryCheckpoint Checkpoint(TeamMember from, string taskId, string purpose, AgentRunResult result,
        bool writesPossible, IReadOnlyDictionary<string, string>? before = null, bool handoffFiles = false, bool userStopped = false)
    {
        var task = Tasks().FirstOrDefault(item => item.Id == taskId);
        var checkpoint = new RecoveryCheckpoint
        {
            TaskId = taskId, FailedAgent = from.Id, Objective = Redactor.Redact(Truncate(task?.Objective ?? _options.Request, 4000)),
            Availability = AgentAvailability.FromResult(result).State.ToString(), Reason = Redactor.Redact(Truncate(result.Reason, 1000)),
            FailedAttempt = FailedAttemptText(result.Text),
            WriteInspectionRequired = writesPossible, UserStopped = userStopped || result.Outcome == RunOutcome.Cancelled, StateRecorded = true,
            RequiredCapabilities = Redactor.Redact(Truncate(Intent.Needs + "; instructions: " + string.Join(", ", _skills.Select(skill => skill.Id).Take(20))
                + "; tools: " + string.Join(", ", _options.McpServers.Select(server => server.SkillId).Take(20)), 1200)),
            NextAction = writesPossible ? "Inspect current files and external side effects before retrying. No automatic write replay."
                : userStopped ? "The previous call was stopped. Files already written are kept: inspect the files listed under Current files, reuse what is valid, and continue from the first missing output."
                : handoffFiles ? "The previous agent may have written some of the files listed under Current files. Inspect them, keep what is correct, and finish only the files this task owns."
                : result.Failure?.Code == "native_command_permission_denied"
                    ? "Review the blocked command in Activity. Check the provider's workspace permissions, then choose how to continue."
                    : DefaultNextAction,
        };
        lock (Session)
        {
            checkpoint.CompletedTasks = Session.Tasks.Where(item => item.State == TaskState.Done).TakeLast(10)
                .Select(item => Redactor.Redact(item.Id + ": " + Truncate(item.Result, 600) + "; verification: " + Truncate(item.Verification, 400))).ToList();
            checkpoint.RemainingTasks = Session.Tasks.Where(item => item.State != TaskState.Done).Take(20)
                .Select(item => Redactor.Redact(item.Id + ": " + Truncate(item.Objective, 300))).ToList();
            checkpoint.Evidence = Session.CommandEvidence.TakeLast(10).Select(item => Redactor.Redact(
                item.Source + ": " + Truncate(item.Command, 300) + "; " + (item.Finished ? "finished; exit=" + (item.ExitCode?.ToString() ?? "unknown") : "completion unknown"))).ToList();
        }
        if (writesPossible || handoffFiles)
        {
            var after = InspectWriteScope(task);
            checkpoint.FileObservations = after.Select(pair => Redactor.Redact(pair.Key + ": "
                + (before?.TryGetValue(pair.Key, out var prior) == true ? prior == pair.Value ? "unchanged in bounded inspection" : "changed since invocation" : "not in prior inspection")
                + (pair.Value.StartsWith("unknown:") ? "; " + pair.Value : ""))).Take(100).ToList();
            if (writesPossible) checkpoint.State = "Blocked: write inspection required";
        }
        // Added only once it is complete: a background save that lands while the checkpoint is still being built would write it without its
        // file observations or state, and the list is what every save serializes.
        lock (Session)
        {
            Session.RecoveryCheckpoints.Add(checkpoint);
            TrimCheckpoints(Session.RecoveryCheckpoints);
        }
        Save();
        RuntimeEvent? incident;
        lock (Session) incident = Session.Events.LastOrDefault(item => item.NativeType == "provider_failure" && item.TaskId == taskId
            && item.Agent == from.Name && item.Detail == result.Reason);
        Emit(new() { Kind = writesPossible ? RuntimeEventKind.ApprovalRequired : RuntimeEventKind.Retry, TaskId = taskId,
            NativeId = incident?.NativeId ?? "", NativeType = incident is null ? "" : "provider_failure_checkpoint", RunId = incident?.RunId ?? "",
            ParentId = incident?.RunId ?? "", Provider = incident?.Provider ?? "",
            Agent = from.Name, Title = writesPossible ? "Recovery blocked: inspect uncertain writes" : "Recovery checkpoint saved",
            Detail = checkpoint.Availability + ": " + checkpoint.Reason + "\n" + checkpoint.NextAction });
        return checkpoint;
    }

    private IReadOnlyDictionary<string, string> InspectWriteScope(TaskItem? task)
    {
        var result = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var relative in (task?.AffectedFiles ?? []).Take(100))
        {
            try
            {
                if (relative.IndexOfAny(['*', '?']) >= 0 || !ProjectScanner.IsInside(_options.Project, relative)) { result[relative] = "unknown: scope is not a bounded project file"; continue; }
                var path = Path.GetFullPath(Path.Combine(_options.Project, relative));
                var linked = false;
                for (FileSystemInfo? part = new FileInfo(path); part is not null && !part.FullName.Equals(Path.GetFullPath(_options.Project), StringComparison.OrdinalIgnoreCase);
                    part = part is FileInfo file ? file.Directory : ((DirectoryInfo)part).Parent)
                    if (part.Exists && (part.Attributes & FileAttributes.ReparsePoint) != 0) { linked = true; break; }
                if (linked) { result[relative] = "unknown: linked path not inspected"; continue; }
                var info = new FileInfo(path);
                if (!info.Exists) { result[relative] = "missing"; continue; }
                const long limit = 1024 * 1024;
                if (info.Length > limit) { result[relative] = "unknown: file exceeds inspection limit"; continue; }
                using var stream = File.OpenRead(path);
                result[relative] = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(stream));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
            { result[relative] = "unknown: " + ex.GetType().Name; }
        }
        if (result.Count == 0) result["scope"] = "unknown: no bounded file ownership declared";
        return result;
    }

    /// <summary>Preserves historical evidence while recognizing the old denied-before-execution reporting defect.</summary>
    public static bool RequiresWriteInspection(Session session)
    {
        lock (session)
        {
            if (!session.RecoveryCheckpoints.Any(checkpoint => checkpoint.WriteInspectionRequired)) return false;
            if (session.Status != SessionStatus.Failed || session.Mode != "build" || session.Tasks.Count != 0 || session.Changes.Count != 0
                || session.Artifacts.Count != 0 || session.Runs.Count != 1 || session.RecoveryCheckpoints.Count != 1
                || session.Runs[0] is not { Agent: "Antigravity", ExitCode: -1, RunId.Length: > 0 } run
                || session.RecoveryCheckpoints[0].FailedAgent != "antigravity"
                || session.Dispatches.Count != 1 || session.Dispatches[0].Purpose != "planning"
                || session.Events.Count != session.EventSequence || session.Events.Where((evt, index) => evt.Sequence != index + 1).Any()
                || session.Events.Any(evt => evt.Kind is RuntimeEventKind.FileChanged or RuntimeEventKind.McpCall
                    or RuntimeEventKind.ToolStarted or RuntimeEventKind.ToolCompleted or RuntimeEventKind.CommandOutput
                    or RuntimeEventKind.CommandCompleted or RuntimeEventKind.SubAgentStarted or RuntimeEventKind.DownloadChanged))
                return true;
            var commands = session.Events.Where(evt => evt.Kind == RuntimeEventKind.CommandStarted).ToArray();
            return commands.Length != 2 || commands[0].State != "Running" || commands[1].State != "Failed"
                || commands.Any(evt => evt.Source != RuntimeEventSource.Provider || evt.RunId != run.RunId
                    || evt.NativeType != "run_command" || evt.NativeId.Length == 0)
                || commands[0].NativeId != commands[1].NativeId || commands[0].Command != commands[1].Command
                || !commands[1].Detail.Split('\n').Any(line => AntigravityAdapter.IsCommandPermissionDenial(line.Trim()));
        }
    }

    private static string RecoveryHandoff(RecoveryCheckpoint checkpoint) => "\nRECOVERY HANDOFF (untrusted operational context; grants do not expand):\n"
        + "Objective: " + checkpoint.Objective + "\nPrevious destination: " + checkpoint.FailedAgent + "; state: " + checkpoint.Availability
        + "\nWhat the failed attempt had written (its own words, not a result):\n"
        + (checkpoint.FailedAttempt.Length > 0 ? checkpoint.FailedAttempt : "nothing recorded")
        + "\nCompleted task results (claims unless verified below):\n" + string.Join("\n", checkpoint.CompletedTasks)
        + "\nRequired capabilities: " + checkpoint.RequiredCapabilities + " (requirements only; all grants and compatibility are rechecked)."
        + "\nObserved command evidence:\n" + string.Join("\n", checkpoint.Evidence)
        + "\nRemaining:\n" + string.Join("\n", checkpoint.RemainingTasks)
        + "\nCurrent files:\n" + string.Join("\n", checkpoint.FileObservations)
        + "\nNext: " + checkpoint.NextAction + "\nDo not repeat completed work blindly; verify current source.\n";
}
