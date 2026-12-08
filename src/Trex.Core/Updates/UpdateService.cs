using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Trex.Core.Platform;
using Trex.Core.Runtime;
using Trex.Core.Downloads;

namespace Trex.Core.Updates;

public sealed record ReleaseAsset(string Name, Uri Url, long Size);

/// <summary>The result of checking the release signature over SHA256SUMS.txt.</summary>
public enum ReleaseSignatureState
{
    /// <summary>Not checked yet (offline during the check). The download checks it before anything is installed.</summary>
    NotChecked,
    /// <summary>The release has no SHA256SUMS.txt.sig.</summary>
    Missing,
    /// <summary>The signature matches the T-Rex release key.</summary>
    Verified,
    /// <summary>The signature does not match the T-Rex release key.</summary>
    Invalid,
}

public sealed record UpdateInfo(bool Available, string CurrentVersion, string LatestVersion, string Notes, ReleaseAsset? Package, ReleaseAsset? Checksums, ReleaseAsset? Signature, string Message)
{
    /// <summary>The release page to download by hand, when a newer version exists.</summary>
    public string ManualDownloadUrl { get; init; } = "";
    public bool Prerelease { get; init; }
    /// <summary>The release's own installer script (trex-install.ps1 or trex-install.sh), when it publishes one.</summary>
    public ReleaseAsset? Installer { get; init; }
    /// <summary>What the signature check found. The text shown to the user comes from this, never from the asset list alone.</summary>
    public ReleaseSignatureState SignatureState { get; init; }
}

