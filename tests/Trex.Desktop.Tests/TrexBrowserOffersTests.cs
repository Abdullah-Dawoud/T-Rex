using System.Reflection;
using Trex.Core;
using Trex.Core.Agents;
using Trex.Core.Platform;
using Trex.Core.Sessions;
using Trex.Desktop.Pages;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.VisualTree;
using Xunit;

namespace Trex.Desktop.Tests;

public sealed class TrexBrowserOffersTests
{
    [AvaloniaFact]
    public void Observed_provider_url_offers_preview_without_loading_or_claiming_shared_session()
    {
        var (workspace, main) = Setup();
        try
        {
            var panel = main.WorkspacePanel;
            panel.OfferWebPreview(new Uri("https://example.com/observed"));
            panel.Select(WorkspaceSurface.Browser);
            Assert.Empty(BrowserTabs(panel));
            var offers = Offers(panel);
            var open = Assert.Single(offers.GetVisualDescendants().OfType<Button>(), b => Avalonia.Automation.AutomationProperties.GetName(b).StartsWith("Open preview ", StringComparison.Ordinal));
            Assert.Contains("cookies and live browser state are not shared", ToolTip.GetTip(open)?.ToString());
        }
        finally { main.Close(); workspace.Shutdown(); }
    }

    [AvaloniaFact]
    public async Task Loopback_offer_does_not_probe_until_open_action_and_does_not_navigate_after_failed_check()
    {
        var (workspace, main) = Setup();
        try
        {
            var panel = main.WorkspacePanel;
            var uri = new Uri("http://127.0.0.1:61523/private/page?discarded=1");
            var checks = 0;
            typeof(WorkspacePanel).GetField("_verifyLocalPreview", BindingFlags.Instance | BindingFlags.NonPublic)!.SetValue(panel,
                new Func<Uri, CancellationToken, Task<bool>>((observed, _) =>
                {
                    checks++;
                    Assert.Equal("/private/page", observed.AbsolutePath);
                    Assert.Empty(observed.Query);
                    return Task.FromResult(false);
                }));

            panel.OfferWebPreview(uri);
            panel.Select(WorkspaceSurface.Browser);
            Assert.Equal(0, checks);
            Assert.Empty(BrowserTabs(panel));
            var offeredUri = new UriBuilder(uri) { Query = "", Fragment = "" }.Uri;

            var open = Assert.Single(Offers(panel).GetVisualDescendants().OfType<Button>(), button =>
                Avalonia.Automation.AutomationProperties.GetName(button).StartsWith("Open preview ", StringComparison.Ordinal));
            Assert.Contains("127.0.0.1:61523/private/page", Avalonia.Automation.AutomationProperties.GetName(open));
            open.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
            for (var attempt = 0; attempt < 20 && ((Dictionary<string, bool?>)typeof(WorkspacePanel).GetField("_localPreviewStatus", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(panel)!)[offeredUri.AbsoluteUri] is null; attempt++)
            {
                Avalonia.Threading.Dispatcher.UIThread.RunJobs();
                await Task.Delay(5);
            }
            Avalonia.Threading.Dispatcher.UIThread.RunJobs();

            Assert.Equal(1, checks);
            Assert.False(((Dictionary<string, bool?>)typeof(WorkspacePanel).GetField("_localPreviewStatus", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(panel)!)[offeredUri.AbsoluteUri]);
            Assert.Empty(BrowserTabs(panel));
        }
        finally { main.Close(); workspace.Shutdown(); }
    }

    [AvaloniaFact]
    public async Task Loopback_offer_is_passive_and_explicit_open_verifies_before_navigation()
    {
        var (workspace, main) = Setup();
        try
        {
            var panel = main.WorkspacePanel;
            var uri = new Uri("http://127.0.0.1:61523/private/page?discarded=1");
            var checks = 0;
            typeof(WorkspacePanel).GetField("_verifyLocalPreview", BindingFlags.Instance | BindingFlags.NonPublic)!.SetValue(panel,
                new Func<Uri, CancellationToken, Task<bool>>((observed, _) =>
                {
                    checks++;
                    Assert.Equal("/private/page", observed.AbsolutePath);
                    Assert.Empty(observed.Query);
                    return Task.FromResult(false);
                }));

            panel.OfferWebPreview(uri);
            panel.Select(WorkspaceSurface.Browser);
            Assert.Equal(0, checks);
            Assert.Empty(BrowserTabs(panel));

            var open = Assert.Single(Offers(panel).GetVisualDescendants().OfType<Button>(), button =>
                Avalonia.Automation.AutomationProperties.GetName(button).StartsWith("Open preview ", StringComparison.Ordinal));
            Assert.Contains("127.0.0.1:61523/private/page", Avalonia.Automation.AutomationProperties.GetName(open));
            open.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
            for (var attempt = 0; attempt < 10 && checks == 0; attempt++)
            {
                Avalonia.Threading.Dispatcher.UIThread.RunJobs();
                await Task.Delay(5);
            }
            Avalonia.Threading.Dispatcher.UIThread.RunJobs();

            Assert.Equal(1, checks);
            Assert.Empty(BrowserTabs(panel));
            Assert.False(((Dictionary<string, bool?>)typeof(WorkspacePanel).GetField("_localPreviewStatus", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(panel)!)["http://127.0.0.1:61523/private/page"]);
        }
        finally { main.Close(); workspace.Shutdown(); }
    }

    [AvaloniaFact]
    public void Observation_rejects_credentials_and_bounds_offers_without_starting_webview()
    {
        var (workspace, main) = Setup();
        try
        {
            var panel = main.WorkspacePanel;
            panel.OfferWebPreview(new Uri("https://secret@example.com/private"));
            panel.OfferWebPreview(new Uri("file:///C:/private.txt"));
            for (var index = 0; index < 12; index++) panel.OfferWebPreview(new Uri("https://example.com/" + index));
            Assert.Equal(8, ((List<Uri>)typeof(WorkspacePanel).GetField("_pendingUrls", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(panel)!).Count);
            Assert.Empty(BrowserTabs(panel));
        }
        finally { main.Close(); workspace.Shutdown(); }
    }

    [AvaloniaFact]
    public void Terminal_command_text_is_not_server_evidence_and_project_change_discards_observed_offers()
    {
        var (workspace, main) = Setup();
        try
        {
            var panel = main.WorkspacePanel;
            workspace.Settings.LiveView = Trex.Core.Settings.LiveViewMode.Normal;
            var observe = typeof(WorkspacePanel).GetMethod("ObserveAgentActivity", BindingFlags.Instance | BindingFlags.NonPublic)!;
            observe.Invoke(panel, ["fixture", new AgentActivity(ActivityKind.ToolStarted, "curl http://localhost:5173/") { Surface = AgentSurface.Terminal, Id = "command" }]);
            Assert.Empty((List<Uri>)typeof(WorkspacePanel).GetField("_pendingUrls", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(panel)!);
            panel.OfferWebPreview(new Uri("https://example.com/project-one"));
            var second = Path.Combine(Path.GetTempPath(), "trex-browser-project-" + Guid.NewGuid().ToString("N")); Directory.CreateDirectory(second);
            workspace.ClearProject(); // OpenProject opens another window when a project is already attached.
            workspace.OpenProject(second);
            Assert.Empty((List<Uri>)typeof(WorkspacePanel).GetField("_pendingUrls", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(panel)!);
        }
        finally { main.Close(); workspace.Shutdown(); }
    }

    private static StackPanel Offers(WorkspacePanel panel) => (StackPanel)typeof(WorkspacePanel).GetField("_browserOffers", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(panel)!;
    private static List<TabItem> BrowserTabs(WorkspacePanel panel) => (List<TabItem>)typeof(WorkspacePanel).GetField("_browserItems", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(panel)!;
    private static (Workspace, MainWindow) Setup()
    {
        var root = Path.Combine(Path.GetTempPath(), "trex-browser-offers-" + Guid.NewGuid().ToString("N"));
        var project = Path.Combine(root, "project"); Directory.CreateDirectory(project);
        var core = new TrexCore(PlatformFactory.Create(Path.Combine(root, "home")));
        core.Settings.FirstRunComplete = true; core.Settings.CheckForUpdates = false;
        var workspace = new Workspace(core, null); workspace.OpenProject(project);
        var main = new MainWindow(workspace); main.Show(); main.UpdateLayout();
        return (workspace, main);
    }
}
