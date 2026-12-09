using System.Text.RegularExpressions;
using Trex.Core.Platform;

namespace Trex.Core.Connections;

/// <summary>
/// A reviewed, hash-pinned dependency lock for a Python package T-Rex installs itself (Graphify, the skill scanner). The lock lists the
/// package and every dependency at an exact version with its SHA-256 hashes; it ships inside T-Rex, so the resolved set is the same on every
/// machine and uv refuses any download whose content differs. Only the packages named on a "# source-build-allowed:" line may be built from
/// source; every other one must be a wheel, so no other package's build code runs.
/// </summary>
public sealed partial record ManagedPythonLock(string Name, string Version, string Text, IReadOnlyList<string> Packages, IReadOnlyList<string> SourceBuildAllowed)
{
    /// <summary>The embedded lock for <paramref name="name"/> at <paramref name="version"/>, or null when T-Rex has none.</summary>
    public static ManagedPythonLock? For(string name, string version)
    {
        using var stream = typeof(ManagedPythonLock).Assembly.GetManifestResourceStream($"Trex.Core.Connections.Locks.{name}-{version}.requirements.txt");
        if (stream is null) return null;
        using var reader = new StreamReader(stream);
        return Parse(name, version, reader.ReadToEnd());
    }

    internal static ManagedPythonLock Parse(string name, string version, string text)
    {
        var packages = PackageLine().Matches(text).Select(match => match.Groups[1].Value).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        var allowed = text.Split('\n').Select(line => line.Trim()).Where(line => line.StartsWith("# source-build-allowed:", StringComparison.Ordinal))
            .SelectMany(line => line["# source-build-allowed:".Length..].Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)).ToList();
        if (!packages.Contains(name, StringComparer.OrdinalIgnoreCase)) throw new InvalidOperationException($"The lock for {name} does not list {name}.");
        return new ManagedPythonLock(name, version, text, packages, allowed);
    }

    /// <summary>
    /// The uv pip install arguments after the target interpreter: hashes required, no dependency resolution beyond the lock, and no source
    /// builds except the allowed ones.
    /// </summary>
    public IReadOnlyList<string> InstallArguments(string requirementsFile)
    {
        var arguments = new List<string> { "--require-hashes", "--no-deps", "-r", requirementsFile };
        if (SourceBuildAllowed.Count == 0) arguments.Add("--no-build");
        else
            foreach (var package in Packages.Where(package => !SourceBuildAllowed.Contains(package, StringComparer.OrdinalIgnoreCase)))
                arguments.AddRange(["--only-binary", package]);
        return arguments;
    }

    /// <summary>
    /// The environment for uv: the allowlisted system and profile variables (ChildEnvironments.Default) and the network settings a package
    /// download needs (proxies, certificate bundles, the package index). The user's tokens and other variables are not passed, so build code
    /// never sees them.
    /// </summary>
    /// <summary>
    /// The interpreter every managed Python install asks uv for. One rule for all packages: uv fetches and keeps it under T-Rex's own data root, so
    /// no install depends on the python the machine happens to have. A package that needed a newer Python than the machine's was failing with the
    /// tool's own resolver text and no way for a person to see why.
    /// </summary>
    public const string PythonSpec = ">=3.11,<3.15";

    public static IDictionary<string, string?> InstallEnvironment(IPlatformService platform)
    {
        var environment = ChildEnvironments.Default(platform);
        foreach (var (name, value) in platform.ChildEnvironment())
            if (NetworkSettings.Contains(name)) environment[name] = value;
        return environment;
    }

    private static readonly HashSet<string> NetworkSettings = new(StringComparer.OrdinalIgnoreCase)
    {
        "HTTP_PROXY", "HTTPS_PROXY", "ALL_PROXY", "NO_PROXY", "SSL_CERT_FILE", "SSL_CERT_DIR", "REQUESTS_CA_BUNDLE",
        "UV_NATIVE_TLS", "UV_INDEX_URL", "UV_DEFAULT_INDEX", "UV_EXTRA_INDEX_URL", "UV_INDEX", "PIP_INDEX_URL", "PIP_EXTRA_INDEX_URL",
    };

    [GeneratedRegex(@"^([A-Za-z0-9][A-Za-z0-9._-]*)==", RegexOptions.Multiline)]
    private static partial Regex PackageLine();
}
