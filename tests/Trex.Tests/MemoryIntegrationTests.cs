using System.Text.Json;
using Trex.Core;
using Trex.Core.Memory;
using Microsoft.Data.Sqlite;

namespace Trex.Tests;

public sealed class MemoryIntegrationTests
{
    [Fact]
    public async Task Interactive_memory_results_are_captured_for_recipient_inspection()
    {
        using var box = new Sandbox();
        var store = new MemoryStore(Path.Combine(box.Home, "memory.db"));
        var grant = MemoryGrant.User(store.Project(box.Project).Id);
        store.Record(grant, new() { Content = "payment evidence", Source = new("user", "source", "User") });
        string? observed = null;
        var tools = new MemoryTools(store, grant, box.Project) { OnResult = (operation, text) => observed = operation + text };
        await tools.CallAsync("memory.search", JsonSerializer.SerializeToElement(new { query = "payment" }), default);
        Assert.Contains("memory.search", observed);
        Assert.Contains("payment evidence", observed);
    }
    [Fact]
    public async Task Graph_links_real_agents_tasks_files_sources_and_scoped_memories()
    {
        using var box = new Sandbox();
        var store = new MemoryStore(Path.Combine(box.Home, "memory.db"));
        var grant = MemoryGrant.User(store.Project(box.Project).Id);
        var memory = store.Record(grant, new() { Content = "payment architecture", Source = new("file", "PaymentService.cs", "PaymentService") });
        store.RecordActivity(grant, new() { Agent = "Claude", Task = "payment fix", FilesChanged = ["PaymentService.cs"], MemoryIds = [memory.Id], SessionId = "session-1" });
        var graph = (await new MemoryGraphBuilder(store).BuildAsync(grant, "payment"));
        Assert.Contains(graph.Nodes, n => n.Kind == "agent" && n.Label == "Claude");
        Assert.Contains(graph.Nodes, n => n.Kind == "file" && n.Reference == "PaymentService.cs");
        Assert.Contains(graph.Edges, e => e.Relation == "used_memory" && e.To == "memory:" + memory.Id);
        Assert.DoesNotContain((await new MemoryGraphBuilder(store).BuildAsync(new MemoryGrant(grant.ProjectId, ReadProject: true), "payment")).Nodes, n => n.Kind == "agent");
        Assert.True(graph.Nodes.Count <= 100);
    }

    [Fact]
    public void Timeline_filters_date_kind_and_topic_before_applying_limit()
    {
        using var box = new Sandbox();
        var store = new MemoryStore(Path.Combine(box.Home, "memory.db"));
        var grant = MemoryGrant.User(store.Project(box.Project).Id);
        store.Record(grant, new() { Content = "payment decision", Source = new("user", "1", "User") });
        Assert.Single(store.Timeline(grant, since: DateTimeOffset.UtcNow.AddDays(-1), kind: "recorded", query: "payment"));
        Assert.Empty(store.Timeline(grant, since: DateTimeOffset.UtcNow.AddDays(1)));
        Assert.Empty(store.Timeline(grant, query: "marketing"));
    }
    [Fact]
    public async Task Orchestration_respects_opt_in_cloud_boundary_and_records_selected_sources()
    {
        using var box = new Sandbox();
        var core = box.Core();
        var profile = core.SettingsStore.LoadProject(box.Project);
        var grant = MemoryGrant.User(core.Memory.Project(box.Project).Id);
        var item = core.Memory.Record(grant, new() { Content = "payment uses idempotent correction", Source = new("user", "statement", "Architecture") });
        var members = core.BuildMembers(profile, agentIds: ["codex"]);
        var noMemory = core.CreateRequest(box.Project, "Explain payment", new ScriptedHost(), members, profile, [], []);
        Assert.Empty(noMemory.Session.MemoryUses);
        profile.MemoryEnabled = true;
        var privateMemory = core.CreateRequest(box.Project, "Explain payment", new ScriptedHost(), members, profile, [], []);
        box.LeaderPlans("""{"goal_status":"COMPLETE","reason":"payment explained","tasks":[]}""");
        await privateMemory.RunAsync(default);
        Assert.Empty(privateMemory.Session.MemoryUses);
        profile.MemoryShareWithCloud = true;
        var enabled = core.CreateRequest(box.Project, "Explain payment", new ScriptedHost(), members, profile, [], []);
        await enabled.RunAsync(default);
        Assert.Contains(enabled.Session.MemoryUses, use => use.Context.Items.Any(hit => hit.Record.Id == item.Id));
        Assert.NotEmpty(core.Memory.Activities(grant, "payment"));
    }

    [Fact]
    public async Task Ledger_context_handoff_conflicts_and_budget_are_real_and_bounded()
    {
        using var box = new Sandbox();
        var store = new MemoryStore(Path.Combine(box.Home, "memory.db"));
        var grant = MemoryGrant.User(store.Project(box.Project).Id);
        store.RecordActivity(grant, new AgentLedgerEntry { Agent = "Claude", Task = "payment correction", Result = "Idempotent transaction", Tests = ["38 passed (agent report)"], Remaining = ["Browser verification"], Completed = true });
        foreach (var text in new[] { "Use Redis for payment", "Avoid Redis for payment" })
            store.Record(grant, new() { Content = text, Kind = MemoryKind.Decision, Source = new("user", "statement", "Decision") });
        Assert.Single(store.Conflicts(grant, "Redis"));
        var engine = new MemoryContextEngine(store);
        var handoff = (await engine.HandoffAsync(grant, "payment correction", box.Project));
        Assert.Contains("Claude", handoff);
        Assert.Contains("Browser verification", handoff);
        Assert.True((await engine.BuildAsync(grant, "payment", box.Project, 700)).Text.Length <= 700);
    }

