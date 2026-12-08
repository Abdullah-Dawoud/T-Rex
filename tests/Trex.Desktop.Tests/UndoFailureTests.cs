using Trex.Desktop.Pages;
using Xunit;

namespace Trex.Desktop.Tests;

/// <summary>Spec item 4: the undo button discarded its task, so a throw before the restore ended as a silent dead click.</summary>
public sealed class UndoFailureTests
{
    [Fact]
    public async Task A_throwing_undo_is_reported_instead_of_vanishing()
    {
        Exception? reported = null;

        await SessionsPage.RunUndoAsync(() => throw new IOException("git is not available"), ex => reported = ex);

        Assert.IsType<IOException>(reported);
    }

    [Fact]
    public async Task A_finished_undo_reports_nothing()
    {
        var reported = false;

        await SessionsPage.RunUndoAsync(() => Task.CompletedTask, _ => reported = true);

        Assert.False(reported);
    }

    [Fact]
    public async Task A_cancelled_undo_is_not_an_error()
    {
        var reported = false;

        await SessionsPage.RunUndoAsync(() => throw new OperationCanceledException(), _ => reported = true);

        Assert.False(reported);
    }
}
