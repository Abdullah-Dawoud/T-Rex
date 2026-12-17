using Trex.Core.Sessions;
using Trex.Core.Projects;

namespace Trex.Desktop.Pages;

/// <summary>Capability: one skill, connected tool (MCP server) or program used in the request, shared by every agent and step that used it.</summary>
public enum AgentGraphNodeKind { Agent, Task, Tool, Artifact, Activity, Start, Result, Capability }
public sealed record AgentGraphNode(string Key, AgentGraphNodeKind Kind, string Title, string Agent, string State,
    string Task, string Activity, string Detail, string EventId, RuntimeEvent[] Evidence, bool Active = false, bool Failed = false,
    string NavigationPath = "", string ThumbnailPath = "", string ThumbnailSha256 = "", string AttemptDetails = "", string Uses = "");
public sealed record AgentGraphEdge(string From, string To, string Kind, string Evidence);
public sealed record AgentGraphSnapshot(IReadOnlyList<AgentGraphNode> Nodes, IReadOnlyList<AgentGraphEdge> Edges, int Omitted, string Provenance);

/// <summary>Only public operational evidence and explicit task/message relationships enter this projection.
/// Session.Agents is a historical roster, not configuration or evidence of invocation.</summary>
public static class AgentGraphProjection
{
    public const int MaximumAgents = 24, MaximumTasks = 48, MaximumTools = 48, MaximumArtifacts = 48, MaximumCapabilities = 48;
    private static string Key(params string[] values) => string.Join("/", values.Select(Uri.EscapeDataString));

