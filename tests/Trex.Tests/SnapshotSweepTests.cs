using Trex.Core.Platform;
using Trex.Core.Projects;
using Trex.Core.Runtime;
using Trex.Core.Sessions;
using Xunit;

namespace Trex.Tests;

/// <summary>
/// A snapshot reference whose session is gone stays in the repository for good. The startup sweep removes exactly those: it never touches a
/// reference a saved session owns, never touches a project no session points at (a moved or copied repository), and leaves anything it cannot
/// classify rather than guessing.
/// </summary>
public sealed class SnapshotSweepTests
{
    private static async Task InitAsync(Sandbox box, string project)
    {
        var runner = new ProcessRunner(box.Platform);
        async Task Run(params string[] arguments) =>
            Assert.True((await runner.RunAsync(new ProcessRequest
            {
                FileName = box.Platform.FindExecutable("git")!, WorkingDirectory = project,
                Arguments = ["-C", project, "-c", "user.name=t", "-c", "user.email=t@t", .. arguments],
            })).Succeeded, "git " + string.Join(' ', arguments));
        await Run("init", "-q");
        File.WriteAllText(Path.Combine(project, "a.cs"), "first\n");
        await Run("add", "-A");
        await Run("commit", "-q", "-m", "init");
    }

    [ToolFact("git")]
    public async Task The_sweep_removes_refs_no_session_owns_and_leaves_what_it_cannot_classify()
    {
        using var box = new Sandbox("snapshot-sweep");
        await InitAsync(box, box.Project);
        var git = new GitService(box.Platform, new ProcessRunner(box.Platform));
        var root = Path.Combine(box.Root, "sessions");
        var store = new SessionStore(root);

        // A live session that owns its snapshot.
        var live = new Session { Id = "20260101-120000-abcdef", Request = "live", Project = box.Project, Status = SessionStatus.Complete };
        var liveRef = (await git.SnapshotAsync(box.Project, live.Id))!;
        Assert.True(store.Save(live));

        // A session whose file was removed by hand outside the app: the reference it left behind is an orphan.
        var hand = new Session { Id = "20260102-120000-abcdef", Request = "removed by hand", Project = box.Project, Status = SessionStatus.Complete };
        var handRef = (await git.SnapshotAsync(box.Project, hand.Id))!;
        Assert.True(store.Save(hand));
        foreach (var file in Directory.GetFiles(root, "*" + hand.Id + "*")) File.Delete(file);
        // The index still listed it, so the store has to rebuild from the files that are left, exactly as it would on a fresh start.
        foreach (var file in Directory.GetFiles(root, "index*.json")) File.Delete(file);

        // A reference whose name is not a session id at all: not provably ours, so it stays.
        var manual = (await git.SnapshotAsync(box.Project, "manual-test"))!;

        // A repository no session points at, as if it had been copied or moved: nothing in it is touched.
        var other = Directory.CreateDirectory(Path.Combine(box.Root, "copied repo")).FullName;
        await InitAsync(box, other);
        var copied = (await git.SnapshotAsync(other, "20260103-120000-abcdef"))!;

        var (removed, kept) = await new SnapshotSweep(store, git).RunAsync();

        Assert.Equal(1, removed);
        Assert.Equal(2, kept);
        Assert.True((await git.SnapshotRefsAsync(box.Project)).Contains(liveRef));
        Assert.False((await git.SnapshotRefsAsync(box.Project)).Contains(handRef));
        Assert.True((await git.SnapshotRefsAsync(box.Project)).Contains(manual));
        Assert.True((await git.SnapshotRefsAsync(other)).Contains(copied));
    }

    [Fact]
    public void Only_a_session_id_shaped_name_can_be_swept()
    {
        Assert.True(SnapshotSweep.IsSessionId("20260101-120000-abcdef"));
        Assert.False(SnapshotSweep.IsSessionId("manual-test"));
        Assert.False(SnapshotSweep.IsSessionId(""));
        Assert.False(SnapshotSweep.IsSessionId("20260101-120000-abcdef/nested"));
    }
}
