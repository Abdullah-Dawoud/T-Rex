using Trex.Core.Sessions;
using Trex.Desktop.Pages;
using Xunit;

namespace Trex.Desktop.Tests;

public sealed class TrexAgentProjectionTests
{
    [Theory]
    // The node keeps the specific state. The run-level table gives the run one word as a person reads it ("Cancelled" for a
    // run they stopped), and the graph must not inherit that: a node says how one agent ended, and a stop by the person and
    // a stop by the app are different answers to that question.
    [InlineData("Cancelled", "Cancelled")]
    [InlineData("Interrupted", "Interrupted")]
    [InlineData("TimedOut", "Timed out")]
    [InlineData("Unavailable", "Unavailable")]
    public void Root_terminal_outcome_keeps_specific_state(string outcome, string state)
    {
        var start = Start("start", "Engineer", "run");
        var end = start with { Id = "end", Kind = RuntimeEventKind.Error, ParentId = "run", State = outcome };
        var node = Assert.Single(AgentGraphProjection.Build([start, end]).Nodes, value => value.Kind == AgentGraphNodeKind.Agent);
        Assert.Equal(state, node.State); Assert.False(node.Active);
    }
    private static RuntimeEvent Start(string id, string agent, string run, string task = "") => new() { Id = id, Agent = agent, RunId = run,
        TaskId = task, Kind = RuntimeEventKind.AgentStarted, Source = RuntimeEventSource.Synthetic, Title = "Fixture task " + task };

    [Fact]
    public void Task_dependencies_and_messages_are_explicit_and_roster_does_not_invent_invocations()
    {
        var session = new Session { Id = "fixture", Agents = ["Configured-looking roster entry"], Tasks = [
            new() { Id = "design", Agent = "Designer", Title = "Design", State = TaskState.Done },
            new() { Id = "build", Agent = "Engineer", Title = "Build", Dependencies = ["design"] }],
            Messages = [new() { Id = "message", From = "Designer", To = "Engineer", Type = MessageType.Result }] };
        var result = AgentGraphProjection.Build([Start("a", "Designer", "one", "design"), Start("b", "Engineer", "two", "build")], session);
        Assert.Equal(2, result.Nodes.Count(node => node.Kind == AgentGraphNodeKind.Agent));
        Assert.DoesNotContain(result.Nodes, node => node.Title.Contains("roster"));
        Assert.Single(result.Edges, edge => edge.Kind == "Required by");
        Assert.Single(result.Edges, edge => edge.Kind == "Handoff");
        Assert.Equal(2, result.Edges.Count(edge => edge.Kind == "Assigned"));
        var noRelations = AgentGraphProjection.Build([Start("a", "Designer", "one"), Start("b", "Engineer", "two")]);
        Assert.Empty(noRelations.Edges);
    }

    [Fact]
    public void Tool_failure_does_not_fail_agent_and_prior_failed_run_does_not_taint_fallback()
    {
        var first = Start("a", "Engineer", "old", "task"); var next = Start("b", "Engineer", "new", "task");
        var result = AgentGraphProjection.Build([first, first with { Id = "failed", Kind = RuntimeEventKind.Error, ParentId = "old" },
            next, next with { Id = "tool-error", Kind = RuntimeEventKind.Error, NativeId = "tool", ParentId = "new/tool", Detail = "Fixture tool error" }]);
        var node = Assert.Single(result.Nodes, node => node.Kind == AgentGraphNodeKind.Agent);
        Assert.Equal("Working", node.State); Assert.False(node.Failed);
        var ended = AgentGraphProjection.Build([next, next with { Id = "end", Kind = RuntimeEventKind.Error, ParentId = "new" }]);
        Assert.Equal("Failed", Assert.Single(ended.Nodes, node => node.Kind == AgentGraphNodeKind.Agent).State);
        var historical = AgentGraphProjection.Build([next], live: false);
        Assert.Equal("No completion observed", Assert.Single(historical.Nodes, node => node.Kind == AgentGraphNodeKind.Agent).State);
    }

