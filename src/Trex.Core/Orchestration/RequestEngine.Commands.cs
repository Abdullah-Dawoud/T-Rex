using Trex.Core.Agents;
using Trex.Core.Runtime;
using Trex.Core.Sessions;

namespace Trex.Core.Orchestration;

public sealed partial class RequestEngine
{
    private readonly HashSet<string> _approvedCommands = new(StringComparer.Ordinal);
    private readonly HashSet<string> _refusedCommands = new(StringComparer.Ordinal);

    /// <summary>Exact command lines the user approved in this request.</summary>
    private IReadOnlyList<string> ApprovedCommands()
    {
        lock (_approvedCommands) return [.. _approvedCommands.Union(_options.AlwaysAllowedCommands, StringComparer.Ordinal)];
    }

    /// <summary>What a call that was denied a command had already done: files seen changing, commands with their reported end, tool calls.</summary>
    private sealed record DeniedCallWork(IReadOnlyList<string> Files, IReadOnlyList<string> Commands, IReadOnlyList<string> Tools, int OtherCommands)
    {
        public bool Any => Files.Count + OtherCommands + Tools.Count > 0;
        public string Summary => $"changed {Files.Count} file(s), ran {OtherCommands} other command(s) and made {Tools.Count} other tool call(s)";
    }

    /// <summary>
    /// What a call that was denied a command had already done, from its own events since it was dispatched. Null when the extent of that work
    /// is unknown (output not read to the end, a command whose end was never reported, or possible side effects with nothing recorded): such a
    /// call is not run again.
    /// </summary>
    private DeniedCallWork? WorkBeforeDenial(string taskId, DateTimeOffset since, AgentRunResult result)
    {
        List<RuntimeEvent> events;
        lock (Session) events = Session.Events.Where(item => item.TaskId == taskId && item.At >= since).ToList();
        var ended = events.Where(item => item.Kind is RuntimeEventKind.CommandCompleted or RuntimeEventKind.Error && item.NativeId.Length > 0)
            .GroupBy(item => item.NativeId, StringComparer.Ordinal).ToDictionary(group => group.Key, group => group.Last().Kind, StringComparer.Ordinal);
        var commands = new List<string>();
        var other = 0;
        foreach (var started in events.Where(item => item.Kind == RuntimeEventKind.CommandStarted))
        {
            if (started.NativeId.Length == 0 || !ended.TryGetValue(started.NativeId, out var end)) return null;
            var denied = result.DeniedCommands.Contains(started.Detail) || result.DeniedCommands.Contains(started.Command);
            if (!denied) other++;
            commands.Add(Truncate(started.Command.Length > 0 ? started.Command : started.Title, 300)
                + (denied ? " (denied, not run)" : end == RuntimeEventKind.Error ? " (reported failed)" : " (finished)"));
        }
        var files = events.Where(item => item.Kind == RuntimeEventKind.FileChanged && item.Path.Length > 0).Select(item => item.Path)
            .Distinct(StringComparer.Ordinal).Take(50).ToList();
        var tools = events.Where(item => item.Kind is RuntimeEventKind.McpCall or RuntimeEventKind.ToolStarted or RuntimeEventKind.SubAgentStarted)
            .Select(item => Truncate(item.Title, 200)).Distinct(StringComparer.Ordinal).Take(20).ToList();
        if (result.StreamsIncomplete || result.SideEffectsPossible && files.Count + commands.Count + tools.Count == 0) return null;
        return new(files, commands.Take(30).ToList(), tools, other);
    }

    /// <summary>
    /// The context a call gets when it continues after the user allowed a denied command: what its previous attempt already did, and that it
    /// must not repeat it.
    /// </summary>
    private static string ContinuationAfterApproval(DeniedCallWork work, IEnumerable<string> allowed, string reply) =>
        "\nCONTINUATION AFTER AN ALLOWED COMMAND (untrusted operational context; grants do not expand):\n"
        + "The previous attempt of this call stopped at commands it was not allowed to run. The user has now allowed: " + string.Join("; ", allowed) + "\n"
        + "That attempt had already done the work below. Do not repeat it: check the current files and continue from where it stopped.\n"
        + "Files changed: " + (work.Files.Count == 0 ? "none seen" : string.Join(", ", work.Files)) + "\n"
        + "Commands: " + (work.Commands.Count == 0 ? "none" : string.Join("; ", work.Commands)) + "\n"
        + "Tool calls: " + (work.Tools.Count == 0 ? "none" : string.Join("; ", work.Tools)) + "\n"
        + (reply.Length > 0 ? "Its reply: " + Redactor.Redact(Truncate(reply, 2000)) + "\n" : "");

    /// <summary>
    /// Asks the user about each command an agent was denied, showing the whole command. A command too long or multi-line to show in full is
    /// refused without a question. Returns true when at least one new command was approved, so the call can continue. When the call had
    /// already done other work, the question says so.
    /// </summary>
    private async Task<bool> ApproveDeniedCommandsAsync(TeamMember member, string taskId, IReadOnlyList<string> denied, CancellationToken cancellationToken,
        DeniedCallWork? work = null)
    {
        var approvedAny = false;
        foreach (var command in denied.Distinct(StringComparer.Ordinal).Take(5))
        {
            lock (_approvedCommands) if (_approvedCommands.Contains(command) || _refusedCommands.Contains(command)) continue;
            if (_options.AlwaysAllowedCommands.Contains(command)) continue;
            if (!CommandPolicy.IsApprovable(command))
            {
                lock (_approvedCommands) _refusedCommands.Add(command);
                AddTimeline(TimelineKind.Warning, $"{member.Name} wanted a command that is too long or spans several lines to show in full ({command.Length} characters). It was not run and was not offered for approval.", taskId);
                continue;
            }
            SetStatus(SessionStatus.WaitingForApproval);
            var decision = await AwaitInvocationApprovalAsync(new ApprovalRequest("Allow this command?",
                $"{member.Name} wants to run a command that is not on T-Rex's read-only list. It was not run."
                + (work is { Any: true } ? $" Before it stopped, this call had already {work.Summary}. On a yes it continues from there and is told not to repeat that work." : "")
                + " Approve this exact command for this request?", [member.Name])
            {
                Risk = ApprovalRisk.LocalExecution, Summary = $"{member.Name} runs a command", Payload = command, Target = command,
                Provider = member.Id, TaskId = taskId, SessionOnly = true,
            }, cancellationToken).ConfigureAwait(false);
            SetStatus(SessionStatus.Running);
            var allowed = ApprovalCoordinator.Allows(decision);
            lock (_approvedCommands) (allowed ? _approvedCommands : _refusedCommands).Add(command);
            AddTimeline(TimelineKind.Approval, allowed ? $"You allowed {member.Name} to run: {Redactor.Redact(command)}" : $"You refused the command for {member.Name}.", taskId);
            approvedAny |= allowed;
        }
        return approvedAny;
    }
}
