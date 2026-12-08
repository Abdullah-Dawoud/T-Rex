using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.VisualTree;
using Trex.Core;
using Trex.Core.Platform;
using Trex.Desktop;
using Xunit;

namespace Trex.Desktop.Tests;

/// <summary>A page is only ever highlighted as itself: Live work used to light up the past-activity entry.</summary>
public sealed class NavigationHighlightTests
{
    [AvaloniaFact]
    public void Live_work_highlights_no_other_entry()
    {
        var root = Path.Combine(Path.GetTempPath(), "trex-nav-highlight-" + Guid.NewGuid().ToString("N"));
        var core = new TrexCore(PlatformFactory.Create(root));
        core.Settings.FirstRunComplete = true; core.Settings.CheckForUpdates = false;
        var workspace = new Workspace(core, null);
        var main = new MainWindow(workspace);
        try
        {
            main.Show();
            main.Navigate("room");
            main.UpdateLayout();
            var lit = main.GetVisualDescendants().OfType<Button>()
                .Where(button => button.Classes.Contains("nav") && button.Classes.Contains("active"))
                .Select(button => AutomationProperties.GetName(button))
                .ToList();
            Assert.DoesNotContain("Past activity", lit);
        }
        finally { main.Close(); workspace.Shutdown(); }
    }
}
