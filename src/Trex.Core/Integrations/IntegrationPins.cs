using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Trex.Core.Integrations;

/// <summary>
/// Exact pins for everything T-Rex installs from its catalog: hashed pip requirements, npm lock files, winget versions and skill commits.
/// The pin files ship inside T-Rex (Integrations\Pins). Nothing is installed by bare name or from a moving branch.
/// </summary>
public static partial class IntegrationPins
{
    [GeneratedRegex("^[0-9a-f]{40}$")]
    private static partial Regex CommitSha();

    [GeneratedRegex(@"^\d+(\.\d+)*$")]
    private static partial Regex ExactNpmVersion();

    /// <summary>Text of a pin file shipped with T-Rex, with line endings normalised.</summary>
    public static string Text(string name)
    {
        using var stream = typeof(IntegrationPins).Assembly.GetManifestResourceStream("Trex.Core.Integrations.Pins." + name)
            ?? throw new InvalidOperationException("Pin file missing from this build: " + name);
        using var reader = new StreamReader(stream, Encoding.UTF8);
        return Normalize(reader.ReadToEnd());
    }

    public static string Normalize(string text) => text.Replace("\r\n", "\n");

    /// <summary>One pip requirement: name (normalised), the version or link, and the SHA-256 hashes pip may accept.</summary>
    public sealed record PipRequirement(string Name, string Spec, IReadOnlySet<string> Hashes);

    public static string NormalizeName(string name) => Regex.Replace(name.Trim().ToLowerInvariant(), "[-_.]+", "-");

    /// <summary>Requirements of a hashed requirements file, continuation lines joined and comments removed.</summary>
    public static IReadOnlyList<PipRequirement> PipRequirements(string text)
    {
        var list = new List<PipRequirement>();
        var joined = Normalize(text).Replace("\\\n", " ");
        foreach (var raw in joined.Split('\n'))
        {
            var line = raw.Trim();
            if (line.Length == 0 || line.StartsWith('#')) continue;
            var hashes = Regex.Matches(line, @"--hash=sha256:([0-9a-fA-F]{64})").Select(match => match.Groups[1].Value.ToLowerInvariant()).ToHashSet();
            var spec = Regex.Replace(line, @"\s*--hash=\S+", "").Trim();
            var marker = spec.IndexOf(';');
            var requirement = (marker >= 0 ? spec[..marker] : spec).Trim();
            var name = Regex.Match(requirement, @"^[A-Za-z0-9][A-Za-z0-9._-]*").Value;
            list.Add(new(NormalizeName(name), requirement, hashes));
        }
        return list;
    }

    /// <summary>Why an entry is not safely pinned, or null when every install step is pinned to exact content.</summary>
    public static string? Problem(IntegrationEntry entry)
    {
        if (entry.Install != IntegrationInstall.Command || !entry.Managed) return null;
        if (entry.PipPackage.Length > 0)
        {
            var requirements = PipRequirements(entry.PipRequirements);
            if (requirements.Count == 0) return entry.Name + " has no hashed requirements file.";
            foreach (var requirement in requirements)
            {
                if (requirement.Hashes.Count == 0) return "The requirement " + requirement.Spec + " has no SHA-256 hash.";
                if (!requirement.Spec.Contains("==", StringComparison.Ordinal) && !requirement.Spec.Contains(" @ ", StringComparison.Ordinal))
                    return "The requirement " + requirement.Spec + " is not pinned to an exact version.";
            }
            if (!requirements.Any(item => item.Name == NormalizeName(entry.PipPackage))) return entry.PipPackage + " is not in its own requirements file.";
            return null;
        }
        if (entry.NpmPackages.Count > 0) return NpmProblem(entry);
        if (entry.WingetId.Length > 0) return entry.WingetVersion.Length > 0 ? null : entry.Name + " has no exact winget version.";
        if (entry.SkillFolders.Count > 0) return CommitSha().IsMatch(entry.SkillRef) ? null : entry.Name + " is not pinned to a full commit hash.";
        return null;
    }

