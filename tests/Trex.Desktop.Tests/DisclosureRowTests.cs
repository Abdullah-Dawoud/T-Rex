using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.VisualTree;
using Trex.Desktop.Ui;
using Xunit;

namespace Trex.Desktop.Tests;

/// <summary>
/// "Verification and changes" only opened from the chevron at the far right, about 320 px from the words. The tester pressed the words three
/// times and nothing happened, then pressed the chevron and it opened. A row that looks like a row and answers only at one end is a defect
/// wherever it appears, so the whole row toggles and the chevron is the indicator.
/// </summary>
public sealed class DisclosureRowTests
{
    [AvaloniaFact]
    public void Pressing_the_words_opens_the_section()
    {
        var section = Disclosure.Create("Verification and changes", Kit.Text("Read ~/trex-demo/a1.txt (content: hello a1, 8 bytes).", "small"));
        var window = new Window { Width = 500, Height = 200, Content = section };
        window.Show();
        window.UpdateLayout();
        Avalonia.Threading.Dispatcher.UIThread.RunJobs();
        Assert.False(Disclosure.IsOpen(section));

        var title = window.GetVisualDescendants().OfType<TextBlock>().First(block => block.Text == "Verification and changes");
        var middle = title.TranslatePoint(new Point(title.Bounds.Width / 2, title.Bounds.Height / 2), window);
        Assert.NotNull(middle);
        window.MouseDown(middle!.Value, MouseButton.Left);
        window.MouseUp(middle.Value, MouseButton.Left);
        window.UpdateLayout();

        Assert.True(Disclosure.IsOpen(section));

        // And the chevron still closes it, so it stays the accessible control rather than becoming decoration.
        var arrow = window.GetVisualDescendants().OfType<Button>().First(button => button.Name == Disclosure.ArrowName);
        var arrowMiddle = arrow.TranslatePoint(new Point(arrow.Bounds.Width / 2, arrow.Bounds.Height / 2), window);
        Assert.NotNull(arrowMiddle);
        window.MouseDown(arrowMiddle!.Value, MouseButton.Left);
        window.MouseUp(arrowMiddle.Value, MouseButton.Left);
        window.UpdateLayout();
        Assert.False(Disclosure.IsOpen(section));
    }
}
