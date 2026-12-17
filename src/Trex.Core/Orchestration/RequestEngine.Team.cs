using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Trex.Core.Settings;
using Trex.Core.Agents;
using Trex.Core.Projects;
using Trex.Core.Runtime;
using Trex.Core.Sessions;
using Trex.Core.Connections;

namespace Trex.Core.Orchestration;

/// <summary>
/// The team can change while a request runs: the person turns an agent on or off, or picks another model. Work that is already
/// running finishes as it is; every step that starts afterwards uses the new team, and waiting steps move to an agent that joined.
/// </summary>
public sealed partial class RequestEngine
{
    private IReadOnlyList<TeamMember>? _teamNow;
    private readonly System.Collections.Concurrent.ConcurrentDictionary<string, TeamMember> _everOnTeam = new(StringComparer.Ordinal);
    private readonly HashSet<string> _joined = new(StringComparer.Ordinal);
    private TaskCompletionSource _teamChanged = new(TaskCreationOptions.RunContinuationsAsynchronously);

    /// <summary>The team as it stands now.</summary>
    public IReadOnlyList<TeamMember> Team => Volatile.Read(ref _teamNow) ?? _options.Members;

    /// <summary>Replaces the team for the rest of the run. The Leader always stays: it holds the plan.</summary>
    public void SetTeam(IReadOnlyList<TeamMember> members)
    {
        TaskCompletionSource signal;
        string added, removed;
        lock (_everOnTeam)
        {
            var before = Team;
            var next = members.Any(member => member.Id == _leader.Id) ? members.ToList() : [_leader, .. members];
            var joined = next.Where(member => before.All(old => old.Id != member.Id)).ToList();
            var left = before.Where(old => next.All(member => member.Id != old.Id)).ToList();
            foreach (var member in before) _everOnTeam[member.Id] = member;
            foreach (var member in joined) _joined.Add(member.Id);
            added = string.Join(", ", joined.Select(member => member.Name));
            removed = string.Join(", ", left.Select(member => member.Name));
            Volatile.Write(ref _teamNow, next);
            signal = _teamChanged;
            _teamChanged = new(TaskCreationOptions.RunContinuationsAsynchronously);
        }
        lock (Session) Session.Agents = Session.Agents.Union(Team.Select(member => member.Name)).ToList();
        if (added.Length > 0) AddTimeline(TimelineKind.Input, $"You added {added}. It takes work from the next step.");
        if (removed.Length > 0) AddTimeline(TimelineKind.Input, $"You removed {removed}. It finishes its current step and gets no more.");
        signal.TrySetResult();
    }

    private Task TeamChange { get { lock (_everOnTeam) return _teamChanged.Task; } }

    private TeamMember? OnTeam(string id) => Team.FirstOrDefault(member => member.Id == id) ?? _everOnTeam.GetValueOrDefault(id);

    /// <summary>
    /// Moves a waiting step when the person changed the team: off an agent they removed, or from a busy agent to an idle one they
    /// added. A step pinned to a department role stays where it was put.
    /// </summary>
    private void RebalanceWaiting(TaskItem task)
    {
        if (Volatile.Read(ref _teamNow) is not { } team || task.DepartmentRole.Length > 0 && _options.DepartmentRoleMembers.ContainsKey(task.DepartmentRole)) return;
        var gone = team.All(member => member.Id != task.Agent);
        var busy = !gone && _runningPerAgent.GetValueOrDefault(task.Agent) >= Member(task.Agent).Adapter.MaxConcurrentRuns;
        if (!gone && !busy) return;
        var next = team.Where(member => member.Id != task.Agent && (gone || _joined.Contains(member.Id))
                && _runningPerAgent.GetValueOrDefault(member.Id) == 0 && ConfigurationFailure(member) is null && !ConsumptionExhausted(member)
                && _registry.Health(member.Id).Healthy && (task.AffectedFiles.Count == 0 || member.CanWrite))
            .FirstOrDefault();
        if (next is null) return;
        lock (Session) task.Agent = next.Id;
        AddTimeline(TimelineKind.Info, $"{Number(task.Id)} moved to {next.Name}.", task.Id);
    }
}
