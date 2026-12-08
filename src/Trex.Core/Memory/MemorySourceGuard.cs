namespace Trex.Core.Memory;

/// <summary>Per-read source verification. Never caches across requests or mutates retained evidence.</summary>
public sealed class MemorySourceGuard
{
    private readonly string _projectPath;
    private readonly bool _boundRoot;
    private readonly Dictionary<string, string> _states = new(StringComparer.Ordinal);
    public int SourceReads { get; private set; }

    public MemorySourceGuard(MemoryStore store, MemoryGrant grant, string projectPath)
    {
        _projectPath = projectPath;
        var boundPath = store.BoundProjectPath(grant);
        _boundRoot = boundPath is not null && Trex.Core.Sessions.SessionStore.SamePath(boundPath, projectPath);
    }

    public (MemoryRecord Record, string State) Check(MemoryRecord item)
    {
        if (item.Source.Type != "file") return (item, item.Status.ToString());
        var key = item.Source.Reference + "\n" + item.Source.Hash;
        if (!_states.TryGetValue(key, out var state))
        {
            state = "hash-current";
            try
            {
                if (!_boundRoot || item.Scope != MemoryScope.Project || item.Source.Hash is null) state = "source-changed";
                else
                {
                    SourceReads++;
                    if (item.Source.Hash != MemoryHashes.FileHash(_projectPath, item.Source.Reference)) state = "source-changed";
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException) { state = "source-unavailable"; }
            _states[key] = state;
        }
        return state == "hash-current" ? (item, state) : (item with {
            Status = MemoryStatus.NeedsVerification,
            Content = "[Source summary withheld: "
                + (state == "source-unavailable" ? "the file could not be read" : "the file changed since this was saved")
                + ". Open the current source to check it.]",
            Source = item.Source with { Available = state != "source-unavailable" }
        }, state);
    }

    public MemoryHit Check(MemoryHit hit)
    {
        var checkedSource = Check(hit.Record);
        return hit with { Record = checkedSource.Record, Reason = hit.Reason + "; source state " + checkedSource.State };
    }
}
