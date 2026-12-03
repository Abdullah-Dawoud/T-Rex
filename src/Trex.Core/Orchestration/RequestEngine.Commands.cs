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
        lock (_approvedCommands) return [.. _approvedCommands];
    }

    /// <summary>
    /// Asks the user about each command an agent was denied, showing the whole command. A command too long or multi-line to show in full is
    /// refused without a question. Returns true when at least one new command was approved, so the call can run again.
    /// </summary>
    private async Task<bool> ApproveDeniedCommandsAsync(TeamMember member, string taskId, IReadOnlyList<string> denied, CancellationToken cancellationToken)
    {
        var approvedAny = false;
        foreach (var command in denied.Distinct(StringComparer.Ordinal).Take(5))
        {
            lock (_approvedCommands) if (_approvedCommands.Contains(command) || _refusedCommands.Contains(command)) continue;
            if (!CommandPolicy.IsApprovable(command))
            {
                lock (_approvedCommands) _refusedCommands.Add(command);
                AddTimeline(TimelineKind.Warning, $"{member.Name} wanted a command that is too long or spans several lines to show in full ({command.Length} characters). It was not run and was not offered for approval.", taskId);
                continue;
            }
            SetStatus(SessionStatus.WaitingForApproval);
            var decision = await AwaitInvocationApprovalAsync(new ApprovalRequest("Allow this command?",
                $"{member.Name} wants to run a command that is not on T-Rex's read-only list. It was not run. Approve this exact command for this request?", [member.Name])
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
