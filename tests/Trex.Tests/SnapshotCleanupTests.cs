using Trex.Core.Platform;
using Trex.Core.Projects;
using Trex.Core.Runtime;
using Trex.Core.Sessions;
using Xunit;

namespace Trex.Tests;

/// <summary>
/// Every session leaves a snapshot reference named after it, and nothing removed it when the session went: undo, retention and delete all
/// dropped the session and left the reference behind, so the repository grew for good on the user's disk. This is proved on one repository
/// that goes through all three, because that is where the references actually pile up.
/// </summary>
public sealed class SnapshotCleanupTests
{
    private static async Task InitAsync(Sandbox box)
    {
        var runner = new ProcessRunner(box.Platform);
        async Task Run(params string[] arguments) =>
            Assert.True((await runner.RunAsync(new ProcessRequest
            {
                FileName = box.Platform.FindExecutable("git")!, WorkingDirectory = box.Project,
                Arguments = ["-C", box.Project, "-c", "user.name=t", "-c", "user.email=t@t", .. arguments],
            })).Succeeded, "git " + string.Join(' ', arguments));
        await Run("init", "-q");
        File.WriteAllText(Path.Combine(box.Project, "a.cs"), "first\n");
        await Run("add", "-A");
        await Run("commit", "-q", "-m", "init");
    }

    [ToolFact("git")]
    public async Task Undo_retention_and_delete_remove_the_snapshots_they_leave_behind()
    {
        using var box = new Sandbox("snapshot-cleanup");
        await InitAsync(box);
        var git = new GitService(box.Platform, new ProcessRunner(box.Platform));
        var store = new SessionStore(Path.Combine(box.Root, "sessions"));
        // The same wiring the app uses: a session that goes takes its snapshot reference with it.
        store.Deleted = summary =>
        {
            if (summary.SnapshotRef.Length > 0 && summary.Project.Length > 0)
                Assert.True(git.DeleteSnapshotAsync(summary.Project, summary.SnapshotRef).GetAwaiter().GetResult());
        };

        // 1. Undo: the removed turn's snapshot goes with the turn.
        var undo = (await git.SnapshotAsync(box.Project, "t2"))!;
        File.WriteAllText(Path.Combine(box.Project, "a.cs"), "second\n");
        var kept = new Session { Id = "t1", Request = "first", Project = box.Project, CreatedAt = DateTimeOffset.UtcNow.AddMinutes(-2) };
        var undone = new Session
        {
            Id = "t2", Request = "second", Project = box.Project, CreatedAt = DateTimeOffset.UtcNow.AddMinutes(-1), SnapshotRef = undo,
        };
        undone.Changes = [new FileChange { Path = "a.cs", Kind = "modified" }];
        Assert.True(store.Save(kept));
        Assert.True(store.Save(undone));

        var result = await new ConversationRewind(store, git).RewindAsync([kept, undone], "t2", keepTarget: false, box.Project, restoreFiles: true);
        Assert.True(result.Ok, result.Problem);
        Assert.Equal("first\n", File.ReadAllText(Path.Combine(box.Project, "a.cs")));
        await Assert.ThrowsAsync<GitChangeCheckException>(() => git.ChangedSinceAsync(box.Project, undo));

        // 2. Retention: the sessions it deletes take their references with them.
        var keptOne = (await git.SnapshotAsync(box.Project, "keep-1"))!;
        var keptTwo = (await git.SnapshotAsync(box.Project, "keep-2"))!;
        Assert.True(store.Save(new Session { Id = "keep-1", Request = "one", Project = box.Project, Status = SessionStatus.Complete, SnapshotRef = keptOne }));
        Assert.True(store.Save(new Session { Id = "keep-2", Request = "two", Project = box.Project, Status = SessionStatus.Complete, SnapshotRef = keptTwo }));

        // keep-1, keep-2 and the turn the undo left behind (no status, no process) are all eligible now.
        Assert.Equal(3, store.ApplyRetention(retentionDays: 3650, maxSessions: 0));
        await Assert.ThrowsAsync<GitChangeCheckException>(() => git.ChangedSinceAsync(box.Project, keptOne));
        await Assert.ThrowsAsync<GitChangeCheckException>(() => git.ChangedSinceAsync(box.Project, keptTwo));

        // 3. Delete: the same for a session the user removes by hand.
        var removed = (await git.SnapshotAsync(box.Project, "gone"))!;
        Assert.True(store.Save(new Session { Id = "gone", Request = "gone", Project = box.Project, Status = SessionStatus.Complete, SnapshotRef = removed }));
        Assert.True(store.Delete("gone"));
        await Assert.ThrowsAsync<GitChangeCheckException>(() => git.ChangedSinceAsync(box.Project, removed));
    }
}
