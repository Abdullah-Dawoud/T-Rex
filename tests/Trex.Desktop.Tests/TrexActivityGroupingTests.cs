using Trex.Core.Sessions;
using Trex.Desktop.Pages;
using Xunit;

namespace Trex.Desktop.Tests;

public sealed class TrexActivityGroupingTests
{
    [Fact]
    public void Accessible_group_name_does_not_dump_operational_metadata()
    {
        var group = Assert.Single(ActivityProjection.Build([new() { Kind = RuntimeEventKind.Status, Title = "Checking source", RunId = "private-run-id", Detail = "Technical detail" }]));
        Assert.Equal("Checking source", group.ToString());
        Assert.DoesNotContain("private-run-id", group.ToString());
        Assert.DoesNotContain("Technical detail", group.ToString());
    }
    private static RuntimeEvent Read(string path, string run = "r", RuntimeEventSource source = RuntimeEventSource.Provider) => new()
    { Kind = RuntimeEventKind.FileRead, Path = path, RunId = run, Agent = "agent", Source = source, Title = "Read " + path };

    [Fact]
    public void Repeated_reads_group_without_losing_evidence_or_counting_duplicate_paths()
    {
        var events = new[] { Read("a.cs"), Read("a.cs"), Read("مشروع/b.cs") };
        var group = Assert.Single(ActivityProjection.Build(events));
        Assert.Equal("Inspected 2 project files", group.Title);
        Assert.Equal(events.Select(item => item.Id), group.Events.Select(item => item.Id));
    }

    [Fact]
    public void Actor_run_task_and_source_boundaries_remain_distinct()
    {
        var first = Read("a");
        var groups = ActivityProjection.Build([first, Read("b", "other"), Read("c", source: RuntimeEventSource.Synthetic), Read("d") with { TaskId = "next" }, Read("e") with { Agent = "reviewer" }]);
        Assert.Equal(5, groups.Count);
    }

    [Fact]
    public void Failures_and_approvals_are_not_hidden_inside_context_groups()
    {
        var groups = ActivityProjection.Build([Read("a"), new() { Kind = RuntimeEventKind.Error, Title = "Access denied" }, Read("b"), new() { Kind = RuntimeEventKind.ApprovalRequired, Title = "Run migration" }]);
        Assert.Equal(4, groups.Count);
        Assert.Equal("Access denied", groups[1].Title);
        Assert.Equal("Waiting for approval", groups[3].Category);
    }

    [Fact]
    public void Skill_supply_never_becomes_verified_tool_execution()
    {
        var group = Assert.Single(ActivityProjection.Build([new() { Kind = RuntimeEventKind.SkillUsed, Title = "Skill supplied: workflow" }, new() { Kind = RuntimeEventKind.SkillUsed, Title = "Skill supplied: review" }]));
        Assert.Equal("2 workflow context entries supplied", group.Title);
        Assert.DoesNotContain("used", group.Title, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Command_output_is_folded_only_when_operation_identity_matches()
    {
        RuntimeEvent E(RuntimeEventKind kind, string id) => new() { Kind = kind, RunId = "r", NativeId = id, Title = kind.ToString() };
        var groups = ActivityProjection.Build([E(RuntimeEventKind.CommandStarted, "one"), E(RuntimeEventKind.CommandOutput, "two"), E(RuntimeEventKind.CommandCompleted, "one")]);
        Assert.Equal(3, groups.Count);
    }

    [Fact]
    public void Missing_command_identity_does_not_invent_a_shared_operation()
    {
        var groups = ActivityProjection.Build([new() { Kind = RuntimeEventKind.CommandStarted }, new() { Kind = RuntimeEventKind.CommandCompleted, ExitCode = 0 }]);
        Assert.Equal(2, groups.Count);
    }

    [Fact]
    public void Correlated_command_keeps_output_and_exit_with_original_command()
    {
        var groups = ActivityProjection.Build([
            new() { Kind = RuntimeEventKind.CommandStarted, NativeId = "cmd", Title = "dotnet test" },
            new() { Kind = RuntimeEventKind.CommandOutput, NativeId = "cmd", Detail = "Result: synthetic fixture" },
            new() { Kind = RuntimeEventKind.CommandCompleted, NativeId = "cmd", ExitCode = 1 }]);
        var group = Assert.Single(groups);
        Assert.Equal("dotnet test", group.Title);
        Assert.Equal("The command failed", group.State);
        Assert.Equal(3, group.Events.Count);
    }

    [Fact]
    public void Correlated_test_completion_groups_without_parsing_test_counts_from_prose()
    {
        var group = Assert.Single(ActivityProjection.Build([
            new() { Kind = RuntimeEventKind.TestStarted, NativeId = "test", Title = "Run unit tests" },
            new() { Kind = RuntimeEventKind.TestCompleted, NativeId = "test", Title = "Provider reports completion", Detail = "183 passed (provider text)", ExitCode = 0 }]));
        Assert.Equal("Run unit tests", group.Title);
        Assert.Equal(2, group.Events.Count);
    }
}

