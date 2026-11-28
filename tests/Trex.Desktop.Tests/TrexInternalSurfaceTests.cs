using System.Reflection;
using Trex.Core;
using Trex.Core.Platform;
using Trex.Desktop.Pages;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using Xunit;

namespace Trex.Desktop.Tests;

public sealed class TrexInternalSurfaceTests
{
    [AvaloniaFact]
    public void Missing_embedded_engine_never_opens_external_browser_without_user_action()
    {
        var (workspace, main, launches) = Setup();
        Window? host = null;
        try
        {
            var preview = new WebPreview(main, browseWeb: true, createView: () => throw new PlatformNotSupportedException("Fixture: no embedded engine"));
            host = new Window { Content = preview, Width = 800, Height = 600 }; host.Show(); host.UpdateLayout();
            var target = new Uri("https://example.com/review");
            preview.Show(target, null); // Headless platform has no native web engine.
            Assert.Empty(launches.Calls);
            var button = Assert.Single(preview.GetVisualDescendants().OfType<Button>(), button =>
                Avalonia.Automation.AutomationProperties.GetName(button) == "Open in your browser");
            button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.Equal(["OpenUrl"], launches.Calls);
        }
        finally { host?.Close(); main.Close(); workspace.Shutdown(); }
    }

    [AvaloniaFact]
    public void Failed_page_load_keeps_browser_inside_Trex_and_explains_manual_fallback()
    {
        var (workspace, main, launches) = Setup();
        try
        {
            var preview = new WebPreview(main, browseWeb: true);
            typeof(WebPreview).GetMethod("NavigationFinished", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(preview, [false]);
            Assert.Empty(launches.Calls);
            var status = (TextBlock)typeof(WebPreview).GetField("_status", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(preview)!;
            Assert.Contains("Retry or choose Open in your browser", status.Text);
        }
        finally { main.Close(); workspace.Shutdown(); }
    }

    [AvaloniaFact]
    public void Browser_chrome_stays_compact_and_exposes_navigation_actions()
    {
        var (workspace, main, _) = Setup();
        Window? host = null;
        try
        {
            var preview = new WebPreview(main, browseWeb: true, createView: () => throw new PlatformNotSupportedException());
            host = new Window { Content = preview, Width = 800, Height = 600 };
            host.Show(); host.UpdateLayout();
            Assert.Collection(preview.GetVisualDescendants().OfType<Button>()
                    .Select(button => Avalonia.Automation.AutomationProperties.GetName(button)),
                name => Assert.Equal("Back", name),
                name => Assert.Equal("Forward", name),
                name => Assert.Equal("Reload", name),
                name => Assert.Equal("Go to address", name),
                name => Assert.Equal("Open in your browser", name));
            Assert.Single(preview.GetVisualDescendants().OfType<TextBox>());
            var viewport = (Border)typeof(WebPreview).GetField("_host", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(preview)!;
            Assert.Equal(0, viewport.MinHeight);
        }
        finally { host?.Close(); main.Close(); workspace.Shutdown(); }
    }

    [AvaloniaFact]
    public void Project_terminal_action_routes_to_internal_terminal()
    {
        var (workspace, main, launches) = Setup();
        Window? host = null;
        try
        {
            var page = (Control)typeof(ProjectsPage).GetMethod("Detail", BindingFlags.Instance | BindingFlags.NonPublic)!
                .Invoke(new ProjectsPage(main), [workspace.Project!])!;
            host = new Window { Content = page, Width = 1000, Height = 800 }; host.Show(); host.UpdateLayout();
            Assert.Single(page.GetVisualDescendants().OfType<Expander>(), expander => Equals(expander.Header, "Project settings and permissions")).IsExpanded = true;
            host.UpdateLayout();
            var button = Assert.Single(page.GetVisualDescendants().OfType<Button>(), button =>
                Avalonia.Automation.AutomationProperties.GetName(button) == "Open terminal here");
            button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.Empty(launches.Calls);
            var items = typeof(WorkspacePanel).GetField("_terminalItems", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(main.WorkspacePanel) as List<TabItem>;
            // Production monitor stays beside the new shell; exactly one user shell opens.
            Assert.IsType<TerminalTab>(Assert.Single(items!, item => item.Content is TerminalTab).Content);
        }
        finally { host?.Close(); main.Close(); workspace.Shutdown(); }
    }

    private static (Workspace, MainWindow, LaunchGuard) Setup()
    {
        var root = Path.Combine(Path.GetTempPath(), "trex-surfaces-" + Guid.NewGuid().ToString("N"));
        var project = Path.Combine(root, "project"); Directory.CreateDirectory(project);
        var platform = DispatchProxy.Create<IPlatformService, LaunchGuard>();
        var guard = (LaunchGuard)(object)platform;
        guard.Inner = PlatformFactory.Create(Path.Combine(root, "home"));
        var core = new TrexCore(platform); core.Settings.FirstRunComplete = true; core.Settings.CheckForUpdates = false;
        var workspace = new Workspace(core, null); workspace.OpenProject(project);
        return (workspace, new MainWindow(workspace), guard);
    }

    public class LaunchGuard : DispatchProxy
    {
        public IPlatformService Inner = null!;
        public List<string> Calls { get; } = [];
        protected override object? Invoke(MethodInfo? method, object?[]? arguments)
        {
            if (method!.Name is "OpenUrl" or "OpenPath" or "OpenTerminal" or "RunInTerminal" or "RevealInFileManager" or "Notify")
            {
                Calls.Add(method.Name);
                return method.ReturnType == typeof(bool) ? true : null;
            }
            return method.Invoke(Inner, arguments);
        }
    }
}
