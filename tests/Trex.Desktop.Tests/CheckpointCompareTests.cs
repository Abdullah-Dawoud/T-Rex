using Trex.Desktop.Pages;
using Trex.Desktop.Ui;
using Xunit;

namespace Trex.Desktop.Tests;

/// <summary>Spec item 6: comparing checkpoints with nothing previewed compared the newest checkpoint with itself.</summary>
public sealed class CheckpointCompareTests
{
    [Fact]
    public void With_nothing_previewed_the_two_most_recent_checkpoints_are_compared()
    {
        var pair = WorkspacePanel.ComparePair(["c3.png", "c2.png", "c1.png"], null);

        Assert.Equal(("c3.png", "c2.png"), pair);
    }

    [Fact]
    public void A_previewed_checkpoint_is_compared_with_a_different_one()
    {
        var files = new[] { "c3.png", "c2.png", "c1.png" };

        var pair = WorkspacePanel.ComparePair(files, "c2.png");

        Assert.NotNull(pair);
        Assert.NotEqual(pair!.Value.Left, pair.Value.Right);
        Assert.Equal("c2.png", pair.Value.Left);
    }

    [Fact]
    public void A_single_checkpoint_has_nothing_to_compare_with()
    {
        Assert.Null(WorkspacePanel.ComparePair(["only.png"], null));
        Assert.Null(WorkspacePanel.ComparePair([], null));
    }

    [Fact]
    public void An_unknown_preview_falls_back_to_the_two_most_recent()
    {
        var pair = WorkspacePanel.ComparePair(["c3.png", "c2.png"], "gone.png");

        Assert.Equal(("c3.png", "c2.png"), pair);
    }
}
