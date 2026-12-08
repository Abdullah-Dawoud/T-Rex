using Trex.Core.Platform;

namespace Trex.Core.Connections;

/// <summary>
/// What T-Rex downloads when it installs a runtime, and how it checks it. Node.js is pinned here: the exact release and the SHA-256 of every
/// archive T-Rex may download, copied from that release's own SHASUMS256.txt on nodejs.org. The pin decides the version, so a change on the
/// site cannot swap the archive under a hash that was reviewed. uv has no pinned release yet: its archive is checked against the .sha256 file
/// published with that release, and the install stops when that file cannot be read.
/// </summary>
public static class PinnedRuntimes
{
    /// <summary>The Node.js release T-Rex installs. Change this and the hashes below together, from that release's SHASUMS256.txt.</summary>
    public const string NodeVersion = "v24.20.0";

    /// <summary>SHA-256 of each Node.js archive T-Rex may download, per platform and architecture.</summary>
    private static readonly Dictionary<(OsKind Os, string Architecture), string> NodeArchives = new()
    {
        [(OsKind.Linux, "x64")] = "855d581f8a4eb1a8117e3426de25fe02770592febcfb31369aee1ffbfee9e8ec",
        [(OsKind.Linux, "arm64")] = "3515603e2487879a39bc75716f1a2affd027500c64ba50e845cf72cb33219013",
        [(OsKind.MacOS, "x64")] = "9e5b2644cf107befb6aefca676b96d3296bc10138096f022ed378d6233ed81f4",
        [(OsKind.MacOS, "arm64")] = "40e5607e5ecb3db9192723776da2d75d966260fc74a7a9e731c1bd67dda96bc8",
        [(OsKind.Windows, "x64")] = "6cac9ffbca8f6a47091e4b5c772e0606049c3871cb67d900c0cedde630e545ba",
        [(OsKind.Windows, "arm64")] = "31c6799744de8a54601643098040c68c3697e56c94e407d61d0e5fa5f34191d7",
    };

    /// <summary>The platforms T-Rex can install Node.js on with a hash it already has.</summary>
    public static IReadOnlyCollection<(OsKind Os, string Architecture)> NodePlatforms => NodeArchives.Keys;

    /// <summary>The pinned Node.js archive for this computer: where it comes from, its SHA-256, and the folder inside it.</summary>
    public static (Uri Url, string Sha256, string Top) Node(OsKind os, string architecture)
    {
        if (!NodeArchives.TryGetValue((os, architecture), out var sha))
            throw new InstallFailedException($"T-Rex has no verified Node.js for {os} on {architecture}. Install Node.js yourself from https://nodejs.org/ and it will be used as it is, or run T-Rex on a computer this version can check.");
        var (name, extension) = os switch
        {
            OsKind.Windows => ("win", "zip"),
            OsKind.MacOS => ("darwin", "tar.gz"),
            _ => ("linux", "tar.gz"),
        };
        var file = $"node-{NodeVersion}-{name}-{architecture}";
        return (new Uri($"https://nodejs.org/dist/{NodeVersion}/{file}.{extension}"), sha, file);
    }

    /// <summary>
    /// The SHA-256 from a release's published .sha256 file. Text that is not a hash refuses the install: continuing without a check is the one
    /// thing this method exists to prevent.
    /// </summary>
    public static string PublishedHash(string text, string file)
    {
        var sha = text.Split(' ', '\t', '\r', '\n')[0].Trim();
        if (sha.Length != 64 || !sha.All(Uri.IsHexDigit))
            throw new InstallFailedException($"{file}'s published checksum could not be read, so T-Rex stopped before installing it. Try again, or install it yourself from its official download page.");
        return sha;
    }
}
