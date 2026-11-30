using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Trex.Core.Runtime;

namespace Trex.Core.Memory;

/// <summary>One change to a file, as reported by an agent session.</summary>
public sealed record FileTimelineEntry(DateTimeOffset At, string Agent, string SessionId, string Task, string Result);

/// <summary>Everything known about one file across sessions, oldest first.</summary>
public sealed record FileTimeline(string Path, IReadOnlyList<FileTimelineEntry> Entries)
{
    public int Sessions => Entries.Select(entry => entry.SessionId).Where(id => id.Length > 0).Distinct(StringComparer.Ordinal).Count();
}

public sealed partial class MemoryStore
{
    private static string FileKey(string path) => path.Trim().Replace('\\', '/').TrimStart('.', '/').ToLowerInvariant();

    /// <summary>
    /// The unified history of one file: every recorded agent activity that changed it, from every session, sorted by time.
    /// One session that edited the file several times stays several entries; <see cref="FileTimeline.Sessions"/> counts distinct sessions.
    /// </summary>
    public FileTimeline FileHistory(MemoryGrant grant, string path, int limit = 20)
    {
        grant.DemandRead(MemoryScope.Project);
        var key = FileKey(path);
        using var c = Open();
        using var cmd = Command(c,
            "SELECT body FROM activity WHERE project=$p AND ($imports=1 OR COALESCE(json_extract(body,'$.uses_imported_history'),0)=0)"
            + " AND ($global=1 OR COALESCE(json_extract(body,'$.uses_global_memory'),0)=0) ORDER BY at DESC LIMIT 500", null,
            ("$p", grant.ProjectId), ("$imports", grant.ReadImports ? 1 : 0), ("$global", grant.ReadGlobal ? 1 : 0));
        using var reader = cmd.ExecuteReader();
        var entries = new List<FileTimelineEntry>();
        while (reader.Read())
        {
            var entry = JsonSerializer.Deserialize<AgentLedgerEntry>(reader.GetString(0), Json.Options);
            if (entry is null || !entry.FilesChanged.Any(file => FileKey(file) == key)) continue;
            entries.Add(new(entry.StartedAt, entry.Agent, entry.SessionId, entry.Task, entry.Result));
        }
        // Newest `limit` entries, then chronological, so a long history keeps its latest changes.
        var ordered = entries.OrderByDescending(entry => entry.At).Take(Math.Clamp(limit, 1, 100)).OrderBy(entry => entry.At).ToList();
        return new(path, ordered);
    }

    /// <summary>
    /// Prompt text for files the request names that were changed in two or more sessions: one chronological story per file,
    /// so a new agent sees what was done, when and by whom before it edits. Empty when nothing qualifies.
    /// </summary>
    public string FileTimelineContext(MemoryGrant grant, string request, int maxCharacters = 1800)
    {
        if (!grant.ReadProject || string.IsNullOrWhiteSpace(request)) return "";
        var builder = new StringBuilder();
        foreach (var path in Regex.Matches(request, @"[\w./\\-]+\.[A-Za-z][A-Za-z0-9]{0,7}", RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(100))
            .Select(match => match.Value).Distinct(StringComparer.OrdinalIgnoreCase).Take(4))
        {
            var timeline = FileHistory(grant, path);
            if (timeline.Sessions < 2) continue;
            var text = new StringBuilder($"FILE HISTORY (reported across {timeline.Sessions} sessions, oldest first; read the current file before editing and do not overwrite newer changes) {path}:\n");
            foreach (var entry in timeline.Entries)
                text.Append("  ").Append(entry.At.ToUniversalTime().ToString("yyyy-MM-dd HH:mm")).Append("Z · ").Append(entry.Agent)
                    .Append(" · session ").Append(entry.SessionId.Length > 8 ? entry.SessionId[..8] : entry.SessionId).Append(" · ")
                    .Append(Clip(entry.Task, 140)).Append(entry.Result.Length > 0 ? " → " + Clip(entry.Result, 160) : "").Append('\n');
            if (builder.Length + text.Length > maxCharacters) break;
            builder.Append(text);
        }
        return builder.ToString();
    }

    private static string Clip(string value, int length) => value.Length <= length ? value : value[..length] + "…";
}
