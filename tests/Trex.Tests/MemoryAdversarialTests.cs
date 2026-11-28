using System.Diagnostics;
using System.Text.Json;
using Trex.Core;
using Trex.Core.Memory;
using Microsoft.Data.Sqlite;
using Xunit.Abstractions;

namespace Trex.Tests;

public sealed class MemoryAdversarialTests(ITestOutputHelper output)
{
    [Fact]
    public void Activity_cannot_launder_imported_or_global_context_into_restricted_reads()
    {
        using var box = new Sandbox();
        var store = new MemoryStore(Path.Combine(box.Home, "memory.db"));
        var user = MemoryGrant.User(store.Project(box.Project).Id);
        store.RecordActivity(user, new() { Agent = "Claude", Task = "private payment", Result = "Sensitive imported global context" });
        var restricted = new MemoryGrant(user.ProjectId, ReadProject: true);
        Assert.Empty(store.Activities(restricted, "payment"));
        Assert.DoesNotContain(store.Timeline(restricted), e => e.Text.Contains("private payment"));
        Assert.Single(store.Activities(user, "payment"));
    }
    [Fact]
    public void Expiry_uses_absolute_time_across_offsets()
    {
        using var box = new Sandbox();
        var store = new MemoryStore(Path.Combine(box.Home, "memory.db"));
        var grant = MemoryGrant.User(store.Project(box.Project).Id);
        store.Record(grant, new() { Content = "expired payment", ExpiresAt = DateTimeOffset.UtcNow.AddHours(-1).ToOffset(TimeSpan.FromHours(14)), Source = new("user", "temporary", "User") });
        Assert.Empty(store.Search(grant, "payment"));
    }
    [Fact]
    public void Exact_duplicates_are_reused_and_archived_records_leave_normal_retrieval()
    {
        using var box = new Sandbox();
        var store = new MemoryStore(Path.Combine(box.Home, "memory.db"));
        var grant = MemoryGrant.User(store.Project(box.Project).Id);
        var record = new MemoryRecord { Content = "payment architecture", Source = new("user", "same-source", "User") };
        var first = store.Record(grant, record);
        Assert.Equal(first.Id, store.Record(grant, record).Id);
        store.Archive(grant, first.Id);
        Assert.Empty(store.Search(grant, "payment"));
        Assert.Single(store.Search(grant, "payment", includeHistory: true));
    }
    [Fact]
    public void Foreign_database_with_matching_version_cannot_replace_memory()
    {
        using var box = new Sandbox();
        var store = new MemoryStore(Path.Combine(box.Home, "memory.db"));
        var grant = MemoryGrant.User(store.Project(box.Project).Id);
        store.Record(grant, new() { Content = "payment survives", Source = new("user", "source", "User") });
        var foreign = Path.Combine(box.Home, "foreign.db");
        using (var c = new SqliteConnection("Data Source=" + foreign))
        { c.Open(); using var cmd = c.CreateCommand(); cmd.CommandText = "CREATE TABLE unrelated(id TEXT); PRAGMA user_version=1"; cmd.ExecuteNonQuery(); }
        Assert.Throws<InvalidOperationException>(() => store.Restore(foreign));
        Assert.Single(store.Search(grant, "survives"));
    }

    [Fact]
    public void Corrupted_memory_never_blocks_source_only_request_creation()
    {
        using var box = new Sandbox();
        var core = box.Core();
        var profile = core.SettingsStore.LoadProject(box.Project);
        profile.MemoryEnabled = true;
        Directory.CreateDirectory(Path.GetDirectoryName(core.Memory.DatabasePath)!);
        File.WriteAllText(core.Memory.DatabasePath, "broken database");
        var request = core.CreateRequest(box.Project, "Explain current source", new ScriptedHost(), core.BuildMembers(profile, agentIds: ["codex"]), profile, [], []);
        Assert.Empty(request.Session.MemoryUses);
        Assert.Contains(core.StartupNotices, n => n.Contains("Memory unavailable"));
    }
    [Fact]
    public void Ledger_events_redact_secrets_and_future_schema_does_not_change_journal_mode()
    {
        using var box = new Sandbox();
        var path = Path.Combine(box.Home, "memory.db");
        var store = new MemoryStore(path);
        var grant = MemoryGrant.User(store.Project(box.Project).Id);
        store.RecordActivity(grant, new() { Agent = "agent", Task = "password=supersecret123" });
        Assert.DoesNotContain(store.Timeline(grant), e => e.Text.Contains("supersecret123"));
        var future = Path.Combine(box.Home, "future.db");
        using (var c = new SqliteConnection("Data Source=" + future))
        { c.Open(); using var cmd = c.CreateCommand(); cmd.CommandText = "PRAGMA user_version=999; PRAGMA journal_mode=DELETE"; cmd.ExecuteNonQuery(); }
        Assert.Throws<InvalidOperationException>(() => new MemoryStore(future).Projects());
        using var check = new SqliteConnection("Data Source=" + future); check.Open();
        using var mode = check.CreateCommand(); mode.CommandText = "PRAGMA journal_mode";
        Assert.Equal("delete", mode.ExecuteScalar());
    }
    [Fact]
    public void Untrusted_source_types_and_global_import_promotion_are_rejected()
    {
        using var box = new Sandbox();
        var store = new MemoryStore(Path.Combine(box.Home, "memory.db"));
        var grant = MemoryGrant.User(store.Project(box.Project).Id);
        Assert.Throws<ArgumentException>(() => store.Record(grant, new() { Content = "privacy bypass", Source = new("Import", "guess", "secret") }));
        Assert.Throws<ArgumentException>(() => store.Record(grant, new() { Content = "private conversation", Scope = MemoryScope.Global, Source = new("import", "guess", "secret") }));
    }

