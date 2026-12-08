using Trex.Core.Projects;
using Trex.Core.Runtime;
using Trex.Core.Sessions;
using Xunit;

namespace Trex.Tests;

/// <summary>
/// An undo whose files could not be put back refused on the person's behalf: the messages stayed, and nothing offered to remove them.
/// The refusal now names the files as its reason, so the caller can offer the same undo without touching them, and that undo runs.
/// </summary>
public sealed class RewindWithoutFilesTests
{
    private static SessionStore Store(Sandbox box) => new(Path.Combine(box.Root, "sessions"));

    private static Session Turn(Sandbox box, string id, DateTimeOffset at, string snapshot, params FileChange[] changes)
    {
        var session = new Session { Id = id, Request = id, Project = box.Project, CreatedAt = at, SnapshotRef = snapshot };
        session.Changes = [.. changes];
        return session;
    }

    [Fact]
    public async Task An_undo_with_no_snapshot_to_put_back_says_the_files_stopped_it_and_still_removes_the_messages()
    {
        using var box = new Sandbox("rewind-no-snapshot");
        var store = Store(box);
        var git = new GitService(box.Platform, new ProcessRunner(box.Platform));
        // A project without Git: the turn changed a file, and there is no snapshot to go back to.
        var kept = Turn(box, "t1", DateTimeOffset.UtcNow.AddMinutes(-3), "");
        var undone = Turn(box, "t2", DateTimeOffset.UtcNow.AddMinutes(-2), "", new FileChange { Path = "a.cs", Kind = "modified" });
        Assert.True(store.Save(kept));
        Assert.True(store.Save(undone));

        var rewind = new ConversationRewind(store, git);
        var refused = await rewind.RewindAsync([kept, undone], "t2", keepTarget: false, box.Project, restoreFiles: true);

        // The files are the reason it stopped, so the caller can offer the same undo without them instead of refusing for the person.
        Assert.False(refused.Ok);
        Assert.True(refused.FilesBlocked);
        Assert.Contains("no saved snapshot", refused.Problem);
        Assert.NotNull(store.Load("t2"));

        var done = await rewind.RewindAsync([kept, undone], "t2", keepTarget: false, box.Project, restoreFiles: false);

        Assert.True(done.Ok, done.Problem);
        Assert.False(done.FilesRestored);
        Assert.Null(store.Load("t2"));
        Assert.Equal(["t1"], store.List().Select(item => item.Id));
    }

    [Fact]
    public async Task A_file_restore_that_cannot_run_is_offered_without_the_files_too()
    {
        using var box = new Sandbox("rewind-restore-failed");
        var store = Store(box);
        var git = new GitService(box.Platform, new ProcessRunner(box.Platform));
        // The turn recorded a snapshot reference, but the project is not a repository, so the files cannot be put back.
        var kept = Turn(box, "t1", DateTimeOffset.UtcNow.AddMinutes(-3), "");
        var undone = Turn(box, "t2", DateTimeOffset.UtcNow.AddMinutes(-2), "refs/agex/snapshots/20250101-120000-abcdef",
            new FileChange { Path = "a.cs", Kind = "modified" });
        Assert.True(store.Save(kept));
        Assert.True(store.Save(undone));

        var rewind = new ConversationRewind(store, git);
        var refused = await rewind.RewindAsync([kept, undone], "t2", keepTarget: false, box.Project, restoreFiles: true);

        Assert.False(refused.Ok);
        Assert.True(refused.FilesBlocked);
        Assert.NotNull(store.Load("t2"));

        var done = await rewind.RewindAsync([kept, undone], "t2", keepTarget: false, box.Project, restoreFiles: false);

        Assert.True(done.Ok, done.Problem);
        Assert.Null(store.Load("t2"));
    }

    [Fact]
    public async Task A_turn_that_cannot_be_found_is_not_reported_as_a_file_problem()
    {
        using var box = new Sandbox("rewind-unknown-turn");
        var store = Store(box);
        var git = new GitService(box.Platform, new ProcessRunner(box.Platform));
        var only = Turn(box, "t1", DateTimeOffset.UtcNow, "");
        Assert.True(store.Save(only));

        var result = await new ConversationRewind(store, git).RewindAsync([only], "gone", keepTarget: false, box.Project, restoreFiles: true);

        // Nothing to do with files: the offer to remove the messages without them must not appear for this refusal.
        Assert.False(result.Ok);
        Assert.False(result.FilesBlocked);
    }
}
