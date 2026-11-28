namespace Trex.Core.Skills;

public sealed record SkillSourceReference(string Publisher, string Url, string Format, string CheckedOn, string Limitation);

/// <summary>Publisher discovery references, not an allowlist or an execution grant.</summary>
public static class SkillSources
{
    public static IReadOnlyList<SkillSourceReference> Reviewed { get; } =
    [
        new("OpenAI", "https://github.com/openai/skills", "Agent Skills / SKILL.md", "2026-10-26",
            "First-party repository. Choose a skill folder and review its individual license, dependencies and provider requirements; repository membership does not prove universal compatibility."),
        new("Anthropic", "https://github.com/anthropics/skills", "Agent Skills / SKILL.md", "2026-10-26",
            "First-party examples and document skills. Some document skills have source-available license terms. Import remains untrusted community content until individually reviewed."),
        new("Agent Skills specification", "https://agentskills.io/specification", "Open format specification", "2026-10-26",
            "T-Rex reads required name/description and plain, quoted, folded or literal scalar values. It rejects YAML tags/aliases for required fields. allowed-tools never changes T-Rex permissions."),
    ];
}
