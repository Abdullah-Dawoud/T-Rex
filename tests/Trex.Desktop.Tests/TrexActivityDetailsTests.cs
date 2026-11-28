using Trex.Core.Sessions;
using Trex.Desktop.Pages;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.VisualTree;
using Xunit;

namespace Trex.Desktop.Tests;

public sealed class TrexActivityDetailsTests
{
    [AvaloniaFact]
    public void Sparse_event_has_no_empty_metadata_or_large_blank_card()
    {
        var item = new RuntimeEvent { Kind = RuntimeEventKind.ReviewStarted, Title = "Reviewing changes" };
        var details = RuntimeActivityView.BuildDetails(Assert.Single(ActivityProjection.Build([item])), item);
        var host = new Window { Width = 360, Height = 600, Content = new StackPanel { Children = { details } } };
        host.Show(); host.UpdateLayout();
        try
        {
            Assert.Empty(details.GetVisualDescendants().OfType<Expander>());
            Assert.True(details.Bounds.Height < 160);
            Assert.DoesNotContain(details.GetVisualDescendants().OfType<SelectableTextBlock>(), text => (text.Text ?? "").Contains("Provider:"));
        }
        finally { host.Close(); }
    }

    [AvaloniaFact]
    public void Grouped_details_keep_paths_and_use_virtualized_bounded_evidence()
    {
        var events = Enumerable.Range(0, 1000).Select(index => new RuntimeEvent { Kind = RuntimeEventKind.FileRead, Path = $"src/مشروع/LongDirectory/Source{index}.cs", Title = "Inspect source", RunId = "run" }).ToArray();
        var group = Assert.Single(ActivityProjection.Build(events));
        var details = RuntimeActivityView.BuildDetails(group, events[^1]);
        var host = new Window { Width = 360, Height = 600, Content = details };
        host.Show(); host.UpdateLayout();
        try
        {
            var list = Assert.Single(details.GetVisualDescendants().OfType<ListBox>());
            Assert.Equal(1000, list.ItemCount);
            Assert.True(list.Bounds.Height <= 240);
            Assert.True(list.GetVisualDescendants().OfType<ListBoxItem>().Count() < 100);
        }
        finally { host.Close(); }
    }
}