    public static AgentGraphSnapshot Build(RuntimeEvent[] events, Session? session = null, bool live = true, string selected = "")
    {
        TaskItem[] tasks = []; AgentMessage[] messages = []; RunRecord[] records = []; Artifact[] artifacts = []; var sessionId = session?.Id ?? "";
        var skillNames = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var project = session?.Project ?? "";
        var status = SessionStatus.Running;
        if (session is not null) lock (session)
        {
            status = session.Status;
            records = session.Runs.TakeLast(500).Select(run => new RunRecord { Agent = run.Agent, AgentId = run.AgentId, RunId = run.RunId,
                Provider = run.Provider, TaskId = run.TaskId, Purpose = run.Purpose, Outcome = run.Outcome, Reason = run.Reason, ExitCode = run.ExitCode }).ToArray();
            tasks = session.Tasks.Select(task => new TaskItem { Id = task.Id, OriginalId = task.OriginalId, Aliases = [.. task.Aliases],
                Title = task.Title, Objective = task.Objective, Agent = task.Agent, State = task.State, Dependencies = [.. task.Dependencies], Note = task.Note,
                Error = task.Error, Verification = task.Verification, RepairFor = [.. task.RepairFor],
                Capabilities = [.. task.Capabilities], CapabilityReason = task.CapabilityReason }).ToArray();
            lock (session.SkillDelivery)
                foreach (var delivery in session.SkillDelivery.Where(item => item.Skill.Length > 0 && item.SkillName.Length > 0))
                    skillNames[delivery.Skill] = delivery.SkillName;
            messages = session.Messages.TakeLast(RuntimeEvents.MaximumEvents).Select(message => new AgentMessage { Id = message.Id,
                From = message.From, To = message.To, TaskId = message.TaskId, Type = message.Type }).ToArray();
            artifacts = session.Artifacts.TakeLast(RuntimeEvents.MaximumEvents).Select(item => new Artifact { Kind = item.Kind, Name = item.Name,
                Path = item.Path, Detail = item.Detail, TaskId = item.TaskId, MediaType = item.MediaType, PreviewPath = item.PreviewPath,
                PreviewSha256 = item.PreviewSha256, Sha256 = item.Sha256, Bytes = item.Bytes, At = item.At }).ToArray();
        }
        var retained = events.Where(item => session is null || item.SessionId.Length == 0 || item.SessionId == sessionId)
            .TakeLast(RuntimeEvents.MaximumEvents).ToArray();
        // Only explicit single-target repairs count as attempts. Similar labels do
        // not prove that two tasks are interchangeable.
        var roots = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var task in tasks.Where(task => task.Id.Length > 0))
            roots.TryAdd(task.Id, task.RepairFor.Count == 1 && roots.TryGetValue(task.RepairFor[0], out var parent)
                ? parent : task.Id);
        string Logical(string taskId) => roots.GetValueOrDefault(taskId, taskId);
        var nodes = new List<AgentGraphNode>();
        foreach (var item in retained.Where(item => item.Kind == RuntimeEventKind.RequestStarted
                     || item.Kind == RuntimeEventKind.TaskCompleted && item.TaskId.Length == 0)
                     .GroupBy(item => item.Kind).Select(group => group.Last()))
            nodes.Add(new(Key("request-milestone", sessionId, item.Kind.ToString()),
                item.Kind == RuntimeEventKind.RequestStarted ? AgentGraphNodeKind.Start : AgentGraphNodeKind.Result,
                item.Title, "", item.Kind == RuntimeEventKind.TaskCompleted && session is not null ? WorkflowPhase.Label(session, retained, live)
                    : item.State.Length > 0 ? item.State : "Recorded", "", "", item.Detail, item.Id, [item]));
        // Root actors aggregate sequential invocations; native subagents retain distinct run/native identity.
        var starts = retained.Where(item => item.Agent.Length > 0 && item.Kind is RuntimeEventKind.AgentStarted or RuntimeEventKind.SubAgentStarted);
        foreach (var group in starts.GroupBy(item => (item.SessionId, item.Agent, Demo: item.Source == RuntimeEventSource.Synthetic,
                     Child: item.Kind == RuntimeEventKind.SubAgentStarted ? Key(item.RunId, item.NativeId.Length > 0 ? item.NativeId : item.Id) : "")))
        {
            var start = group.Last();
            var evidence = retained.Where(item => item.SessionId == start.SessionId && item.Agent == start.Agent
                && (item.Source == RuntimeEventSource.Synthetic) == group.Key.Demo
                && (start.RunId.Length > 0 ? item.RunId == start.RunId : item.Id == start.Id)
                && item.TaskId == start.TaskId
                && (group.Key.Child.Length > 0 ? start.NativeId.Length > 0 ? item.NativeId == start.NativeId : item.Id == start.Id : item.Kind is not (RuntimeEventKind.SubAgentStarted or RuntimeEventKind.SubAgentCompleted))).ToArray();
            var terminal = evidence.LastOrDefault(item => group.Key.Child.Length > 0
                ? item.Kind is RuntimeEventKind.SubAgentCompleted or RuntimeEventKind.Error && item.NativeId == start.NativeId
                : item.NativeId.Length == 0 && (item.ParentId.Length == 0 || item.ParentId == start.RunId)
                    && item.Kind is RuntimeEventKind.AgentCompleted or RuntimeEventKind.Error);
            var last = evidence.LastOrDefault(item => item.Kind is not (RuntimeEventKind.UsageUpdated or RuntimeEventKind.CommandOutput)) ?? start;
            var invocations = group.Select(item => (item.RunId, item.TaskId)).Where(item => item.RunId.Length > 0).ToHashSet();
            var startIds = group.Select(item => item.Id).ToHashSet(StringComparer.Ordinal);
            var allEvidence = retained.Where(item => item.SessionId == start.SessionId && item.Agent == start.Agent
                && (item.Source == RuntimeEventSource.Synthetic) == group.Key.Demo
                && (item.RunId.Length > 0 ? invocations.Contains((item.RunId, item.TaskId)) : startIds.Contains(item.Id))
                && (group.Key.Child.Length > 0 ? start.NativeId.Length > 0 ? item.NativeId == start.NativeId : startIds.Contains(item.Id)
                    : item.Kind is not (RuntimeEventKind.SubAgentStarted or RuntimeEventKind.SubAgentCompleted))).ToArray();
            // One circle per agent for the whole chat: the key of a root agent does not carry the turn (session) it ran in.
            var actorKey = Key("agent", group.Key.Child.Length > 0 ? group.Key.SessionId : "", group.Key.Agent, group.Key.Demo.ToString(), group.Key.Child);
            if (!group.Key.Demo && group.Key.Child.Length == 0)
            {
                var runIds = group.Select(item => item.RunId).Where(id => id.Length > 0).ToHashSet(StringComparer.Ordinal);
                var stable = records.Where(record => record.Agent == group.Key.Agent && record.AgentId.Length > 0 && record.Provider.Length > 0
                        && (runIds.Contains(record.RunId) || record.RunId.Length == 0 && allEvidence.Any(item => item.TaskId == record.TaskId)))
                    .Select(record => (record.AgentId, record.Provider)).Distinct().Take(2).ToArray();
                if (stable.Length == 1) actorKey = Key("agent-identity", stable[0].AgentId, stable[0].Provider);
            }
            var task = tasks.FirstOrDefault(item => item.Id == start.TaskId);
            var active = terminal is null && live && SessionStatusText.IsActive(status);
            // A node says how one agent ended, which is not the question the run-level table answers. RunOutcomeWords
            // deliberately gives the run as a person reads it one word - "Stopped" for a run they stopped - and a graph
            // that went through it would flatten every distinct terminal state into that word as the table grows, until a
            // person looking at the graph could no longer tell what happened to an agent. The node keeps its own words.
            var state = terminal?.State switch { "Cancelled" => "Cancelled", "Interrupted" => "Interrupted", "TimedOut" => "Timed out",
                "Unavailable" => "Unavailable", "AuthRequired" => "Authentication required", "StartFailed" => "Failed to start",
                _ => terminal?.Kind == RuntimeEventKind.Error ? "Failed"
                : terminal is not null ? "Finished"
                : active && (last.Kind == RuntimeEventKind.ApprovalRequired || task?.State == TaskState.Waiting || status is SessionStatus.WaitingForApproval or SessionStatus.WaitingForInput or SessionStatus.Paused or SessionStatus.Stopping) ? "Waiting"
                : active ? "Working" : "No completion observed" };
            var detail = terminal?.Detail.Length > 0 ? terminal.Detail : task?.Note ?? "";
            nodes.Add(new(actorKey, AgentGraphNodeKind.Agent,
                start.Agent, start.Agent, state, task?.Label ?? (start.Title.Length > 0 ? start.Title : start.TaskId),
                last.Kind == RuntimeEventKind.TaskCompleted ? "Result in Home" : last.Title,
                detail, terminal?.Id ?? last.Id, allEvidence, active && state == "Working", state is "Failed" or "Timed out" or "Failed to start"));
        }
        // The bounded event buffer may evict a start while retaining observed operations.
        // That proves participation, never a running invocation or agent-wide failure.
        foreach (var group in retained.Where(item => item.Agent.Length > 0 && item.Kind is
                     RuntimeEventKind.CommandStarted or RuntimeEventKind.CommandCompleted or RuntimeEventKind.ToolStarted or RuntimeEventKind.ToolCompleted
                     or RuntimeEventKind.TestStarted or RuntimeEventKind.TestCompleted or RuntimeEventKind.FileRead or RuntimeEventKind.FileChanged
                     or RuntimeEventKind.ReviewStarted or RuntimeEventKind.ReviewFinding or RuntimeEventKind.UsageUpdated or RuntimeEventKind.Error
                     or RuntimeEventKind.AgentCompleted or RuntimeEventKind.SubAgentCompleted)
                     .GroupBy(item => (item.SessionId, item.Agent, Demo: item.Source == RuntimeEventSource.Synthetic)))
        {
            if (nodes.Any(node => node.Kind == AgentGraphNodeKind.Agent && node.Agent == group.Key.Agent
                && node.Evidence.Any(item => (item.Source == RuntimeEventSource.Synthetic) == group.Key.Demo))) continue;
            var evidence = group.ToArray(); var last = evidence.LastOrDefault(item => item.Kind != RuntimeEventKind.UsageUpdated) ?? evidence[^1];
            nodes.Add(new(Key("agent", "", group.Key.Agent, group.Key.Demo.ToString(), ""), AgentGraphNodeKind.Agent,
                group.Key.Agent, group.Key.Agent, "Evidence recorded", tasks.FirstOrDefault(task => task.Id == last.TaskId)?.Label ?? last.TaskId,
                last.Title, "No start or finish record for this; it does not show what an agent is doing now.", last.Id, evidence));
        }
        // Older sessions may retain invocation records after start events have been evicted.
        foreach (var group in records.Where(run => run.Agent.Length > 0 || run.AgentId.Length > 0)
                     .GroupBy(run => run.Agent.Length > 0 ? run.Agent : run.AgentId))
        {
            if (nodes.Any(node => node.Kind == AgentGraphNodeKind.Agent && node.Agent == group.Key)) continue;
            var run = group.Last(); var task = tasks.FirstOrDefault(task => task.Id == run.TaskId);
            // Same reason as the terminal state above: an agent's recorded run keeps its own word here.
            var state = run.Outcome switch { "Ok" => "Finished", "Cancelled" => "Cancelled", "TimedOut" => "Timed out",
                "Failed" => "Failed", "StartFailed" => "Failed to start", "AuthRequired" => "Authentication required",
                "Unavailable" => "Unavailable", "NoResult" => "No result", _ => "Run recorded" };
            var stableIdentity = group.Where(run => run.AgentId.Length > 0 && run.Provider.Length > 0)
                .Select(run => (run.AgentId, run.Provider)).Distinct().Take(2).ToArray();
            var recordKey = stableIdentity.Length == 1 ? Key("agent-identity", stableIdentity[0].AgentId, stableIdentity[0].Provider)
                : Key("record", "", group.Key);
            nodes.Add(new(recordKey, AgentGraphNodeKind.Agent, group.Key, group.Key, state,
                task?.Label ?? (run.Purpose.Length > 0 ? RunWords.Purpose(run.Purpose) : run.TaskId), "Record of a past call",
                "A record of a past call. Nothing is inferred about what is running now." + (run.Reason.Length > 0 ? " " + run.Reason : ""),
                "", [], false, state is "Failed" or "Timed out" or "Failed to start"));
        }
        // Task records retain queued/waiting/failure information even before any invocation is observed.
        foreach (var group in tasks.Where(task => task.Id.Length > 0).GroupBy(task => Logical(task.Id)))
        {
            var task = group.Last(); var ids = group.Select(attempt => attempt.Id).ToHashSet(StringComparer.Ordinal);
            var evidence = retained.Where(item => ids.Contains(item.TaskId)).ToArray();
            var last = evidence.LastOrDefault(item => item.Kind is not (RuntimeEventKind.UsageUpdated or RuntimeEventKind.CommandOutput));
            var state = task.State switch { TaskState.Done when group.Count() > 1 || task.Note.StartsWith("Recovered output.", StringComparison.Ordinal) => "Recovered",
                TaskState.Done => "Finished", TaskState.RepairRequired => "Repair required",
                TaskState.Queued => "Waiting to start", TaskState.Waiting => "Waiting for another task",
                TaskState.Starting => "Starting", TaskState.Running => "Running", TaskState.Verifying => "Checking the result",
                TaskState.Failed => "Failed", TaskState.Cancelled => "Cancelled", TaskState.Skipped => "Skipped",
                TaskState.Blocked => "Blocked", _ => "No state recorded" };
            if (!live && task.State is TaskState.Starting or TaskState.Running or TaskState.Verifying) state = "No completion observed";
            var attempts = records.Where(run => ids.Contains(run.TaskId)).Select(run =>
                $"{run.TaskId} · {run.Agent} · {run.Outcome}{(run.Reason.Length > 0 ? ": " + run.Reason : "")}").TakeLast(20);
            nodes.Add(new(Key("task", sessionId, group.Key), AgentGraphNodeKind.Task, group.First().Label, task.Agent, state, group.Key,
                last?.Kind == RuntimeEventKind.TaskCompleted ? "Result in Home" : last?.Title ?? task.Objective,
                task.Error.Length > 0 ? task.Error : task.Note.Length > 0 ? task.Note : task.Objective,
                last?.Id ?? "", evidence, live && task.State is TaskState.Starting or TaskState.Running or TaskState.Verifying, task.State == TaskState.Failed,
                AttemptDetails: string.Join("\n", attempts)));
        }
        // Event-only sessions still have honest task groupings, without inventing plan/dependency records.
        foreach (var group in retained.Where(item => item.TaskId.Length > 0 && !tasks.Any(task => task.Id == item.TaskId)).GroupBy(item => (item.SessionId, item.TaskId)))
        {
            var evidence = group.ToArray(); var last = evidence.LastOrDefault(item => item.Kind != RuntimeEventKind.CommandOutput) ?? evidence[^1];
            var purpose = evidence.FirstOrDefault(item => item.Kind == RuntimeEventKind.AgentStarted && item.Title.Length > 0)?.Title ?? group.Key.TaskId;
            nodes.Add(new(Key("task", group.Key.SessionId, group.Key.TaskId), AgentGraphNodeKind.Task, purpose, last.Agent,
                "Evidence recorded", group.Key.TaskId, last.Kind == RuntimeEventKind.TaskCompleted ? "Result in Home" : last.Title,
                "Task inferred from recorded task identity; no plan state available.", last.Id, evidence));
        }
        // Tool nodes represent explicit tool/command/test events. A title alone never creates a tool.
        var toolKinds = new[] { RuntimeEventKind.ToolStarted, RuntimeEventKind.ToolCompleted, RuntimeEventKind.McpCall,
            RuntimeEventKind.CommandStarted, RuntimeEventKind.CommandCompleted, RuntimeEventKind.TestStarted, RuntimeEventKind.TestCompleted };
        foreach (var group in retained.Where(item => toolKinds.Contains(item.Kind)).GroupBy(item =>
                     (item.SessionId, item.Source == RuntimeEventSource.Synthetic, item.Agent, TaskId: Logical(item.TaskId),
                      Identity: item.TaskId.Length > 0 && item.Kind is RuntimeEventKind.CommandStarted or RuntimeEventKind.CommandCompleted ? "commands"
                        : item.RunId.Length > 0 && item.NativeId.Length > 0 ? item.RunId + "/" + item.NativeId : item.Id)))
        {
            var evidence = group.ToArray(); var last = evidence[^1];
            var label = last.Command.Length > 0 ? last.Command : last.Title.Length > 0 ? last.Title : last.NativeType.Length > 0 ? last.NativeType : last.Kind.ToString();
            var commandCluster = group.Key.Identity == "commands";
            if (commandCluster) label = $"Command activity · {Math.Max(evidence.Count(item => item.Kind == RuntimeEventKind.CommandStarted), evidence.Count(item => item.Kind == RuntimeEventKind.CommandCompleted))}";
            var current = live && SessionStatusText.IsActive(status);
            var state = last.State.Length > 0 ? last.State : last.Kind switch
            {
                RuntimeEventKind.ToolStarted or RuntimeEventKind.CommandStarted or RuntimeEventKind.TestStarted => current ? "Running" : "No completion observed",
                RuntimeEventKind.ToolCompleted or RuntimeEventKind.CommandCompleted or RuntimeEventKind.TestCompleted => "Completed",
                _ => "Recorded",
            };
            nodes.Add(new(Key("tool", group.Key.SessionId, group.Key.Item2.ToString(), group.Key.Agent, group.Key.TaskId, group.Key.Identity), AgentGraphNodeKind.Tool, label, group.Key.Agent,
                commandCluster ? "Recorded" : state, group.Key.TaskId, RuntimeEvents.SourceLabel(last.Source), last.Detail,
                last.Id, evidence, current && last.Kind is RuntimeEventKind.ToolStarted or RuntimeEventKind.CommandStarted or RuntimeEventKind.TestStarted));
        }
        foreach (var artifact in artifacts.Where(item => item.Name.Length > 0 || item.Path.Length > 0)
                     .GroupBy(item => item.Path.Length > 0 ? item.Path : item.Name, OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal)
                     .Select(group => group.Last()))
        {
            var previewKind = Trex.Core.Attachments.ArtifactFormats.For(artifact.Path).Label;
            var (thumbnail, hash) = ArtifactDelivery.Thumbnail(artifact);
            if (thumbnail == artifact.Path && hash.Length != 64
                && (project.Length == 0 || !Path.IsPathFullyQualified(thumbnail) || !ProjectScanner.IsInside(project, thumbnail))) thumbnail = "";
            nodes.Add(new(Key("artifact", sessionId, artifact.Path.Length > 0 ? artifact.Path : artifact.Name), AgentGraphNodeKind.Artifact,
                artifact.Name.Length > 0 ? artifact.Name : Path.GetFileName(artifact.Path) ?? "Recorded output", "", previewKind + " output", Logical(artifact.TaskId),
                artifact.MediaType.Length > 0 ? artifact.MediaType : previewKind, artifact.Detail, "", [],
                NavigationPath: artifact.Kind == ArtifactKind.Snapshot ? "" : artifact.Path,
                ThumbnailPath: thumbnail, ThumbnailSha256: hash));
        }
        // Sparse legacy events may have neither an actor nor a task. Retain selectable evidence
        // without inventing an agent identity or asserting that this was a planned task.
        foreach (var group in retained.Where(item => item.Agent.Length == 0 && item.TaskId.Length == 0 && !toolKinds.Contains(item.Kind)
                     && item.Kind is not (RuntimeEventKind.RequestStarted or RuntimeEventKind.TaskCompleted))
                     .GroupBy(item => (item.SessionId, item.Source)))
        {
            var evidence = group.ToArray(); var last = evidence.LastOrDefault(item => item.Kind is not (RuntimeEventKind.CommandOutput or RuntimeEventKind.UsageUpdated)) ?? evidence[^1];
            nodes.Add(new(Key("activity", group.Key.SessionId, group.Key.Source.ToString()), AgentGraphNodeKind.Activity,
                "Unassigned activity", "", "Evidence recorded", "", last.Kind == RuntimeEventKind.TaskCompleted ? "Result in Home" : last.Title,
                "No agent or task identity was reported for this evidence.", last.Id, evidence));
        }
        var edges = new List<AgentGraphEdge>();
        void Edge(string from, string to, string kind, string evidence)
        { if (from != to && !edges.Any(edge => edge.From == from && edge.To == to && edge.Kind == kind)) edges.Add(new(from, to, kind, evidence)); }
        string? Actor(string name) { var matches = nodes.Where(node => node.Kind == AgentGraphNodeKind.Agent && node.Agent == name).ToArray(); return matches.Length == 1 ? matches[0].Key : null; }
        foreach (var task in tasks)
        {
            var target = nodes.FirstOrDefault(node => node.Kind == AgentGraphNodeKind.Task && node.Task == Logical(task.Id));
            if (target is null) continue;
            if (task.Agent == target.Agent && Actor(task.Agent) is { } actor) Edge(actor, target.Key, "Assigned", "Task " + task.Id + " agent assignment");
            foreach (var dependency in task.Dependencies)
            {
                var matches = tasks.Where(value => value.Id == dependency || value.OriginalId == dependency || value.Aliases.Contains(dependency)).ToArray();
                if (matches.Length == 1 && nodes.FirstOrDefault(node => node.Kind == AgentGraphNodeKind.Task && node.Task == Logical(matches[0].Id)) is { } parent)
                    Edge(parent.Key, target.Key, "Required by", "Task " + task.Id + " depends on " + dependency);
            }
        }
        foreach (var tool in nodes.Where(node => node.Kind == AgentGraphNodeKind.Tool))
        {
            if (Actor(tool.Agent) is { } actor) Edge(actor, tool.Key, "Executed", "Tool event " + tool.EventId);
            var task = nodes.FirstOrDefault(node => node.Kind == AgentGraphNodeKind.Task && node.Task == tool.Task);
            if (task is not null) Edge(task.Key, tool.Key, "Uses", "Tool event reports task " + tool.Task);
        }
        foreach (var artifact in nodes.Where(node => node.Kind == AgentGraphNodeKind.Artifact))
        {
            if (artifact.Task.Length > 0 && nodes.FirstOrDefault(node => node.Kind == AgentGraphNodeKind.Task && node.Task == artifact.Task) is { } task)
                Edge(task.Key, artifact.Key, "Produced", "Artifact record associates output with task " + artifact.Task);
            if (nodes.FirstOrDefault(node => node.Kind == AgentGraphNodeKind.Result) is { } result)
                Edge(artifact.Key, result.Key, "Result", "Recorded output for this request");
        }
        foreach (var message in messages.Where(message => message.Type is MessageType.Assignment or MessageType.Result or MessageType.Revision))
            if (Actor(message.From) is { } from && Actor(message.To) is { } to)
                Edge(from, to, message.Type == MessageType.Result ? "Handoff" : "Assignment", "Recorded message " + message.Id);
        AddCapabilities(nodes, Edge, Actor, retained, tasks, skillNames, sessionId, Logical);
        // Parent aliases must be unique within the session and provenance domain.
        var identities = new Dictionary<(string Session, bool Demo, string Id), HashSet<string>>();
        foreach (var node in nodes.Where(node => node.Kind == AgentGraphNodeKind.Agent))
        foreach (var item in node.Evidence.Where(item => item.Kind is RuntimeEventKind.AgentStarted or RuntimeEventKind.SubAgentStarted))
        foreach (var id in new[] { item.Id, item.Kind == RuntimeEventKind.AgentStarted ? item.RunId : "", item.NativeId.Length > 0 ? item.RunId + "/" + item.NativeId : "" }.Where(id => id.Length > 0))
        {
            var key = (item.SessionId, item.Source == RuntimeEventSource.Synthetic, id);
            if (!identities.TryGetValue(key, out var matches)) identities[key] = matches = [];
            matches.Add(node.Key);
        }
        foreach (var node in nodes.Where(node => node.Kind == AgentGraphNodeKind.Agent))
        foreach (var item in node.Evidence.Where(item => item.Kind is RuntimeEventKind.AgentStarted or RuntimeEventKind.SubAgentStarted && item.ParentId.Length > 0))
            if (identities.TryGetValue((item.SessionId, item.Source == RuntimeEventSource.Synthetic, item.ParentId), out var parents) && parents.Count == 1)
                Edge(parents.Single(), node.Key, "Parent", "Recorded parent: " + item.ParentId);
        var shown = new List<AgentGraphNode>();
        foreach (var kind in Enum.GetValues<AgentGraphNodeKind>())
        {
            var candidates = nodes.Where(node => node.Kind == kind).ToArray(); var limit = kind switch { AgentGraphNodeKind.Agent => MaximumAgents,
                AgentGraphNodeKind.Task => MaximumTasks, AgentGraphNodeKind.Tool => MaximumTools, AgentGraphNodeKind.Artifact => MaximumArtifacts,
                AgentGraphNodeKind.Capability => MaximumCapabilities, _ => 8 };
            var chosen = candidates.TakeLast(limit).ToList();
            if (candidates.FirstOrDefault(node => node.Key == selected || node.Evidence.Any(item => item.Id == selected)) is { } selectedNode && !chosen.Contains(selectedNode))
            { chosen.RemoveAt(0); chosen.Insert(0, selectedNode); }
            shown.AddRange(chosen);
        }
        var keys = shown.Select(node => node.Key).ToHashSet(StringComparer.Ordinal);
        var synthetic = retained.Count(item => item.Source == RuntimeEventSource.Synthetic);
        return new(shown, edges.Where(edge => keys.Contains(edge.From) && keys.Contains(edge.To)).Take(200).ToArray(), nodes.Count - shown.Count,
            synthetic == 0 ? "Recorded evidence" : synthetic == retained.Length && records.Length == 0 ? "Demo evidence; no AI ran" : "Contains demo evidence");
    }

    /// <summary>Combines validated conversation turns while keeping task/tool/output identities turn-scoped.</summary>
    public static AgentGraphSnapshot BuildConversation(IReadOnlyList<(Session Session, RuntimeEvent[] Events)> turns,
        bool live, string selected = "")
    {
        var recent = turns.TakeLast(20).ToArray();
        var snapshots = recent.Select((turn, index) => Build(turn.Events, turn.Session, live && index == recent.Length - 1, selected)).ToArray();
        var nodes = snapshots.SelectMany(snapshot => snapshot.Nodes).GroupBy(node => node.Key, StringComparer.Ordinal)
            .Select(group =>
            {
                var ordered = group.ToArray(); var latest = ordered[^1];
                var evidence = ordered.SelectMany(node => node.Evidence).GroupBy(item => (item.SessionId, item.Id)).Select(items => items.Last()).ToArray();
                return latest with { Evidence = evidence, Active = ordered.Any(node => node.Active), Failed = ordered[^1].Failed };
            }).ToList();
        var edges = snapshots.SelectMany(snapshot => snapshot.Edges).GroupBy(edge => (edge.From, edge.To, edge.Kind))
            .Select(group => group.Last()).Take(1000).ToList();
        var limits = new Dictionary<AgentGraphNodeKind, int>
        {
            [AgentGraphNodeKind.Agent] = MaximumAgents, [AgentGraphNodeKind.Task] = MaximumTasks,
            [AgentGraphNodeKind.Tool] = MaximumTools, [AgentGraphNodeKind.Artifact] = MaximumArtifacts,
            [AgentGraphNodeKind.Activity] = 8,
            [AgentGraphNodeKind.Start] = 8,
            [AgentGraphNodeKind.Result] = 8,
            [AgentGraphNodeKind.Capability] = MaximumCapabilities,
        };
        var shown = new List<AgentGraphNode>();
        foreach (var kind in Enum.GetValues<AgentGraphNodeKind>())
        {
            var candidates = nodes.Where(node => node.Kind == kind).ToArray();
            var chosen = candidates.TakeLast(limits[kind]).ToList();
            if (candidates.FirstOrDefault(node => node.Key == selected || node.Evidence.Any(item => item.Id == selected)) is { } chosenNode && !chosen.Contains(chosenNode))
            { chosen.RemoveAt(0); chosen.Insert(0, chosenNode); }
            shown.AddRange(chosen);
        }
        var keys = shown.Select(node => node.Key).ToHashSet(StringComparer.Ordinal);
        var omitted = snapshots.Sum(snapshot => snapshot.Omitted) + nodes.Count - shown.Count;
        var sources = recent.SelectMany(turn => turn.Events).TakeLast(RuntimeEvents.MaximumEvents * 20).ToArray();
        var synthetic = sources.Count(item => item.Source == RuntimeEventSource.Synthetic);
        return new(shown, edges.Where(edge => keys.Contains(edge.From) && keys.Contains(edge.To)).ToArray(), omitted,
            synthetic == 0 ? "Recorded evidence" : synthetic == sources.Length ? "Demo evidence; no AI ran" : "Contains demo evidence");
    }

    /// <summary>Kinds of capability shown on the graph, in the order a node's summary line lists them.</summary>
    public const string SkillCapability = "Skill", ToolCapability = "MCP server", ProgramCapability = "Program", LibraryCapability = "Library entry";

    /// <summary>
    /// One node per skill, connected tool (MCP server) and program the request used, joined to each agent and step that used it, and a
    /// short "uses" line on those agents and steps. Only recorded evidence counts: a skill T-Rex supplied, a connected-tool call an agent
    /// made, a command it ran, or a library entry the planner chose for a step (labelled as chosen, not as used).
    /// </summary>
    private static void AddCapabilities(List<AgentGraphNode> nodes, Action<string, string, string, string> edge, Func<string, string?> actor,
        RuntimeEvent[] retained, TaskItem[] tasks, IReadOnlyDictionary<string, string> skillNames, string sessionId, Func<string, string> logical)
    {
        var uses = new List<(string Kind, string Name, string Agent, string Task, string Relation, string Evidence, RuntimeEvent? Event)>();
        foreach (var item in retained)
        {
            var (kind, name, relation) = item.Kind switch
            {
                RuntimeEventKind.SkillUsed => (SkillCapability, SkillName(item.Title), "Given skill"),
                RuntimeEventKind.McpCall => (ToolCapability, ServerName(item), "Called"),
                RuntimeEventKind.CommandStarted => (ProgramCapability, ProgramName(item.Command), "Ran"),
                _ => ("", "", ""),
            };
            if (name.Length > 0) uses.Add((kind, name, item.Agent, item.TaskId.Length > 0 ? logical(item.TaskId) : "", relation, "Runtime event " + item.Id, item));
        }
        foreach (var task in tasks.Where(task => task.Id.Length > 0))
            foreach (var id in task.Capabilities.Where(id => id.Length > 0))
                uses.Add(skillNames.TryGetValue(id, out var name) ? (SkillCapability, name, "", logical(task.Id), "Chosen for step", "The planner chose it for task " + task.Id, null)
                    : (LibraryCapability, id, "", logical(task.Id), "Chosen for step", "The planner chose it for task " + task.Id, null));
        if (uses.Count == 0) return;
        var summaries = new Dictionary<string, List<(string Kind, string Name)>>(StringComparer.Ordinal);
        void Note(string owner, string kind, string name)
        {
            if (!summaries.TryGetValue(owner, out var list)) summaries[owner] = list = [];
            if (!list.Contains((kind, name))) list.Add((kind, name));
        }
        foreach (var group in uses.GroupBy(use => (use.Kind, Name: use.Name.ToLowerInvariant())))
        {
            var first = group.First();
            var key = Key("capability", sessionId, group.Key.Kind, group.Key.Name);
            var agents = group.Select(use => use.Agent).Where(agent => agent.Length > 0).Distinct(StringComparer.Ordinal).ToArray();
            var steps = group.Select(use => use.Task).Where(task => task.Length > 0).Distinct(StringComparer.Ordinal).ToArray();
            var reasons = tasks.Where(task => task.CapabilityReason.Length > 0 && steps.Contains(logical(task.Id))
                    && task.Capabilities.Any(id => id.Equals(first.Name, StringComparison.OrdinalIgnoreCase) || skillNames.GetValueOrDefault(id, "").Equals(first.Name, StringComparison.OrdinalIgnoreCase)))
                .Select(task => task.Id + ": " + task.CapabilityReason).Distinct().Take(6).ToArray();
            var state = (agents.Length, steps.Length) switch
            {
                (0, 0) => "Recorded",
                (0, var s) => s == 1 ? "Chosen for 1 step" : $"Chosen for {s} steps",
                (var a, 0) => a == 1 ? "Used by 1 agent" : $"Used by {a} agents",
                (var a, var s) => $"{(a == 1 ? "1 agent" : a + " agents")} · {(s == 1 ? "1 step" : s + " steps")}",
            };
            var evidence = group.Select(use => use.Event).OfType<RuntimeEvent>().TakeLast(24).ToArray();
            var detail = first.Kind + ": " + first.Name
                + (agents.Length > 0 ? "\nAgents: " + string.Join(", ", agents) : "")
                + (steps.Length > 0 ? "\nSteps: " + string.Join(", ", steps.Select(step => tasks.FirstOrDefault(task => task.Id == step)?.Label ?? step)) : "")
                + (reasons.Length > 0 ? "\nWhy the planner chose it:\n" + string.Join("\n", reasons) : "")
                + (group.All(use => use.Relation == "Chosen for step") ? "\nChosen by the planner; no use of it is recorded yet." : "");
            nodes.Add(new(key, AgentGraphNodeKind.Capability, first.Name, "", state, "", first.Kind, detail, evidence.LastOrDefault()?.Id ?? "", evidence));
            foreach (var use in group)
            {
                if (use.Agent.Length > 0 && actor(use.Agent) is { } agentKey) { edge(agentKey, key, use.Relation, use.Evidence); Note(agentKey, first.Kind, first.Name); }
                if (use.Task.Length > 0 && nodes.FirstOrDefault(node => node.Kind == AgentGraphNodeKind.Task && node.Task == use.Task) is { } taskNode)
                { edge(taskNode.Key, key, use.Relation, use.Evidence); Note(taskNode.Key, first.Kind, first.Name); }
            }
        }
        for (var index = 0; index < nodes.Count; index++)
            if (summaries.TryGetValue(nodes[index].Key, out var list))
                nodes[index] = nodes[index] with { Uses = UsesLine(list) };
    }

    /// <summary>"Skills: a, b · MCP: gmail · Programs: ffmpeg" for one agent or step.</summary>
    public static string UsesLine(IEnumerable<(string Kind, string Name)> items)
    {
        var parts = new List<string>();
        foreach (var (kind, label) in new[] { (SkillCapability, "Skills"), (LibraryCapability, "Library"), (ToolCapability, "MCP"), (ProgramCapability, "Programs") })
        {
            var names = items.Where(item => item.Kind == kind).Select(item => item.Name).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
            if (names.Length > 0) parts.Add(label + ": " + string.Join(", ", names.Take(4)) + (names.Length > 4 ? $" +{names.Length - 4}" : ""));
        }
        return string.Join(" · ", parts);
    }

    internal static string SkillName(string title)
    {
        const string prefix = "Skill supplied:";
        var name = title.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) ? title[prefix.Length..] : title;
        return name.Trim();
    }

    /// <summary>The MCP server a recorded connected-tool call went to, from the shapes the adapters report.</summary>
    internal static string ServerName(RuntimeEvent item)
    {
        if (item.NativeType == "memory_write") return "T-Rex memory";
        var title = item.Title.Trim();
        if (title.StartsWith("mcp__", StringComparison.Ordinal))
        {
            var rest = title[5..];
            var end = rest.IndexOf("__", StringComparison.Ordinal);
            return (end > 0 ? rest[..end] : rest.Split(':')[0]).Trim();
        }
        if (title.StartsWith("Using ", StringComparison.Ordinal) && title.IndexOf(':') is var colon and > 6) return title[6..colon].Trim();
        foreach (var text in new[] { title, item.Detail })
            if (text.IndexOf('/') is var slash and > 0 && !text[..slash].Contains(' ')) return text[..slash];
        return title.Length is > 0 and <= 40 ? title : "";
    }

    private static readonly HashSet<string> Shells = new(StringComparer.OrdinalIgnoreCase) { "powershell", "pwsh", "bash", "sh", "zsh", "cmd" };
    private static readonly HashSet<string> Builtins = new(StringComparer.OrdinalIgnoreCase)
    {
        "cd", "echo", "ls", "dir", "cat", "type", "mkdir", "md", "rm", "rmdir", "del", "cp", "copy", "mv", "move", "set", "export", "pwd", "test",
        "true", "false", "sleep", "start-sleep", "get-childitem", "get-content", "set-content", "write-output", "write-host", "select-string",
        "out-file", "new-item", "remove-item", "copy-item", "move-item", "test-path", "where", "which", "findstr", "grep", "find", "head", "tail",
        "sed", "awk", "sort", "wc", "touch", "chmod", "timeout", "exit", "if", "for", "foreach", "get-item", "resolve-path", "join-path", "&",
    };

    /// <summary>The program a recorded command ran, looking through a shell wrapper ("bash -lc 'ffmpeg ...'"). Empty for shell built-ins.</summary>
    internal static string ProgramName(string command)
    {
        var tokens = System.Text.RegularExpressions.Regex.Matches(command, "\"[^\"]*\"|'[^']*'|\\S+").Select(match => match.Value).Take(12).ToList();
        static string Bare(string token)
        {
            var quoted = token.TrimStart().StartsWith('"') || token.TrimStart().StartsWith('\'');
            var text = token.Trim().Trim('"', '\'').Trim();
            // A quoted full path may contain spaces ("C:\Program Files\...\ffmpeg.exe"); a quoted command line has flags after the program.
            var word = quoted && (text.Contains(":\\") || text.StartsWith('/')) && !text.Contains(" -") ? text : text.Split((char[])[' ', '\t'], 2)[0];
            // Both separators on every system: a Windows path recorded in a session is read on macOS and Linux too.
            var name = word[(word.LastIndexOfAny(['/', '\\']) + 1)..];
            var dot = name.LastIndexOf('.');
            return (dot > 0 ? name[..dot] : name).ToLowerInvariant();
        }
        var index = tokens.FindIndex(token => token != "&");
        if (index < 0) return "";
        var program = Bare(tokens[index]);
        if (Shells.Contains(program))
        {
            var flag = tokens.FindIndex(index + 1, token => token is "-c" or "-lc" or "/c" or "/C" || token.Equals("-Command", StringComparison.OrdinalIgnoreCase));
            if (flag < 0 || flag + 1 >= tokens.Count) return "";
            var inner = tokens[flag + 1].Trim().Trim('"', '\'').TrimStart('&', ' ');
            return inner.Length == 0 ? "" : ProgramName(inner);
        }
        return program.Length is 0 or > 40 || Builtins.Contains(program) ? "" : program;
    }
}






