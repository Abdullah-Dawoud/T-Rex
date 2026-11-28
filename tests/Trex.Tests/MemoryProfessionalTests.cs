using Trex.Core.Memory;
namespace Trex.Tests;

public sealed class MemoryProfessionalTests
{
    private static (MemoryStore Store, MemoryGrant Grant) Store()
    {
        var root = Path.Combine(Path.GetTempPath(), "tirex-prof-memory-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root); var store = new MemoryStore(Path.Combine(root, "memory.db"));
        return (store, MemoryGrant.User(store.Project(root).Id));
    }

    [Fact]
    public void Native_candidates_are_unverified_idempotent_and_require_grants()
    {
        var (store, grant) = Store(); var service = new MemoryNativeCapture(store);
        var entry = new AgentLedgerEntry { Id = "ledger", SessionId = "session", Agent = "test", Task = "test", Decisions = ["Use local storage"], Remaining = ["Review migration"], Completed = true };
        var saved = service.RecordCompletion(grant, entry);
        Assert.Equal(2, saved.Count); Assert.All(saved, r => { Assert.Equal(MemoryStatus.NeedsVerification, r.Status); Assert.Equal("session", r.Source.Type); Assert.Equal("session", r.Source.Reference); });
        Assert.Equal(saved.Select(r => r.Id), service.RecordCompletion(grant, entry).Select(r => r.Id));
        Assert.Throws<UnauthorizedAccessException>(() => service.RecordCompletion(grant with { WriteProject = false }, entry));
        Assert.Empty(store.Search(grant with { ProjectId = "different" }, "storage"));
    }

    [Fact]
    public void Capture_destination_and_identity_are_bound_and_untrusted_fields_are_rejected()
    {
        var (store, grant) = Store(); var service = new MemorySnapshotCapture(store);
        var context = new SnapshotContext(grant.ProjectId, "test-agent", SnapshotContextMode.UserAssistedExternal, ["selected-chat"], "User-selected context only");
        var snapshot = service.Parse("""{"schemaVersion":1,"projectReference":"spoof","goals":["Keep Unicode مرحبا"],"decisions":["Use local storage"],"completed":[],"files":[],"bugs":[],"tasks":[],"constraints":[],"preferences":[],"status":"Unknown"}""", context);
        var saved = service.Save(grant, snapshot);
        Assert.Equal(3, saved.Count); Assert.All(saved, r => Assert.Equal(grant.ProjectId, r.ProjectId));
        Assert.All(saved, record => Assert.Equal("snapshot", record.Source.Type));
        var withoutHistory = grant with { ReadImports = false };
        Assert.Empty(store.Search(withoutHistory, "local storage"));
        Assert.Throws<UnauthorizedAccessException>(() => service.Get(withoutHistory, saved[0].Source.Reference));
        Assert.Throws<InvalidOperationException>(() => store.Supersede(grant, saved[0].Id, new() { Content = "Copied summary", Source = new("user", "s", "User") }));
        Assert.Throws<UnauthorizedAccessException>(() => service.Save(grant with { ProjectId = "spoof" }, snapshot));
        Assert.Throws<System.Text.Json.JsonException>(() => service.Parse("""{"schemaVersion":2}""", context));
        Assert.NotNull(service.Get(grant, saved[0].Source.Reference));
        Assert.Throws<InvalidOperationException>(() => service.Save(grant, snapshot with { Items = [new("decisions", "forged")] }));
        Assert.Equal(saved.Select(r => r.Id), service.Save(grant, snapshot).Select(r => r.Id));
    }

    [Fact]
    public void Snapshot_global_provenance_is_required_for_records_envelopes_and_timeline()
    {
        var (store, grant) = Store(); var service = new MemorySnapshotCapture(store);
        var context = new SnapshotContext(grant.ProjectId, "test-agent", SnapshotContextMode.TirexSession, ["selected-session"], "Includes supplied global memory", IncludesGlobalContext: true);
        var snapshot = service.Parse("""{"schemaVersion":1,"projectReference":"project","goals":[],"completed":[],"decisions":["Use shared global convention"],"files":[],"bugs":[],"tasks":[],"constraints":[],"preferences":[],"status":"Unknown"}""", context);
        var limited = grant with { ReadGlobal = false };
        Assert.Throws<UnauthorizedAccessException>(() => service.Save(limited, snapshot));
        var record = service.Save(grant, snapshot)[0];
        Assert.True(record.RequiresGlobalContext);
        Assert.Empty(store.Search(limited, "convention"));
        Assert.Empty(store.Timeline(limited));
        Assert.Throws<UnauthorizedAccessException>(() => service.Get(limited, record.Source.Reference));
        Assert.Null(store.Get(limited, record.Id));
    }

    [Fact]
    public void Sources_registration_is_persisted_isolated_and_manual_only()
    {
        var (store, grant) = Store(); var registry = new MemorySourceRegistry(store);
        var source = registry.Register(grant, "gemini", "selected file", "C:/chosen/session.json", "File snapshot; attachments omitted");
        Assert.Single(new MemorySourceRegistry(new MemoryStore(store.DatabasePath)).List(grant));
        Assert.Empty(registry.List(grant with { ProjectId = "another" }));
        Assert.Throws<UnauthorizedAccessException>(() => registry.Disconnect(grant with { ProjectId = "another" }, source.Id));
        registry.Disconnect(grant, source.Id); Assert.Empty(registry.List(grant));
    }

    [Fact]
    public void Gemini_legacy_selected_snapshot_does_not_keep_thoughts_or_tools()
    {
        var chat = new GeminiSessionImporter().Parse("""{"sessionId":"s","projectHash":"p","startTime":"2026-10-21T00:00:00Z","messages":[{"id":"u","type":"user","content":"hello","timestamp":"2026-10-21T00:00:00Z"},{"id":"a","type":"gemini","content":"answer","thoughts":[{"text":"hidden"}],"timestamp":"2026-10-21T00:00:01Z"}]}""").Single();
        Assert.Equal(2, chat.Messages.Count); Assert.DoesNotContain("hidden", chat.RawJson ?? "");
        Assert.Contains("limited", chat.SourceMetadata!);
    }
}
