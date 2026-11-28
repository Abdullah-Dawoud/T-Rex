using Trex.Core.Agents;
using Trex.Core.Memory;
using Trex.Core.Orchestration;
using Trex.Core.Sessions;

namespace Trex.Tests;

public sealed class TrexEvidenceTests
{
    [Fact]
    public void Handoff_preserves_command_source_and_unknown_exit_without_claiming_success()
    {
        var session = new Session { CommandEvidence = [new("one", "agent", "task", "verify", "", null, true, RuntimeEventSource.Synthetic)] };
        var text = MemoryRoleContext.Handoff(session, new("goal", [], [], []));
        Assert.Contains("Synthetic / demo command", text);
        Assert.Contains("finished; exit code unavailable", text);
        Assert.DoesNotContain("Provider-reported command", text);
    }

    [Fact]
    public void Fallback_discloses_actual_provider_override_without_url_credentials()
    {
        using var box = new Sandbox();
        var member = new TeamMember(box.Core().Registry.Get("codex")!, "fixture-model", null, true, PrivacyKind.Cloud)
        { Provider = new("fixture", "Third-party endpoint", "https://user:password@example.test/v1?token=private-value", false, "secret") };
        var destination = RequestEngine.FallbackDestination(member);
        Assert.Contains("Third-party endpoint", destination); Assert.Contains("example.test/v1", destination);
        Assert.DoesNotContain("password", destination); Assert.DoesNotContain("private-value", destination);
    }
    [Fact]
    public async Task Provider_events_retain_provenance_and_model_claims_never_become_observed_tests()
    {
        using var box = new Sandbox(); box.Mode("codex", "observed-tests");
        var core = box.Core(); var profile = core.SettingsStore.LoadProject(box.Project);
        profile.MemoryEnabled = true;
        box.LeaderPlans("Claimed 999 tests passed.");
        var engine = core.CreateRequest(box.Project, "Explain test evidence", new ScriptedHost(), core.BuildMembers(profile, agentIds: ["codex"]), profile, [], []);
        await engine.RunAsync(default);
        var events = RuntimeEvents.Snapshot(engine.Session);
        Assert.Contains(events, item => item.Kind == RuntimeEventKind.CommandCompleted && item.Source == RuntimeEventSource.Provider && item.ExitCode == 0);
        Assert.DoesNotContain(events, item => item.Kind == RuntimeEventKind.TestCompleted && item.Source == RuntimeEventSource.Trex);
        Assert.DoesNotContain(events, item => item.Title.Contains("999") && item.Kind == RuntimeEventKind.TestCompleted);
        Assert.Contains(events, item => item.Kind == RuntimeEventKind.TaskCompleted);
        Assert.Equal(events.Length, events.Select(item => item.Sequence).Distinct().Count());
        var loaded = core.Sessions.Load(engine.Session.Id)!;
        Assert.Equal(events.Length, loaded.Events.Count);
        Assert.All(loaded.Events, item => Assert.Equal(engine.Session.Id, item.SessionId));
    }

    [Fact]
    public void Handoff_is_bounded_redacted_and_role_priorities_differ()
    {
        var session = new Session { Request = "Review password=secret-test-value", Changes = [new() { Path = "src/Test.cs", Kind = "modified" }], CommandEvidence = [new("one", "Agent", "task", "dotnet test", "claimed tests", null, false)] };
        var text = MemoryRoleContext.Handoff(session, new("goal", [], [], []));
        Assert.DoesNotContain("secret-test-value", text);
        Assert.Contains("completion unknown", text); Assert.Contains("src/Test.cs", text);
        Assert.NotEqual(MemoryRoleContext.Priorities("review").First(), MemoryRoleContext.Priorities("design").First());
        Assert.DoesNotContain("claimed tests", text);
    }

    [Fact]
    public void Redaction_covers_event_details_and_native_identity()
    {
        var session = new Session();
        var item = RuntimeEvents.Append(session, new() { Title = "token=secret-test-value", Detail = "password=secret-test-value", NativeId = "sk-proj-abcdefghijklmnopqrstuvwx" });
        Assert.DoesNotContain("secret-test-value", item.Title + item.Detail);
        Assert.DoesNotContain("abcdefghijklmnop", item.NativeId);
    }

    [Fact]
    public void Redaction_precedes_bounding_so_private_keys_never_lose_their_closing_marker()
    {
        var key = "-----BEGIN PRIVATE KEY-----\n" + new string('A', 9000) + "\n-----END PRIVATE KEY-----";
        var item = RuntimeEvents.Append(new Session(), new() { Title = key, Detail = key });
        Assert.DoesNotContain("BEGIN PRIVATE KEY", item.Title + item.Detail);
        Assert.DoesNotContain(new string('A', 50), item.Title + item.Detail);
    }
}
