using Trex.Core.Sessions;

namespace Trex.Tests;

public sealed class SessionIndexConcurrencyTests
{
    [Fact]
    public void Two_processes_saving_at_once_never_drop_a_session_from_the_index()
    {
        var root = Path.Combine(Path.GetTempPath(), "session-index-" + Guid.NewGuid().ToString("N"));
        try
        {
            // Separate store objects have separate in-process locks, exactly like the desktop app and a terminal run.
            var desktop = new SessionStore(root);
            var terminal = new SessionStore(root);
            const int perWriter = 40;
            var writers = new[] { desktop, terminal, desktop, terminal }.Select((store, writer) => Task.Run(() =>
            {
                for (var index = 0; index < perWriter; index++)
                    Assert.True(store.Save(new Session { Id = $"w{writer}-s{index}", Request = "Concurrent fixture", Title = $"Fixture {writer}-{index}" }));
            })).ToArray();
            Task.WaitAll(writers);

            var listed = new SessionStore(root).List().Select(item => item.Id).ToHashSet();
            Assert.Equal(4 * perWriter, listed.Count);
            for (var writer = 0; writer < 4; writer++)
                for (var index = 0; index < perWriter; index++) Assert.Contains($"w{writer}-s{index}", listed);
            // Every saved file is readable and nothing temporary is left behind.
            Assert.Equal(4 * perWriter, Directory.GetFiles(root, "w*.json").Length);
            Assert.Empty(Directory.GetFiles(root, "*.tmp"));
        }
        finally { try { Directory.Delete(root, recursive: true); } catch (IOException) { } }
    }

    [Fact]
    public void A_deleted_session_leaves_the_index_and_others_survive_concurrent_deletes()
    {
        var root = Path.Combine(Path.GetTempPath(), "session-index-" + Guid.NewGuid().ToString("N"));
        try
        {
            var first = new SessionStore(root);
            var second = new SessionStore(root);
            for (var index = 0; index < 20; index++) Assert.True(first.Save(new Session { Id = "keep-" + index, Request = "Keep" }));
            for (var index = 0; index < 20; index++) Assert.True(first.Save(new Session { Id = "drop-" + index, Request = "Drop" }));
            Task.WaitAll(Task.Run(() => { for (var index = 0; index < 10; index++) first.Delete("drop-" + index); }),
                Task.Run(() => { for (var index = 10; index < 20; index++) second.Delete("drop-" + index); }));

            var listed = new SessionStore(root).List().Select(item => item.Id).ToArray();
            Assert.Equal(20, listed.Length);
            Assert.All(listed, id => Assert.StartsWith("keep-", id));
        }
        finally { try { Directory.Delete(root, recursive: true); } catch (IOException) { } }
    }
}
