using System.Text.RegularExpressions;

namespace Trex.Core.Agents;

/// <summary>
/// Human labels for models that keep the family and version visible (for example "Sonnet 5.5"
/// or "GPT-5.5") so similar models can be told apart. Labels are display text only: the provider's
/// model ID is never replaced or rewritten.
/// </summary>
public static partial class ModelLabels
{
    [GeneratedRegex(@"\d")]
    private static partial Regex Digit();

    // "claude-sonnet-5-5", "claude-opus-4-1-20250805", "claude-3-5-haiku-20241022"
    [GeneratedRegex(@"^claude-(?:(?<family>opus|sonnet|haiku|fable)-(?<major>\d+)(?:[-.](?<minor>\d{1,2}))?|(?<major>\d+)(?:[-.](?<minor>\d{1,2}))?-(?<family>opus|sonnet|haiku|fable))(?:-\d{8})?(?<suffix>\[1m\])?$", RegexOptions.IgnoreCase)]
    private static partial Regex ClaudeId();

    // "gpt-5.5", "gpt-5.5-codex", "gpt-6-astra"
    [GeneratedRegex(@"^gpt-(?<version>\d+(?:\.\d+)?)(?<rest>(?:-[a-z0-9]+)*)$", RegexOptions.IgnoreCase)]
    private static partial Regex GptId();

    /// <summary>Complete label: the provider's own name when it already carries a version, otherwise a version-bearing form.</summary>
    public static string Complete(string id, string displayName, string description = "")
    {
        var name = displayName.Trim();
        if (name.Length > 0 && Digit().IsMatch(name)) return name;
        if (FromId(id) is { } fromId) return name.Length > 0 && name.Contains('(') ? $"{fromId} {name[name.IndexOf('(')..]}" : fromId;
        if (name.Length > 0 && FromDescription(name, description) is { } described) return described;
        return name.Length > 0 ? name : id;
    }

    public static string Complete(ModelInfo model) => Complete(model.Id, model.DisplayName, model.Description);

    /// <summary>Version-bearing label derived from a well-known provider ID pattern, or null.</summary>
    public static string? FromId(string id)
    {
        if (ClaudeId().Match(id) is { Success: true } claude)
        {
            var family = Capitalize(claude.Groups["family"].Value.ToLowerInvariant());
            var version = claude.Groups["minor"].Success ? $"{claude.Groups["major"].Value}.{claude.Groups["minor"].Value}" : claude.Groups["major"].Value;
            return $"Claude {family} {version}" + (claude.Groups["suffix"].Success ? " (1M context)" : "");
        }
        if (GptId().Match(id) is { Success: true } gpt)
        {
            var rest = gpt.Groups["rest"].Value.Split('-', StringSplitOptions.RemoveEmptyEntries).Select(Capitalize);
            return string.Join(' ', new[] { "GPT-" + gpt.Groups["version"].Value }.Concat(rest));
        }
        return null;
    }

    /// <summary>
    /// Alias catalogs (Claude Code: value "sonnet", displayName "Sonnet") put the exact version in the
    /// description ("Sonnet 5.5 · Best for everyday tasks"). Use that version when the family matches.
    /// </summary>
    private static string? FromDescription(string name, string description)
    {
        var family = Regex.Match(name, @"\b(Opus|Sonnet|Haiku|Fable)\b", RegexOptions.IgnoreCase, TimeSpan.FromMilliseconds(100));
        var search = family.Success ? Regex.Escape(family.Value) : "Opus|Sonnet|Haiku|Fable";
        var match = Regex.Match(description, $@"\b(?<label>(?:{search})\s+\d+(?:\.\d+)?)\b", RegexOptions.IgnoreCase, TimeSpan.FromMilliseconds(100));
        if (!match.Success) return null;
        var label = match.Groups["label"].Value;
        label = char.ToUpperInvariant(label[0]) + label[1..];
        // A family alias becomes its versioned name ("Sonnet" -> "Sonnet 5.5"); any other alias keeps its own
        // name next to the version it currently resolves to ("Default (recommended) · Opus 5.5").
        return family.Success && name.Equals(family.Value, StringComparison.OrdinalIgnoreCase) ? label : $"{name} · {label}";
    }

    private static string Capitalize(string value) => value.Length == 0 ? value : char.ToUpperInvariant(value[0]) + value[1..];
}
