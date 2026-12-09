using System.Security.Cryptography;
using System.Text.Json;

namespace Trex.Core.Skills;

/// <summary>
/// GitHub Spec Kit, vendored unmodified into this build so it installs offline. The package's own manifest (package.json beside
/// the files) carries the pins: every file's path, size and SHA-256. Only that exact package may use the embedded bytes, so a
/// catalogue entry that differs in one hash takes the verified download path instead of installing content nobody reviewed.
/// </summary>
public static class SpecKitPackage
{
    public const string Id = "spec-driven-development";
    private const string Root = "Trex.Core.Skills.Reviewed.spec-kit.";
    private static SkillManifest? _manifest;

    public static IReadOnlyList<SkillManifest> Catalog() => [Manifest()];

    private static SkillManifest Manifest() => _manifest ??= Read();

    private static SkillManifest Read()
    {
        using var stream = typeof(SpecKitPackage).Assembly.GetManifestResourceStream(Root + "package.json")
            ?? throw new SkillException("The bundled Spec Kit package is missing from this build.");
        return JsonSerializer.Deserialize<SkillManifest>(stream, Json.Options)
            ?? throw new SkillException("The bundled Spec Kit package manifest could not be read.");
    }

    /// <summary>True only for this exact reviewed package: the same id, repository, commit, base path and the same pins.</summary>
    public static bool IsBundled(SkillManifest manifest)
    {
        if (manifest.Id != Id) return false;
        try { Check(manifest); return true; }
        catch (SkillException) { return false; }
    }

    /// <summary>Embedded bytes for one path of the reviewed package, or null when the manifest is not that package.</summary>
    public static byte[]? Payload(SkillManifest manifest, string path)
    {
        if (manifest.Id != Id) return null;
        var expected = Check(manifest);
        var file = expected.Files.FirstOrDefault(item => item.Path == path);
        var extra = expected.ExtraFiles.FirstOrDefault(item => item.To == path);
        if (file is null && extra is null) return null;
        var size = file is not null ? file.Size : extra!.Size;
        var hash = file is not null ? file.Sha256 : extra!.Sha256;
        using var stream = typeof(SpecKitPackage).Assembly.GetManifestResourceStream(Root + path.Replace('/', '.'))
            ?? throw new SkillException($"The bundled Spec Kit package is missing {path}.");
        using var buffer = new MemoryStream();
        stream.CopyTo(buffer);
        var bytes = buffer.ToArray();
        if (bytes.Length != size || !Convert.ToHexString(SHA256.HashData(bytes)).Equals(hash, StringComparison.OrdinalIgnoreCase))
            throw new SkillException($"The bundled Spec Kit package failed its content check at {path}.");
        return bytes;
    }

    private static SkillSource Check(SkillManifest manifest)
    {
        var known = Manifest().Source ?? throw new SkillException("The bundled Spec Kit package has no pinned source.");
        var source = manifest.Source;
        if (manifest.Kind != SkillKind.Instructions || source is null
            || source.Repository != known.Repository || source.Commit != known.Commit || source.BasePath != known.BasePath
            || source.Files.Count != known.Files.Count || source.ExtraFiles.Count != known.ExtraFiles.Count
            || known.Files.Any(item => source.Files.Count(candidate => candidate.Path == item.Path && candidate.Sha256 == item.Sha256 && candidate.Size == item.Size) != 1)
            || known.ExtraFiles.Any(item => source.ExtraFiles.Count(candidate => candidate.From == item.From && candidate.To == item.To && candidate.Sha256 == item.Sha256 && candidate.Size == item.Size) != 1))
            throw new SkillException("The Spec Kit package does not match the reviewed GitHub source.");
        return source;
    }
}