    [Fact]
    public async Task Tools_do_not_hide_imported_data_in_untyped_source_records()
    {
        using var box = new Sandbox();
        var store = new MemoryStore(Path.Combine(box.Home, "memory.db"));
        var grant = MemoryGrant.User(store.Project(box.Project).Id);
        var id = new MemoryIngestion(store).Import(grant, new("chatgpt", "private", "Private", DateTimeOffset.UtcNow, [new("1", "user", "treasury private", null)]));
        var item = store.Record(grant, new() { Content = "treasury imported", Source = new("import", id, "Source") });
        var restricted = grant with { ReadImports = false };
        Assert.Null(store.Get(restricted, item.Id));
        Assert.DoesNotContain(store.Timeline(restricted), e => e.Text.Contains("treasury"));
        var tools = new MemoryTools(store, restricted, box.Project);
        var response = await tools.CallAsync("memory.search", JsonSerializer.SerializeToElement(new { query = "treasury" }), default);
        Assert.DoesNotContain("treasury imported", JsonSerializer.Serialize(response));
    }

    [Fact]
    public void Scoped_deletion_keeps_other_projects_globals_and_source_files()
    {
        using var box = new Sandbox();
        var store = new MemoryStore(Path.Combine(box.Home, "memory.db"));
        var a = MemoryGrant.User(store.Project(box.Project).Id);
        var b = MemoryGrant.User(store.Project(Path.Combine(box.Root, "other")).Id);
        var file = Path.Combine(box.Project, "source.txt"); File.WriteAllText(file, "real source");
        store.Record(a, new() { Content = "payment A", Source = new("user", "a", "A") });
        store.Record(b, new() { Content = "payment B", Source = new("user", "b", "B") });
        store.Record(a, new() { Content = "payment global", Scope = MemoryScope.Global, Source = new("user", "global", "Global") });
        store.DeleteProject(a);
        Assert.Single(store.Search(a, "payment"));
        Assert.Equal(2, store.Search(b, "payment").Count);
        Assert.Equal("real source", File.ReadAllText(file));
    }

    [Fact]
    public void Restore_roundtrip_and_invalid_backup_preserve_current_data()
    {
        using var box = new Sandbox();
        var store = new MemoryStore(Path.Combine(box.Home, "memory.db"));
        var grant = MemoryGrant.User(store.Project(box.Project).Id);
        store.Record(grant, new() { Content = "payment original", Source = new("user", "1", "Original") });
        var path = Path.Combine(box.Home, "snapshot.db"); store.Backup(path);
        store.Record(grant, new() { Content = "payment later", Source = new("user", "2", "Later") });
        var safety = store.Restore(path);
        Assert.Single(store.Search(grant, "payment"));
        Assert.Equal(2, new MemoryStore(safety).Search(grant, "payment").Count);
        File.WriteAllText(Path.Combine(box.Home, "bad.db"), "broken");
        Assert.ThrowsAny<Exception>(() => store.Restore(Path.Combine(box.Home, "bad.db")));
        Assert.Single(store.Search(grant, "payment"));
    }

    [Fact]
    public void Ten_thousand_records_have_indexed_bounded_retrieval()
    {
        using var box = new Sandbox();
        var store = new MemoryStore(Path.Combine(box.Home, "memory.db"));
        var grant = MemoryGrant.User(store.Project(box.Project).Id);
        using (var c = store.Open())
        using (var t = c.BeginTransaction())
        {
            for (var i = 0; i < 10000; i++) MemoryStore.SaveRecord(c, t, new MemoryRecord
            {
                Id = i.ToString(), ProjectId = grant.ProjectId, Content = i % 100 == 0 ? "treasury payment correction" : "unrelated marketing design " + i,
                Source = new("user", "benchmark", "Synthetic benchmark"),
            });
            t.Commit();
        }
        var times = new List<double>();
        for (var run = 0; run < 20; run++)
        {
            var timer = Stopwatch.StartNew();
            var hits = store.Search(grant, "treasury payment", 8);
            times.Add(timer.Elapsed.TotalMilliseconds);
            Assert.Equal(8, hits.Count);
            Assert.All(hits, h => Assert.Contains("treasury", h.Record.Content));
        }
        times.Sort();
        output.WriteLine($"10,000 records; 20 queries; median {times[10]:F2} ms; p95 {times[18]:F2} ms; max {times[^1]:F2} ms; limit 8.");
        Assert.True(times[18] < 2000, "Indexed query exceeded generous 2-second regression budget.");
    }
}
