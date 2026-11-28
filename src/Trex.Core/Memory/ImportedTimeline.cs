using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Trex.Core.Memory;

/// <summary>One message in the unified, cross-agent history of a project.</summary>
public sealed record UnifiedEntry(DateTimeOffset At, bool TimeKnown, string Role, string Text, IReadOnlyList<string> Providers,
    IReadOnlyList<string> Conversations, IReadOnlyList<string> Files, IReadOnlyList<string> Decisions);

/// <summary>The merged history: oldest first, duplicates folded together, with the provenance of every entry kept.</summary>
public sealed record UnifiedTimeline(IReadOnlyList<UnifiedEntry> Entries, IReadOnlyList<string> Providers, int Sources, int DuplicatesFolded)
{
    public DateTimeOffset? First => Entries.Count == 0 ? null : Entries[0].At;
    public DateTimeOffset? Latest => Entries.Count == 0 ? null : Entries[^1].At;
}

/// <summary>
/// Merges conversations imported from several AI environments (Codex, Claude, Antigravity, ChatGPT, OpenCode, Gemini, T-Rex) about the same project
/// into one chronological timeline. Order is by timestamp; an untimed message keeps its place after the message before it. The same message seen
/// in two exports (a re-export, or the same exchange copied between tools) appears once and lists every source it was found in.
/// </summary>
public static partial class ImportedTimelineBuilder
{
    public static UnifiedTimeline Build(IEnumerable<ImportedConversation> conversations)
    {
        var sources = conversations.OrderBy(item => item.At).ThenBy(item => item.Provider, StringComparer.Ordinal).ToList();
        var raw = new List<(DateTimeOffset At, bool Known, int Order, string Role, string Text, string Provider, string Conversation)>();
        var order = 0;
        foreach (var conversation in sources)
        {
            var cursor = conversation.At;
            foreach (var message in conversation.Messages)
            {
                var text = (message.Text ?? "").Trim();
                if (text.Length == 0) continue;
                // An untimed message sits just after the one before it, so the order inside a conversation never scrambles.
                var known = message.At is not null;
                var at = message.At ?? cursor.AddMilliseconds(1);
                if (at < cursor && !known) at = cursor;
                cursor = at > cursor ? at : cursor;
                var title = conversation.Title.Length > 0 ? conversation.Title : conversation.OriginalId;
                raw.Add((at.ToUniversalTime(), known, order++, NormalizeRole(message.Role), text, conversation.Provider, title));
            }
        }
        var folded = 0;
        var merged = new List<UnifiedEntry>();
        var byKey = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var item in raw.OrderBy(entry => entry.At).ThenBy(entry => entry.Order))
        {
            var key = item.Role + "\n" + Fingerprint(item.Text);
            if (byKey.TryGetValue(key, out var index))
            {
                var existing = merged[index];
                folded++;
                merged[index] = existing with
                {
                    TimeKnown = existing.TimeKnown || item.Known,
                    Providers = existing.Providers.Contains(item.Provider) ? existing.Providers : [.. existing.Providers, item.Provider],
                    Conversations = existing.Conversations.Contains(item.Conversation) ? existing.Conversations : [.. existing.Conversations, item.Conversation],
                };
                continue;
            }
            byKey[key] = merged.Count;
            merged.Add(new(item.At, item.Known, item.Role, item.Text, [item.Provider], [item.Conversation], FilesIn(item.Text), DecisionsIn(item.Text)));
        }
        return new(merged, sources.Select(item => item.Provider).Distinct(StringComparer.Ordinal).ToList(), sources.Count, folded);
    }

    /// <summary>A short, ordered brief an agent can read first: sources, first event, decisions and files in order, and the latest state.</summary>
    public static string Summarize(UnifiedTimeline timeline, int maxCharacters = 7000)
    {
        if (timeline.Entries.Count == 0) return "";
        var text = new StringBuilder();
        text.Append("UNIFIED HISTORY (oldest to newest) from ").Append(string.Join(", ", timeline.Providers)).Append(": ")
            .Append(timeline.Sources).Append(" imported conversation").Append(timeline.Sources == 1 ? "" : "s").Append(", ")
            .Append(timeline.Entries.Count).Append(" distinct messages");
        if (timeline.DuplicatesFolded > 0) text.Append(" (").Append(timeline.DuplicatesFolded).Append(" repeats merged)");
        text.Append(".\n");
        text.Append("First: ").Append(Stamp(timeline.Entries[0])).Append(' ').Append(Shorten(timeline.Entries[0].Text, 220)).Append('\n');
        var decisions = timeline.Entries.SelectMany(entry => entry.Decisions.Select(decision => (entry, decision))).DistinctBy(pair => Fingerprint(pair.decision)).ToList();
        if (decisions.Count > 0)
        {
            text.Append("Decisions in order:\n");
            foreach (var (entry, decision) in decisions.TakeLast(12)) text.Append("- ").Append(Stamp(entry)).Append(' ').Append(Shorten(decision, 200)).Append('\n');
        }
        var files = new List<string>();
        foreach (var file in timeline.Entries.SelectMany(entry => entry.Files)) if (!files.Contains(file, StringComparer.OrdinalIgnoreCase)) files.Add(file);
        if (files.Count > 0) text.Append("Files mentioned (first seen first): ").Append(string.Join(", ", files.Take(25))).Append('\n');
        text.Append("Sequence:\n");
        var budget = Math.Max(1200, maxCharacters - text.Length - 700);
        var lines = new List<string>();
        foreach (var entry in timeline.Entries)
            lines.Add($"- {Stamp(entry)} {entry.Role} ({string.Join("+", entry.Providers)}): {Shorten(entry.Text, 140)}");
        // Keep the earliest and the latest lines when the history is long; the middle is what can be left out.
        var head = new List<string>(); var tail = new List<string>(); var used = 0;
        for (int low = 0, high = lines.Count - 1; low <= high;)
        {
            var next = low <= lines.Count - 1 - high ? lines[low] : lines[high];
            if (used + next.Length + 1 > budget) break;
            used += next.Length + 1;
            if (low <= lines.Count - 1 - high) { head.Add(next); low++; } else { tail.Insert(0, next); high--; }
        }
        foreach (var line in head) text.Append(line).Append('\n');
        var skipped = lines.Count - head.Count - tail.Count;
        if (skipped > 0) text.Append("- ... ").Append(skipped).Append(" messages in between ...\n");
        foreach (var line in tail) text.Append(line).Append('\n');
        var latest = timeline.Entries[^1];
        text.Append("Latest state: ").Append(Stamp(latest)).Append(' ').Append(latest.Role).Append(": ").Append(Shorten(latest.Text, 300));
        var result = text.ToString();
        return result.Length <= maxCharacters ? result : result[..maxCharacters];
    }

    private static string Stamp(UnifiedEntry entry) => "[" + entry.At.UtcDateTime.ToString("yyyy-MM-dd HH:mm") + (entry.TimeKnown ? "" : "~") + "]";

    private static string Shorten(string text, int length)
    {
        var flat = Whitespace().Replace(text, " ").Trim();
        return flat.Length <= length ? flat : flat[..length].TrimEnd() + "...";
    }

    private static string NormalizeRole(string role) => role.Trim().ToLowerInvariant() switch
    {
        "user" or "human" or "me" => "user",
        "assistant" or "model" or "ai" or "trex" or "agent" or "claude" or "codex" or "gemini" => "assistant",
        "system" or "tool" => "system",
        var other => other.Length == 0 ? "assistant" : other,
    };

    private static string Fingerprint(string text)
    {
        var flat = Whitespace().Replace(text.ToLowerInvariant(), " ").Trim();
        if (flat.Length > 600) flat = flat[..600];
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(flat)))[..24];
    }

    private static IReadOnlyList<string> FilesIn(string text) =>
        FilePattern().Matches(text).Select(match => match.Value.Trim('.', '/', '\\').Replace('\\', '/')).Where(value => value.Length > 2)
            .Distinct(StringComparer.OrdinalIgnoreCase).Take(12).ToArray();

    private static IReadOnlyList<string> DecisionsIn(string text) =>
        Sentence().Split(text).Select(part => Whitespace().Replace(part, " ").Trim())
            .Where(part => part.Length is > 12 and < 400 && DecisionPattern().IsMatch(part)).Take(3).ToArray();

    [GeneratedRegex(@"\s+")] private static partial Regex Whitespace();
    [GeneratedRegex(@"(?<![\w/])(?:[\w.-]+[/\\])*[\w.-]+\.(?:cs|csproj|ts|tsx|js|jsx|py|md|json|html|css|ps1|sh|sql|ya?ml|toml|xaml|axaml|go|rs|java)\b", RegexOptions.IgnoreCase)]
    private static partial Regex FilePattern();
    [GeneratedRegex(@"(?<=[.!?\n])\s+")] private static partial Regex Sentence();
    [GeneratedRegex(@"\b(decid(?:ed|e)|decision|we will|we'll use|let's use|going with|agreed|chose|chosen|settled on|instead of)\b", RegexOptions.IgnoreCase)]
    private static partial Regex DecisionPattern();
}

