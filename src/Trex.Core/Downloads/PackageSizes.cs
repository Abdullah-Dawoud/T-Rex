using System.Collections.Concurrent;
using System.Runtime.InteropServices;
using System.Text.Json;

namespace Trex.Core.Downloads;

/// <summary>How much a package downloads and how much disk it takes. Null when its registry does not say.</summary>
public sealed record PackageSize(long? Download, long? Disk)
{
    /// <summary>"40 KB" / "62 MB" / "1.4 GB".</summary>
    public static string Text(long bytes) => bytes switch
    {
        0 => "nothing to download",
        < 1_000_000 => Math.Max(1, Math.Round(bytes / 1000d)) + " KB",
        < 1_000_000_000 => Math.Round(bytes / 1_000_000d) + " MB",
        _ => (bytes / 1_000_000_000d).ToString("0.#", System.Globalization.CultureInfo.InvariantCulture) + " GB",
    };

    public string Describe() => (Download, Disk) switch
    {
        (0, _) => "Nothing to download",
        ({ } download, { } disk) when download == disk => Text(download),
        ({ } download, { } disk) => $"{Text(download)} download, {Text(disk)} on disk",
        ({ } download, null) => Text(download) + " download",
        (null, { } disk) => Text(disk) + " on disk",
        _ => "",
    };
}

/// <summary>Reads versions and sizes from npm's public registry. Only the package's name is sent.</summary>
public static class NpmRegistry
{
    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(12), DefaultRequestHeaders = { { "User-Agent", "T-Rex" } } };
    private static readonly ConcurrentDictionary<string, (long At, string? Json)> Cache = new(StringComparer.Ordinal);

    /// <summary>Test seam: answers in place of the registry, given the address.</summary>
    internal static Func<Uri, CancellationToken, Task<string?>>? Fetch { get; set; }

    private static async Task<string?> ReadAsync(string package, string version, CancellationToken cancellationToken)
    {
        var address = new Uri("https://registry.npmjs.org/" + package.Replace("/", "%2f") + "/" + Uri.EscapeDataString(version));
        if (Fetch is { } fake) return await fake(address, cancellationToken).ConfigureAwait(false);
        if (Cache.TryGetValue(address.AbsoluteUri, out var known) && Environment.TickCount64 - known.At < 3_600_000) return known.Json;
        try
        {
            using var response = await Http.GetAsync(address, cancellationToken).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode) return null;
            var json = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
            Cache[address.AbsoluteUri] = (Environment.TickCount64, json);
            return json;
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException && !cancellationToken.IsCancellationRequested) { return null; }
    }

    /// <summary>The newest published version, or null when the registry cannot be asked now.</summary>
    public static async Task<string?> LatestAsync(string package, CancellationToken cancellationToken)
    {
        if (await ReadAsync(package, "latest", cancellationToken).ConfigureAwait(false) is not { } json) return null;
        try { using var document = JsonDocument.Parse(json); return document.RootElement.GetProperty("version").GetString(); }
        catch (Exception ex) when (ex is JsonException or KeyNotFoundException) { return null; }
    }

    /// <summary>
    /// What installing the package puts on this computer: the package and the part of it made for this system. Agents ship as a small package
    /// that pulls in one large program for the system, so the small package's own number alone would be misleading.
    /// </summary>
    public static async Task<PackageSize?> SizeAsync(string package, CancellationToken cancellationToken, string version = "latest")
    {
        if (await ReadAsync(package, version, cancellationToken).ConfigureAwait(false) is not { } json) return null;
        try
        {
            using var document = JsonDocument.Parse(json);
            var disk = Unpacked(document.RootElement);
            if (document.RootElement.TryGetProperty("optionalDependencies", out var parts) && parts.ValueKind == JsonValueKind.Object
                && parts.EnumerateObject().FirstOrDefault(part => ForThisSystem(part.Name)) is { Value.ValueKind: JsonValueKind.String } native)
            {
                // An alias ("npm:@openai/codex@0.180.0-win32-x64") names the real package and version.
                var (name, exact) = (native.Name, native.Value.GetString()!);
                if (exact.StartsWith("npm:", StringComparison.Ordinal) && exact.LastIndexOf('@') is var at && at > 4) (name, exact) = (exact[4..at], exact[(at + 1)..]);
                if (await ReadAsync(name, exact.TrimStart('^', '~'), cancellationToken).ConfigureAwait(false) is not { } part) return null;
                using var platform = JsonDocument.Parse(part);
                if (Unpacked(platform.RootElement) is not { } large) return null;
                disk = (disk ?? 0) + large;
            }
            return disk is null ? null : new(null, disk);
        }
        catch (JsonException) { return null; }
    }

    private static long? Unpacked(JsonElement package) => package.TryGetProperty("dist", out var dist)
        && dist.TryGetProperty("unpackedSize", out var size) && size.TryGetInt64(out var bytes) ? bytes : null;

    internal static bool ForThisSystem(string name)
    {
        var system = OperatingSystem.IsWindows() ? new[] { "win32", "windows" } : OperatingSystem.IsMacOS() ? ["darwin"] : ["linux"];
        var chip = RuntimeInformation.OSArchitecture == Architecture.Arm64 ? "arm64" : "x64";
        return system.Any(word => name.EndsWith("-" + word + "-" + chip, StringComparison.Ordinal));
    }
}
