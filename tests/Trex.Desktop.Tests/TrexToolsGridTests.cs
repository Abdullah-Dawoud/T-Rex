using Trex.Core;
using Trex.Core.Platform;
using Trex.Desktop.Pages;
using Trex.Desktop.Ui;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.LogicalTree;
using Avalonia.Threading;
using Xunit;

namespace Trex.Desktop.Tests;

/// <summary>The Tools card grid: it reflows with the window, keeps every card in a row the same height, and never overflows.</summary>
public sealed class TrexToolsGridTests
{
    private static ResponsiveGrid Grid(int cards, int spanAt = -1)
    {
        var grid = new ResponsiveGrid { MinCellWidth = 300, Gap = 12 };
        for (var i = 0; i < cards; i++)
        {
            var card = new Border { MinHeight = 80 + (i % 3) * 40, Child = new TextBlock { Text = "card " + i } };
            if (i == spanAt) ResponsiveGrid.SetSpan(card, true);
            grid.Children.Add(card);
        }
        return grid;
    }

    private static void Layout(ResponsiveGrid grid, double width)
    {
        grid.Measure(new Size(width, double.PositiveInfinity));
        grid.Arrange(new Rect(0, 0, width, grid.DesiredSize.Height));
    }

    [AvaloniaTheory]
    [InlineData(1400, 4)]
    [InlineData(1000, 3)]
    [InlineData(700, 2)]
    [InlineData(620, 2)]
    [InlineData(400, 1)]
    [InlineData(280, 1)]
    public void Columns_follow_the_width_and_nothing_leaves_the_grid(double width, int columns)
    {
        var grid = Grid(9);
        Layout(grid, width);
        Assert.Equal(columns, grid.ColumnsFor(width));
        Assert.Equal(columns, grid.Children.Select(child => child.Bounds.X).Distinct().Count() == 0 ? 0 : grid.Children.Take(columns).Select(child => Math.Round(child.Bounds.X)).Distinct().Count());
        foreach (var child in grid.Children)
        {
            Assert.True(child.Bounds.Left >= -0.01 && child.Bounds.Right <= width + 0.01, $"card at {child.Bounds} leaves a grid {width} wide");
            Assert.True(child.Bounds.Width >= Math.Min(width, 300) - 0.5 || columns == 1);
        }
    }

    [AvaloniaFact]
    public void Cards_in_a_row_share_one_height_and_one_top_so_pinned_footers_line_up()
    {
        var grid = Grid(8);
        Layout(grid, 1000);
        var rows = grid.Children.Select((child, index) => (child, row: index / 3)).GroupBy(item => item.row);
        foreach (var row in rows)
        {
            Assert.Single(row.Select(item => Math.Round(item.child.Bounds.Top)).Distinct());
            Assert.Single(row.Select(item => Math.Round(item.child.Bounds.Height)).Distinct());
        }
        // Rows stack without overlap.
        Assert.True(grid.Children[3].Bounds.Top >= grid.Children[0].Bounds.Bottom + 11);
    }

    [AvaloniaFact]
    public void An_opened_card_takes_a_whole_row_and_the_others_flow_around_it()
    {
        var grid = Grid(7, spanAt: 4);
        Layout(grid, 1000);
        var opened = grid.Children[4];
        Assert.Equal(1000, opened.Bounds.Width, 0.5);
        Assert.Equal(0, opened.Bounds.X, 0.5);
        Assert.DoesNotContain(grid.Children.Where(child => child != opened), child => child.Bounds.Top < opened.Bounds.Bottom && child.Bounds.Bottom > opened.Bounds.Top);
    }

    [AvaloniaFact]
    public void The_Tools_hub_lists_tools_as_cards_with_install_pinned_in_the_footer()
    {
        var root = Path.Combine(Path.GetTempPath(), "tools-grid-" + Guid.NewGuid().ToString("N"));
        var core = new TrexCore(PlatformFactory.Create(root));
        core.Settings.FirstRunComplete = true; core.Settings.CheckForUpdates = false;
        var workspace = new Workspace(core, null);
        var main = new MainWindow(workspace);
        try
        {
            var page = main.Page<ConnectionsPage>("connections"); _ = page.View;
            page.OnShown(); Dispatcher.UIThread.RunJobs();
            var discover = page.View.GetLogicalDescendants().OfType<Button>().First(item => AutomationProperties.GetName(item).StartsWith("Tools: Discover", StringComparison.Ordinal));
            discover.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent)); Dispatcher.UIThread.RunJobs();

            var grid = page.View.GetLogicalDescendants().OfType<ResponsiveGrid>().Single();
            Assert.True(grid.Children.Count >= 20, "library, programs and extensions are all listed as cards");
            page.View.GetLogicalDescendants().OfType<TextBox>().First(box => AutomationProperties.GetName(box) == "Search tools").Text = "moviepy";
            Dispatcher.UIThread.RunJobs();
            var card = grid.Children.OfType<Border>().First(item => AutomationProperties.GetName(item) == "Tool card: MoviePy");
            var buttons = card.GetLogicalDescendants().OfType<Button>().Select(AutomationProperties.GetName).ToArray();
            Assert.Contains("Install: MoviePy", buttons);
            Assert.Contains("Details: MoviePy", buttons);
            // The facts line shows stars and license; Piper appears once.
            Assert.Contains(card.GetLogicalDescendants().OfType<TextBlock>(), text => (text.Text ?? "").Contains("stars") && (text.Text ?? "").Contains("MIT"));
            page.View.GetLogicalDescendants().OfType<TextBox>().First(box => AutomationProperties.GetName(box) == "Search tools").Text = "piper";
            Dispatcher.UIThread.RunJobs();
            Assert.Single(grid.Children.OfType<Border>(), item => AutomationProperties.GetName(item).Contains("Piper", StringComparison.OrdinalIgnoreCase));
            // Nothing was installed by merely looking.
            Assert.Equal(0, core.Integrations.Jobs.All().Count);
        }
        finally { main.Close(); workspace.Shutdown(); }
    }
}