/// <summary>Rebuilds the project's one unified-history memory record from every conversation imported for it.</summary>
public static class UnifiedTimelineMemory
{
    public const string Tag = "unified-timeline";

    /// <summary>
    /// Reads all imports of the grant's project, merges them, and stores the result as a single current record
    /// (replacing the previous one). Returns null when the project has no imports or the grant may not read them.
    /// </summary>
    public static MemoryRecord? Refresh(MemoryStore store, MemoryGrant grant)
    {
        grant.DemandWrite(MemoryScope.Project);
        if (!grant.ReadImports) return null;
        var conversations = new List<ImportedConversation>();
        string? newestId = null; var newest = DateTimeOffset.MinValue;
        using (var c = store.Open())
        {
            using var command = MemoryStore.Command(c, "SELECT id,body FROM imports WHERE project=$p ORDER BY at", null, ("$p", grant.ProjectId));
            using var reader = command.ExecuteReader();
            while (reader.Read())
            {
                if (JsonSerializer.Deserialize<ImportedConversation>(reader.GetString(1), Json.Options) is not { } conversation) continue;
                conversations.Add(conversation);
                if (conversation.At >= newest) { newest = conversation.At; newestId = reader.GetString(0); }
            }
        }
        if (conversations.Count == 0 || newestId is null) return null;
        var timeline = ImportedTimelineBuilder.Build(conversations);
        var content = ImportedTimelineBuilder.Summarize(timeline);
        if (content.Length == 0) return null;
        // One current timeline per project: remove the earlier one, then record the new one under the newest import.
        using (var c = store.Open())
        {
            using var t = c.BeginTransaction();
            using var find = MemoryStore.Command(c, "SELECT id FROM records WHERE project=$p AND json_extract(body,'$.source.type')='import' AND body LIKE $tag", t,
                ("$p", grant.ProjectId), ("$tag", "%\"" + Tag + "\"%"));
            var old = new List<string>();
            using (var reader = find.ExecuteReader()) while (reader.Read()) old.Add(reader.GetString(0));
            foreach (var id in old) MemoryStore.DeleteRecord(c, t, id);
            t.Commit();
        }
        return store.Record(grant, new MemoryRecord
        {
            Scope = MemoryScope.Project, Kind = MemoryKind.TaskState, Content = content,
            Source = new("import", newestId, "Unified history from " + string.Join(", ", timeline.Providers)),
            Confidence = 0.7, Status = MemoryStatus.Current, Tags = [Tag, .. timeline.Providers.Select(p => p.ToLowerInvariant()).Take(8)],
            ExpiresAt = DateTimeOffset.UtcNow.AddYears(5),
        });
    }
}
