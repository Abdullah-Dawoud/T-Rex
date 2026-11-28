using System.Security.Cryptography;
using System.Text.Json;

namespace Trex.Core.Skills;

public sealed partial class SkillManager
{
    public bool HasRollback(string id) => IdPattern().IsMatch(id)
        && File.Exists(Path.Combine(Root, id + ".previous.json")) && Directory.Exists(Path.Combine(Root, id + ".previous"));

    /// <summary>Restores one verified package and its prior permission choices. No download or executable runs.</summary>
    public InstalledSkill Rollback(string id)
    {
        lock (_lock)
        {
            if (!HasRollback(id)) throw new SkillException("No previous package is available for recovery.");
            var previous = Json.ReadFile<InstalledSkill>(Path.Combine(Root, id + ".previous.json"))
                ?? throw new SkillException("The recovery record is unreadable.");
            if (previous.Id != id || previous.Manifest.Id != id || previous.Manifest.Kind != SkillKind.Instructions)
                throw new SkillException("The recovery record does not match the requested skill.");
            var recovery = Path.Combine(Root, id + ".previous");
            var files = EnumerateSafeFiles(recovery).ToArray();
            if (files.Length != previous.FileHashes.Count) throw new SkillException("The recovery inventory changed.");
            foreach (var file in files)
            {
                var relative = Path.GetRelativePath(recovery, file).Replace('\\', '/');
                if (!previous.FileHashes.TryGetValue(relative, out var expected)
                    || !string.Equals(Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(file))), expected, StringComparison.OrdinalIgnoreCase))
                    throw new SkillException("The previous package failed checksum validation; recovery was not applied.");
            }
            ReadSkillMd(File.ReadAllText(Path.Combine(recovery, "SKILL.md")));
            var staging = Path.Combine(_platform.Paths.Temp, "skill-" + Guid.NewGuid().ToString("N"));
            try
            {
                CopyDirectory(recovery, staging);
                previous.Folder = Promote(staging, id, previous);
                _log?.Write("skill_rollback", new { id, version = previous.Manifest.Version });
                return previous;
            }
            finally { if (Directory.Exists(staging)) Directory.Delete(staging, true); }
        }
    }
}
