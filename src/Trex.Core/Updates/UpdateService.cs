using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Trex.Core.Platform;
using Trex.Core.Runtime;
using Trex.Core.Downloads;

namespace Trex.Core.Updates;

public sealed record ReleaseAsset(string Name, Uri Url, long Size);

public sealed record UpdateInfo(bool Available, string CurrentVersion, string LatestVersion, string Notes, ReleaseAsset? Package, ReleaseAsset? Checksums, ReleaseAsset? Signature, string Message)
{
    /// <summary>The release page to download by hand, when a newer version exists.</summary>
    public string ManualDownloadUrl { get; init; } = "";
    public bool Prerelease { get; init; }
}

public sealed record DownloadedUpdate(string PackagePath, string Version, bool SignatureVerified)
{
    public string Sha256 { get; init; } = "";
}

/// <summary>
/// Finds, downloads and verifies T-Rex releases from GitHub Releases. The
/// package for this operating system and processor is chosen by name; it must
/// match SHA256SUMS.txt, and when the release is signed the checksum file's
/// ECDSA signature must match the public key built into T-Rex. Nothing is run
/// until verification passes.
/// </summary>
public sealed class UpdateService(IPlatformService platform, TrexLog? log = null, HttpClient? http = null, DownloadManager? downloadManager = null, bool releaseUpdatesEnabled = true)
{
    private readonly HttpClient _http = http ?? CreateHttp();
    public bool ReleaseUpdatesEnabled { get; } = releaseUpdatesEnabled;

    /// <summary>
    /// PEM public key (ECDSA P-256) that verifies SHA256SUMS.txt.sig. Every update must carry a valid signature from this key;
    /// an unsigned or checksum-only release is never installed. The private key lives only in the GitHub secret AGEX_RELEASE_SIGNING_KEY.
    /// </summary>
    public const string ReleasePublicKeyPem = """
        -----BEGIN PUBLIC KEY-----
        MFkwEwYHKoZIzj0CAQYIKoZIzj0DAQcDQgAE0HGwIt5P09Hj/A4lKB0lE22kcBnk
        YQCYv1eYcF65np+mOzlDTxbs/d1qT9VmsIoo5NJ7GfEpvMWW022/HxbkGw==
        -----END PUBLIC KEY-----
        """;

    private static HttpClient CreateHttp()
    {
        var client = new HttpClient(new SocketsHttpHandler { AllowAutoRedirect = true, MaxAutomaticRedirections = 5, AutomaticDecompression = DecompressionMethods.All }) { Timeout = TimeSpan.FromMinutes(10) };
        client.DefaultRequestHeaders.UserAgent.ParseAdd($"Trex/{TrexInfo.Version}");
        return client;
    }

    /// <summary>Release asset name for this platform, for example "trex-2.0.0-osx-arm64.zip".</summary>
    public static string PackageName(string version, string runtimeId) =>
        $"trex-{version}-{runtimeId}.{ReleaseRuntimes.Extension(runtimeId)}";

