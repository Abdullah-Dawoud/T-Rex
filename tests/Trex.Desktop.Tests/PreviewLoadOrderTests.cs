using Xunit;
using Trex.Desktop.Pages;

namespace Trex.Desktop.Tests;

// Work order item 149: an older preview load that finished last could replace the file the user selected.
public sealed class PreviewLoadOrderTests
{
    [Fact]
    public void Only_the_last_selected_load_may_show_its_content()
    {
        var loads = Enumerable.Range(0, 5).Select(_ => new CancellationTokenSource()).ToList();
        CancellationTokenSource? current = null;
        foreach (var load in loads) { current?.Cancel(); current = load; } // five quick tab switches

        // The loads finish in reverse order; only the last selection may show.
        for (var i = loads.Count - 1; i >= 0; i--)
            Assert.Equal(i == loads.Count - 1, WorkspacePanel.IsCurrentLoad(current, loads[i].Token));
        Assert.False(WorkspacePanel.IsCurrentLoad(null, loads[^1].Token));
        foreach (var load in loads) load.Dispose();
    }
}
