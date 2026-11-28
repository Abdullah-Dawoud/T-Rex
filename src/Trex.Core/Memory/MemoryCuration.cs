using System.Text.Json;

namespace Trex.Core.Memory;

public sealed partial class MemoryStore
{
    /// <summary>User-owned overview ordering only. A pin never verifies a claim or bypasses retrieval permissions.</summary>
    public void SetPinned(MemoryGrant grant, string id, bool pinned)
    {
        using var connection = Open(); using var transaction = connection.BeginTransaction();
        var item = Get(connection, transaction, grant, id) ?? throw new UnauthorizedAccessException("Memory unavailable in this scope.");
        grant.DemandWrite(item.Scope);
        var tags = item.Tags.Where(tag => tag != "pinned").ToList();
        if (pinned) tags.Add("pinned");
        var next = item with { Tags = tags.ToArray() };
        Validate(next);
        // A reserved UI pin changes neither indexed evidence nor its content/verification timestamps.
        Execute(connection, "UPDATE records SET body=$body WHERE id=$id", transaction,
            ("$body", JsonSerializer.Serialize(next, Json.Compact)), ("$id", item.Id));
        Event(connection, transaction, item.ProjectId, pinned ? "pinned" : "unpinned", "Project overview pin changed.", item.Id);
        transaction.Commit();
    }

    /// <summary>Restores an explicitly archived record as unverified; retains expiry and source restrictions.</summary>
    public void RestoreArchived(MemoryGrant grant, string id)
    {
        using var connection = Open(); using var transaction = connection.BeginTransaction();
        var item = Get(connection, transaction, grant, id) ?? throw new UnauthorizedAccessException("Memory unavailable in this scope.");
        grant.DemandWrite(item.Scope);
        if (item.Status != MemoryStatus.Archived || item.SupersededBy is not null)
            throw new InvalidOperationException("Only archived, unreplaced records can be restored for review.");
        var at = DateTimeOffset.UtcNow;
        SaveRecord(connection, transaction, item with { Status = MemoryStatus.NeedsVerification, LastVerifiedAt = null, UpdatedAt = at });
        Event(connection, transaction, item.ProjectId, "restored", "Archived memory restored for review; source verification remains required.", item.Id, at);
        transaction.Commit();
    }
}
