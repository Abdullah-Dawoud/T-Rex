using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.VisualTree;
using Trex.Core;
using Trex.Core.Platform;
using Trex.Desktop;
using Trex.Desktop.Pages;
using Xunit;

namespace Trex.Desktop.Tests;

/// <summary>
/// The composer belongs to the person from the first keystroke. A saved draft arriving after that must not touch it: the project finishes being
/// read a moment after the window opens, and the draft used to be written into the box whenever that happened, which replaced the sentence
/// being typed mid-word and dropped the draft in at the caret.
/// </summary>
public sealed class ComposerDraftTests
{
    private static (MainWindow Main, Workspace Workspace, TrexCore Core, TextBox Composer) Open()
    {
        var root = Path.Combine(Path.GetTempPath(), "trex-composer-" + Guid.NewGuid().ToString("N"));
        var core = new TrexCore(PlatformFactory.Create(root));
        core.Settings.FirstRunComplete = true; core.Settings.CheckForUpdates = false;
        var workspace = new Workspace(core, null);
        var main = new MainWindow(workspace);
        main.Show();
        main.UpdateLayout();
        var composer = main.GetVisualDescendants().OfType<TextBox>()
            .Single(box => AutomationProperties.GetName(box) == "Request");
        return (main, workspace, core, composer);
    }

    [AvaloniaFact]
    public void A_draft_arriving_after_typing_does_not_touch_the_box()
    {
        var (main, workspace, _, composer) = Open();
        try
        {
            const string typed = "Write a two-line poem about the sea.";
            foreach (var letter in typed)
            {
                composer.Text = (composer.Text ?? "") + letter;
                composer.CaretIndex = composer.Text.Length;
                main.UpdateLayout();
            }

            main.Page<HomePage>("home").RestoreDraft("Write a two-line poem about the sea.");

            Assert.Equal(typed, composer.Text);
        }
        finally { main.Close(); workspace.Shutdown(); }
    }

    [AvaloniaFact]
    public void A_draft_still_fills_an_empty_untouched_box()
    {
        var (main, workspace, _, composer) = Open();
        try
        {
            main.Page<HomePage>("home").RestoreDraft("Half a thought from yesterday");

            Assert.Equal("Half a thought from yesterday", composer.Text);
        }
        finally { main.Close(); workspace.Shutdown(); }
    }
}
