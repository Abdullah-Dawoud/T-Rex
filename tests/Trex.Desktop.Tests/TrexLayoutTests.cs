using Trex.Desktop.Ui;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.VisualTree;
using Xunit;

namespace Trex.Desktop.Tests;

public sealed class TrexLayoutTests
{
    private const string LongLabel = "Review project knowledge and connection permissions · مراجعة معرفة المشروع وصلاحيات الاتصال";
    private const string LongPath = @"C:\Users\Example\Documents\ProjectKnowledgeAndConnectionPermissions\DesignReview\CurrentRelease\SourceOfTruth.json";

    [AvaloniaTheory]
    [InlineData(720, 1.25)]
    [InlineData(720, 1.5)]
    [InlineData(240, 1.25)]
    [InlineData(240, 1.5)]
    public void Buttons_badges_and_headers_keep_long_labels_inside_available_width(double width, double scale)
    {
        App.ApplyTextScale(scale);
        var button = Kit.Button(LongLabel, () => { }, icon: Icons.Check);
        var badge = Kit.Badge(LongLabel, Tone.Success);
        var setting = Kit.SettingRow(LongLabel, LongPath, Kit.Button("Review connection permissions · مراجعة الصلاحيات", () => { }));
        var pageHeader = Kit.PageHeader(LongLabel, LongPath, Kit.Row(8, Kit.Button(LongLabel, () => { }), Kit.Button("Export", () => { })));
        var section = Kit.SectionHeader(LongLabel, LongPath, Kit.Button(LongLabel, () => { }));
        var content = Kit.Column(12, button, badge, setting, pageHeader, section);
        var host = new Window { Width = width, Height = 1600, Content = new ScrollViewer { Content = content, HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled } };
        host.Show();
        try
        {
            host.UpdateLayout();
            foreach (var block in content.GetVisualDescendants().OfType<TextBlock>().Where(block => block.Text is LongLabel or LongPath))
            {
                Assert.Equal(TextWrapping.Wrap, block.TextWrapping);
                Assert.True(block.Bounds.Width > 0);
                var origin = block.TranslatePoint(default, content)!.Value;
                Assert.True(origin.X >= -1, $"Text starts outside content: {origin.X}");
                Assert.True(origin.X + block.Bounds.Width <= width + 1, $"Text extends beyond {width}: {origin.X + block.Bounds.Width}");
                Assert.True(block.DesiredSize.Height <= block.Bounds.Height + 1, "Wrapped text height is clipped");
            }
            Assert.True(double.IsNaN(button.Height));
            Assert.True(button.Bounds.Height >= button.MinHeight);
            if (width == 240)
            {
                Assert.True(button.Bounds.Height > 32);
                var parts = ((Panel)setting).Children;
                Assert.True(parts[1].Bounds.Top >= parts[0].Bounds.Bottom, "Compact settings control overlaps label");
            }
        }
        finally { host.Close(); App.ApplyTextScale(1); }
    }

    [AvaloniaFact]
    public void Intentional_trimming_keeps_full_path_available_in_tooltip()
    {
        var block = Kit.Text(LongPath).Trimmed(160);
        Assert.Equal(TextWrapping.NoWrap, block.TextWrapping);
        Assert.Equal(TextTrimming.CharacterEllipsis, block.TextTrimming);
        Assert.Equal(LongPath, ToolTip.GetTip(block));
    }

    [AvaloniaFact]
    public void Header_actions_return_to_horizontal_layout_when_width_increases()
    {
        var actions = Kit.Row(8, Kit.Button(LongLabel, () => { }), Kit.Button("Export", () => { }));
        var header = Kit.PageHeader("Project", LongPath, actions);
        header.Measure(new Size(240, double.PositiveInfinity));
        header.Arrange(new Rect(0, 0, 240, header.DesiredSize.Height));
        Assert.Equal(Orientation.Vertical, actions.Orientation);
        header.Measure(new Size(1280, double.PositiveInfinity));
        header.Arrange(new Rect(0, 0, 1280, header.DesiredSize.Height));
        Assert.Equal(Orientation.Horizontal, actions.Orientation);
    }

    [AvaloniaTheory]
    [InlineData(240)]
    [InlineData(720)]
    public void List_items_constrain_runtime_path_labels(double width)
    {
        var label = Kit.Text(LongPath + " · " + LongLabel);
        var list = new ListBox { ItemsSource = new[] { label } };
        var host = new Window { Width = width, Height = 700, Content = list };
        host.Show();
        try
        {
            host.UpdateLayout();
            var origin = label.TranslatePoint(default, host)!.Value;
            Assert.True(label.Bounds.Width > 0);
            Assert.True(origin.X + label.Bounds.Width <= width + 1, "List item allows horizontal text overflow");
            Assert.True(label.Bounds.Height > 30, "Long list text does not wrap");
        }
        finally { host.Close(); }
    }
}
