using Trex.Core.Sessions;
using Xunit;

namespace Trex.Tests;

/// <summary>
/// Work order item 71: repairing a damaged index writes it under the cross-process index lock, so the repair never lands inside another
/// process's read-change-write and drops the session that process just added.
/// </summary>
public sealed class SessionIndexRepairTests
{
    [Fact]
    public async Task A_repair_waits_for_the_other_writer_and_keeps_the_session_it_added()
    {
        using var box = new Sandbox("session-index-repair");
        var root = Path.Combine(box.Root, "sessions");
        var mine = new SessionStore(root);
        Assert.True(mine.Save(new Session { Id = "a", Request = "First", Project = box.Project }));
        var index = Path.Combine(root, "index.json");
        File.WriteAllText(index, "{ damaged");

        // The other process holds the index lock while it adds session "b": its file first, then the index.
        var held = new FileStream(Path.Combine(root, "index.lock"), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.Read);
        var reader = new SessionStore(root);
        var listed = Task.Run(() => reader.List());
        await Task.Delay(300);
        Assert.Equal("{ damaged", File.ReadAllText(index));
        var other = new SessionStore(Path.Combine(box.Root, "other-scratch"));
        Assert.True(other.Save(new Session { Id = "b", Request = "Second", Project = box.Project }));
        File.Copy(Path.Combine(box.Root, "other-scratch", "b.json"), Path.Combine(root, "b.json"));
        File.Copy(Path.Combine(box.Root, "other-scratch", "index.json"), index, overwrite: true);
        held.Dispose();

        var result = await listed;
        Assert.Contains(result, item => item.Id == "b");
        // The repair found the index already valid and did not replace it with a scan that predates "b".
        Assert.Contains(new SessionStore(root).List(), item => item.Id == "b");
    }

    [Fact]
    public void A_damaged_index_is_rebuilt_from_the_session_files()
    {
        using var box = new Sandbox("session-index-rebuild");
        var root = Path.Combine(box.Root, "sessions");
        var store = new SessionStore(root);
        Assert.True(store.Save(new Session { Id = "a", Request = "First", Project = box.Project }));
        Assert.True(store.Save(new Session { Id = "b", Request = "Second", Project = box.Project }));
        File.WriteAllText(Path.Combine(root, "index.json"), "{ damaged");

        Assert.Equal(2, new SessionStore(root).List().Count);
        Assert.Equal(2, new SessionStore(root).List().Count);
        Assert.Equal(2, store.RebuildIndex().Count);
    }
}
