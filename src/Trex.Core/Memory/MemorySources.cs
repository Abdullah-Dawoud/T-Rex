using System.Text.Json;
using Trex.Core.Runtime;
namespace Trex.Core.Memory;

public sealed record RegisteredMemorySource(string Id, string ProjectId, string Provider, string Label, string Location,
    string Coverage, DateTimeOffset? LastSync = null, string Status = "Selected; manual sync only", string Method = "file", string? Executable = null, HistorySession? Session = null, string? ArchiveEntry = null);

/// <summary>Profile database registration only; no global provider configuration or background polling.</summary>
public sealed class MemorySourceRegistry(MemoryStore store)
{
    public RegisteredMemorySource Register(MemoryGrant grant, string provider, string label, string location, string coverage, string? archiveEntry = null)
    {
        grant.DemandWrite(MemoryScope.Project);
        if (!grant.ReadImports) throw new UnauthorizedAccessException("History permission is required.");
        if (!MemoryIngestion.Importers.Any(i => i.Provider == provider) || string.IsNullOrWhiteSpace(location) || location.Length > 2048
            || label.Length > 300 || coverage.Length > 4000 || Redactor.Redact(location) != location) throw new ArgumentException("Select a supported source with bounded non-secret metadata.");
        if (archiveEntry is not null && !MemoryExportArchive.List(location).Any(entry => entry.Name == archiveEntry)) throw new ArgumentException("Selected archive entry is unavailable.");
        var existing = List(grant).FirstOrDefault(source => source.Method == "file" && source.Provider == provider && source.ArchiveEntry == archiveEntry && Trex.Core.Sessions.SessionStore.SamePath(source.Location, location));
        if (existing is not null) return existing;
        var item = new RegisteredMemorySource(Guid.NewGuid().ToString("N"), grant.ProjectId, provider, Redactor.Redact(label), Path.GetFullPath(location), Redactor.Redact(coverage), ArchiveEntry: archiveEntry);
        using var c = store.Open(); using var t = c.BeginTransaction();
        MemoryStore.Execute(c, "INSERT INTO memory_sources VALUES($id,$p,$body)", t, ("$id", item.Id), ("$p", grant.ProjectId), ("$body", JsonSerializer.Serialize(item, Json.Compact)));
        t.Commit(); return item;
    }
    public RegisteredMemorySource RegisterLocal(MemoryGrant grant, string provider, string executable, string location, HistorySession session)
    {
        grant.DemandWrite(MemoryScope.Project); if (!grant.ReadImports) throw new UnauthorizedAccessException("History permission is required.");
        if (provider is not ("codex" or "opencode" or "claude-code" or "gemini") || location.Length > 2048 || executable.Length > 2048) throw new ArgumentException("Unsupported local source.");
        var project = store.Projects().SingleOrDefault(p => p.Id == grant.ProjectId) ?? throw new UnauthorizedAccessException("Project unavailable.");
        if (!Trex.Core.Sessions.SessionStore.SamePath(project.Path, session.ProjectPath)) throw new UnauthorizedAccessException("Session belongs to another project.");
        var item = new RegisteredMemorySource(Guid.NewGuid().ToString("N"), grant.ProjectId, provider, session.Title, location, session.Coverage, Method: provider, Executable: executable, Session: session);
        using var c = store.Open(); using var t = c.BeginTransaction();
        MemoryStore.Execute(c, "INSERT INTO memory_sources VALUES($id,$p,$body)", t, ("$id", item.Id), ("$p", grant.ProjectId), ("$body", JsonSerializer.Serialize(item, Json.Compact))); t.Commit(); return item;
    }
    public IReadOnlyList<RegisteredMemorySource> List(MemoryGrant grant)
    {
        grant.DemandRead(MemoryScope.Project); if (!grant.ReadImports) return [];
        using var c = store.Open(); using var cmd = MemoryStore.Command(c, "SELECT id,body FROM memory_sources WHERE project=$p LIMIT 100", null, ("$p", grant.ProjectId));
        using var reader = cmd.ExecuteReader(); var result = new List<RegisteredMemorySource>();
        while (reader.Read()) { var item = JsonSerializer.Deserialize<RegisteredMemorySource>(reader.GetString(1), Json.Options); if (item is not null) result.Add(item with { Id = reader.GetString(0), ProjectId = grant.ProjectId, Provider = EarlierNames.Provider(item.Provider) }); }
        return result;
    }
    public void Disconnect(MemoryGrant grant, string id)
    {
        grant.DemandWrite(MemoryScope.Project); if (!grant.ReadImports) throw new UnauthorizedAccessException("History permission is required.");
        using var c = store.Open(); using var t = c.BeginTransaction();
        if (MemoryStore.Scalar(c, "SELECT id FROM memory_sources WHERE id=$id AND project=$p", t, ("$id", id), ("$p", grant.ProjectId)) is null) throw new UnauthorizedAccessException("Source is unavailable in this project.");
        MemoryStore.Execute(c, "DELETE FROM memory_sources WHERE id=$id AND project=$p", t, ("$id", id), ("$p", grant.ProjectId)); t.Commit();
    }
    public async Task<ImportReview> PreviewSyncAsync(MemoryGrant grant, string id, CancellationToken token = default)
    {
        var item = List(grant).SingleOrDefault(s => s.Id == id) ?? throw new UnauthorizedAccessException("Source is unavailable in this project.");
        var review = await MemoryImportReview.PreviewAsync(item.Location, store, token).ConfigureAwait(false);
        if (review.Provider != item.Provider) throw new InvalidOperationException("Source format changed. Register the replacement explicitly.");
        return review;
    }
    public void MarkSynced(MemoryGrant grant, string id)
    {
        grant.DemandWrite(MemoryScope.Project);
        var item = List(grant).SingleOrDefault(s => s.Id == id) ?? throw new UnauthorizedAccessException("Source is unavailable in this project.");
        using var c = store.Open(); using var t = c.BeginTransaction();
        MemoryStore.Execute(c, "UPDATE memory_sources SET body=$body WHERE id=$id AND project=$p", t, ("$body", JsonSerializer.Serialize(item with { LastSync = DateTimeOffset.UtcNow, Status = "Last reviewed sync saved; manual only" }, Json.Compact)), ("$id", id), ("$p", grant.ProjectId)); t.Commit();
    }
}
