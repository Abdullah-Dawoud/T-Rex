using System.Security.Cryptography;

namespace Trex.Core.Skills;

/// <summary>Unmodified, reviewed third-party instruction packages, retained for verified offline installation.</summary>
public static class ReviewedSkillPackages
{
    public const string CavemanId = "caveman-hve";
    private const string Commit = "854593cab3f35b3c57035c88794b705b4b64e6a0";

    public static IReadOnlyList<SkillManifest> Catalog() =>
    [
        new()
        {
            Id = CavemanId, Name = "Caveman · General response style (Microsoft HVE)", Kind = SkillKind.Instructions,
            Guidance = "Microsoft HVE's version of the compressed answer style: shorter answers in lite, full, ultra, wenyan or off modes, chosen in the conversation. A good fit when a long technical exchange is being read on a small screen or the output tokens matter. A poor fit for a document, a report or a message someone outside the conversation will read.",
            Description = "General-purpose concise answers with lite, full, ultra, wenyan and off modes. Microsoft HVE's original specification, based on Julius Brussee's Caveman concept; this is a separate package, not a coding-only or ultra-only variant.",
            Author = "Microsoft / hve-core", Version = Commit[..7], License = "MIT", Trust = SkillTrust.Curated,
            Homepage = $"https://github.com/microsoft/hve-core/tree/{Commit}/.github/skills/experimental/caveman",
            Categories = ["Productivity", "Efficiency"], Capabilities = ["response_style"],
            Aliases = ["caveman", "general caveman", "short answers", "concise responses", "hve"],
            Modes = ["lite", "full", "ultra", "wenyan", "off"], InvocationCommand = "/caveman", ExplicitInvocationOnly = true,
            LastUpdated = "2026-10-28", Tags = ["reviewed", "general-purpose", "offline", "experimental"],
            CompatibilityNote = "Delivering these instructions needs an AI that supports skills. Choose that AI explicitly, or begin a message with /caveman and a mode. The package's source turns off automatic model invocation. Choosing the skill does not make the model follow it; the state lives in the conversation, not in T-Rex. Off ends the style; it does not uninstall the package.",
            RiskNote = "Reviewed 2026-10-29: instructions and MIT license only; no scripts, tools, accounts or executable permissions. The Microsoft HVE source differs from the Julius Brussee package and from local copies.",
            ReleaseNotes = $"Unmodified Microsoft HVE experimental Caveman specification pinned to {Commit}. Original attribution and MIT license included. Installation requires explicit review; bundled availability never installs it automatically.",
            Source = new()
            {
                Repository = "microsoft/hve-core", Commit = Commit, BasePath = ".github/skills/experimental/caveman",
                Files =
                [
                    new() { Path = "SKILL.md", Sha256 = "5f1026bb171b3b557969a0293b5f0b09af1bad6f4db7a7c4123e2eed47660cf2", Size = 5558 },
                ],
                ExtraFiles = [new() { From = "LICENSE", To = "LICENSE", Sha256 = "c7eb8fb4cf893534af823d4aa0fe6fa83a961320375772915fd9b6a21d890d87", Size = 1097 }],
            },
        },
    ];

    /// <summary>
    /// Core Hermes Agent skills shipped inside T-Rex so they install offline. The embedded bytes are used only when they
    /// match the SHA-256 and size the catalog entry pins; any other manifest falls back to the verified download.
    /// </summary>
    private static byte[]? HermesPayload(SkillManifest manifest, string path)
    {
        if (manifest.Kind != SkillKind.Instructions || manifest.Source is not { Repository: "NousResearch/hermes-agent" } source) return null;
        if (manifest.Id is not ("grounded-citations" or "spike")) return null;
        var pinned = source.Files.FirstOrDefault(file => file.Path == path) is { } file ? (file.Sha256, file.Size, $"{manifest.Id}.{path.Replace('/', '.')}")
            : source.ExtraFiles.FirstOrDefault(extra => extra.To == path && extra.From == "LICENSE") is { } extra ? (extra.Sha256, extra.Size, "LICENSE")
            : default((string Sha256, long Size, string Name)?);
        if (pinned is not { } expected) return null;
        using var stream = typeof(ReviewedSkillPackages).Assembly.GetManifestResourceStream("Trex.Core.Skills.Reviewed.hermes." + expected.Name);
        if (stream is null) return null;
        using var buffer = new MemoryStream();
        stream.CopyTo(buffer);
        var bytes = buffer.ToArray();
        return bytes.Length == expected.Size && Convert.ToHexString(SHA256.HashData(bytes)).Equals(expected.Sha256, StringComparison.OrdinalIgnoreCase) ? bytes : null;
    }

    /// <summary>Only this exact reviewed package can use the embedded bytes. No id-only substitution.</summary>
    public static byte[]? Payload(SkillManifest manifest, string path)
    {
        if (manifest.Id != CavemanId) return HermesPayload(manifest, path);
        var known = Catalog()[0];
        var source = manifest.Source;
        var expected = known.Source!;
        if (manifest.Kind != SkillKind.Instructions || source is null || source.Repository != expected.Repository
            || source.Commit != expected.Commit || source.BasePath != expected.BasePath || source.ExtraFiles.Count != 1
            || source.ExtraFiles[0].From != "LICENSE" || source.ExtraFiles[0].To != "LICENSE"
            || source.ExtraFiles[0].Sha256 != expected.ExtraFiles[0].Sha256 || source.ExtraFiles[0].Size != expected.ExtraFiles[0].Size
            || source.Files.Count != expected.Files.Count || expected.Files.Any(item => source.Files.Count(candidate =>
                candidate.Path == item.Path && candidate.Sha256 == item.Sha256 && candidate.Size == item.Size) != 1)
            || path is not ("SKILL.md" or "LICENSE"))
            throw new SkillException("The Caveman package does not match the reviewed Microsoft HVE source.");
        using var stream = typeof(ReviewedSkillPackages).Assembly.GetManifestResourceStream("Trex.Core.Skills.Reviewed.caveman-hve." + path)
            ?? throw new SkillException("The reviewed Caveman package is missing from this build.");
        using var buffer = new MemoryStream();
        stream.CopyTo(buffer);
        var bytes = buffer.ToArray();
        var size = path == "LICENSE" ? expected.ExtraFiles[0].Size : expected.Files[0].Size;
        var hash = path == "LICENSE" ? expected.ExtraFiles[0].Sha256 : expected.Files[0].Sha256;
        if (bytes.Length != size || !Convert.ToHexString(SHA256.HashData(bytes)).Equals(hash, StringComparison.OrdinalIgnoreCase))
            throw new SkillException("The reviewed Caveman package failed its content check.");
        return bytes;
    }
}
