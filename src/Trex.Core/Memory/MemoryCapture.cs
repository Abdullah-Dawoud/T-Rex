using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Trex.Core.Runtime;

namespace Trex.Core.Memory;

/// <summary>Local selective extraction; operational messages/tests remain in the ledger.</summary>
public sealed class MemoryNativeCapture(MemoryStore store)
{
    public IReadOnlyList<MemoryRecord> RecordCompletion(MemoryGrant grant, AgentLedgerEntry entry)
    {
        grant.DemandWrite(MemoryScope.Project);
        if (string.IsNullOrWhiteSpace(entry.SessionId)) throw new ArgumentException("Native capture needs its retained session reference.");
        // A session record has no import/global provenance gate. Never launder restricted context into it.
        if (entry.UsesImportedHistory || entry.UsesGlobalMemory) return [];
        using var c = store.Open(); using var transaction = c.BeginTransaction();
        var result = new List<MemoryRecord>();
        foreach (var (kind, content) in entry.Decisions.Take(30).Select(s => (MemoryKind.Decision, s))
            .Concat(entry.Remaining.Take(30).Select(s => (MemoryKind.TaskState, s))))
        {
            if (string.IsNullOrWhiteSpace(content) || content.Length > 4000) continue;
            var clean = Redactor.Redact(content);
            // Retry/invocation IDs change across agents; the same statement in one session is one candidate.
            // Different sessions retain their independent provenance and never overwrite each other.
            var hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(kind + "\n" + MemoryText.Normalize(clean))));
            var id = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(grant.ProjectId + "\n" + entry.SessionId + "\n" + hash)));
            var existing = MemoryStore.Scalar(c, "SELECT body FROM records WHERE id=$id AND project=$p", transaction, ("$id", id), ("$p", grant.ProjectId)) as string;
            if (existing is not null) { result.Add(JsonSerializer.Deserialize<MemoryRecord>(existing, Json.Options)!); continue; }
            var record = new MemoryRecord
            {
                Id = id, ProjectId = grant.ProjectId,
                Kind = kind, Content = clean, Status = MemoryStatus.NeedsVerification,
                Source = new("session", entry.SessionId, "Native ledger · reported evidence", hash),
                ExpiresAt = kind == MemoryKind.TaskState ? DateTimeOffset.UtcNow.AddDays(14) : null,
                Tags = ["native-candidate", "reported"], Confidence = .5,
            };
            MemoryStore.Validate(record); MemoryStore.SaveRecord(c, transaction, record); result.Add(record);
        }
        transaction.Commit();
        return result;
    }
}

public enum SnapshotContextMode { TirexSession, SelectedExternalSession, UserAssistedExternal }
public sealed record SnapshotContext(string ProjectId, string Agent, SnapshotContextMode Mode, string[] References, string Coverage, bool IncludesGlobalContext = false);
public sealed record SnapshotItem(string Topic, string Text);
public sealed record ProjectSnapshot(string Fingerprint, SnapshotContext Context, string ReportedProject, DateTimeOffset CapturedAt,
    IReadOnlyList<SnapshotItem> Items, bool UserEdited = false);

/// <summary>Agent JSON is untrusted content; caller supplies the destination and actual accessible context.</summary>
public sealed class MemorySnapshotCapture(MemoryStore store)
{
    public const string Instruction = "Summarize ONLY the context actually visible in this conversation. Never invent history, evidence, completed work or verification. Exclude credentials and private unrelated information. Return JSON only: {\"schemaVersion\":1,\"projectReference\":\"reported project\",\"goals\":[],\"completed\":[],\"decisions\":[],\"files\":[],\"bugs\":[],\"tasks\":[],\"constraints\":[],\"preferences\":[],\"status\":\"last known status and limitations\"}. Lists contain at most 100 strings of at most 4000 characters. Include evidence references and uncertainty in each string; empty means unknown. This is an unverified summary, not full history.";
    private static readonly string[] Topics = ["goals", "completed", "decisions", "files", "bugs", "tasks", "constraints", "preferences"];