    public async Task<UpdateInfo> CheckAsync(CancellationToken cancellationToken)
    {
        var current = TrexInfo.Version;
        if (!ReleaseUpdatesEnabled) return new UpdateInfo(false, current, current, "", null, null, null,
            "Automatic updates are disabled for this T-Rex review. Use a verified T-Rex package to upgrade.");
        JsonDocument release;
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, $"https://api.github.com/repos/{TrexInfo.Repository}/releases?per_page=10");
            request.Headers.Accept.ParseAdd("application/vnd.github+json");
            using var response = await _http.SendAsync(request, cancellationToken).ConfigureAwait(false);
            if (response.StatusCode == HttpStatusCode.NotFound) return new UpdateInfo(false, current, current, "", null, null, null, "No T-Rex release has been published yet.");
            if (!response.IsSuccessStatusCode) return new UpdateInfo(false, current, current, "", null, null, null, $"Update server answered {(int)response.StatusCode}. Try again later.");
            release = JsonDocument.Parse(await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false));
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException && !cancellationToken.IsCancellationRequested)
        {
            return new UpdateInfo(false, current, current, "", null, null, null, "You appear to be offline. T-Rex keeps working; check for updates later.");
        }
        using (release)
        {
            // The list is newest first and includes pre-releases, so pre-release builds are offered too.
            if (release.RootElement.ValueKind != JsonValueKind.Array) return new UpdateInfo(false, current, current, "", null, null, null, "The update server sent an unexpected answer. Try again later.");
            var published = release.RootElement.EnumerateArray().Where(item => !(item.TryGetProperty("draft", out var d) && d.ValueKind == JsonValueKind.True)).ToList();
            if (published.Count == 0) return new UpdateInfo(false, current, current, "", null, null, null, "No T-Rex release has been published yet.");
            var info = Evaluate(published[0], current, platform.RuntimeId);
            // Runtime id and asset names go to the log only; the message stays plain.
            if (info.LatestVersion != current && info.Package is null)
                log?.Write("update_no_package", new { runtime = platform.RuntimeId, version = info.LatestVersion,
                    looked_for = ReleaseRuntimes.CandidateNames(info.LatestVersion, platform.RuntimeId), assets = AssetNames(published[0]) });
            return info;
        }
    }

    private static string[] AssetNames(JsonElement release) =>
        release.TryGetProperty("assets", out var a) && a.ValueKind == JsonValueKind.Array
            ? [.. a.EnumerateArray().Select(asset => asset.TryGetProperty("name", out var n) ? n.GetString() ?? "" : "")] : [];

    /// <summary>
    /// What one published release means for this installation: whether there is a newer version, the package for this runtime
    /// (chosen from <see cref="ReleaseRuntimes"/>), and a plain message. When something is missing the update is not offered and the
    /// message gives the manual download page instead.
    /// </summary>
    public static UpdateInfo Evaluate(JsonElement release, string current, string runtimeId)
    {
        var tag = release.TryGetProperty("tag_name", out var t) ? t.GetString() ?? "" : "";
        var latest = tag.TrimStart('v', 'V');
        var notes = release.TryGetProperty("body", out var b) ? b.GetString() ?? "" : "";
        var prerelease = release.TryGetProperty("prerelease", out var p) && p.ValueKind == JsonValueKind.True;
        var assets = release.TryGetProperty("assets", out var a) && a.ValueKind == JsonValueKind.Array ? a.EnumerateArray().Select(asset => new ReleaseAsset(
            asset.GetProperty("name").GetString() ?? "", new Uri(asset.GetProperty("browser_download_url").GetString() ?? "https://invalid/"), asset.TryGetProperty("size", out var s) ? s.GetInt64() : 0)).ToList() : [];
        var package = ReleaseRuntimes.Match(assets, latest, runtimeId);
        var sums = assets.FirstOrDefault(asset => asset.Name == "SHA256SUMS.txt");
        var signature = assets.FirstOrDefault(asset => asset.Name == "SHA256SUMS.txt.sig");
        var newer = latest.Length > 0 && TrexInfo.CompareVersions(latest, current) > 0;
        var link = ReleaseRuntimes.ManualDownloadPage(tag);
        var label = prerelease ? $"T-Rex {latest} (pre-release)" : $"T-Rex {latest}";
        var message = !newer ? $"T-Rex {current} is up to date."
            : package is null ? $"The new version is not available yet for {ReleaseRuntimes.FriendlyName(runtimeId)}. You can download it manually: {link}"
            : sums is null ? $"{label} is available, but it has no checksum file, so T-Rex will not install it. You can download it manually: {link}"
            : signature is null ? $"{label} is available, but it is not signed, so T-Rex will not install it. You can download it manually: {link}"
            : $"{label} is available.";
        return new UpdateInfo(newer && package is not null && sums is not null && signature is not null, current, latest.Length > 0 ? latest : current, notes, package, sums, signature, message)
        {
            ManualDownloadUrl = newer ? link : "",
            Prerelease = prerelease,
        };
    }

    /// <summary>Downloads the package and verifies it. Throws when any check fails; the file is deleted in that case.</summary>
    public async Task<DownloadedUpdate> DownloadAsync(UpdateInfo info, IProgress<double>? progress, CancellationToken cancellationToken)
    {
        if (!ReleaseUpdatesEnabled) throw new InvalidOperationException("Automatic updates are disabled for this T-Rex review.");
        if (!info.Available || info.Package is null || info.Checksums is null || info.Signature is null) throw new InvalidOperationException("No signed update is available.");
        var folder = Path.Combine(platform.Paths.Updates, info.LatestVersion);
        Directory.CreateDirectory(folder);
        var sumsText = await _http.GetStringAsync(info.Checksums.Url, cancellationToken).ConfigureAwait(false);
        // The checksums come from the same release as the package, so they prove nothing until the signature over them is valid.
        var signature = await _http.GetByteArrayAsync(info.Signature.Url, cancellationToken).ConfigureAwait(false);
        if (!VerifySignature(Encoding.UTF8.GetBytes(sumsText), signature, ReleasePublicKeyPem)) throw new InvalidDataException("The release signature is not valid. The update was not installed.");
        const bool signatureVerified = true;
        var expected = ExpectedHash(sumsText, info.Package.Name) ?? throw new InvalidDataException($"{info.Package.Name} is not listed in SHA256SUMS.txt.");
        var target = Path.Combine(folder, info.Package.Name);
        var partial = target + ".part";
        try
        {
            if (downloadManager is not null)
            {
                var size = info.Package.Size > 0 ? info.Package.Size : (long?)null;
                var progressAdapter = progress is null ? null : new DownloadProgressAdapter(progress, size);
                var operation = downloadManager.Start(new DownloadRequest("update-" + info.LatestVersion + "-" + info.Package.Name,
                    info.Package.Name, "T-Rex application update", info.Package.Url.Host, info.Package.Url,
                    null, size, target, expected), cancellationToken, progressAdapter);
                await operation.Completion.ConfigureAwait(false);
                var actualManagedHash = await HashFileAsync(target, cancellationToken).ConfigureAwait(false);
                log?.Write("update_downloaded", new { version = info.LatestVersion, signed = signatureVerified });
                return new DownloadedUpdate(target, info.LatestVersion, signatureVerified) { Sha256 = actualManagedHash };
            }
            using (var response = await _http.GetAsync(info.Package.Url, HttpCompletionOption.ResponseHeadersRead, cancellationToken).ConfigureAwait(false))
            {
                response.EnsureSuccessStatusCode();
                var total = response.Content.Headers.ContentLength ?? info.Package.Size;
                await using var input = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
                await using var output = File.Create(partial);
                var buffer = new byte[81920];
                long written = 0;
                int read;
                while ((read = await input.ReadAsync(buffer, cancellationToken).ConfigureAwait(false)) > 0)
                {
                    await output.WriteAsync(buffer.AsMemory(0, read), cancellationToken).ConfigureAwait(false);
                    written += read;
                    if (total > 0) progress?.Report((double)written / total);
                }
            }
            var actual = await HashFileAsync(partial, cancellationToken).ConfigureAwait(false);
            if (!actual.Equals(expected, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("The download does not match the published checksum. It may be damaged or altered, so it was deleted.");
            File.Move(partial, target, overwrite: true);
            log?.Write("update_downloaded", new { version = info.LatestVersion, signed = signatureVerified });
            return new DownloadedUpdate(target, info.LatestVersion, signatureVerified) { Sha256 = actual };
        }
        catch
        {
            try { File.Delete(partial); } catch (IOException) { }
            throw;
        }
    }

    private sealed class DownloadProgressAdapter(IProgress<double> inner, long? total) : IProgress<long>
    {
        public void Report(long value) { if (total is > 0) inner.Report(Math.Clamp((double)value / total.Value, 0, 1)); }
    }

    /// <summary>
    /// Starts the installer that shipped with this T-Rex installation on the
    /// verified package. The installer checks the hash again, waits for T-Rex to
    /// close, replaces only T-Rex's own files and starts the new version.
    /// </summary>
    public bool StartInstaller(DownloadedUpdate update)
    {
        var baseDirectory = AppContext.BaseDirectory;
        var psi = platform.Os == OsKind.Windows
            ? new System.Diagnostics.ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "WindowsPowerShell", "v1.0", "powershell.exe"))
            : new System.Diagnostics.ProcessStartInfo("/bin/sh");
        var script = Path.Combine(baseDirectory, "install", platform.Os == OsKind.Windows ? "trex-install.ps1" : "trex-install.sh");
        if (!File.Exists(script)) return false;
        if (platform.Os == OsKind.Windows)
            foreach (var arg in new[] { "-NoProfile", "-ExecutionPolicy", "Bypass", "-File", script, "-Package", update.PackagePath, "-ExpectedSha256", update.Sha256, "-WaitForExit", Environment.ProcessId.ToString() })
                psi.ArgumentList.Add(arg);
        else
            foreach (var arg in new[] { script, "--package", update.PackagePath, "--sha256", update.Sha256, "--wait-pid", Environment.ProcessId.ToString() })
                psi.ArgumentList.Add(arg);
        psi.UseShellExecute = false;
        psi.CreateNoWindow = true;
        using var process = System.Diagnostics.Process.Start(psi);
        log?.Write("update_installer_started", new { version = update.Version });
        return process is not null;
    }

    public static string? ExpectedHash(string sumsText, string fileName)
    {
        foreach (var line in sumsText.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var parts = line.Split((char[])[' ', '\t'], 2, StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length == 2 && parts[1].TrimStart(' ', '\t', '*') == fileName && parts[0].Length == 64) return parts[0].ToLowerInvariant();
        }
        return null;
    }

    public static async Task<string> HashFileAsync(string path, CancellationToken cancellationToken)
    {
        await using var stream = File.OpenRead(path);
        return Convert.ToHexString(await SHA256.HashDataAsync(stream, cancellationToken).ConfigureAwait(false)).ToLowerInvariant();
    }

    public static bool VerifySignature(byte[] data, byte[] signature, string publicKeyPem)
    {
        try
        {
            using var key = ECDsa.Create();
            key.ImportFromPem(publicKeyPem);
            return key.VerifyData(data, signature, HashAlgorithmName.SHA256, DSASignatureFormat.Rfc3279DerSequence);
        }
        catch (CryptographicException) { return false; }
    }
}
