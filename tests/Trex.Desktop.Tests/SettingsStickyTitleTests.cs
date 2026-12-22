using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.VisualTree;
using Trex.Core;
using Trex.Core.Platform;
using Xunit;

namespace Trex.Desktop.Tests;

/// <summary>Scrolling a long Settings section must not carry the title and the section list off the screen.</summary>
public sealed class SettingsStickyTitleTests
{
    [AvaloniaFact]
    public async Task The_title_and_section_list_stay_put_while_the_section_scrolls()
    {
        var root = Path.Combine(Path.GetTempPath(), "trex-settings-sticky-" + Guid.NewGuid().ToString("N"));
        var project = Path.Combine(root, "project");
        Directory.CreateDirectory(project);
        var core = new TrexCore(PlatformFactory.Create(Path.Combine(root, "home")));
        core.Settings.FirstRunComplete = true;
        core.Settings.CheckForUpdates = false;
        var workspace = new Workspace(core, project);
        var main = new MainWindow(workspace);
        main.Width = 1280; main.Height = 600;
        try
        {
            main.Show();
            main.Navigate("settings");
            main.Page<Trex.Desktop.Pages.SettingsPage>("settings").ShowSection("diagnostics");
            for (var i = 0; i < 20; i++) { main.UpdateLayout(); await Task.Delay(50); }
            var title = main.GetVisualDescendants().OfType<TextBlock>().First(text => text.Text == "Diagnostics" && text.Classes.Contains("title"));
            var general = main.GetVisualDescendants().OfType<Button>().First(button => Avalonia.Automation.AutomationProperties.GetName(button) == "General");
            var before = (title.TranslatePoint(default, main)!.Value.Y, general.TranslatePoint(default, main)!.Value.Y);
            var body = main.GetVisualDescendants().OfType<ScrollViewer>().Where(viewer => viewer.Extent.Height > viewer.Viewport.Height + 1
                && !viewer.IsVisualAncestorOf(general)).ToArray(); // a short window scrolls the section list too, but only by itself
            Assert.NotEmpty(body); // the section's content is the thing that scrolls
            foreach (var viewer in body) viewer.Offset = new Vector(0, viewer.Extent.Height);
            main.UpdateLayout();
            var after = (title.TranslatePoint(default, main)!.Value.Y, general.TranslatePoint(default, main)!.Value.Y);
            Assert.Equal(before, after);
            Assert.True(after.Item1 >= 0 && after.Item2 >= 0 && after.Item2 < main.Height);
        }
        finally { main.Close(); workspace.Shutdown(); }
    }
}
