using Trex.Core.Runtime;
using Trex.Core.Sessions;
using Xunit;

namespace Trex.Tests;

/// <summary>
/// An index entry whose session file was gone still counted as a session: history showed a chat that could not be opened, and cleanup kept
/// its snapshot for a conversation that no longer existed. The list now checks the files, drops what is gone and records how many it dropped.
/// </summary>
public sealed class SessionIndexTruthTests
{
    [Fact]
    public void A_session_file_that_is_gone_is_dropped_from_the_index_and_the_drop_is_recorded()
    {
        using var box = new Sandbox("index-gone");
        var logs = Path.Combine(box.Root, "logs");
        Directory.CreateDirectory(logs);
        var log = new TrexLog(logs);
        var store = new SessionStore(Path.Combine(box.Root, "sessions"), log);
        Assert.True(store.Save(new Session { Id = "keep", Request = "keep", Project = box.Project, CreatedAt = DateTimeOffset.UtcNow }));
        Assert.True(store.Save(new Session { Id = "removed-by-hand", Request = "gone", Project = box.Project, CreatedAt = DateTimeOffset.UtcNow }));
        Assert.Equal(2, store.List().Count);

        // The file disappears behind T-Rex's back: the index still lists it.
        var file = Path.Combine(box.Root, "sessions", "removed-by-hand.json");
        var bytes = File.ReadAllBytes(file);
        File.Delete(file);

        var listed = store.List();

        Assert.Equal(["keep"], listed.Select(item => item.Id));
        // Not filtered in memory only: the index on disk no longer claims the session exists.
        Assert.DoesNotContain("removed-by-hand", File.ReadAllText(Path.Combine(box.Root, "sessions", "index.json")));
        // And it says so instead of shrinking quietly.
        var written = File.ReadAllText(log.CurrentFile);
        Assert.Contains("session_index_dropped", written);
        Assert.Contains("\"count\":1", written);
        Assert.Equal(1, store.List().Count);

        // A file that was only out of reach comes back on the next listing, so dropping the entry lost nothing.
        File.WriteAllBytes(file, bytes);
        Assert.Equal(2, store.List().Count);
        Assert.NotNull(store.Load("removed-by-hand"));
    }

    [Fact]
    public void A_history_folder_that_is_not_there_keeps_its_index()
    {
        using var box = new Sandbox("index-folder-away");
        var root = Path.Combine(box.Root, "sessions");
        var store = new SessionStore(root);
        Assert.True(store.Save(new Session { Id = "keep", Request = "keep", Project = box.Project, CreatedAt = DateTimeOffset.UtcNow }));

        // A profile on a drive that is not mounted right now: nothing can be checked, so nothing is dropped.
        var index = File.ReadAllText(Path.Combine(root, "index.json"));
        var away = root + "-away";
        Directory.Move(root, away);
        Assert.Empty(store.List());

        // The index that could not be checked is exactly as it was: no entry was dropped from a history T-Rex could not read.
        Assert.Equal(index, File.ReadAllText(Path.Combine(away, "index.json")));
    }
}
