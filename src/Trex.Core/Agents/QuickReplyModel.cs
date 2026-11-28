using System.Text.RegularExpressions;

namespace Trex.Core.Agents;

/// <summary>
/// Picks the fast model of the same agent for a greeting or small talk. A reasoning model (for example "Hydrogen Medium" or a "high effort" variant) spends
/// tens of seconds thinking before it can say hello; a flash, lite or mini model answers in a few seconds. The agent and its provider stay the same.
/// </summary>
public static class QuickReplyModel
{
    // Best first. "flash-low" beats plain "flash", which beats the smaller-family names.
    private static readonly Regex[] Fast =
    [
        new(@"flash[-_ ]?(low|lite|minimal)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(100)),
        new(@"(^|[-_/ .])(flash|lite|mini|haiku|nano|instant|fast|turbo|spark)([-_ .]|$)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(100)),
    ];

    private static readonly Regex Slow = new(@"(high|xhigh|max|think|reason|opus|pro|hydrogen|ultra|deep)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(100));

    /// <summary>True when the model is already a fast one (or the agent default, which T-Rex does not second-guess).</summary>
    public static bool IsFast(string? model) => string.IsNullOrEmpty(model) || Fast.Any(rule => Safe(rule, model)) && !Safe(Slow, model);

    /// <summary>
    /// The model to use for a quick reply, or null to keep the chosen one. Null when the chosen model is already fast, the catalog lists no fast
    /// model, or the catalog is empty. The result is always a model the agent itself lists.
    /// </summary>
    public static string? Pick(IReadOnlyList<ModelInfo> catalog, string? chosen)
    {
        if (catalog.Count == 0 || IsFast(chosen)) return null;
        // Only the same model family of the same provider (gemini to gemini, claude to claude): a quick reply never moves your message to another vendor.
        var current = catalog.FirstOrDefault(model => model.Id == chosen);
        if (current is null) return null;
        var family = Family(current.Id);
        foreach (var rule in Fast)
        {
            var match = catalog.Where(model => model.Id != chosen && Safe(rule, model.Id) && Family(model.Id) == family
                    && string.Equals(model.Provider, current.Provider, StringComparison.OrdinalIgnoreCase) && !Safe(Slow, model.Id.Replace("flash-high", "flash")))
                .OrderBy(model => model.Id, StringComparer.Ordinal).ToList();
            // Prefer the lowest effort variant of the family (the cheapest to think), then the newest-looking id.
            if (match.Count > 0) return match.OrderBy(model => EffortRank(model.Id)).ThenByDescending(model => model.Id, StringComparer.Ordinal).First().Id;
        }
        return null;
    }

    /// <summary>The vendor family of a model id: the leading letters after any route prefix ("opencode/deepseek-v4" and "deepseek-v4-pro" are both "deepseek").</summary>
    internal static string Family(string id)
    {
        var name = id[(id.LastIndexOf('/') + 1)..];
        var length = 0;
        while (length < name.Length && char.IsLetter(name[length])) length++;
        return name[..length].ToLowerInvariant();
    }

    private static int EffortRank(string id) => id.EndsWith("-low", StringComparison.OrdinalIgnoreCase) ? 0
        : id.EndsWith("-minimal", StringComparison.OrdinalIgnoreCase) ? 0
        : id.EndsWith("-medium", StringComparison.OrdinalIgnoreCase) ? 2 : id.EndsWith("-high", StringComparison.OrdinalIgnoreCase) ? 3 : 1;

    private static bool Safe(Regex rule, string value)
    {
        try { return rule.IsMatch(value); }
        catch (RegexMatchTimeoutException) { return false; }
    }
}
