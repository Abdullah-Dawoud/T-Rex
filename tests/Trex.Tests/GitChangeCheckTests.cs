using Trex.Core.Projects;
using Trex.Core.Runtime;
using Trex.Core.Sessions;
using Xunit;

namespace Trex.Tests;

/// <summary>
/// A failed change check read as "nothing changed": <c>ChangedSinceAsync</c> turned every failure into an empty list, so the undo dialog
/// said the project already matched the snapshot and the rewind toast claimed the files were restored when nothing had been checked. A
/// failure now throws, and a rewind that cannot put the files back removes nothing and says why.
/// </summary>
public sealed class GitChangeCheckTests
{
    private static GitService Git(Sandbox box) => new(box.Platform, new ProcessRunner(box.Platform));

    [Fact]
    public async Task A_failed_change_check_throws_instead_of_reporting_no_changes()
    {
        using var box = new Sandbox("git-change-check");

        var failure = await Assert.ThrowsAsync<GitChangeCheckException>(() => Git(box).ChangedSinceAsync(box.Project, "refs/agex/snapshots/missing"));

        Assert.Contains("snapshot could not be read", failure.Message);
    }

    [Fact]
    public async Task A_rewind_that_cannot_restore_files_removes_nothing_and_says_why()
    {
        using var box = new Sandbox("rewind-restore-failed");
        var store = new SessionStore(Path.Combine(box.Root, "sessions"));
        var first = new Session { Id = "t1", Request = "First", Project = box.Project, CreatedAt = DateTimeOffset.UtcNow.AddMinutes(-2) };
        var second = new Session
        {
            Id = "t2", Request = "Second", Project = box.Project, CreatedAt = DateTimeOffset.UtcNow.AddMinutes(-1),
            SnapshotRef = "refs/agex/snapshots/missing",
        };
        Assert.True(store.Save(first));
        Assert.True(store.Save(second));

        var result = await new ConversationRewind(store, Git(box)).RewindAsync([first, second], "t2", keepTarget: false, box.Project, restoreFiles: true);

        Assert.False(result.Ok);
        Assert.Contains("Nothing was removed", result.Problem);
        Assert.Equal(2, store.List().Count);
    }
}
