using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using Trex.Core;
using Trex.Core.Platform;
using Trex.Desktop;
using Trex.Desktop.Pages;
using Xunit;

namespace Trex.Desktop.Tests;

/// <summary>The empty Downloads page names where downloads are authorized, and now takes you there.</summary>
public sealed class DownloadsEmptyStateTests
{
    [AvaloniaFact]
    public void Empty_page_offers_the_way_to_authorize_a_download()
    {
        var root = Path.Combine(Path.GetTempPath(), "trex-downloads-empty-" + Guid.NewGuid().ToString("N"));
        var core = new TrexCore(PlatformFactory.Create(root));
        core.Settings.FirstRunComplete = true; core.Settings.CheckForUpdates = false;
        var workspace = new Workspace(core, null);
        var main = new MainWindow(workspace);
        try
        {
            main.Show();
            main.Navigate("downloads");
            main.UpdateLayout();
            var button = main.GetVisualDescendants().OfType<Button>()
                .Single(control => AutomationProperties.GetName(control) == "Open Updates");
            Assert.True(button.IsVisible, "The empty Downloads page offers no way to authorize a download.");

            button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            main.UpdateLayout();
            Assert.Equal("settings", main.CurrentPageId);
            Assert.Equal("updates", main.Page<SettingsPage>("settings").CurrentSection);
        }
        finally { main.Close(); workspace.Shutdown(); }
    }
}
