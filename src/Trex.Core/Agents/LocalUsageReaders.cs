using System.Text.Json;

namespace Trex.Core.Agents;

/// <summary>
/// Reads token usage that agent CLIs themselves record. Nothing is estimated: every number is a
/// sum of values the agent wrote. Account identifiers, prompts and replies are never read or kept.
/// </summary>
public static class LocalUsageReaders
{
    public static readonly TimeSpan FiveHours = TimeSpan.FromHours(5);
    public static readonly TimeSpan SevenDays = TimeSpan.FromDays(7);

    /// <summary>
    /// Parses 'opencode stats --days N --models --cost --json'. Tokens = input + output + reasoning;
    /// cache reads are not counted (OpenCode reports them separately and they are not new work).
    /// </summary>
    public static (long Tokens, decimal? Cost)? ParseOpenCodeStats(string json)
    {
        try
        {
            using var document = JsonDocument.Parse(json);
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("tokens", out var tokens) || tokens.ValueKind != JsonValueKind.Object) return null;
            long Read(string name) => tokens.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.Number && value.TryGetInt64(out var number) ? number : 0;
            decimal? cost = root.TryGetProperty("cost", out var c) && c.ValueKind == JsonValueKind.Number ? c.GetDecimal() : null;
            return (Read("input") + Read("output") + Read("reasoning"), cost);
        }
        catch (JsonException) { return null; }
    }

    /// <summary>
    /// Sums Claude Code's own per-message usage from its local session transcripts (~/.claude/projects/**/*.jsonl).
    /// Each assistant message is counted once (streamed lines repeat the same message id).
    /// Tokens = input + cache creation + output. Cache reads are excluded.
    /// </summary>
    public static IReadOnlyList<TokenWindow> ClaudeTranscriptTokens(string projectsFolder, DateTimeOffset now, CancellationToken cancellationToken = default)
    {
        long fiveHours = 0, week = 0;
        if (!Directory.Exists(projectsFolder)) return [];
        var seen = new HashSet<string>(StringComparer.Ordinal);
        IEnumerable<string> files;
        try { files = Directory.EnumerateFiles(projectsFolder, "*.jsonl", SearchOption.AllDirectories).ToArray(); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return []; }
        foreach (var file in files)
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                if (now - new DateTimeOffset(File.GetLastWriteTimeUtc(file)) > SevenDays) continue;
                using var stream = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                using var reader = new StreamReader(stream);
                while (reader.ReadLine() is { } line)
                {
                    if (!line.Contains("\"usage\"", StringComparison.Ordinal)) continue;
                    var entry = ClaudeLine(line);
                    if (entry is not { } item || now - item.At > SevenDays || item.At > now.AddMinutes(5)) continue;
                    if (item.Id.Length > 0 && !seen.Add(item.Id)) continue;
                    week += item.Tokens;
                    if (now - item.At <= FiveHours) fiveHours += item.Tokens;
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }
        return [new TokenWindow("Last 5 hours", fiveHours, FiveHours), new TokenWindow("Last 7 days", week, SevenDays)];
    }

    internal static (string Id, DateTimeOffset At, long Tokens)? ClaudeLine(string line)
    {
        try
        {
            using var document = JsonDocument.Parse(line);
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("message", out var message) || message.ValueKind != JsonValueKind.Object
                || !message.TryGetProperty("usage", out var usage) || usage.ValueKind != JsonValueKind.Object) return null;
            if (!root.TryGetProperty("timestamp", out var stamp) || stamp.ValueKind != JsonValueKind.String || !DateTimeOffset.TryParse(stamp.GetString(), out var at)) return null;
            long Read(string name) => usage.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.Number && value.TryGetInt64(out var number) ? number : 0;
            var id = message.TryGetProperty("id", out var messageId) && messageId.ValueKind == JsonValueKind.String ? messageId.GetString() ?? ""
                : root.TryGetProperty("requestId", out var request) && request.ValueKind == JsonValueKind.String ? request.GetString() ?? "" : "";
            return (id, at, Read("input_tokens") + Read("cache_creation_input_tokens") + Read("output_tokens"));
        }
        catch (JsonException) { return null; }
    }

    public static string Compact(long tokens) => tokens switch
    {
        >= 1_000_000_000 => $"{tokens / 1_000_000_000d:0.#}B",
        >= 1_000_000 => $"{tokens / 1_000_000d:0.#}M",
        >= 100_000 => $"{tokens / 1_000d:0}k",
        >= 1_000 => $"{tokens / 1_000d:0.#}k",
        _ => tokens.ToString(System.Globalization.CultureInfo.InvariantCulture),
    };
}