    private static string? NpmProblem(IntegrationEntry entry)
    {
        if (entry.NpmManifest.Length == 0 || entry.NpmLock.Length == 0) return entry.Name + " has no package.json and package-lock.json.";
        try
        {
            using var manifest = JsonDocument.Parse(entry.NpmManifest);
            if (!manifest.RootElement.TryGetProperty("dependencies", out var dependencies)) return "package.json lists no dependencies.";
            foreach (var dependency in dependencies.EnumerateObject())
                if (!ExactNpmVersion().IsMatch(dependency.Value.GetString() ?? "")) return dependency.Name + " is not pinned to an exact version.";
            foreach (var name in entry.NpmPackages)
                if (!dependencies.TryGetProperty(name, out _)) return name + " is not in package.json.";
            var packages = NpmLockPackages(entry.NpmLock);
            if (packages.Count == 0) return "package-lock.json lists no packages.";
            foreach (var (path, package) in packages)
            {
                if (package.Integrity.Length == 0) return path + " has no integrity hash in package-lock.json.";
                // npm checks integrity for registry downloads. It does not for file:, git or other links, so only the public registry is accepted.
                if (!package.Resolved.StartsWith(NpmRegistry, StringComparison.Ordinal)) return path + " does not come from the npm registry.";
            }
            return null;
        }
        catch (JsonException ex) { return "The npm pin files are not valid JSON: " + ex.Message; }
    }

    public const string NpmRegistry = "https://registry.npmjs.org/";

    public sealed record NpmLockPackage(string Version, string Integrity, string Resolved);

    /// <summary>The installed packages of a lock file ("node_modules/..." entries), without links.</summary>
    public static IReadOnlyDictionary<string, NpmLockPackage> NpmLockPackages(string json)
    {
        var result = new Dictionary<string, NpmLockPackage>(StringComparer.Ordinal);
        using var lockFile = JsonDocument.Parse(json);
        if (!lockFile.RootElement.TryGetProperty("packages", out var packages)) return result;
        foreach (var package in packages.EnumerateObject())
        {
            if (!package.Name.StartsWith("node_modules/", StringComparison.Ordinal)) continue;
            if (package.Value.TryGetProperty("link", out var link) && link.ValueKind == JsonValueKind.True) continue;
            string Read(string key) => package.Value.TryGetProperty(key, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString()! : "";
            result[package.Name] = new(Read("version"), Read("integrity"), Read("resolved"));
        }
        return result;
    }

    /// <summary>
    /// The content identity of an entry: exactly what its installer may download. For pip and npm this covers the per-file hashes in the
    /// requirements and lock files, so a changed download changes the hash; for winget the exact version; for skills the commit.
    /// </summary>
    public static string DefinitionHash(IntegrationEntry entry) => Hash(Definition(entry, entry.PipRequirements, entry.NpmManifest, entry.NpmLock));

    /// <summary>The same identity, computed from pin files as they were found on disk after the installer used them.</summary>
    public static string DefinitionHash(IntegrationEntry entry, string pipRequirements, string npmManifest, string npmLock) =>
        Hash(Definition(entry, pipRequirements, npmManifest, npmLock));

    private static string Definition(IntegrationEntry entry, string pip, string manifest, string npmLock)
    {
        var text = new StringBuilder().Append(entry.Id).Append('\n').Append(entry.Name).Append('\n');
        if (entry.PipPackage.Length > 0) text.Append("pip\n").Append(Normalize(pip));
        else if (entry.NpmPackages.Count > 0) text.Append("npm\n").Append(Normalize(manifest)).Append('\n').Append(Normalize(npmLock));
        else if (entry.WingetId.Length > 0) text.Append("winget\n").Append(entry.WingetId).Append('\n').Append(entry.WingetVersion);
        else if (entry.SkillFolders.Count > 0) text.Append("skills\n").Append(entry.Repository).Append('\n').Append(entry.SkillRef).Append('\n').AppendJoin('\n', entry.SkillFolders);
        else text.Append(entry.InstallCommandText);
        return text.ToString();
    }

    public static string Hash(string text) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text))).ToLowerInvariant();

    /// <summary>The pin shown in the install dialog and saved in the install record.</summary>
    public static string Pin(IntegrationEntry entry) =>
        entry.PipPackage.Length > 0 ? entry.PipPackage + "==" + entry.PipVersion
        : entry.NpmPackages.Count > 0 ? string.Join(", ", ManifestVersions(entry.NpmManifest))
        : entry.WingetId.Length > 0 ? entry.WingetId + " " + entry.WingetVersion
        : entry.SkillFolders.Count > 0 ? entry.SkillRef
        : "catalog";

    private static IEnumerable<string> ManifestVersions(string manifest)
    {
        if (manifest.Length == 0) yield break;
        using var document = JsonDocument.Parse(manifest);
        if (!document.RootElement.TryGetProperty("dependencies", out var dependencies)) yield break;
        foreach (var dependency in dependencies.EnumerateObject()) yield return dependency.Name + "@" + dependency.Value.GetString();
    }
}
