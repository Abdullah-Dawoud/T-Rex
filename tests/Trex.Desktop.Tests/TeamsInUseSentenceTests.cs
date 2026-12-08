using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.VisualTree;
using Trex.Core;
using Trex.Core.Platform;
using Xunit;

namespace Trex.Desktop.Tests;

/// <summary>The only sentence that explains Automatic was cut at the card edge: "...3D is added only when you ask fo".</summary>
public sealed class TeamsInUseSentenceTests
{
    [AvaloniaTheory]
    [InlineData(1280)]
    [InlineData(720)]
    public async Task The_in_use_sentence_wraps_inside_its_card_and_ends_whole(int width)
    {
        var root = Path.Combine(Path.GetTempPath(), "trex-teams-inuse-" + Guid.NewGuid().ToString("N"));
        var project = Path.Combine(root, "project");
        Directory.CreateDirectory(project);
        var core = new TrexCore(PlatformFactory.Create(Path.Combine(root, "home")));
        core.Settings.FirstRunComplete = true;
        core.Settings.CheckForUpdates = false;
        var workspace = new Workspace(core, project);
        var main = new MainWindow(workspace);
        main.Width = width; main.Height = 800;
        try
        {
            main.Show();
            main.Navigate("teams");
            for (var i = 0; i < 20; i++) { main.UpdateLayout(); await Task.Delay(50); }
            var text = main.GetVisualDescendants().OfType<TextBlock>().First(block => block.Text?.StartsWith("T-Rex reads each request and combines", StringComparison.Ordinal) == true);
            Assert.EndsWith("for every request.", text.Text);
            var card = text.GetVisualAncestors().OfType<Border>().First(border => border.Classes.Contains("card") || border.CornerRadius.TopLeft >= 8);
            var left = text.TranslatePoint(default, main)!.Value.X;
            var cardRight = card.TranslatePoint(new Point(card.Bounds.Width, 0), main)!.Value.X;
            Assert.True(left + text.Bounds.Width <= cardRight + 0.5, $"text ends at {left + text.Bounds.Width}, card at {cardRight}");
            Assert.True(text.Bounds.Height > text.FontSize * 1.8, "the sentence takes more than one line at this width");
        }
        finally { main.Close(); workspace.Shutdown(); }
    }
}
