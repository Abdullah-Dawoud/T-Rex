using System.Security.Cryptography;

namespace Trex.Core.Connections;

/// <summary>One installed core program: the exact executable T-Rex installed and its SHA-256 at install time.</summary>
public sealed record CoreProgram(string Id, string ExecutablePath, string Sha256);

/// <summary>
/// The two core system programs: the Skill Security Scanner and Graphify. A program counts as core only when its
/// executable path is the one T-Rex installed and the file still has the SHA-256 recorded at install. A name never counts.
/// </summary>
public static class CorePrograms
{
    public static readonly IReadOnlyList<string> Ids = [Skills.CiscoSkillScanner.Id, GraphifyExtension.Id];

    public static string HashFile(string path)
    {
        try
        {
            using var stream = File.OpenRead(path);
            return Convert.ToHexString(SHA256.HashData(stream));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return ""; }
    }

    /// <summary>True only when <paramref name="executablePath"/> is the installed core executable and its current hash matches.</summary>
    public static bool Verify(string? executablePath, IEnumerable<CoreProgram> installed)
    {
        if (string.IsNullOrWhiteSpace(executablePath) || !Path.IsPathFullyQualified(executablePath)) return false;
        var full = Path.GetFullPath(executablePath);
        var comparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        var match = installed.FirstOrDefault(program => string.Equals(Path.GetFullPath(program.ExecutablePath), full, comparison));
        return match is not null && match.Sha256.Length == 64 && string.Equals(HashFile(full), match.Sha256, StringComparison.OrdinalIgnoreCase);
    }
}
