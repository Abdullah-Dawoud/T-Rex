using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.VisualTree;
using Trex.Core;
using Trex.Core.Platform;
using Trex.Desktop;
using Trex.Desktop.Pages;
using Xunit;

namespace Trex.Desktop.Tests;

/// <summary>The Models card says which state it is in instead of standing empty under a heading.</summary>
public sealed class ModelsSectionStateTests
{
    [AvaloniaFact]
    public void With_no_models_the_card_says_so_and_keeps_the_way_to_get_them()
    {
        var root = Path.Combine(Path.GetTempPath(), "trex-models-state-" + Guid.NewGuid().ToString("N"));
        var core = new TrexCore(PlatformFactory.Create(root));
        core.Settings.FirstRunComplete = true; core.Settings.CheckForUpdates = false;
        var workspace = new Workspace(core, null);
        var main = new MainWindow(workspace);
        try
        {
            main.Show();
            main.Navigate("settings");
            main.Page<SettingsPage>("settings").ShowSection("models");
            main.UpdateLayout();
            var texts = main.GetVisualDescendants().OfType<TextBlock>().Select(text => text.Text ?? "").ToList();
            // df2da511e (wording lane, "Settings name the thing the person is changing") rewrote this sentence; the assertion named the old one.
            Assert.Contains(texts, text => text.StartsWith("No models yet. Choose an AI service", StringComparison.Ordinal));
            Assert.Contains(main.GetVisualDescendants().OfType<Button>(), button =>
                button.GetVisualDescendants().OfType<TextBlock>().Any(text => text.Text == "Choose models"));
        }
        finally { main.Close(); workspace.Shutdown(); }
    }
}
