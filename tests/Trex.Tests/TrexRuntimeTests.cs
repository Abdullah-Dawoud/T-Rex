using Trex.Core.Agents;
using Trex.Core.Sessions;
using Trex.Core.Skills;

namespace Trex.Tests;

public sealed class TrexRuntimeTests
{
    [Fact]
    public void Session_index_retains_team_for_scoped_usage_without_loading_other_projects()
    {
        using var box = new Sandbox();
        var store = new SessionStore(Path.Combine(box.Home, "sessions"));
        store.Save(new() { Project = box.Project, Team = "software-builder", Usage = new() { ["fixture"] = new() { InputTokens = 12 } } });
        Assert.Equal("software-builder", Assert.Single(store.List(box.Project)).Team);
    }
    [Fact]
    public void Runtime_stream_rejects_foreign_sessions_and_bounds_redacted_details()
    {
        var session = new Session { Id = "one", Project = "project-one" };
        Assert.Throws<ArgumentException>(() => RuntimeEvents.Append(session, new() { SessionId = "other" }));
        for (var i = 0; i < 10000; i++) RuntimeEvents.Append(session, new() { Kind = RuntimeEventKind.ToolStarted, Title = "Reading file " + i, Detail = i == 9999 ? new string('x', 9000) : "Fixture operational detail", Source = RuntimeEventSource.Provider });
        Assert.Equal(RuntimeEvents.MaximumEvents, session.Events.Count);
        Assert.Equal(10000, session.Events[^1].Sequence);
        Assert.All(session.Events, item => Assert.True(item.Detail.Length <= RuntimeEvents.MaximumDetail));
        Assert.Equal(10000 - RuntimeEvents.MaximumEvents, session.DroppedEvents);
        Assert.Equal("one", session.Events[^1].SessionId);
    }

    [Fact]
    public void Usage_distinguishes_unknown_partial_and_complete_without_zero_fill()
    {
        Assert.Equal("Not reported by provider", ProviderUsage.Describe(null));
        var partial = new UsageReport { InputTokens = 12, Source = "Fixture" };
        Assert.Equal("Partial", ProviderUsage.Coverage(partial));
        Assert.Null(partial.OutputTokens);
        Assert.Equal("Cost unavailable", ProviderUsage.Cost(partial));
        Assert.Equal("Known", ProviderUsage.Coverage(partial with { OutputTokens = 0 }));
        var total = UsageReport.Combine(partial, new UsageReport { OutputTokens = 4 });
        Assert.Equal(12, total!.InputTokens); Assert.Equal(4, total.OutputTokens);
        Assert.True(total.IsPartialAggregate);
    }

    [Fact]
    public void Removed_serena_is_absent_from_active_catalog_and_rejected_for_execution()
    {
        Assert.DoesNotContain(SkillManager.BuiltInCatalog().Skills, skill => skill.Id == "serena");
        Assert.Contains(SkillManager.ValidateManifest(new SkillManifest { Id = "serena", Name = "Legacy" }), p => p.Contains("removed", StringComparison.OrdinalIgnoreCase));
    }
}
