using System.Text.Json;
using Trex.Core;
using Trex.Core.Memory;
using Microsoft.Data.Sqlite;

namespace Trex.Tests;

public sealed class MemoryPhase2BoundaryTests
{
    private sealed class InlineProgress(Action<CodeIndexProgress> action) : IProgress<CodeIndexProgress>
    { public void Report(CodeIndexProgress value) => action(value); }

    [Fact]
    public async Task Project_deletion_fences_an_active_code_job()
    {
        using var box = new Sandbox(); var store = new MemoryStore(Path.Combine(box.Home, "memory.db"));
        var grant = MemoryGrant.User(store.Project(box.Project).Id);
        File.WriteAllText(Path.Combine(box.Project, "One.cs"), "class One {} ");
        File.WriteAllText(Path.Combine(box.Project, "Two.cs"), "class Two {} ");
        var deleted = false;
        var progress = new InlineProgress(_ => { if (!deleted) { deleted = true; store.DeleteProject(grant); } });
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => new MemoryCodeIndex(store).IndexAsync(grant, box.Project, progress: progress));
        Assert.Empty((await new MemoryCodeIndex(store).SearchAsync(grant, box.Project, "")));
    }
    private sealed class Delayed : ILocalEmbeddingProvider
    {
        public TaskCompletionSource Started { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource Finish { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public EmbeddingProfile Profile => new("delay", "1", 2, "delay");
        public async Task<float[]> EmbedAsync(string text, bool query, CancellationToken token = default)
        { Started.TrySetResult(); await Finish.Task.WaitAsync(token); throw new IOException("Simulated local inference failure"); }
    }

    [Fact]
    public async Task Lexical_fallback_does_not_replay_deleted_hits_after_inference_await()
    {
        using var box = new Sandbox(); var provider = new Delayed();
        var store = new MemoryStore(Path.Combine(box.Home, "memory.db")) { EmbeddingProvider = provider };
        var grant = MemoryGrant.User(store.Project(box.Project).Id);
        var record = store.Record(grant, new() { Content = "payment architecture", Source = new("user", "s", "s") });
        var pending = store.SearchAdvancedAsync(grant, "payment"); await provider.Started.Task;
        store.Delete(grant, record.Id); provider.Finish.SetResult();
        Assert.Empty((await pending).Hits);
    }

    [Fact]
    public void Imported_knowledge_cannot_be_laundered_through_user_supersession()
    {
        using var box = new Sandbox(); var store = new MemoryStore(Path.Combine(box.Home, "memory.db"));
        var grant = MemoryGrant.User(store.Project(box.Project).Id);
        var source = new MemoryIngestion(store).Import(grant, new("test", "one", "one", DateTimeOffset.UnixEpoch, [new("m", "user", "private payment", null)]));
        var memory = store.Record(grant, new() { Content = "private payment", Source = new("import", source, "source") });
        Assert.Throws<InvalidOperationException>(() => store.Supersede(grant, memory.Id, new() { Content = memory.Content, Source = new("user", "rewrite", "rewrite") }));
    }

    [Fact]
    public void Changed_import_source_is_reported_rather_than_silently_ignored()
    {
        using var box = new Sandbox(); var store = new MemoryStore(Path.Combine(box.Home, "memory.db"));
        var grant = MemoryGrant.User(store.Project(box.Project).Id); var ingestion = new MemoryIngestion(store);
        var original = new ImportedConversation("test", "one", "one", DateTimeOffset.UnixEpoch, [new("m", "user", "original", null)]);
        ingestion.Import(grant, original);
        Assert.Throws<InvalidOperationException>(() => ingestion.Import(grant, original with { Messages = [new("m", "user", "changed", null)] }));
    }

    [Fact]
    public void Backup_with_malformed_import_cannot_replace_current_database()
    {
        using var box = new Sandbox(); var store = new MemoryStore(Path.Combine(box.Home, "memory.db"));
        var grant = MemoryGrant.User(store.Project(box.Project).Id);
        store.Record(grant, new() { Content = "survives restore", Source = new("user", "s", "s") });
        var backup = Path.Combine(box.Home, "bad.db"); store.Backup(backup);
        using (var c = new SqliteConnection("Data Source=" + backup + ";Pooling=False"))
        { c.Open(); using var cmd = c.CreateCommand(); cmd.CommandText = "INSERT INTO imports VALUES('bad','" + grant.ProjectId + "','x','bad','2026-01-01','invalid-json')"; cmd.ExecuteNonQuery(); }
        Assert.Throws<InvalidOperationException>(() => store.Restore(backup));
        Assert.Single(store.Search(grant, "survives"));
    }
}
