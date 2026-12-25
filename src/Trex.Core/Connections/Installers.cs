using System.Formats.Tar;
using System.IO.Compression;
using System.Text.Json;
using Trex.Core.Platform;
using Trex.Core.Runtime;
using Trex.Core.Updates;
using Trex.Core.Downloads;

namespace Trex.Core.Connections;

/// <summary>A download whose SHA-256 did not match the published checksum. Nothing from it was installed.</summary>
public sealed class ChecksumMismatchException(string file, string expected, string actual)
    : Exception($"{file} does not match its published checksum (expected {expected[..12]}..., got {actual[..12]}...). Nothing was installed.");

/// <summary>An installation step failed; everything it changed was put back.</summary>
public sealed class InstallFailedException(string message, Exception? inner = null) : Exception(message, inner);

/// <summary>Downloads a file (https or a local file) and checks its SHA-256 when one is known.</summary>
public sealed class ArtifactDownloader(HttpClient http, DownloadManager? downloadManager = null)
{
    internal bool TracksDownloads => downloadManager is not null;
    /// <summary>Downloads a pinned artifact with an exact byte limit and live policy checks. The shared manager verifies any resumed partial.</summary>
    public async Task<string> DownloadVerifiedAsync(Uri source, string target, string sha256, long expectedBytes,
        Func<bool> canContinue, CancellationToken cancellationToken, IProgress<long>? progress = null, DownloadDescription? description = null)
    {
        if (expectedBytes <= 0 || sha256.Length != 64 || !sha256.All(Uri.IsHexDigit)) throw new InstallFailedException("Invalid artifact pin.");
        if (downloadManager is not null && !source.IsFile)
        {
            var operation = downloadManager.Start(new DownloadRequest("artifact-" + sha256.ToLowerInvariant(), description?.Name ?? Path.GetFileName(target), description?.Purpose ?? "Verified installer artifact",
                description?.Publisher ?? source.Host, source, description?.License, expectedBytes, target, sha256), cancellationToken, progress, canContinue);
            await operation.Completion.ConfigureAwait(false);
            return target;
        }
        void Check() { cancellationToken.ThrowIfCancellationRequested(); if (!canContinue()) throw new InstallFailedException("Installation permission is no longer available."); }
        Check();
        foreach (var path in new[] { target, target + ".partial" })
            for (var item = Path.GetFullPath(path); !string.IsNullOrEmpty(item); item = Path.GetDirectoryName(item))
                if ((File.Exists(item) || Directory.Exists(item)) && (File.GetAttributes(item) & FileAttributes.ReparsePoint) != 0)
                    throw new InstallFailedException("Download paths cannot contain links or junctions.");
        Directory.CreateDirectory(Path.GetDirectoryName(target)!);
        var pending = target + ".partial";
        try
        {
            if (File.Exists(pending)) File.Delete(pending);
            using var headers = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken); headers.CancelAfter(TimeSpan.FromSeconds(30));
            using var response = source.IsFile ? null : await http.GetAsync(source.Scheme == "https" ? source : throw new InstallFailedException("Only HTTPS is allowed."), HttpCompletionOption.ResponseHeadersRead, headers.Token).ConfigureAwait(false);
            headers.CancelAfter(Timeout.InfiniteTimeSpan);
            if (response is not null && (!response.IsSuccessStatusCode || response.Content.Headers.ContentLength is long length && length != expectedBytes)) throw new InstallFailedException("The pinned download is unavailable or its size changed.");
            await using var input = source.IsFile ? File.OpenRead(source.LocalPath) : await response!.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
            await using (var output = new FileStream(pending, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                var buffer = new byte[81920]; long total = 0;
                while (true)
                {
                    Check(); using var idle = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken); idle.CancelAfter(TimeSpan.FromSeconds(60)); var count = await input.ReadAsync(buffer, idle.Token).AsTask().WaitAsync(idle.Token).ConfigureAwait(false); if (count == 0) break;
                    total = checked(total + count); if (total > expectedBytes) throw new InstallFailedException("The download exceeds its approved size.");
                    await output.WriteAsync(buffer.AsMemory(0, count), cancellationToken).ConfigureAwait(false);
                    progress?.Report(total);
                }
                if (total != expectedBytes) throw new InstallFailedException("The download is incomplete.");
            }
            var actual = await UpdateService.HashFileAsync(pending, cancellationToken).ConfigureAwait(false);
            if (!actual.Equals(sha256, StringComparison.OrdinalIgnoreCase)) throw new ChecksumMismatchException(Path.GetFileName(target), sha256, actual);
            Check(); File.Move(pending, target, true); return target;
        }
        finally { if (File.Exists(pending)) File.Delete(pending); }
    }

    /// <summary>Reads bounded setup metadata from an immutable official URL.</summary>
    public async Task<string> BoundedTextAsync(Uri source, int maximumBytes, CancellationToken cancellationToken)
    {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        deadline.CancelAfter(TimeSpan.FromSeconds(20)); cancellationToken = deadline.Token;
        using var response = await http.GetAsync(source, HttpCompletionOption.ResponseHeadersRead, cancellationToken).ConfigureAwait(false);
        response.EnsureSuccessStatusCode();
        await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
        using var bytes = new MemoryStream(); var buffer = new byte[8192];
        while (true) { var count = await stream.ReadAsync(buffer, cancellationToken).ConfigureAwait(false); if (count == 0) break; if (bytes.Length + count > maximumBytes) throw new InstallFailedException("Setup metadata is too large."); bytes.Write(buffer, 0, count); }
        return System.Text.Encoding.UTF8.GetString(bytes.ToArray());
    }

    public async Task<string> DownloadAsync(Uri source, string target, string? expectedSha256, CancellationToken cancellationToken)
    {
        if (downloadManager is not null && !source.IsFile)
        {
            var id = "artifact-" + (expectedSha256 ?? Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(source.AbsoluteUri))).ToLowerInvariant());
            var operation = downloadManager.Start(new DownloadRequest(id, Path.GetFileName(target), "Installer artifact", source.Host, source, null, null, target, expectedSha256), cancellationToken);
            await operation.Completion.ConfigureAwait(false);
            return target;
        }
        Directory.CreateDirectory(Path.GetDirectoryName(target)!);
        if (source.IsFile) File.Copy(source.LocalPath, target, overwrite: true);
        else
        {
            if (source.Scheme != Uri.UriSchemeHttps) throw new InstallFailedException("Only https downloads are allowed.");
            using var response = await http.GetAsync(source, HttpCompletionOption.ResponseHeadersRead, cancellationToken).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode) throw new InstallFailedException($"The download failed (HTTP {(int)response.StatusCode}) from {source.Host}.");
            await using var input = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
            await using var output = File.Create(target);
            await input.CopyToAsync(output, cancellationToken).ConfigureAwait(false);
        }
        if (expectedSha256 is { Length: > 0 })
        {
            var actual = await UpdateService.HashFileAsync(target, cancellationToken).ConfigureAwait(false);
            if (!actual.Equals(expectedSha256.Trim(), StringComparison.OrdinalIgnoreCase))
            {
                File.Delete(target);
                throw new ChecksumMismatchException(Path.GetFileName(target), expectedSha256, actual);
            }
        }
        return target;
    }

    public async Task<string> TextAsync(Uri source, CancellationToken cancellationToken) =>
        source.IsFile ? await File.ReadAllTextAsync(source.LocalPath, cancellationToken).ConfigureAwait(false) : await http.GetStringAsync(source, cancellationToken).ConfigureAwait(false);

    /// <summary>The artifact's exact bytes. A signature covers bytes, never a decoded string.</summary>
    public async Task<byte[]> BytesAsync(Uri source, CancellationToken cancellationToken) =>
        source.IsFile ? await File.ReadAllBytesAsync(source.LocalPath, cancellationToken).ConfigureAwait(false) : await http.GetByteArrayAsync(source, cancellationToken).ConfigureAwait(false);

    /// <summary>
    /// Extracts a .zip or .tar.gz into a folder. No entry may land outside it, and no entry may be a link: a link written by an archive is a way
    /// to make a later entry, or the program that runs afterwards, write or read somewhere else. The path check runs on the normalized path, not
    /// on the text of the entry.
    /// </summary>
    public static void Extract(string archive, string destination)
    {
        Directory.CreateDirectory(destination);
        var root = Path.GetFullPath(destination) + Path.DirectorySeparatorChar;
        var comparison = OperatingSystem.IsWindows() || OperatingSystem.IsMacOS() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        string Target(string name)
        {
            if (name.Contains('\0')) throw new InstallFailedException("The archive contains an invalid path.");
            var relative = name.Replace('\\', '/').TrimStart('/');
            foreach (var segment in relative.Split('/', StringSplitOptions.RemoveEmptyEntries))
                if (OperatingSystem.IsWindows() && (segment.Contains(':') || IsDeviceName(segment) || segment.EndsWith('.') || segment.EndsWith(' ')))
                    throw new InstallFailedException($"The archive contains a path Windows would not treat as a file ({name}).");
            var full = Path.GetFullPath(Path.Combine(destination, relative));
            if (!full.StartsWith(root, comparison)) throw new InstallFailedException($"The archive contains a path outside its folder ({name}).");
            return full;
        }
        if (archive.EndsWith(".zip", StringComparison.OrdinalIgnoreCase))
        {
            using var zip = ZipFile.OpenRead(archive);
            foreach (var entry in zip.Entries)
            {
                if (IsLink(entry)) throw new InstallFailedException($"The archive contains a link ({entry.FullName}).");
                var path = Target(entry.FullName);
                if (entry.FullName.EndsWith('/') || entry.FullName.EndsWith('\\')) { Directory.CreateDirectory(path); continue; }
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                entry.ExtractToFile(path, overwrite: true);
            }
            return;
        }
        using var file = File.OpenRead(archive);
        using var gzip = new GZipStream(file, CompressionMode.Decompress);
        using var tar = new TarReader(gzip);
        while (tar.GetNextEntry() is { } item)
        {
            if (item.EntryType is TarEntryType.SymbolicLink or TarEntryType.HardLink)
                throw new InstallFailedException($"The archive contains a link ({item.Name}).");
            var path = Target(item.Name);
            if (item.EntryType == TarEntryType.Directory) { Directory.CreateDirectory(path); continue; }
            if (item.EntryType is not (TarEntryType.RegularFile or TarEntryType.V7RegularFile)) continue;
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            item.ExtractToFile(path, overwrite: true);
        }
    }

    /// <summary>Whether a zip entry records a symbolic link, from the Unix mode the archive stores in its external attributes.</summary>
    internal static bool IsLink(ZipArchiveEntry entry) => (entry.ExternalAttributes >> 16 & 0xF000) == 0xA000;

    /// <summary>A Windows device name, which is opened as a device wherever it appears in a path.</summary>
    internal static bool IsDeviceName(string segment)
    {
        var name = segment.Split('.')[0].TrimEnd(' ');
        return name.Equals("CON", StringComparison.OrdinalIgnoreCase) || name.Equals("PRN", StringComparison.OrdinalIgnoreCase)
            || name.Equals("AUX", StringComparison.OrdinalIgnoreCase) || name.Equals("NUL", StringComparison.OrdinalIgnoreCase)
            || name.Length == 4 && (name.StartsWith("COM", StringComparison.OrdinalIgnoreCase) || name.StartsWith("LPT", StringComparison.OrdinalIgnoreCase))
                && char.IsAsciiDigit(name[3]) && name[3] != '0';
    }
}

