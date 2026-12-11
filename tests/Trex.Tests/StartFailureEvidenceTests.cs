using Trex.Core.Sessions;

namespace Trex.Tests;

/// <summary>
/// "Could not start" is a claim about what happened: nothing reached the provider. When the provider answered, produced text and then
/// failed, the request failed, and saying it never started is a wrong sentence about work that did happen.
/// </summary>
public sealed class StartFailureEvidenceTests
{
    [Fact]
    public async Task A_provider_that_answered_and_then_failed_is_not_reported_as_never_starting()
    {
        using var sandbox = new Sandbox("answer-then-provider-error");
        sandbox.Mode("opencode", "answer-then-provider-error");
        var core = sandbox.Core();
        core.Settings.Leader = "opencode";
        var profile = core.SettingsStore.LoadProject(sandbox.Project);
        var members = core.BuildMembers(profile, agentIds: ["opencode"]);
        var engine = core.CreateRequest(sandbox.Project, "What is the answer?", new ScriptedHost(), members, profile, [], [],
            mode: Trex.Core.Orchestration.ChatMode.Ask);
        var session = await engine.RunAsync(CancellationToken.None);

        // The provider sent protocol events and an answer, then failed. The status must not say it never started.
        Assert.Contains(session.Events, item => item.NativeType == "provider_step_started");
        Assert.Equal(SessionStatus.Failed, session.Status);
        Assert.Equal("Request could not be completed.", session.Outcome!.Headline);
        Assert.Contains("Fixture provider stopped after answering", session.Outcome.Reason);
    }

    [Theory]
    [InlineData("codex", "fail-start")]
    [InlineData("agy", "fail-start")]
    public async Task A_cli_that_never_answered_still_reports_could_not_start(string fake, string mode)
    {
        using var sandbox = new Sandbox("never-answered-" + fake);
        sandbox.Mode(fake, mode);
        var core = sandbox.Core();
        core.Settings.Leader = fake == "agy" ? "antigravity" : "codex";
        var profile = core.SettingsStore.LoadProject(sandbox.Project);
        var members = core.BuildMembers(profile, agentIds: [fake == "agy" ? "antigravity" : "codex"]);
        var engine = core.CreateRequest(sandbox.Project, "What is the answer?", new ScriptedHost(), members, profile, [], [],
            mode: Trex.Core.Orchestration.ChatMode.Ask);
        var session = await engine.RunAsync(CancellationToken.None);

        Assert.Equal(SessionStatus.StartFailed, session.Status);
        Assert.DoesNotContain(session.Events, item => item.NativeType == "provider_step_started");
    }

    [Fact]
    public async Task An_agent_that_needs_a_sign_in_still_reports_could_not_start()
    {
        using var sandbox = new Sandbox("needs-sign-in");
        sandbox.Mode("gemini", "auth-json");
        var core = sandbox.Core();
        core.Settings.Leader = "gemini-cli";
        var profile = core.SettingsStore.LoadProject(sandbox.Project);
        var members = core.BuildMembers(profile, agentIds: ["gemini-cli"]);
        var engine = core.CreateRequest(sandbox.Project, "What is the answer?", new ScriptedHost(), members, profile, [], [],
            mode: Trex.Core.Orchestration.ChatMode.Ask);
        var session = await engine.RunAsync(CancellationToken.None);

        Assert.Equal(SessionStatus.StartFailed, session.Status);
        Assert.Contains("sign in", session.Outcome!.Reason);
    }

    [Fact]
    public async Task A_provider_that_never_answered_still_reports_could_not_start()
    {
        using var sandbox = new Sandbox("never-started");
        sandbox.Mode("codex", "fail-start");
        sandbox.Mode("agy", "fail-start");
        var core = sandbox.Core();
        var profile = core.SettingsStore.LoadProject(sandbox.Project);
        var members = core.BuildMembers(profile, agentIds: ["codex", "antigravity"]);
        var engine = core.CreateRequest(sandbox.Project, "Hello", new ScriptedHost(), members, profile, [], []);
        var session = await engine.RunAsync(CancellationToken.None);

        // Nothing from the provider arrived: this one really did not start, and must keep saying so.
        Assert.DoesNotContain(session.Events, item => item.NativeType == "provider_step_started");
        Assert.Equal(SessionStatus.StartFailed, session.Status);
    }
}
