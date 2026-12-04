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

    /// <summary>Tasks that can start without anyone changing anything: still queued, or waiting only on prerequisites that did not stop.</summary>
    public static IReadOnlyList<TaskItem> ResumableTasks(Session session) => session.Tasks.Where(task =>
        (task.State == TaskState.Queued || task is { State: TaskState.Blocked, BlockKind: "dependency", Attempts: 0 })
        && task.Dependencies.All(id => session.Tasks.FirstOrDefault(prior => prior.Id == id) is { } prior && !Stopped(prior.State))).ToList();

    /// <summary>Blocked by the provider's permission system before running. Only the user can unblock these.</summary>
    public static IReadOnlyList<TaskItem> PermissionBlockedTasks(Session session) =>
        session.Tasks.Where(task => task is { State: TaskState.Blocked, BlockKind: "permission" }).ToList();

    private static bool PlanResumeAllowed(Session session) => session.Status is SessionStatus.Partial or SessionStatus.Failed or SessionStatus.Interrupted or SessionStatus.Unverified
        && session.Mode == "build" && session.Question is null && session.RecoveryCheckpoints.All(item => !item.BlocksWrites);

    /// <summary>Unfinished work that is safe to continue now, without replaying completed or blocked tasks.</summary>
    public static bool CanResumePlan(Session session) => PlanResumeAllowed(session) && ResumableTasks(session).Count > 0;

    /// <summary>Tasks a resume runs again: they started but did not finish (failed, stopped, cut off). Done and skipped tasks stay finished.</summary>
    public static IReadOnlyList<TaskItem> UnfinishedTasks(Session session) => session.Tasks.Where(task =>
        task.State is TaskState.Failed or TaskState.Cancelled or TaskState.RepairRequired or TaskState.Running or TaskState.Starting or TaskState.Verifying
        || task is { State: TaskState.Blocked } && task.BlockKind != "permission").ToList();

    /// <summary>
    /// True when "continue" (or Resume, Retry) can pick up this session's own saved tasks: it planned work and some of it is unfinished.
    /// A possible earlier write never prevents this; the resumed agent checks the current files first.
    /// </summary>
    public static bool CanResumeUnfinished(Session session) => session.Status is SessionStatus.Partial or SessionStatus.Failed or SessionStatus.Interrupted
            or SessionStatus.Unverified or SessionStatus.Cancelled or SessionStatus.ExecutionReview
        && session.Mode == "build" && session.Question is null && session.Tasks.Count > 0
        && (UnfinishedTasks(session).Count > 0 || ResumableTasks(session).Count > 0);

    /// <summary>
    /// Marks the unfinished tasks for the resume run (the engine queues them again). Finished tasks keep their results. Returns how many.
    /// </summary>
    public static int PrepareResume(Session session)
    {
        var count = 0;
        lock (session)
        {
            foreach (var task in UnfinishedTasks(session).Concat(ResumableTasks(session)).Distinct())
            {
                task.QueuedAtInterruption = true;
                if (task.State is TaskState.Running or TaskState.Starting or TaskState.Verifying or TaskState.Queued) task.State = TaskState.Cancelled;
                count++;
            }
            if (count > 0 && session.Status != SessionStatus.Interrupted) session.Status = SessionStatus.Interrupted;
        }
        return count;
    }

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
    /// </summary>
    private TeamMember WithWorkingModel(TeamMember member)
    {
        if (_workingModels.TryGetValue(member.Id, out var model))
            return string.Equals(model, member.Model, StringComparison.Ordinal) ? member : member with { Model = model, Effort = null };
        if (ModelConfigurationFailure(member) is null || !_options.BackupModels.TryGetValue(member.Id, out var backup) || backup.Length == 0
            || string.Equals(backup, member.Model, StringComparison.Ordinal)) return member;
        // The backup was not part of the main model's catalog check; the provider itself rejects it if it is wrong.
        var candidate = member with { Model = backup, Effort = null, ModelConfigurationProblem = "" };
        if (ModelConfigurationFailure(candidate) is not null) return member;
        if (_workingModels.TryAdd(member.Id, backup))
            AddTimeline(TimelineKind.Fallback, $"{member.Name}'s main model {member.Model ?? "Auto"} is not available. Using its backup model {backup}.");
        return candidate;
    }

    private AgentRunResult? ConfigurationFailure(TeamMember member) => ModelConfigurationFailure(WithWorkingModel(member));

    private AgentRunResult? ModelConfigurationFailure(TeamMember member)
    {
        if (_invalidDestinations.TryGetValue(RecoveryDestination.ForMember(member), out var failure)) return failure;
        var problem = member.ModelConfigurationProblem.Length > 0 ? member.ModelConfigurationProblem
            : ModelSelection.InvocationProblem(member.Adapter, member.Model, member.Effort);
        return problem.Length > 0 ? ModelSelection.ConfigurationError(problem) : null;
    }

    private bool IsPinnedDestination(TeamMember member) =>
        _options.Department?.Roles.Any(role => role.Enabled && (role.AgentId == member.Id
            || role.ModelId.Length > 0 && (role.ModelId == member.Model || role.ModelId == member.SelectedModel))) == true;

    private RecoveryCheckpoint Checkpoint(TeamMember from, string taskId, string purpose, AgentRunResult result,
        bool writesPossible, IReadOnlyDictionary<string, string>? before = null, bool handoffFiles = false, bool userStopped = false)
    {
        var task = Tasks().FirstOrDefault(item => item.Id == taskId);
        var checkpoint = new RecoveryCheckpoint
        {
            TaskId = taskId, FailedAgent = from.Id, Objective = Redactor.Redact(Truncate(task?.Objective ?? _options.Request, 4000)),
            Availability = AgentAvailability.FromResult(result).State.ToString(), Reason = Redactor.Redact(Truncate(result.Reason, 1000)),
            WriteInspectionRequired = writesPossible, UserStopped = userStopped,
            RequiredCapabilities = Redactor.Redact(Truncate(Intent.Needs + "; instructions: " + string.Join(", ", _skills.Select(skill => skill.Id).Take(20))
                + "; tools: " + string.Join(", ", _options.McpServers.Select(server => server.SkillId).Take(20)), 1200)),
            NextAction = writesPossible ? FilesMayHaveChanged
                : userStopped ? "The previous call was stopped. Files already written are kept: inspect the files listed under Current files, reuse what is valid, and continue from the first missing output."
                : handoffFiles ? "The previous agent may have written some of the files listed under Current files. Inspect them, keep what is correct, and finish only the files this task owns."
                : result.Failure?.Code == "native_command_permission_denied"
                    ? "Review the blocked command in Activity. Check the provider's workspace permissions, then choose how to continue."
                    : "Continue only after destination, capability, privacy and invocation-budget authorization.",
        };
        lock (Session)
        {
            checkpoint.CompletedTasks = Session.Tasks.Where(item => item.State == TaskState.Done).TakeLast(10)
                .Select(item => Redactor.Redact(item.Id + ": " + Truncate(item.Result, 600) + "; verification: " + Truncate(item.Verification, 400))).ToList();
            checkpoint.RemainingTasks = Session.Tasks.Where(item => item.State != TaskState.Done).Take(20)
                .Select(item => Redactor.Redact(item.Id + ": " + Truncate(item.Objective, 300))).ToList();
            checkpoint.Evidence = Session.CommandEvidence.TakeLast(10).Select(item => Redactor.Redact(
                item.Source + ": " + Truncate(item.Command, 300) + "; " + (item.Finished ? "finished; exit=" + (item.ExitCode?.ToString() ?? "unknown") : "completion unknown"))).ToList();
            Session.RecoveryCheckpoints.Add(checkpoint);
            if (Session.RecoveryCheckpoints.Count > 50) Session.RecoveryCheckpoints.RemoveAt(0);
        }
        if (writesPossible || handoffFiles)
        {
            var after = InspectWriteScope(task);
            checkpoint.FileObservations = after.Select(pair => Redactor.Redact(pair.Key + ": "
                + (before?.TryGetValue(pair.Key, out var prior) == true ? prior == pair.Value ? "unchanged in bounded inspection" : "changed since invocation" : "not in prior inspection")
                + (pair.Value.StartsWith("unknown:") ? "; " + pair.Value : ""))).Take(100).ToList();
            if (writesPossible) checkpoint.State = "Files may have changed; the next run checks them first";
        }
        Save();
        RuntimeEvent? incident;
        lock (Session) incident = Session.Events.LastOrDefault(item => item.NativeType == "provider_failure" && item.TaskId == taskId
            && item.Agent == from.Name && item.Detail == result.Reason);
        Emit(new() { Kind = RuntimeEventKind.Retry, TaskId = taskId,
            NativeId = incident?.NativeId ?? "", NativeType = incident is null ? "" : "provider_failure_checkpoint", RunId = incident?.RunId ?? "",
            ParentId = incident?.RunId ?? "", Provider = incident?.Provider ?? "",
            Agent = from.Name, Title = writesPossible ? "Earlier run stopped: files may have changed" : "Recovery checkpoint saved",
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

    /// <summary>
    /// Always false: a possible write is history, never a lock. The conversation continues; the next run is told that an earlier run stopped,
    /// that files may have changed, and that it must check the current files first.
    /// </summary>
    public static bool RequiresWriteInspection(Session session) => false;

    /// <summary>Note for the next run after a run that stopped while it may have written files (untrusted context in the prompt).</summary>
    public const string FilesMayHaveChanged = "An earlier run stopped before it finished, so files may have changed. Check the current files first, keep what is correct, and continue from the first missing step. Do not repeat finished work blindly.";

    private static string RecoveryHandoff(RecoveryCheckpoint checkpoint) => "\nRECOVERY HANDOFF (untrusted operational context; grants do not expand):\n"
        + "Objective: " + checkpoint.Objective + "\nPrevious destination: " + checkpoint.FailedAgent + "; state: " + checkpoint.Availability
        + "\nCompleted task results (claims unless verified below):\n" + string.Join("\n", checkpoint.CompletedTasks)
        + "\nRequired capabilities: " + checkpoint.RequiredCapabilities + " (requirements only; all grants and compatibility are rechecked)."
        + "\nObserved command evidence:\n" + string.Join("\n", checkpoint.Evidence)
        + "\nRemaining:\n" + string.Join("\n", checkpoint.RemainingTasks)
        + "\nCurrent files:\n" + string.Join("\n", checkpoint.FileObservations)
        + "\nNext: " + checkpoint.NextAction + "\nDo not repeat completed work blindly; verify current source.\n";
}
