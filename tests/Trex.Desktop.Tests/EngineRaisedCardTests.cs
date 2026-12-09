using System.Reflection;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Trex.Core;
using Trex.Core.Agents;
using Trex.Core.Orchestration;
using Trex.Core.Platform;
using Trex.Core.Settings;
using Xunit;

namespace Trex.Desktop.Tests;

/// <summary>
/// The tester's two unanswerable cards both arrived through a real engine run, not through a call made from the UI: the engine holds the session, the
/// host raises the approval, and only then does the window draw a card. This drives that path - a real RequestEngine and its own host - against a real
/// MainWindow and states the same invariant: one card in the window, on screen, and a click the engine receives.
/// </summary>
public sealed class EngineRaisedCardTests
{
    private sealed class Consent : IWorkspaceUi
    {
        public Task<bool> ConfirmAsync(string title, string message, string confirm, string cancel) => Task.FromResult(true);
        public void Toast(string title, string message, ToastKind kind) { }
        public void Notify(string title, string message, ToastKind kind, bool onlyWhenInactive = false) { }
        public Task<ApprovalDecision> ApprovalAsync(ApprovalRequest request) => Task.FromResult(ApprovalDecision.Deny);
        public Task<MissingChoice> ResolveMissingAsync(MissingCapability missing, IReadOnlyList<MissingCapability> all) => Task.FromResult(MissingChoice.Cancel);
        public Task<bool> ConnectToolAsync(string skillId) => Task.FromResult(false);
    }

    private static ApprovalRequest Request() =>
        new("Allow agents to change files?", "The plan changes files in the project.", ["fixture"])
        { Capability = "write-project", Risk = ApprovalRisk.WorkspaceWrite, ToolId = "write-project" };

    [AvaloniaFact]
    public async Task A_card_raised_by_a_real_engine_run_is_one_card_in_the_window_and_a_click_answers_it()
    {
        var root = Path.Combine(Path.GetTempPath(), "trex-engine-card-" + Guid.NewGuid().ToString("N"));
        var project = Path.Combine(root, "project");
        Directory.CreateDirectory(project);
        var core = new TrexCore(PlatformFactory.Create(Path.Combine(root, "home")));
        core.Settings.FirstRunComplete = true;
        core.Settings.CheckForUpdates = false;
        var workspace = new Workspace(core, project) { Ui = new Consent() };
        var main = new MainWindow(workspace);
        try
        {
            // A real engine for this project, and the host the workspace gives it: the same path an approval takes in the app.
            var adapter = new OllamaAdapter(() => "fixture");
            var member = new TeamMember(adapter, "fixture", null, true, PrivacyKind.Local);
            var engine = new RequestEngine(new RequestOptions { Project = project, Request = "Change a file", Members = [member], Leader = member },
                new AgentRegistry(core.Platform, [adapter]), workspace);
            var host = Host(workspace, core, project, engine);

            main.Show();
            main.Navigate("home");
            Pump(main);
            workspace.ShowSession(engine.Session);
            Pump(main);

            var pending = host.RequestApprovalAsync(Request(), CancellationToken.None);
            Pump(main);
            Pump(main);

            var cards = main.GetVisualDescendants().OfType<Button>()
                .Where(button => AutomationProperties.GetName(button) == "Allow once").ToArray();
            var ids = $"engineSession='{engine.Session.Id}' shown='{workspace.Session?.Id}' "
                + $"pending={string.Join(",", workspace.PendingApprovals.Select(item => item.Id))} "
                + $"thread={string.Join(",", workspace.Thread.Select(turn => turn.Id))} cardsInWindow={cards.Length}";
            Assert.True(cards.Length == 1, ids);
            Assert.True(cards[0].IsEffectivelyVisible && cards[0].Bounds.Width > 0, ids);
            var centre = cards[0].TranslatePoint(new Point(cards[0].Bounds.Width / 2, cards[0].Bounds.Height / 2), main);
            Assert.NotNull(centre);
            main.MouseMove(centre!.Value);
            Pump(main);
            main.MouseDown(centre.Value, Avalonia.Input.MouseButton.Left);
            main.MouseUp(centre.Value, Avalonia.Input.MouseButton.Left);
            Pump(main);
            Assert.Equal(ApprovalDecision.Allow, await pending.WaitAsync(TimeSpan.FromSeconds(5)));

            // The tester's second card: the same request's follow-up, whose detail says what it adds. It must still carry the answers.
            var followUp = host.RequestApprovalAsync(new ApprovalRequest("Allow OpenCode to run #1?",
                "Create r49a.txt\n\nThis is the same request you just allowed to change files. What it adds: run commands.", ["OpenCode"])
            { Capability = "task-access:write;commands;", Risk = ApprovalRisk.Destructive, Provider = "opencode:default", TaskId = "task-a" }, CancellationToken.None);
            Pump(main);
            Pump(main);
            var second = main.GetVisualDescendants().OfType<Button>()
                .Where(button => AutomationProperties.GetName(button) == "Allow once").ToArray();
            Assert.True(second.Length == 1, $"follow-up card: allowButtonsInWindow={second.Length} pending={string.Join(",", workspace.PendingApprovals.Select(item => item.Id))}");
            Assert.True(second[0].IsEffectivelyVisible && second[0].Bounds.Height > 0, "the follow-up card's Allow once is in the tree but has no size on screen");
            var followCentre = second[0].TranslatePoint(new Point(second[0].Bounds.Width / 2, second[0].Bounds.Height / 2), main);
            Assert.NotNull(followCentre);
            main.MouseMove(followCentre!.Value);
            Pump(main);
            main.MouseDown(followCentre.Value, Avalonia.Input.MouseButton.Left);
            main.MouseUp(followCentre.Value, Avalonia.Input.MouseButton.Left);
            Pump(main);
            Assert.Equal(ApprovalDecision.Allow, await followUp.WaitAsync(TimeSpan.FromSeconds(5)));
        }
        finally
        {
            main.Close();
            workspace.Shutdown();
            try { Directory.Delete(root, recursive: true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        }
    }

    /// <summary>The engine host the workspace hands a request, built the way the workspace builds it (see BackgroundApprovalOriginTests).</summary>
    private static IEngineHost Host(Workspace workspace, TrexCore core, string project, RequestEngine engine)
    {
        var type = typeof(Workspace);
        var ownerType = type.GetNestedType("GrantOwner", BindingFlags.NonPublic)!;
        var owner = Activator.CreateInstance(ownerType, nonPublic: true)!;
        ownerType.GetField("Session")!.SetValue(owner, engine.Session);
        var originType = type.GetNestedType("ApprovalOrigin", BindingFlags.NonPublic)!;
        var origin = Activator.CreateInstance(originType, [core.SettingsStore.LoadProject(project), project, owner])!;
        var hostType = type.GetNestedType("RequestHost", BindingFlags.NonPublic)!;
        return (IEngineHost)Activator.CreateInstance(hostType, [workspace, origin])!;
    }

    private static void Pump(MainWindow main)
    {
        for (var pass = 0; pass < 3; pass++) { main.UpdateLayout(); Dispatcher.UIThread.RunJobs(); }
    }
}
