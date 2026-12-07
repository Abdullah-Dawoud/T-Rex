using Avalonia;
using Avalonia.Headless.XUnit;
using Avalonia.Media.Imaging;
using Xunit;
using Trex.Desktop.Pages;

namespace Trex.Desktop.Tests;

/// <summary>Panning re-renders the graph on every pointer move; label layouts are reused, not rebuilt each frame.</summary>
public sealed class NexusRenderCacheTests
{
    [AvaloniaFact]
    public void Panning_a_few_hundred_nodes_reuses_the_label_layouts()
    {
        var entities = Enumerable.Range(0, 300).Select(index => new NexusEntity("n" + index, NexusKind.Task, "Placeholder task " + index, "Recorded", "test")).ToList();
        var positions = entities.Select((node, index) => (node.Id, Box: new Rect(index % 20 * 120, index / 20 * 120, 100, 80)))
            .ToDictionary(item => item.Id, item => item.Box);
        var canvas = new NexusCanvas();
        canvas.Set(new NexusSnapshot(entities, [], ""), positions, null);
        canvas.Measure(new Size(1600, 1200));
        canvas.Arrange(new Rect(0, 0, 1600, 1200));
        canvas.Restore(1, new Vector(-900, -700));
        using var bitmap = new RenderTargetBitmap(new PixelSize(1600, 1200));
        void Render() { using var context = bitmap.CreateDrawingContext(); canvas.Render(context); }

        Render();
        var first = canvas.LabelLayoutsCreated;
        Assert.True(first > 50, $"Expected labelled nodes in view, got {first} layouts.");
        for (var step = 1; step <= 10; step++)
        {
            canvas.Restore(1, new Vector(-900 + step * 3, -700 + step * 2));
            Render();
        }
        Assert.Equal(first, canvas.LabelLayoutsCreated);
    }
}
