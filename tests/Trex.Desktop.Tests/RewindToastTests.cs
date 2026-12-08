using Xunit;

namespace Trex.Desktop.Tests;

/// <summary>
/// Spec item 3: a rewind that could not put the project files back still told the user the files were restored.
/// </summary>
public sealed class RewindToastTests
{
    [Fact]
    public void A_restore_that_did_not_happen_is_an_error_that_says_so()
    {
        var toast = Workspace.RewindToast(keepTarget: false, removed: 2, restoreRequested: true, filesRestored: false);

        Assert.Equal(ToastKind.Error, toast.Kind);
        Assert.Contains("were not restored", toast.Message);
        Assert.Contains("Undo changes", toast.Message);
    }

    [Fact]
    public void A_restore_that_happened_is_a_success()
    {
        var toast = Workspace.RewindToast(keepTarget: true, removed: 1, restoreRequested: true, filesRestored: true);

        Assert.Equal(ToastKind.Success, toast.Kind);
        Assert.Contains("1 later turn removed", toast.Message);
        Assert.Contains("project files restored", toast.Message);
    }

    [Fact]
    public void A_rewind_that_never_asked_for_a_restore_is_not_an_error()
    {
        var toast = Workspace.RewindToast(keepTarget: false, removed: 3, restoreRequested: false, filesRestored: false);

        Assert.Equal(ToastKind.Success, toast.Kind);
        Assert.DoesNotContain("restored", toast.Message);
        Assert.Contains("3 later turns removed", toast.Message);
    }
}
