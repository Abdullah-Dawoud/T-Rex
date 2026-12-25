namespace Trex.Core.Skills;

/// <summary>One text of a skill, and the names of the skill's other files so the agent can ask for exactly the one it needs.</summary>
public sealed record SkillReading(string Text, bool Cut, string Folder, IReadOnlyList<string> Files);

/// <summary>Reads a skill for an agent in the middle of its work: the main instructions first, another file only when it is asked for.</summary>
public static class SkillReader
{
    /// <summary>About ten thousand tokens. Longer instructions are cut and say so; the agent reads on in the file itself.</summary>
    public const int Limit = 40_000;

    public static SkillReading Read(string folder, string file)
    {
        var root = Path.GetFullPath(folder) + Path.DirectorySeparatorChar;
        var path = Path.GetFullPath(Path.Combine(root, file.Length > 0 ? file : "SKILL.md"));
        if (!path.StartsWith(root, OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal)) throw new UnauthorizedAccessException("Only the skill's own files can be read.");
        if (!File.Exists(path)) throw new FileNotFoundException("The skill has no file named " + (file.Length > 0 ? file : "SKILL.md") + ".");
        var text = File.ReadAllText(path);
        if (text.Contains('\0')) throw new InvalidOperationException("That file is not text.");
        var others = file.Length > 0 ? [] : Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories)
            .Select(item => Path.GetRelativePath(root, item).Replace('\\', '/')).Where(item => item != "SKILL.md" && !item.StartsWith('.')).Order(StringComparer.Ordinal).Take(60).ToList();
        return new(text.Length > Limit ? text[..Limit] : text, text.Length > Limit, root.TrimEnd(Path.DirectorySeparatorChar), others);
    }
}
