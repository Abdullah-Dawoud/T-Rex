using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.VisualTree;
using Trex.Core;
using Trex.Core.Platform;
using Trex.Desktop.Pages;
using Xunit;

namespace Trex.Desktop.Tests;

/// <summary>With no project the Memory page said memory was off, then offered a live input and button. It now says it once and turns the controls off.</summary>
public sealed class MemoryNoProjectTests
{
    [AvaloniaFact]
    public async Task Without_a_project_the_add_controls_are_off_and_the_page_states_it_once()
    {
        var root = Path.Combine(Path.GetTempPath(), "trex-memory-noproject-" + Guid.NewGuid().ToString("N"));
        var core = new TrexCore(PlatformFactory.Create(Path.Combine(root, "home")));
        core.Settings.FirstRunComplete = true;
        core.Settings.CheckForUpdates = false;
        var workspace = new Workspace(core, null);
        var main = new MainWindow(workspace);
        try
        {
            main.Show();
            main.Navigate("memory");
            for (var i = 0; i < 20; i++) { main.UpdateLayout(); await Task.Delay(50); }
            var input = main.GetVisualDescendants().OfType<TextBox>().First(box => AutomationProperties.GetName(box) == "Add a memory");
            var add = main.GetVisualDescendants().OfType<Button>().First(button => AutomationProperties.GetName(button) == "+ Add Memory");
            Assert.False(input.IsEnabled);
            Assert.False(add.IsEnabled);
            Assert.Equal(MemoryFactsView.AddNeedsProject, input.PlaceholderText);
            var texts = main.GetVisualDescendants().OfType<TextBlock>().Where(text => text.IsEffectivelyVisible).Select(text => text.Text ?? "").ToArray();
            Assert.Single(texts, text => text == MemoryPage.NoProjectNote);
            Assert.DoesNotContain(texts, text => text.StartsWith("Open a project and T-Rex will start remembering", StringComparison.Ordinal));
        }
        finally { main.Close(); workspace.Shutdown(); }
    }
}
