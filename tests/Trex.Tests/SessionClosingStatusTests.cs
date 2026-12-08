using Trex.Core.Sessions;
using Xunit;

namespace Trex.Tests;

/// <summary>
/// Closing the app mid-run is not the user cancelling the request. The run still reaches a terminal state and writes its own last session,
/// but that state says Interrupted, so reopening does not report a cancel the user never asked for.
/// </summary>
public sealed class SessionClosingStatusTests
{
    private const string Done = """{"goal_status":"COMPLETE","reason":"Answered.","verification":"Read the request.","tasks":[]}""";

    private static async Task<Session> RunWhileClosing(Sandbox sandbox, bool closing)
    {
        var core = sandbox.Core();
        core.Settings.Leader = "codex";
        var profile = core.SettingsStore.LoadProject(sandbox.Project);
        var members = core.BuildMembers(profile, agentIds: ["codex", "antigravity"]);
        var engine = core.CreateRequest(sandbox.Project, "Hello", new ScriptedHost(), members, profile, [], []);
        if (closing) engine.MarkClosing();
        using var cancel = new CancellationTokenSource();
        cancel.Cancel();
        return await engine.RunAsync(cancel.Token);
    }

    [Fact]
    public async Task Closing_the_app_saves_the_running_session_as_interrupted()
    {
        using var sandbox = new Sandbox("session-closing");
        sandbox.LeaderPlans(Done);

        var session = await RunWhileClosing(sandbox, closing: true);

        Assert.Equal(SessionStatus.Interrupted, session.Status);
        Assert.Equal("T-Rex was closed during this request.", session.Outcome!.Headline);
        Assert.Equal(SessionStatus.Interrupted, new SessionStore(sandbox.Platform.Paths.Sessions).Load(session.Id)!.Status);
    }

    [Fact]
    public async Task Cancelling_from_the_window_still_saves_the_session_as_cancelled()
    {
        using var sandbox = new Sandbox("session-cancelled");
        sandbox.LeaderPlans(Done);

        var session = await RunWhileClosing(sandbox, closing: false);

        Assert.Equal(SessionStatus.Cancelled, session.Status);
        Assert.Equal(SessionStatus.Cancelled, new SessionStore(sandbox.Platform.Paths.Sessions).Load(session.Id)!.Status);
    }
}
