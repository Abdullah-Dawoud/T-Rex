using System.Text.RegularExpressions;

namespace Trex.Core.Skills;

/// <summary>
/// The one plain sentence that describes a skill or connected tool to an agent. A skill may carry a long description, a list of trigger
/// phrases and separate guidance; an agent reads one short line, the same wherever the skill is listed, and opens the skill's own file for the rest.
/// </summary>
public static partial class SkillBlurb
{
    public const int Limit = 140;

    /// <summary>Guidance when the skill has it (it is written for the agent that chooses), otherwise the description: its first sentence, cut at a word.</summary>
    public static string One(string? guidance, string? description)
    {
        var text = string.IsNullOrWhiteSpace(guidance) ? description ?? "" : guidance;
        text = Whitespace().Replace(text, " ").Trim().Trim('>', '|', ' ');
        if (text.Length == 0) return "";
        var end = Sentence().Match(text);
        if (end.Success) text = text[..(end.Index + 1)];
        if (text.Length <= Limit) return text;
        var cut = text.LastIndexOf(' ', Limit);
        return text[..(cut > 40 ? cut : Limit)].TrimEnd(',', ';', ':', ' ', '.') + "…";
    }

    [GeneratedRegex(@"\s+")]
    private static partial Regex Whitespace();

    // A full stop that ends a sentence: followed by a space and a capital letter, not an abbreviation or a file name.
    [GeneratedRegex(@"(?<=[a-z0-9\)])\.(?=\s+[A-Z])")]
    private static partial Regex Sentence();
}