    [Fact]
    public void Same_named_native_children_keep_independent_state_and_parent_edges()
    {
        var root = Start("root", "Leader", "run");
        var child = root with { Id = "a", Agent = "Worker", Kind = RuntimeEventKind.SubAgentStarted, NativeId = "a", ParentId = "run" };
        var other = child with { Id = "b", NativeId = "b" };
        var result = AgentGraphProjection.Build([root, child, other, other with { Id = "b-end", Kind = RuntimeEventKind.SubAgentCompleted }]);
        var workers = result.Nodes.Where(node => node.Agent == "Worker").ToArray();
        Assert.Equal(2, workers.Length); Assert.Single(workers, node => node.State == "Working"); Assert.Single(workers, node => node.State == "Finished");
        Assert.Equal(2, result.Edges.Count(edge => edge.Kind == "Parent"));
    }

    [Fact]
    public void Retained_projection_is_bounded_selected_evidence_is_pinned_and_demo_does_not_resolve_real_parent()
    {
        var events = Enumerable.Range(0, 1000).Select(index => Start("agent-" + index, "Agent " + index, "run-" + index, "task-" + index)).ToArray();
        var result = AgentGraphProjection.Build(events, selected: "agent-0");
        Assert.Equal(AgentGraphProjection.MaximumAgents + AgentGraphProjection.MaximumTasks, result.Nodes.Count);
        Assert.Contains(result.Nodes, node => node.Kind == AgentGraphNodeKind.Agent && node.Evidence.Any(item => item.Id == "agent-0"));
        Assert.True(result.Omitted > 0);
        var real = Start("real", "Real", "run") with { Source = RuntimeEventSource.Provider };
        var demoChild = Start("demo", "Demo", "run") with { Kind = RuntimeEventKind.SubAgentStarted, NativeId = "child", ParentId = "run" };
        Assert.Empty(AgentGraphProjection.Build([real, demoChild]).Edges);
    }

    [Fact]
    public void Session_filter_rejects_foreign_events_and_ambiguous_dependency_aliases()
    {
        var session = new Session { Id = "fixture", Tasks = [new() { Id = "a", OriginalId = "alias" }, new() { Id = "b", Aliases = ["alias"] },
            new() { Id = "c", Dependencies = ["alias", "missing"] }] };
        var result = AgentGraphProjection.Build([Start("foreign", "Foreign", "run") with { SessionId = "different" }], session);
        Assert.DoesNotContain(result.Nodes, node => node.Kind == AgentGraphNodeKind.Agent); Assert.Empty(result.Edges);
    }
    [Fact]
    public void Historical_run_records_remain_participation_evidence_without_live_start_events()
    {
        var session = new Session { Id = "fixture", Status = SessionStatus.Complete,
            Runs = [new() { Agent = "Historical engineer", RunId = "past", TaskId = "task", Purpose = "Recorded repair", Outcome = "Ok", ExitCode = 0 }] };
        var result = AgentGraphProjection.Build([], session, live: false);
        var agent = Assert.Single(result.Nodes, node => node.Kind == AgentGraphNodeKind.Agent);
        Assert.Equal("Historical engineer", agent.Agent); Assert.False(agent.Active);
        Assert.Equal("Finished", agent.State); Assert.Empty(agent.EventId);
        Assert.Contains("A record of a past call. Nothing is inferred about what is running now.", agent.Detail);
    }    [Fact]
    public void Retained_operational_evidence_keeps_actor_visible_when_start_was_evicted()
    {
        var evidence = Start("retained", "Engineer", "run", "task") with { Kind = RuntimeEventKind.CommandCompleted,
            NativeId = "command", Title = "Fixture command", ExitCode = 1 };
        var result = AgentGraphProjection.Build([evidence]);
        var agent = Assert.Single(result.Nodes, node => node.Kind == AgentGraphNodeKind.Agent);
        Assert.Equal("Evidence recorded", agent.State); Assert.False(agent.Failed); Assert.False(agent.Active);
        Assert.Contains(agent.Evidence, item => item.Id == evidence.Id);
    }}