/// <summary>
/// Records what an installation changed so it can be undone: new files and
/// folders are removed, replaced ones are restored from a backup.
/// </summary>
public sealed class InstallJournal : IDisposable
{
    private readonly List<(string Target, string? Backup)> _changes = [];
    private readonly string _backupRoot;
    private bool _committed;

    public InstallJournal(string backupRoot)
    {
        _backupRoot = backupRoot;
        Directory.CreateDirectory(backupRoot);
    }

    /// <summary>Moves an existing file or folder aside before it is replaced.</summary>
    public void Prepare(string target)
    {
        string? backup = null;
        if (File.Exists(target) || Directory.Exists(target))
        {
            backup = Path.Combine(_backupRoot, Guid.NewGuid().ToString("N"));
            if (Directory.Exists(target)) Directory.Move(target, backup); else File.Move(target, backup);
        }
        _changes.Add((target, backup));
    }

    public void CopyDirectory(string source, string target)
    {
        Prepare(target);
        Directory.CreateDirectory(target);
        foreach (var file in Directory.EnumerateFiles(source, "*", SearchOption.AllDirectories))
        {
            var destination = Path.Combine(target, Path.GetRelativePath(source, file));
            Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
            File.Copy(file, destination, overwrite: true);
        }
    }

    public void WriteFile(string target, string contents)
    {
        Prepare(target);
        Directory.CreateDirectory(Path.GetDirectoryName(target)!);
        File.WriteAllText(target, contents, new System.Text.UTF8Encoding(false));
    }