    [Fact]
    public void Repeated_import_is_idempotent_private_and_deleted_with_derived_records()
    {
        using var box = new Sandbox();
        var store = new MemoryStore(Path.Combine(box.Home, "memory.db"));
        var grant = MemoryGrant.User(store.Project(box.Project).Id);
        var ingestion = new MemoryIngestion(store);
        var conversation = new ImportedConversation("chatgpt", "conversation-1", "Payment architecture", DateTimeOffset.UtcNow,
            [new("message-1", "user", "Treasury payment correction", null)]);
        var id = ingestion.Import(grant, conversation);
        Assert.Equal(id, ingestion.Import(grant, conversation));
        Assert.Single(ingestion.Search(grant, "treasury"));
        Assert.Empty(ingestion.Search(grant with { ReadImports = false }, "treasury"));
        var record = store.Record(grant, new() { Content = "Imported treasury lesson", Source = new("import", id, "ChatGPT export") });
        Assert.Equal(MemoryStatus.NeedsVerification, record.Status);
        Assert.Empty(store.Search(grant with { ReadImports = false }, "treasury"));
        ingestion.Delete(grant, id);
        Assert.Null(store.Get(grant, record.Id));
        Assert.Empty(ingestion.Search(grant, "treasury"));
    }

    [Fact]
    public async Task Stdio_mcp_binds_scope_and_denies_writes_by_default()
    {
        using var box = new Sandbox();
        var store = new MemoryStore(Path.Combine(box.Home, "memory.db"));
        var grant = MemoryGrant.User(store.Project(box.Project).Id) with { WriteProject = false, PromoteGlobal = false };
        var dispatcher = new MemoryTools(store, grant, box.Project);
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => dispatcher.CallAsync("memory.record", JsonSerializer.SerializeToElement(new { content = "denied" }), default));
        await Assert.ThrowsAsync<ArgumentException>(() => dispatcher.CallAsync("memory.search", JsonSerializer.SerializeToElement(new { project_id = "other", query = "secret" }), default));
        var input = new StringReader("{\"jsonrpc\":\"2.0\",\"id\":1,\"method\":\"initialize\",\"params\":{\"protocolVersion\":\"2025-03-26\"}}\n{\"jsonrpc\":\"2.0\",\"id\":2,\"method\":\"tools/list\"}\n");
        var output = new StringWriter();
        await MemoryMcpServer.RunAsync(input, output, dispatcher, default);
        Assert.Contains("memory.search", output.ToString());
        Assert.Contains("protocolVersion", output.ToString());
    }

    [Fact]
    public void Backup_rebuild_future_schema_and_malformed_import_are_recoverable()
    {
        using var box = new Sandbox();
        var store = new MemoryStore(Path.Combine(box.Home, "memory.db"));
        var grant = MemoryGrant.User(store.Project(box.Project).Id);
        store.Record(grant, new() { Content = "durable payment", Source = new("user", "statement", "User") });
        var backup = Path.Combine(box.Home, "backup.db");
        store.Backup(backup);
        store.RebuildIndexes();
        Assert.Single(new MemoryStore(backup).Search(grant, "payment"));
        Assert.ThrowsAny<JsonException>(() => new ChatGptExportImporter().Parse("broken").ToArray());
        using (var c = new SqliteConnection("Data Source=" + backup)) { c.Open(); using var cmd = c.CreateCommand(); cmd.CommandText = "PRAGMA user_version=999"; cmd.ExecuteNonQuery(); }
        Assert.Throws<InvalidOperationException>(() => new MemoryStore(backup).Search(grant, "payment"));
    }

    [Fact]
    public void Chatgpt_export_imports_only_active_branch_and_keeps_source_ids()
    {
        var export = """
            [{"id":"chat-1","title":"Payment","current_node":"b","mapping":{
            "a":{"id":"a","parent":null,"message":{"id":"m1","author":{"role":"user"},"content":{"parts":["payment"]}}},
            "b":{"id":"b","parent":"a","message":{"id":"m2","author":{"role":"assistant"},"content":{"parts":["treasury"]}}},
            "c":{"id":"c","parent":"a","message":{"id":"m3","author":{"role":"assistant"},"content":{"parts":["discarded branch"]}}}}}]
            """;
        var conversation = Assert.Single(new ChatGptExportImporter().Parse(export));
        Assert.Equal(2, conversation.Messages.Count);
        Assert.Equal("m1", conversation.Messages[0].Id);
        Assert.DoesNotContain(conversation.Messages, m => m.Text.Contains("discarded"));
        Assert.Contains("discarded branch", conversation.RawJson);
    }

    [Fact]
    public void Raw_exports_are_preserved_sanitized_and_not_used_as_unselected_branch_context()
    {
        using var box = new Sandbox();
        var store = new MemoryStore(Path.Combine(box.Home, "memory.db"));
        var grant = MemoryGrant.User(store.Project(box.Project).Id);
        var source = new ImportedConversation("chatgpt", "raw", "Source", DateTimeOffset.UtcNow,
            [new("1", "user", "payment active", null)], RawJson: "{\"text\":\"unselected zebra\",\"password\":\"supersecret123\"}");
        var ingestion = new MemoryIngestion(store);
        var id = ingestion.Import(grant, source);
        Assert.DoesNotContain("supersecret123", ingestion.Get(grant, id)!.RawJson);
        Assert.Empty(ingestion.Search(grant, "zebra"));
        store.RebuildIndexes();
        Assert.Empty(ingestion.Search(grant, "zebra"));
        Assert.Single(ingestion.Search(grant, "payment"));
    }
}
