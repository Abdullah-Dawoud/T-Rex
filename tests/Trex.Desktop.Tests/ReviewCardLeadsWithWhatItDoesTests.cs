using Trex.Core;
using Trex.Core.Platform;
using Trex.Desktop.Pages;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.VisualTree;
using Xunit;

namespace Trex.Desktop.Tests;

/// <summary>
/// Finding 24: the connect review card was ten grey rows. The sentence saying what the tool does was there all along,
/// but it sat in the same grey weight as the facts under it, so nothing on the card read as its point. Position is
/// this patch's job; weight belongs to the design lane.
///
/// The card is read as it renders, not as source text. The earlier version of this test compared the line order of
/// ConnectWizard.cs and failed the moment the dialog was reorganised, while the thing worth holding is that a person
/// sees the description above the facts. The fold is opened first so the facts have a position to be above.
/// </summary>
public sealed class ReviewCardLeadsWithWhatItDoesTests
{
    [AvaloniaFact]
    public async Task The_description_is_its_own_paragraph_above_the_facts()
    {
        var root = Path.Combine(Path.GetTempPath(), "trex-review-card-" + Guid.NewGuid().ToString("N"));
        var core = new TrexCore(PlatformFactory.Create(root)); core.Settings.FirstRunComplete = true;
        var workspace = new Workspace(core, null); var main = new MainWindow(workspace);
        if (main.Dialogs.Parent is Panel owner) owner.Children.Remove(main.Dialogs);
        var host = new Window { Content = main.Dialogs, Width = 1000, Height = 800 }; host.Show();
        try
        {
            var description = core.Skills.Catalog().Skills.First(skill => skill.Id == "playwright-mcp").Description;
            var task = new ConnectWizard(main).RunAsync("playwright-mcp");
            await Until(() => { host.UpdateLayout(); return Blocks(host).Any(block => block.Text == description); });
            var paragraph = Blocks(host).First(block => block.Text == description);
            Assert.IsType<Border>(paragraph.Parent);
            var fold = host.GetVisualDescendants().OfType<Expander>().First();
            fold.IsExpanded = true; host.UpdateLayout(); await Task.Delay(50); host.UpdateLayout();
            var firstFact = Blocks(host).First(block => block.Text == "Source");
            Assert.True(Top(paragraph, host) < Top(firstFact, host),
                $"The description has to render above the facts: description at {Top(paragraph, host):0.#}, first fact at {Top(firstFact, host):0.#}.");
            main.Dialogs.Close(1); Assert.False(await task);
        }
        finally { host.Close(); main.Close(); workspace.Shutdown(); }
    }

    private static TextBlock[] Blocks(Control host) =>
        host.GetVisualDescendants().OfType<TextBlock>().Where(block => block.IsVisible && block.Text is { Length: > 0 }).ToArray();

    private static double Top(Visual visual, Visual root) => visual.TranslatePoint(new Point(0, 0), root)?.Y ?? double.NaN;

    private static async Task Until(Func<bool> condition)
    {
        for (var i = 0; i < 100 && !condition(); i++) await Task.Delay(30);
        Assert.True(condition(), "The connect review card did not appear.");
    }
}