    public void Commit() => _committed = true;

    /// <summary>Undoes every change, newest first.</summary>
    public void Rollback()
    {
        for (var index = _changes.Count - 1; index >= 0; index--)
        {
            var (target, backup) = _changes[index];
            try
            {
                if (Directory.Exists(target)) Directory.Delete(target, recursive: true);
                else if (File.Exists(target)) File.Delete(target);
                if (backup is null) continue;
                if (Directory.Exists(backup)) Directory.Move(backup, target); else if (File.Exists(backup)) File.Move(backup, target);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }
        _changes.Clear();
    }

    public void Dispose()
    {
        if (!_committed) Rollback();
        try { if (Directory.Exists(_backupRoot)) Directory.Delete(_backupRoot, recursive: true); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }
}

public sealed record InstallStep(string Title, string Detail);

/// <summary>
/// Installs the runtimes MCP servers need (Node.js with npx, uv with uvx) from
/// their official downloads into T-Rex's own folder for this user: no
/// administrator rights, no change to the system PATH, checksums verified.
/// Other tools (Git, Docker, Chrome, CLIs) are not installed automatically;
/// their official download page is opened instead.
/// </summary>
public sealed class DependencyInstaller(IPlatformService platform, ArtifactDownloader downloader, TrexLog? log = null, DownloadManager? downloads = null)
{
    public static bool CanInstall(string toolId) => toolId is "node" or "uv";

    public string RuntimesRoot => Path.Combine(platform.Paths.DataRoot, "runtimes");

    /// <summary>What will be downloaded, from where, and where it goes (shown before anything runs).</summary>
    public string Describe(string toolId) => toolId switch
    {
        "node" => $"Node.js {PinnedRuntimes.NodeVersion} (about 38 MB) from nodejs.org, checked against the SHA-256 hash built into this T-Rex version (the SHA256SUMS.txt value of that release), into {Redactor.RedactPaths(Path.Combine(RuntimesRoot, "node"))}. For your user only; no administrator rights; your system PATH is not changed.",
        "uv" => $"uv (about 16 MB) from its official GitHub release (astral-sh/uv), checked against the .sha256 published with that release; T-Rex has no hash of its own for uv, so if that checksum cannot be downloaded the install stops instead of continuing without one, into {Redactor.RedactPaths(Path.Combine(RuntimesRoot, "uv"))}. For your user only; no administrator rights.",
        _ => "",
    };

    public async Task<string> InstallAsync(string toolId, IProgress<string>? progress, CancellationToken cancellationToken, DownloadGroup? parent = null)
    {
        if (!CanInstall(toolId)) throw new InstallFailedException($"T-Rex does not install {toolId} itself.");
        if (await FindUsableExistingAsync(toolId, cancellationToken).ConfigureAwait(false) is { } existing)
        {
            progress?.Report("Verified existing " + toolId);
            return existing;
        }
        var title = toolId == "node" ? "Node.js" : "uv";
        var id = $"runtime-{toolId}-{Guid.NewGuid():N}";
        var target = Path.Combine(RuntimesRoot, toolId);
        var group = parent ?? new DownloadGroup(id, title, "Runtime installation", IsOwner: true, Staged: true);
        var job = parent is null ? downloads?.RegisterExternalOperation(id, title, group.Purpose, title,
            new Uri(toolId == "node" ? "https://nodejs.org/" : "https://github.com/astral-sh/uv"), null, target,
            cancellationToken, group) : null;
        if (job is not null) cancellationToken = job.CancellationToken;
        var work = Path.Combine(platform.Paths.Temp, "runtime-" + Guid.NewGuid().ToString("N")[..8]);
        try
        {
            Directory.CreateDirectory(work);
            job?.ReportProgress("Resolving release and checksum");
            var (url, sha, top) = toolId switch
            {
                "node" => PinnedRuntimes.Node(platform.Os, platform.Architecture),
                "uv" => await UvSourceAsync(cancellationToken).ConfigureAwait(false),
                _ => throw new InstallFailedException($"T-Rex does not install {toolId} itself."),
            };
            var verification = toolId == "node" ? "sha256-pinned-in-t-rex" : "sha256-published-with-the-release";
            var archive = await FetchVerifiedAsync(toolId, id, title, url, sha, group, downloads, progress, cancellationToken).ConfigureAwait(false);
            progress?.Report("Checksum verified. Extracting...");
            job?.ReportProgress("Verifying and extracting runtime");
            cancellationToken.ThrowIfCancellationRequested();
            var extracted = Path.Combine(work, "x");
            ArtifactDownloader.Extract(archive, extracted);
            var source = top.Length > 0 && Directory.Exists(Path.Combine(extracted, top)) ? Path.Combine(extracted, top) : extracted;
            using (var journal = new InstallJournal(Path.Combine(work, "backup")))
            {
                cancellationToken.ThrowIfCancellationRequested();
                journal.CopyDirectory(source, target);
                if (!OperatingSystem.IsWindows()) MarkExecutable(target);
                cancellationToken.ThrowIfCancellationRequested();
                journal.Commit();
            }
            log?.Write("runtime_installed", new { tool = toolId, source = url.Host, checksum = verification });
            job?.Complete(installed: true);
            return target;
        }
        catch (OperationCanceledException) { job?.Cancelled(); throw; }
        catch (Exception ex)
        {
            log?.Write("runtime_install_failed", new { tool = toolId, reason = Redactor.Redact(ex.Message) });
            job?.Fail(Redactor.Redact(ex.Message));
            throw;
        }
        finally
        {
            try { Directory.Delete(work, recursive: true); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }
    }

    public async Task<string?> FindUsableExistingAsync(string toolId, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (!CanInstall(toolId)) return null;
        var tools = toolId == "node" ? new[] { "node", "npm", "npx" } : new[] { "uv", "uvx" };
        string? directory = null;
        var runner = new ProcessRunner(platform, log);
        foreach (var tool in tools)
        {
            if (platform.FindExecutable(tool) is not { } executable) return null;
            var root = Path.GetDirectoryName(executable)!;
            var result = await runner.RunAsync(new ProcessRequest
            {
                FileName = executable, Arguments = ["--version"], WorkingDirectory = root, Label = tool + " version",
                Timeout = TimeSpan.FromSeconds(12), MaxCaptureChars = 1024,
            }, token).ConfigureAwait(false);
            token.ThrowIfCancellationRequested();
            if (!result.Succeeded || !result.Stdout.Any(char.IsAsciiDigit)) return null;
            directory ??= root;
        }
        return directory;
    }

    /// <summary>
    /// Fetches the runtime archive and checks it against its SHA-256. Nothing is extracted until the bytes on disk match the hash T-Rex was
    /// given, so an archive that changed on the way stops here instead of being unpacked and run.
    /// </summary>
    internal async Task<string> FetchVerifiedAsync(string toolId, string id, string title, Uri url, string sha256, DownloadGroup group,
        DownloadManager? downloads, IProgress<string>? progress, CancellationToken cancellationToken)
    {
        var archive = Path.Combine(RuntimesRoot, ".downloads", toolId, sha256.ToLowerInvariant(), Path.GetFileName(url.AbsolutePath));
        DownloadManager.EnsureSafePath(archive);
        progress?.Report("Checking the runtime cache");
        if (downloads is not null)
            await downloads.Start(new DownloadRequest(id + "-archive", title + " archive", "Runtime download", title,
                url, null, null, archive, sha256, group with { IsOwner = false, Staged = true }), cancellationToken).Completion.ConfigureAwait(false);
        else if (!File.Exists(archive) || !string.Equals(await UpdateService.HashFileAsync(archive, cancellationToken).ConfigureAwait(false),
            sha256, StringComparison.OrdinalIgnoreCase))
            await downloader.DownloadAsync(url, archive, sha256, cancellationToken).ConfigureAwait(false);
        var actual = await UpdateService.HashFileAsync(archive, cancellationToken).ConfigureAwait(false);
        if (!actual.Equals(sha256, StringComparison.OrdinalIgnoreCase))
        {
            try { File.Delete(archive); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
            throw new ChecksumMismatchException(Path.GetFileName(archive), sha256, actual);
        }
        return archive;
    }

    /// <summary>
    /// uv is checked against the .sha256 file published beside the release it comes from. T-Rex has no hash of its own for uv yet, so a
    /// missing or unreadable checksum file refuses the install rather than downloading without a check.
    /// </summary>
    private async Task<(Uri, string, string)> UvSourceAsync(CancellationToken cancellationToken)
    {
        var arch = platform.Architecture == "arm64" ? "aarch64" : "x86_64";
        var target = platform.Os switch
        {
            OsKind.Windows => $"{arch}-pc-windows-msvc",
            OsKind.MacOS => $"{arch}-apple-darwin",
            _ => $"{arch}-unknown-linux-gnu",
        };
        var file = $"uv-{target}.{(platform.Os == OsKind.Windows ? "zip" : "tar.gz")}";
        var baseUrl = "https://github.com/astral-sh/uv/releases/latest/download/";
        string sums;
        try { sums = await downloader.TextAsync(new Uri(baseUrl + file + ".sha256"), cancellationToken).ConfigureAwait(false); }
        catch (Exception ex) when (!cancellationToken.IsCancellationRequested && ex is HttpRequestException or TaskCanceledException or IOException)
        {
            throw new InstallFailedException($"The checksum published with uv ({file}.sha256) could not be downloaded, so T-Rex stopped before installing uv. Try again, or install uv yourself from https://docs.astral.sh/uv/getting-started/installation/.", ex);
        }
        return (new Uri(baseUrl + file), PinnedRuntimes.PublishedHash(sums, file), $"uv-{target}");
    }

    /// <summary>
    /// Makes the installed runtime runnable by the account that installed it, and by nobody else: no group and no other execute bit, so another
    /// account on the same computer cannot run the copy T-Rex verified.
    /// </summary>
    [System.Runtime.Versioning.UnsupportedOSPlatform("windows")]
    internal static void MarkExecutable(string folder)
    {
        foreach (var file in Directory.EnumerateFiles(folder, "*", SearchOption.AllDirectories).Where(file => file.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}") || Path.GetFileName(file) is "uv" or "uvx"))
            try
            {
                var mode = File.GetUnixFileMode(file);
                File.SetUnixFileMode(file, mode & ~(UnixFileMode.GroupExecute | UnixFileMode.OtherExecute) | UnixFileMode.UserExecute);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or PlatformNotSupportedException) { }
    }
}
