using System.Security.Cryptography;

namespace Trex.Core.Skills;

public sealed partial class SkillManager
{
    /// <summary>Rechecks selected packages at the supply boundary, including unrecorded additions and links.</summary>
    public string? IntegrityProblem(InstalledSkill skill)
    {
        if (skill.Manifest.Kind != SkillKind.Instructions) return null;
        try
        {
            if (!IdPattern().IsMatch(skill.Id)) return "Invalid installed skill id.";
            var folder = Path.Combine(Root, skill.Id);
            var files = EnumerateSafeFiles(folder).ToArray();
            if (files.Length != skill.FileHashes.Count || skill.FileHashes.Count == 0) return "Installed file inventory changed.";
            foreach (var file in files)
            {
                var relative = Path.GetRelativePath(folder, file).Replace('\\', '/');
                if (!skill.FileHashes.TryGetValue(relative, out var hash)
                    || !string.Equals(Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(file))), hash, StringComparison.OrdinalIgnoreCase))
                    return "Installed files changed; review and reinstall the skill.";
            }
            ReadSkillMd(File.ReadAllText(Path.Combine(folder, "SKILL.md")));
            return null;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or SkillException)
        { return "Skill integrity validation failed: " + error.GetType().Name; }
    }

    private static IEnumerable<string> EnumerateSafeFiles(string folder)
    {
        var pending = new Stack<DirectoryInfo>();
        pending.Push(new DirectoryInfo(folder));
        long total = 0;
        var count = 0;
        while (pending.TryPop(out var directory))
        {
            if ((directory.Attributes & FileAttributes.ReparsePoint) != 0) throw new SkillException("Links are not allowed in skills.");
            foreach (var entry in directory.EnumerateFileSystemInfos())
            {
                if ((entry.Attributes & FileAttributes.ReparsePoint) != 0) throw new SkillException("Links are not allowed in skills.");
                if (++count > MaxFiles) throw new SkillException("The skill has too many entries.");
                if (entry is DirectoryInfo child) pending.Push(child);
                else if (entry is FileInfo file)
                {
                    total += file.Length;
                    if (file.Length > SafeArchive.MaxEntryBytes || total > MaxTotalBytes) throw new SkillException("The skill exceeds size limits.");
                    yield return file.FullName;
                }
            }
        }
    }
}
