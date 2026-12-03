namespace Trex.Core.Updates;

/// <summary>
/// Release package names, from one table per runtime id. The exact current name ("trex-&lt;version&gt;-&lt;rid&gt;") is preferred; earlier
/// and alternative spellings are accepted as fallbacks, compared without regard to case.
/// </summary>
public static class ReleaseRuntimes
{
    /// <param name="Friendly">Shown to the user.</param>
    /// <param name="Systems">Spellings of the operating system part ("win" also as "windows").</param>
    /// <param name="Architectures">Spellings of the processor part ("x64" also as "amd64").</param>
    public sealed record Runtime(string Id, string Friendly, string Extension, string[] Systems, string[] Architectures);

    public static IReadOnlyList<Runtime> Table { get; } =
    [
        new("win-x64", "64-bit Windows", "zip", ["win", "windows"], ["x64", "amd64"]),
        new("win-arm64", "Windows on ARM", "zip", ["win", "windows"], ["arm64"]),
        new("osx-arm64", "macOS on Apple silicon", "zip", ["osx"], ["arm64"]),
        new("osx-x64", "macOS on Intel", "zip", ["osx"], ["x64", "amd64"]),
        new("linux-x64", "64-bit Linux", "tar.gz", ["linux"], ["x64", "amd64"]),
        new("linux-arm64", "Linux on ARM", "tar.gz", ["linux"], ["arm64"]),
    ];

    /// <summary>Package name prefixes: the current one first, then the earlier product name (AGEX) and the display spelling.</summary>
    public static IReadOnlyList<string> Prefixes { get; } = ["trex", .. TrexInfo.LegacyNames.AssetPrefixes, "t-rex"];

    public static Runtime? Find(string runtimeId) => Table.FirstOrDefault(item => item.Id.Equals(runtimeId, StringComparison.OrdinalIgnoreCase));

    public static string Extension(string runtimeId) => Find(runtimeId)?.Extension ?? (runtimeId.StartsWith("linux", StringComparison.OrdinalIgnoreCase) ? "tar.gz" : "zip");

    public static string FriendlyName(string runtimeId) => Find(runtimeId)?.Friendly ?? "this computer";

    /// <summary>
    /// Every accepted package name for a version and runtime id, in order of preference. Unversioned names ("T-Rex-win-x64.zip") are
    /// accepted last because the release tag already fixes the version; they must have the same archive format as the versioned package.
    /// </summary>
    public static IReadOnlyList<string> CandidateNames(string version, string runtimeId)
    {
        var runtime = Find(runtimeId);
        if (runtime is null) return [$"trex-{version}-{runtimeId}.{Extension(runtimeId)}"];
        var names = new List<string> { $"trex-{version}-{runtime.Id}.{runtime.Extension}" };
        var pairs = runtime.Systems.SelectMany(os => runtime.Architectures.Select(arch => $"{os}-{arch}")).ToList();
        foreach (var prefix in Prefixes)
            foreach (var pair in pairs)
                names.Add($"{prefix}-{version}-{pair}.{runtime.Extension}");
        foreach (var prefix in Prefixes)
            foreach (var pair in pairs)
                names.Add($"{prefix}-{pair}.{runtime.Extension}");
        return [.. names.Distinct(StringComparer.OrdinalIgnoreCase)];
    }

    /// <summary>The asset for this runtime: the first candidate name present, compared without regard to case.</summary>
    public static ReleaseAsset? Match(IReadOnlyList<ReleaseAsset> assets, string version, string runtimeId) =>
        CandidateNames(version, runtimeId).Select(name => assets.FirstOrDefault(asset => asset.Name.Equals(name, StringComparison.OrdinalIgnoreCase)))
            .FirstOrDefault(asset => asset is not null);

    /// <summary>The release page for a tag, where every package can be downloaded by hand.</summary>
    public static string ManualDownloadPage(string tag) =>
        tag.Length > 0 ? $"https://github.com/{TrexInfo.Repository}/releases/tag/{Uri.EscapeDataString(tag)}" : $"https://github.com/{TrexInfo.Repository}/releases";
}
