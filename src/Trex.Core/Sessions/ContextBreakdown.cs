namespace Trex.Core.Sessions;

/// <summary>One line of the context window breakdown, with the loaded resources behind it.</summary>
public sealed record ContextItem(string Key, string Name, long Tokens, IReadOnlyList<string> Resources, bool Deferred = false);

/// <summary>What one conversation sends to a model, in estimated tokens (characters divided by four).</summary>
public sealed record ContextInputs
{
    public long Window { get; init; } = ContextBreakdown.DefaultWindow;
    public long MessageChars { get; init; }
    public long SystemPromptChars { get; init; }
    /// <summary>Built-in tool definitions in use (names).</summary>
    public IReadOnlyList<string> SystemTools { get; init; } = [];
    public IReadOnlyList<string> DeferredSystemTools { get; init; } = [];
    /// <summary>Connected MCP tools in use (server/tool).</summary>
    public IReadOnlyList<string> McpTools { get; init; } = [];
    public IReadOnlyList<string> DeferredMcpTools { get; init; } = [];
    public IReadOnlyList<(string Name, long Chars)> Skills { get; init; } = [];
    public long McpInstructionChars { get; init; }
    public IReadOnlyList<(string Path, long Chars)> MemoryFiles { get; init; } = [];
}

/// <summary>
/// The Context Window Inspector model. It is built from one conversation's own inputs only, so two sessions never share
/// numbers. Token counts are estimates (four characters per token, a fixed size per tool definition) and are labelled so.
/// </summary>
public sealed record ContextBreakdown(long Window, IReadOnlyList<ContextItem> Items, long AutocompleteBuffer, long Free)
{
    public const long DefaultWindow = 200_000;
    public const long ToolDefinitionTokens = 140;
    public const double BufferShare = 0.165;

    public long Used => Items.Where(item => !item.Deferred).Sum(item => item.Tokens);
    public int Percent => Window <= 0 ? 0 : (int)Math.Min(100, Math.Round(Used * 100.0 / Window));
    public long Tokens(string key) => Items.FirstOrDefault(item => item.Key == key)?.Tokens ?? 0;

    /// <summary>True once the conversation has used enough of the window that it should be compacted.</summary>
    public bool NearLimit => Window > 0 && Used >= Window - AutocompleteBuffer;

    /// <summary>"36% used — 358K / 1M".</summary>
    public string Headline => $"{Percent}% used — {Compact(Used)} / {Compact(Window)}";

    public static long TokensFor(long chars) => chars <= 0 ? 0 : (chars + 3) / 4;

    public static string Compact(long tokens) => tokens switch
    {
        >= 1_000_000 => $"{tokens / 1_000_000d:0.#}M",
        >= 1_000 => $"{tokens / 1_000d:0.#}K",
        _ => tokens.ToString(),
    };

    public static ContextBreakdown Build(ContextInputs input)
    {
        var window = input.Window > 0 ? input.Window : DefaultWindow;
        var items = new List<ContextItem>
        {
            new("messages", "Messages", TokensFor(input.MessageChars), []),
            new("system-tools", "System tools", input.SystemTools.Count * ToolDefinitionTokens, input.SystemTools),
            new("mcp-tools", "Connected tools", input.McpTools.Count * ToolDefinitionTokens, input.McpTools),
            new("system-prompt", "System prompt", TokensFor(input.SystemPromptChars), []),
            new("skills", "Skills in the prompt", TokensFor(input.Skills.Sum(skill => skill.Chars)), input.Skills.Select(skill => $"{skill.Name} · {Compact(TokensFor(skill.Chars))}").ToList()),
            new("mcp-instructions", "Connected tool instructions", TokensFor(input.McpInstructionChars), []),
            new("memory", "Memory files", TokensFor(input.MemoryFiles.Sum(file => file.Chars)), input.MemoryFiles.Select(file => $"{file.Path} · {Compact(TokensFor(file.Chars))}").ToList()),
            new("mcp-deferred", "Connected tools (deferred)", input.DeferredMcpTools.Count * ToolDefinitionTokens, input.DeferredMcpTools, Deferred: true),
            new("system-deferred", "System tools (deferred)", input.DeferredSystemTools.Count * ToolDefinitionTokens, input.DeferredSystemTools, Deferred: true),
        };
        var buffer = (long)Math.Round(window * BufferShare);
        var used = items.Where(item => !item.Deferred).Sum(item => item.Tokens);
        return new(window, items, buffer, Math.Max(0, window - used - buffer));
    }

    /// <summary>
    /// Replaces older turns with one short summary: what was asked, what came back and which files exist.
    /// Nothing is sent to a model; the summary is built from the saved turns, so compaction is instant and cannot fail.
    /// </summary>
    public static string Summarize(IEnumerable<Session> turns, int maxChars = 6000)
    {
        var lines = new List<string>();
        foreach (var turn in turns)
        {
            var asked = Clip(turn.Request, 240);
            var result = Clip(turn.Outcome?.Reason is { Length: > 0 } reason ? reason : turn.Outcome?.Headline ?? "", 420);
            var files = turn.Artifacts.Where(item => item.Kind == ArtifactKind.File).Select(item => item.Path).Distinct().Take(8).ToList();
            lines.Add($"- Asked: {asked}\n  Result ({SessionStatusText.Label(turn.Status)}): {result}" + (files.Count > 0 ? "\n  Files: " + string.Join(", ", files) : ""));
        }
        // A summary keeps the earliest asks and the latest state. Keeping only the tail, as this did, drops what the work was for;
        // keeping only the start would drop where it stands now.
        return PromptClip.HeadAndTail(string.Join("\n", lines), maxChars);
    }

    private static string Clip(string text, int max)
    {
        var flat = System.Text.RegularExpressions.Regex.Replace(text.Trim(), @"\s+", " ");
        return flat.Length <= max ? flat : flat[..max] + "…";
    }
}
