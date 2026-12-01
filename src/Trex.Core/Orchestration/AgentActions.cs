using System.Text.Json;
using System.Text.RegularExpressions;

namespace Trex.Core.Orchestration;

/// <summary>What an action button in an agent reply does. Closed set: an agent can never define a new kind.</summary>
public enum AgentActionKind { OpenUrl, InstallTool, OpenPage }

/// <summary>One button an agent placed in its reply. Already validated; the click still asks or runs through the normal install flow.</summary>
public sealed record AgentAction(AgentActionKind Kind, string Label, string Target, string Detail);

/// <summary>
/// Agents add buttons to a reply with a fenced block:
/// <code>
/// ```trex-action
/// {"kind":"open_url","label":"Open YouTube","target":"https://www.youtube.com/","detail":"Upload the exported video"}
/// ```
/// </code>
/// The block may hold one object or an array. T-Rex removes the block from the text and shows native buttons.
/// Only three kinds exist: open an https page, install a catalog tool or skill by id, or open a T-Rex page.
/// Nothing in a block runs a command; anything invalid is dropped.
/// </summary>
public static partial class AgentActions
{
    public const int MaximumPerReply = 4;

    /// <summary>The one line agents are told about the format. Kept short on purpose.</summary>
    public const string Protocol = "\nTo offer the user a one-click step (open a web page, install a missing tool or skill, open a T-Rex page), add a fenced block ```trex-action {\"kind\":\"open_url|install_tool|open_page\",\"label\":\"Short button text\",\"target\":\"https URL, catalog id or page id\"}``` instead of telling the user to run commands.\n";

    /// <summary>T-Rex pages an action may open.</summary>
    public static readonly IReadOnlySet<string> Pages = new HashSet<string>(StringComparer.Ordinal)
        { "home", "projects", "agents", "memory", "connections", "sessions", "settings", "downloads", "skills", "teams" };

    [GeneratedRegex(@"```trex-action[ \t]*\r?\n(?<body>.*?)\r?\n[ \t]*```", RegexOptions.Singleline, matchTimeoutMilliseconds: 200)]
    private static partial Regex Block();

    [GeneratedRegex(@"^[a-z0-9][a-z0-9._-]{1,79}$", RegexOptions.CultureInvariant, matchTimeoutMilliseconds: 100)]
    private static partial Regex CatalogId();

    /// <summary>Removes every action block from <paramref name="text"/> and returns the valid actions it held.</summary>
    public static (string Text, IReadOnlyList<AgentAction> Actions) Extract(string? text)
    {
        if (string.IsNullOrEmpty(text) || !text.Contains("```trex-action", StringComparison.Ordinal)) return (text ?? "", []);
        var actions = new List<AgentAction>();
        string clean;
        try
        {
            clean = Block().Replace(text, match =>
            {
                foreach (var action in Parse(match.Groups["body"].Value))
                    if (actions.Count < MaximumPerReply && !actions.Any(existing => existing.Kind == action.Kind && existing.Target == action.Target))
                        actions.Add(action);
                return "";
            });
        }
        catch (RegexMatchTimeoutException) { return (text, []); }
        return (Regex.Replace(clean, @"\n{3,}", "\n\n", RegexOptions.None, TimeSpan.FromMilliseconds(100)).Trim(), actions);
    }

    private static IEnumerable<AgentAction> Parse(string json)
    {
        JsonDocument document;
        try { document = JsonDocument.Parse(json, new JsonDocumentOptions { MaxDepth = 4 }); }
        catch (JsonException) { yield break; }
        using (document)
        {
            var root = document.RootElement;
            var items = root.ValueKind == JsonValueKind.Array ? root.EnumerateArray().Take(MaximumPerReply).ToArray()
                : root.ValueKind == JsonValueKind.Object ? [root] : [];
            foreach (var item in items)
                if (Validate(item) is { } action) yield return action;
        }
    }

    private static AgentAction? Validate(JsonElement item)
    {
        if (item.ValueKind != JsonValueKind.Object) return null;
        static string Text(JsonElement item, string name) =>
            item.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? (value.GetString() ?? "").Trim() : "";
        var label = Flat(Text(item, "label"), 60);
        var target = Text(item, "target");
        var detail = Flat(Text(item, "detail"), 200);
        if (label.Length == 0 || target.Length is 0 or > 2048) return null;
        return Text(item, "kind").ToLowerInvariant() switch
        {
            "open_url" when Uri.TryCreate(target, UriKind.Absolute, out var uri) && uri.Scheme == Uri.UriSchemeHttps
                && uri.UserInfo.Length == 0 && !uri.IsLoopback && uri.Host.Contains('.') && !NamesOtherDomain(label + " " + detail, uri.Host)
                => new(AgentActionKind.OpenUrl, label, uri.AbsoluteUri, detail),
            "install_tool" when CatalogId().IsMatch(target) => new(AgentActionKind.InstallTool, label, target, detail),
            "open_page" when Pages.Contains(target) => new(AgentActionKind.OpenPage, label, target, detail),
            _ => null,
        };
    }

    [GeneratedRegex(@"(?<![\w@.-])(?:[a-z0-9](?:[a-z0-9-]*[a-z0-9])?\.)+[a-z]{2,24}(?![\w-])", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, matchTimeoutMilliseconds: 100)]
    private static partial Regex DomainName();

    /// <summary>
    /// True when the button text names a web domain that is not the target's host (or a parent of it). A label such as "Open google.com"
    /// on a link to another site is a spoof, so the action is dropped.
    /// </summary>
    public static bool NamesOtherDomain(string text, string host)
    {
        try
        {
            foreach (Match match in DomainName().Matches(text))
            {
                var named = match.Value.TrimEnd('.').ToLowerInvariant();
                if (named.StartsWith("www.", StringComparison.Ordinal)) named = named[4..];
                var actual = host.ToLowerInvariant();
                if (actual == named || actual.EndsWith("." + named, StringComparison.Ordinal) || named.EndsWith("." + actual, StringComparison.Ordinal)) continue;
                return true;
            }
            return false;
        }
        catch (RegexMatchTimeoutException) { return true; }
    }

    /// <summary>One line of plain text: no control characters or line breaks, bounded length.</summary>
    private static string Flat(string value, int length)
    {
        var flat = new string(value.Select(ch => char.IsControl(ch) ? ' ' : ch).ToArray()).Trim();
        return flat.Length <= length ? flat : flat[..length].TrimEnd() + "…";
    }
}