public sealed record DownloadedUpdate(string PackagePath, string Version, bool SignatureVerified)
{
    public string Sha256 { get; init; } = "";
    /// <summary>The release's installer, downloaded next to the package and checked against the signed SHA256SUMS.txt. Null when the release has none.</summary>
    public string? InstallerPath { get; init; }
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
            return info.Available ? await CheckSignatureAsync(info, cancellationToken).ConfigureAwait(false) : info;
        }
    }

    /// <summary>
    /// Checks the release signature during the update check, so the text the user reads reflects the real check rather than which files
    /// the release lists. Offline leaves the state NotChecked; the download checks again before anything is installed.
    /// </summary>
    private async Task<UpdateInfo> CheckSignatureAsync(UpdateInfo info, CancellationToken cancellationToken)
    {
        try
        {
            var sums = Encoding.UTF8.GetBytes(await _http.GetStringAsync(info.Checksums!.Url, cancellationToken).ConfigureAwait(false));
            var signature = await _http.GetByteArrayAsync(info.Signature!.Url, cancellationToken).ConfigureAwait(false);
            var state = VerifySignature(sums, signature, ReleasePublicKeyPem) ? ReleaseSignatureState.Verified : ReleaseSignatureState.Invalid;
            log?.Write("update_signature_checked", new { version = info.LatestVersion, state = state.ToString() });
            return WithSignature(info, state);
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException && !cancellationToken.IsCancellationRequested)
        {
            return info;
        }
    }

    /// <summary>The update info after a signature check: verified keeps the offer, invalid withdraws it with a plain reason.</summary>
    public static UpdateInfo WithSignature(UpdateInfo info, ReleaseSignatureState state)
    {
        var label = info.Prerelease ? $"T-Rex {info.LatestVersion} (pre-release)" : $"T-Rex {info.LatestVersion}";
        return state switch
        {
            ReleaseSignatureState.Verified => info with { SignatureState = state, Message = $"{label} is available. Its signature was verified with the T-Rex release key." },
            ReleaseSignatureState.Invalid => info with
            {
                Available = false, SignatureState = state,
                Message = $"{label} was found, but its signature does not match the T-Rex release key, so T-Rex will not install it.",
            },
            _ => info with { SignatureState = state },
        };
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
        var installerName = InstallerName(runtimeId);
        var installer = assets.FirstOrDefault(asset => asset.Name == installerName);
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
            Installer = installer,
            SignatureState = signature is null ? ReleaseSignatureState.Missing : ReleaseSignatureState.NotChecked,
        };
    }

    /// <summary>The installer script a release publishes for this runtime.</summary>
    public static string InstallerName(string runtimeId) =>
        runtimeId.StartsWith("win", StringComparison.OrdinalIgnoreCase) ? "trex-install.ps1" : "trex-install.sh";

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
        // The release's own installer runs the update, never the one already on disk: an older install carries an older script.
        var installerPath = info.Installer is null ? null : await DownloadInstallerAsync(info.Installer, sumsText, folder, cancellationToken).ConfigureAwait(false);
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
                return new DownloadedUpdate(target, info.LatestVersion, signatureVerified) { Sha256 = actualManagedHash, InstallerPath = installerPath };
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
            return new DownloadedUpdate(target, info.LatestVersion, signatureVerified) { Sha256 = actual, InstallerPath = installerPath };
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
    /// Downloads the release's installer script and checks it against the signed checksum list. Refuses a script that is not listed or does
    /// not match: the update then stops before anything is installed.
    /// </summary>
    public async Task<string> DownloadInstallerAsync(ReleaseAsset installer, string signedSums, string folder, CancellationToken cancellationToken)
    {
        var expected = ExpectedHash(signedSums, installer.Name)
            ?? throw new InvalidDataException($"{installer.Name} is not listed in the signed SHA256SUMS.txt, so the update was not installed.");
        var bytes = await _http.GetByteArrayAsync(installer.Url, cancellationToken).ConfigureAwait(false);
        if (!Convert.ToHexString(SHA256.HashData(bytes)).Equals(expected, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException($"The release installer {installer.Name} does not match the signed checksum list. The update was not installed.");
        Directory.CreateDirectory(folder);
        var path = Path.Combine(folder, installer.Name);
        await File.WriteAllBytesAsync(path, bytes, cancellationToken).ConfigureAwait(false);
        return path;
    }

    /// <summary>
    /// The folder this T-Rex runs from as the installer sees it: the program folder on Windows and Linux, the .app bundle on macOS.
    /// </summary>
    public static string InstallFolder(OsKind os, string baseDirectory)
    {
        var folder = Path.GetFullPath(baseDirectory).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        if (os == OsKind.MacOS && Path.GetFileName(folder) == "MacOS" && Path.GetDirectoryName(folder) is { } contents &&
            Path.GetFileName(contents) == "Contents" && Path.GetDirectoryName(contents) is { } bundle && bundle.EndsWith(".app", StringComparison.Ordinal))
            return bundle;
        return folder;
    }

    /// <summary>True when the folder was installed by the T-Rex installer (its install record is beside or, on macOS, next to the bundle).</summary>
    public static bool IsInstalledCopy(OsKind os, string installFolder) =>
        os == OsKind.MacOS
            ? UpdateHandoff.ProductOf(installFolder + ".install.json") == TrexInfo.DisplayName || UpdateHandoff.IsOwnedFolder(Path.Combine(installFolder, "Contents", "Resources"))
            : UpdateHandoff.IsOwnedFolder(installFolder);

    /// <summary>
    /// The command that runs an installer for a downloaded update. The installer waits for this process to exit, records its log and result,
    /// and checks the new version before it removes the previous one. <paramref name="installFolder"/> is passed only when this copy is an
    /// installed one; otherwise the installer uses its default folder.
    /// </summary>
    public static (string FileName, IReadOnlyList<string> Arguments) InstallerCommand(OsKind os, string script, DownloadedUpdate update, string? installFolder,
        int processId, string resultPath, string logPath, string readyPath)
    {
        var arguments = new List<string>();
        if (os == OsKind.Windows)
        {
            arguments.AddRange(["-NoProfile", "-NonInteractive", "-ExecutionPolicy", "Bypass", "-WindowStyle", "Hidden", "-File", script,
                "-Package", update.PackagePath, "-ExpectedSha256", update.Sha256, "-WaitForExit", processId.ToString(System.Globalization.CultureInfo.InvariantCulture),
                "-ResultFile", resultPath, "-LogFile", logPath, "-ReadyFile", readyPath]);
            if (installFolder is not null) arguments.AddRange(["-InstallDir", installFolder]);
            return (Path.Combine(Environment.SystemDirectory, "WindowsPowerShell", "v1.0", "powershell.exe"), arguments);
        }
        arguments.AddRange([script, "--package", update.PackagePath, "--sha256", update.Sha256, "--wait-pid", processId.ToString(System.Globalization.CultureInfo.InvariantCulture),
            "--result-file", resultPath, "--log-file", logPath, "--ready-file", readyPath]);
        if (installFolder is not null) arguments.AddRange(["--install-dir", installFolder]);
        return ("/bin/sh", arguments);
    }

    /// <summary>
    /// Starts the installer for a verified package: the release's own installer when the release has one (checked against the signed
    /// checksum list), otherwise the installer that came with this copy, which the log records. The installer runs on its own after T-Rex
    /// closes: it waits for this process, installs, starts the new version, waits for it to report ready, and writes update-result.json,
    /// which the next start shows. Throws InvalidOperationException with a plain reason when no installer can be started.
    /// </summary>
    public UpdateLaunch StartInstaller(DownloadedUpdate update)
    {
        var onDisk = Path.Combine(AppContext.BaseDirectory, "install", InstallerName(platform.RuntimeId));
        var fromRelease = update.InstallerPath is { } downloaded && File.Exists(downloaded);
        var script = fromRelease ? update.InstallerPath! : onDisk;
        if (!fromRelease)
        {
            if (!File.Exists(onDisk)) throw new InvalidOperationException("The release has no installer and the installer that came with T-Rex is missing. Download the new version from the releases page instead.");
            log?.Write("update_installer_fallback", new { version = update.Version, reason = "the release publishes no installer; using the one that came with this copy" });
        }
        var folder = InstallFolder(platform.Os, AppContext.BaseDirectory);
        var installed = IsInstalledCopy(platform.Os, folder);
        if (!installed) log?.Write("update_not_installed_copy", new { reason = "no install record; the installer uses its default folder" });
        var paths = platform.Paths;
        var logPath = UpdateHandoff.LogPath(paths, update.Version);
        var launch = new UpdateLaunch(script, fromRelease, UpdateHandoff.ResultPath(paths), logPath, UpdateHandoff.ReadyPath(paths));
        UpdateHandoff.BeginRun(paths, update.Version, TrexInfo.Version, logPath, fromRelease);
        var (fileName, arguments) = InstallerCommand(platform.Os, script, update, installed ? folder : null, Environment.ProcessId, launch.ResultPath, logPath, launch.ReadyPath);
        Start(fileName, arguments, update.Version, fromRelease);
        return launch;
    }

    /// <summary>
    /// Moves an installation made by the AGEX installer (the compatibility package it installs into %LOCALAPPDATA%\Programs\AGEX) to the
    /// T-Rex folder, with the installer that came in that package: this is the code that is running, so nothing new is trusted. Runs once per
    /// version; a failed attempt is reported and not repeated automatically.
    /// </summary>
    public UpdateLaunch StartLegacyMigration(string legacyFolder, bool confirmed)
    {
        if (!confirmed)
            throw new InvalidOperationException("Moving an AGEX installation runs the installer script inside that folder, which T-Rex cannot verify. "
                + "Nothing was started; confirm the move in T-Rex to do it.");
        var script = Path.Combine(legacyFolder, "install", InstallerName(platform.RuntimeId));
        if (!File.Exists(script)) throw new InvalidOperationException("The installer is missing from this copy of T-Rex.");
        var paths = platform.Paths;
        var logPath = UpdateHandoff.LogPath(paths, TrexInfo.Version);
        var launch = new UpdateLaunch(script, false, UpdateHandoff.ResultPath(paths), logPath, UpdateHandoff.ReadyPath(paths));
        UpdateHandoff.BeginRun(paths, TrexInfo.Version, TrexInfo.Version, logPath, false);
        File.WriteAllText(UpdateHandoff.MigrationPath(paths), System.Text.Json.JsonSerializer.Serialize(new { version = TrexInfo.Version, from = legacyFolder, at = DateTimeOffset.UtcNow }));
        var pid = Environment.ProcessId.ToString(System.Globalization.CultureInfo.InvariantCulture);
        var (fileName, arguments) = platform.Os == OsKind.Windows
            ? (Path.Combine(Environment.SystemDirectory, "WindowsPowerShell", "v1.0", "powershell.exe"), (IReadOnlyList<string>)
                ["-NoProfile", "-NonInteractive", "-ExecutionPolicy", "Bypass", "-WindowStyle", "Hidden", "-File", script, "-FromFolder", legacyFolder,
                 "-WaitForExit", pid, "-ResultFile", launch.ResultPath, "-LogFile", logPath, "-ReadyFile", launch.ReadyPath])
            : ("/bin/sh", [script, "--from-folder", legacyFolder, "--wait-pid", pid, "--result-file", launch.ResultPath, "--log-file", logPath, "--ready-file", launch.ReadyPath]);
        Start(fileName, arguments, TrexInfo.Version, false);
        return launch;
    }

    /// <summary>
    /// An installation by the AGEX installer: AgexDesktop (the compatibility forwarder) beside an install record from AGEX, and no
    /// earlier migration attempt for this version.
    /// </summary>
    public static bool NeedsLegacyMigration(OsKind os, string installFolder, AppPaths paths)
    {
        if (os == OsKind.MacOS) return false;
        var forwarder = Path.Combine(installFolder, os == OsKind.Windows ? "AgexDesktop.exe" : "AgexDesktop");
        if (!File.Exists(forwarder) || UpdateHandoff.ProductOf(Path.Combine(installFolder, InstallMarker.FileName)) is not { } product ||
            !TrexInfo.LegacyNames.Products.Contains(product, StringComparer.Ordinal)) return false;
        try
        {
            var attempt = Path.Combine(paths.Updates, UpdateHandoff.MigrationFileName);
            return !File.Exists(attempt) || System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText(attempt))?["version"]?.GetValue<string>() != TrexInfo.Version;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Text.Json.JsonException or InvalidOperationException) { return false; }
    }

    /// <summary>
    /// How the installer process is started. No redirected output: the installer outlives T-Rex, and a pipe to a closed process would end it;
    /// it writes its own log. PSModulePath is removed: when T-Rex was started from PowerShell 7, Windows PowerShell would inherit its module
    /// path, load PowerShell 7's modules and miss commands such as Get-FileHash. Without the variable it uses its own default.
    /// </summary>
    public static System.Diagnostics.ProcessStartInfo InstallerStartInfo(string fileName, IReadOnlyList<string> arguments)
    {
        var psi = new System.Diagnostics.ProcessStartInfo(fileName) { UseShellExecute = false, CreateNoWindow = true, WorkingDirectory = Path.GetTempPath() };
        foreach (var argument in arguments) psi.ArgumentList.Add(argument);
        psi.Environment.Remove("PSModulePath");
        return psi;
    }

    private void Start(string fileName, IReadOnlyList<string> arguments, string version, bool fromRelease)
    {
        var psi = InstallerStartInfo(fileName, arguments);
        using var process = System.Diagnostics.Process.Start(psi) ?? throw new InvalidOperationException("The installer did not start.");
        log?.Write("update_installer_started", new { version, script_from_release = fromRelease, pid = process.Id });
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
