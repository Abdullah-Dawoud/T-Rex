namespace Trex.Core.Skills;

/// <summary>
/// One formula for a pair of skill numbers, so no screen invents its own: "0 installed · 54 available". The tester read
/// five answers to the same question on five screens (54, 13, none, none, 0) and none of them said which question it was
/// answering. A count with no noun is not a fact a person can use.
/// </summary>
public static class SkillCounts
{
    /// <summary>The pair, from the installed list and the catalogue. An installed skill is not counted again as available.</summary>
    public static (int Installed, int Available) Of(SkillManager skills)
    {
        var installed = skills.Installed();
        var ids = installed.Select(item => item.Id).ToHashSet(StringComparer.OrdinalIgnoreCase);
        return (installed.Count, skills.Catalog().Skills.Count(manifest => !ids.Contains(manifest.Id)));
    }

    /// <summary>The one line: installed first, available second, each with its own word.</summary>
    public static string Line(int installed, int available) => $"{installed} installed · {available} available";

    /// <summary>The same line, counted from the skill manager.</summary>
    public static string Line(SkillManager skills)
    {
        var (installed, available) = Of(skills);
        return Line(installed, available);
    }
}