    public ProjectSnapshot Parse(string json, SnapshotContext context, bool userEdited = false)
    {
        if (Encoding.UTF8.GetByteCount(json) > 256 * 1024) throw new ArgumentException("Snapshot exceeds 256 KiB.");
        if (string.IsNullOrWhiteSpace(context.ProjectId) || string.IsNullOrWhiteSpace(context.Agent) || context.References.Length > 100
            || context.References.Any(s => s.Length > 2048) || context.Coverage.Length > 4000) throw new ArgumentException("Invalid bound capture context.");
        using var doc = JsonDocument.Parse(json, new JsonDocumentOptions { MaxDepth = 64 });
        var root = doc.RootElement; OpenCodeExportImporter.ValidateProperties(root);
        if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("schemaVersion", out var schema) || !schema.TryGetInt32(out var version) || version != 1)
            throw new JsonException("Use snapshot schemaVersion 1.");
        var allowed = Topics.Concat(["schemaVersion", "projectReference", "status"]).ToHashSet(StringComparer.Ordinal);
        if (root.EnumerateObject().Any(p => !allowed.Contains(p.Name))) throw new JsonException("Unknown snapshot field. Remove permissions, identity or verification fields.");
        var project = Redactor.Redact(Text(root, "projectReference")); var items = new List<SnapshotItem>();
        foreach (var topic in Topics)
        {
            if (!root.TryGetProperty(topic, out var list) || list.ValueKind != JsonValueKind.Array || list.GetArrayLength() > 100) throw new JsonException("Every snapshot topic must be an array of at most 100 strings.");
            foreach (var item in list.EnumerateArray())
            {
                if (item.ValueKind != JsonValueKind.String || item.GetString()!.Length > 4000) throw new JsonException("Snapshot items must be strings of at most 4000 characters.");
                var text = item.GetString()!.Trim();
                if (topic == "files" && (text.Split('/', '\\').Contains("..") || text.Contains('\0'))) throw new JsonException("File references cannot traverse directories.");
                if (text.Length > 0) items.Add(new(topic, Redactor.Redact(text)));
            }
        }
        var status = Text(root, "status"); if (status.Length > 0) items.Add(new("status", Redactor.Redact(status)));
        if (items.Count == 0) throw new JsonException("No substantive context was supplied. Unknown is not completed work.");
        var canonical = Fingerprint(context, project, items);
        return new(canonical, context with { References = context.References.ToArray() }, project, DateTimeOffset.UtcNow, items.AsReadOnly(), userEdited);
    }

    private static string Fingerprint(SnapshotContext context, string project, IReadOnlyList<SnapshotItem> items)
        => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(JsonSerializer.Serialize(new { context, project, items }, Json.Compact))));

    private static string Text(JsonElement root, string field)
    {
        if (!root.TryGetProperty(field, out var value) || value.ValueKind != JsonValueKind.String || value.GetString()!.Length > 4000)
            throw new JsonException("Snapshot requires bounded projectReference and status strings.");
        return value.GetString()!;
    }

    public IReadOnlyList<MemoryRecord> Save(MemoryGrant grant, ProjectSnapshot snapshot, IReadOnlySet<int>? selected = null, CancellationToken token = default)
    {
        grant.DemandWrite(MemoryScope.Project);
        if (snapshot.Context.ProjectId != grant.ProjectId) throw new UnauthorizedAccessException("Capture belongs to the originally selected project.");
        if (!grant.ReadImports || snapshot.Context.IncludesGlobalContext && !grant.ReadGlobal) throw new UnauthorizedAccessException("Snapshot provenance permissions are required.");
        var context = snapshot.Context with { References = snapshot.Context.References.ToArray() };
        var items = snapshot.Items.ToArray();
        if (!Enum.IsDefined(context.Mode) || context.Agent.Length is < 1 or > 256 || context.Coverage.Length > 4000 || context.References.Length > 100
            || context.References.Any(s => s.Length > 2048) || snapshot.ReportedProject.Length > 4000 || items.Length is < 1 or > 801
            || items.Any(i => !Topics.Contains(i.Topic) && i.Topic != "status" || string.IsNullOrWhiteSpace(i.Text) || i.Text.Length > 4000)
            || items.GroupBy(i => i.Topic).Any(g => g.Count() > (g.Key == "status" ? 1 : 100))) throw new ArgumentException("Invalid or oversized snapshot envelope.");
        if (Fingerprint(context, snapshot.ReportedProject, items) != snapshot.Fingerprint) throw new InvalidOperationException("Snapshot changed after validation. Validate the edited JSON again.");
        snapshot = snapshot with { Context = context, Items = Array.AsReadOnly(items) };
        var envelope = JsonSerializer.Serialize(snapshot, Json.Compact);
        if (Encoding.UTF8.GetByteCount(envelope) > 256 * 1024 || Redactor.Redact(envelope) != envelope) throw new ArgumentException("Snapshot provenance contains secret-like or oversized data. Edit it and validate again.");
        token.ThrowIfCancellationRequested();
        var source = "snapshot:" + snapshot.Fingerprint;
        // Save a compact provenance envelope and selected fields atomically. Never import a fabricated full transcript.
        using var c = store.Open(); using var transaction = c.BeginTransaction();
        MemoryStore.Execute(c, "INSERT OR IGNORE INTO memory_snapshots VALUES($id,$p,$body)", transaction, ("$id", source), ("$p", grant.ProjectId), ("$body", envelope));
        var records = new List<MemoryRecord>();
        for (var index = 0; index < snapshot.Items.Count; index++)
        {
            token.ThrowIfCancellationRequested(); if (selected is not null && !selected.Contains(index)) continue;
            var item = snapshot.Items[index];
            var id = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(grant.ProjectId + source + index)));
            var existing = MemoryStore.Scalar(c, "SELECT body FROM records WHERE id=$id AND project=$p", transaction, ("$id", id), ("$p", grant.ProjectId)) as string;
            if (existing is not null) { records.Add(JsonSerializer.Deserialize<MemoryRecord>(existing, Json.Options)!); continue; }
            var kind = item.Topic switch { "decisions" => MemoryKind.Decision, "bugs" => MemoryKind.BugLesson, "preferences" => MemoryKind.DeveloperPreference, "constraints" => MemoryKind.BusinessRule, _ => MemoryKind.TaskState };
            var record = new MemoryRecord { Id = id, ProjectId = grant.ProjectId, Kind = kind, Content = item.Topic + ": " + item.Text,
                Source = new("snapshot", source, "Agent-provided project summary · " + snapshot.Context.Mode, snapshot.Fingerprint),
                RequiresGlobalContext = snapshot.Context.IncludesGlobalContext,
                Status = MemoryStatus.NeedsVerification, Confidence = .4, ExpiresAt = kind == MemoryKind.TaskState ? snapshot.CapturedAt.AddDays(14) : null,
                Tags = ["agent-snapshot", snapshot.UserEdited ? "user-edited" : "agent-provided", "unverified"],
                Entities = [snapshot.Context.Agent[..Math.Min(256, snapshot.Context.Agent.Length)]] };
            MemoryStore.Validate(record); MemoryStore.SaveRecord(c, transaction, record); records.Add(record);
        }
        MemoryStore.Event(c, transaction, grant.ProjectId, "snapshot_captured", JsonSerializer.Serialize(new { snapshot.Context, snapshot.CapturedAt, snapshot.UserEdited, snapshot.ReportedProject }, Json.Compact), source);
        transaction.Commit(); return records;
    }

    public ProjectSnapshot? Get(MemoryGrant grant, string reference)
    {
        grant.DemandRead(MemoryScope.Project);
        if (!grant.ReadImports) throw new UnauthorizedAccessException("History/snapshot access permission is required.");
        using var c = store.Open();
        var body = MemoryStore.Scalar(c, "SELECT body FROM memory_snapshots WHERE id=$id AND project=$p", null, ("$id", reference), ("$p", grant.ProjectId)) as string;
        var snapshot = body is null ? null : JsonSerializer.Deserialize<ProjectSnapshot>(body, Json.Options);
        if (snapshot?.Context.IncludesGlobalContext == true && !grant.ReadGlobal) throw new UnauthorizedAccessException("Global-context provenance permission is required.");
        return snapshot;
    }
}
