using System.Net;
using System.Net.Sockets;
using System.Text;

namespace Trex.Core.Runtime;

/// <summary>
/// Serves one project folder over http://127.0.0.1 so agents, the browser tool
/// and the web preview open local HTML pages the way a web server would.
/// Pages opened from file:// cannot load JavaScript modules, which is why games
/// and apps built from plain HTML fail there. The server listens on the
/// loopback address only, answers GET and HEAD, serves only files inside the
/// folder, never lists folders and never serves hidden files (.env, .git).
/// </summary>
public sealed class LocalWebServer : IAsyncDisposable
{
    private readonly TcpListener _listener;
    private readonly CancellationTokenSource _stop = new();
    private readonly string _root;
    private readonly string? _media;
    private readonly string[]? _files;
    private readonly string _route = Guid.NewGuid().ToString("N");
    private readonly byte[]? _document;
    private readonly Task _loop;
    private readonly object _clientsGate = new();
    private readonly Dictionary<TcpClient, Task> _clients = [];
    private Task? _dispose;
    internal int ActiveClients { get { lock (_clientsGate) return _clients.Count; } }
    /// <summary>The largest project file served. Larger files get 413 with a short explanation; nothing is read.</summary>
    internal long MaxFileBytes { get; set; } = 512L * 1024 * 1024;
    /// <summary>
    /// The most connections handled at once. While that many are open no further connection is accepted: it waits in the system's listen
    /// queue (which the system bounds) until a handler finishes; an idle handler ends after its 15-second request timeout.
    /// </summary>
    internal int MaxClients { get; set; } = 32;
    /// <summary>
    /// The most requests answered in one window. A page that keeps asking is refused with 429 instead of holding the server: the preview serves
    /// one page and the files it loads, not a workload.
    /// </summary>
    internal int MaxRequestsPerWindow { get; set; } = 300;
    internal TimeSpan RequestWindow { get; set; } = TimeSpan.FromSeconds(10);
    private long _windowStarted = Environment.TickCount64;
    private int _windowCount;

    private LocalWebServer(string root, string? media = null, Func<Uri, string>? document = null, string[]? files = null)
    {
        _root = Path.GetFullPath(root).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar) + Path.DirectorySeparatorChar;
        _listener = new TcpListener(IPAddress.Loopback, 0);
        _listener.Start();
        Port = ((IPEndPoint)_listener.LocalEndpoint).Port;
        _media = media;
        _files = files;
        _document = document is null ? null : Encoding.UTF8.GetBytes(document(new Uri(BaseUri, _route + "/media" + Path.GetExtension(media))));
        _loop = Task.Run(AcceptLoopAsync);
    }

    public int Port { get; }
    /// <summary>The address the socket listens on. Loopback only: nothing outside this computer can reach the preview.</summary>
    internal IPAddress BoundAddress => ((IPEndPoint)_listener.LocalEndpoint).Address;
    public string Root => _root.TrimEnd(Path.DirectorySeparatorChar);
    public Uri BaseUri => new($"http://127.0.0.1:{Port}/");
    public Uri MediaPage => new(BaseUri, _route + "/player");

    public static LocalWebServer StartMedia(string path, Func<Uri, string> document)
    {
        Memory.MemorySelectedFiles.DemandRegular(path);
        return new LocalWebServer(Path.GetDirectoryName(Path.GetFullPath(path))!, path, document);
    }

    /// <summary>
    /// Serves a folder and, beside it, a short list of named files that live outside that folder: the bundled viewer page needs its
    /// own assets from one folder and the one model the person opened from wherever it is. Each listed file is checked once, here, and
    /// is reachable only at its own index under this run's random route; nothing else outside the folder is served.
    /// </summary>
    public static LocalWebServer StartWithFiles(string root, IReadOnlyList<string> files)
    {
        if (!Directory.Exists(root)) throw new DirectoryNotFoundException(root);
        if (files.Count is 0 or > 8) throw new ArgumentOutOfRangeException(nameof(files), "Between one and eight files can be served beside the folder.");
        var resolved = new string[files.Count];
        for (var index = 0; index < files.Count; index++)
        {
            Memory.MemorySelectedFiles.DemandRegular(files[index]);
            resolved[index] = Path.GetFullPath(files[index]);
        }
        return new LocalWebServer(root, files: resolved);
    }

    public static LocalWebServer Start(string root)
    {
        if (!Directory.Exists(root)) throw new DirectoryNotFoundException(root);
        return new LocalWebServer(root);
    }

    /// <summary>The page to open first: index.html in the folder, or in a usual web folder inside it. Null when there is none.</summary>
    public static string? EntryPage(string root)
    {
        foreach (var candidate in new[] { "index.html", "index.htm", "public/index.html", "dist/index.html", "build/index.html", "www/index.html", "docs/index.html" })
            if (File.Exists(Path.Combine(root, candidate))) return candidate;
        return null;
    }

    /// <summary>
    /// The address of a file inside the served folder. Project files live under this run's random route, like the media page: another site on
    /// this computer cannot reach them by scanning ports, because the address is not guessable and every other path answers 404.
    /// </summary>
    /// <summary>The address of one file listed with <see cref="StartWithFiles"/>: <c>/&lt;run route&gt;/model/&lt;index&gt;</c>.</summary>
    public Uri UrlForFile(int index)
    {
        if (_files is null || (uint)index >= (uint)_files.Length) throw new ArgumentOutOfRangeException(nameof(index));
        return new(BaseUri, _route + "/model/" + index + Path.GetExtension(_files[index]));
    }

    public Uri UrlFor(string relativePath) =>
        new(BaseUri, _route + "/" + string.Join('/', relativePath.Replace('\\', '/').Split('/').Select(Uri.EscapeDataString)));

    private async Task AcceptLoopAsync()
    {
        while (!_stop.IsCancellationRequested)
        {
            try { while (ActiveClients >= MaxClients) await Task.Delay(20, _stop.Token).ConfigureAwait(false); }
            catch (OperationCanceledException) { return; }
            TcpClient client;
            try { client = await _listener.AcceptTcpClientAsync(_stop.Token).ConfigureAwait(false); }
            catch (Exception ex) when (ex is OperationCanceledException or ObjectDisposedException or SocketException) { return; }
            lock (_clientsGate)
            {
                if (_stop.IsCancellationRequested) { client.Dispose(); return; }
                var task = Task.Run(() => HandleAsync(client));
                _clients.Add(client, task);
                _ = task.ContinueWith(_ => { lock (_clientsGate) _clients.Remove(client); }, TaskScheduler.Default);
            }
        }
    }

    /// <summary>The full path of the listed file a request names, or null when it names anything else.</summary>
    private string? ListedFile(string target, string prefix)
    {
        var relative = target[prefix.Length..].Split('?', '#')[0];
        const string listing = "model/";
        if (!relative.StartsWith(listing, StringComparison.Ordinal)) return null;
        var name = relative[listing.Length..];
        var dot = name.IndexOf('.');
        var index = int.TryParse(dot < 0 ? name : name[..dot], out var parsed) ? parsed : -1;
        return (uint)index < (uint)(_files?.Length ?? 0) ? _files![index] : null;
    }

    private async Task HandleAsync(TcpClient client)
    {
        using (client)
        {
            try
            {
                NetworkStream stream;
                lock (_clientsGate)
                {
                    if (_stop.IsCancellationRequested) return;
                    // Disposal closes accepted clients under this same gate. Capture the stream before it can close.
                    stream = client.GetStream();
                }
                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(_stop.Token);
                timeout.CancelAfter(TimeSpan.FromSeconds(15));
                var header = await ReadHeaderAsync(stream, timeout.Token).ConfigureAwait(false);
                if (header is null) return;
                var parts = header.Split('\n')[0].Trim().Split(' ');
                if (parts.Length < 2) { await WriteAsync(stream, 400, "Bad Request", "text/plain", "Bad request"u8.ToArray(), true, timeout.Token).ConfigureAwait(false); return; }
                var method = parts[0];
                if (method is not ("GET" or "HEAD")) { await WriteAsync(stream, 405, "Method Not Allowed", "text/plain", "Only GET and HEAD are supported."u8.ToArray(), true, timeout.Token).ConfigureAwait(false); return; }
                // Any page on this computer can reach a loopback port, and a name that resolves to 127.0.0.1 (DNS rebinding) makes the browser send
                // that name instead of the address. Only the address this server was opened under is answered, before a single file is looked at.
                // 421, not 403: the request is well formed and authorised for nobody in particular, it was simply aimed at a different server name,
                // and 421 is the status for exactly that. Do not "correct" it to 403 to match a review note: the refusal happens before any file is
                // looked up, and the code says what went wrong to whoever reads the response.
                if (!IsOwnHost(header))
                {
                    await WriteAsync(stream, 421, "Misdirected Request", "text/plain", "This server answers only 127.0.0.1."u8.ToArray(), method is not ("HEAD"), timeout.Token).ConfigureAwait(false);
                    return;
                }
                if (!AllowRequest())
                {
                    await WriteAsync(stream, 429, "Too Many Requests", "text/plain", "Too many requests to the preview server. Wait a moment and reload."u8.ToArray(), method is not ("HEAD"), timeout.Token).ConfigureAwait(false);
                    return;
                }
                if (_media is not null)
                {
                    if (parts[1] == MediaPage.AbsolutePath)
                        await WriteAsync(stream, 200, "OK", "text/html; charset=utf-8", _document!, method == "GET", timeout.Token).ConfigureAwait(false);
                    else if (parts[1] == "/" + _route + "/media" + Path.GetExtension(_media))
                        await WriteMediaAsync(stream, header, method == "GET", timeout.Token).ConfigureAwait(false);
                    else await WriteAsync(stream, 404, "Not Found", "text/plain", [], false, timeout.Token).ConfigureAwait(false);
                    return;
                }
                var prefix = "/" + _route + "/";
                if (!parts[1].StartsWith(prefix, StringComparison.Ordinal))
                {
                    await WriteAsync(stream, 404, "Not Found", "text/plain", "Not found"u8.ToArray(), method == "GET", timeout.Token).ConfigureAwait(false);
                    return;
                }
                if (_files is not null && ListedFile(parts[1], prefix) is { } listed)
                {
                    await WriteFileAsync(stream, listed, method == "GET", timeout.Token).ConfigureAwait(false);
                    return;
                }
                var file = Resolve(parts[1][prefix.Length..]);
                if (file is null) { await WriteAsync(stream, 404, "Not Found", "text/plain", "Not found"u8.ToArray(), method == "GET", timeout.Token).ConfigureAwait(false); return; }
                await WriteFileAsync(stream, file, method == "GET", timeout.Token).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is IOException or SocketException or OperationCanceledException or UnauthorizedAccessException or ObjectDisposedException) { }
        }
    }

    /// <summary>
    /// A project file: HEAD answers from the file's length without reading it, GET streams it in 64 KB pieces, and a file above
    /// <see cref="MaxFileBytes"/> gets 413 without being read.
    /// </summary>
    private async Task WriteFileAsync(NetworkStream stream, string path, bool sendBody, CancellationToken token)
    {
        await using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 1, FileOptions.Asynchronous);
        var length = file.Length;
        if (length > MaxFileBytes)
        {
            var text = Encoding.UTF8.GetBytes($"This file is {length / (1024 * 1024)} MB. The preview serves files up to {MaxFileBytes / (1024 * 1024)} MB.");
            await WriteAsync(stream, 413, "Content Too Large", "text/plain; charset=utf-8", text, sendBody, token).ConfigureAwait(false);
            return;
        }
        var head = $"HTTP/1.1 200 OK\r\nContent-Type: {ContentType(path)}\r\nContent-Length: {length}\r\nCache-Control: no-store\r\nX-Content-Type-Options: nosniff\r\nConnection: close\r\n\r\n";
        await stream.WriteAsync(Encoding.ASCII.GetBytes(head), token).ConfigureAwait(false);
        if (!sendBody) return;
        var buffer = new byte[65536];
        int read;
        while ((read = await file.ReadAsync(buffer, token).ConfigureAwait(false)) > 0)
            await stream.WriteAsync(buffer.AsMemory(0, read), token).ConfigureAwait(false);
    }

    private async Task WriteMediaAsync(NetworkStream stream, string request, bool sendBody, CancellationToken token)
    {
        await using var file = new FileStream(_media!, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 65536, FileOptions.Asynchronous);
        var length = file.Length;
        var start = 0L;
        var end = length - 1;
        var range = request.Split('\n').FirstOrDefault(line => line.StartsWith("Range:", StringComparison.OrdinalIgnoreCase));
        if (range is not null)
        {
            var match = System.Text.RegularExpressions.Regex.Match(range.Trim(), @"^Range:\s*bytes=(\d*)-(\d*)$", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
            var first = match.Groups[1].Value;
            var last = match.Groups[2].Value;
            if (!match.Success || (first.Length == 0
                ? !long.TryParse(last, out var suffix) || suffix <= 0 || (start = Math.Max(0, length - suffix)) >= length
                : !long.TryParse(first, out start) || start >= length || last.Length > 0 && (!long.TryParse(last, out end) || end < start)))
            {
                await stream.WriteAsync(Encoding.ASCII.GetBytes($"HTTP/1.1 416 Range Not Satisfiable\r\nContent-Range: bytes */{length}\r\nContent-Length: 0\r\nConnection: close\r\n\r\n"), token).ConfigureAwait(false);
                return;
            }
            end = Math.Min(end, length - 1);
        }
        var count = Math.Max(0, end - start + 1);
        var partial = range is not null;
        var type = Path.GetExtension(_media!).ToLowerInvariant() switch { ".mp4" => "video/mp4", ".webm" => "video/webm", _ => ContentType(_media!) };
        var response = $"HTTP/1.1 {(partial ? "206 Partial Content" : "200 OK")}\r\nContent-Type: {type}\r\nContent-Length: {count}\r\nAccept-Ranges: bytes\r\n"
            + (partial ? $"Content-Range: bytes {start}-{end}/{length}\r\n" : "") + "Cache-Control: no-store\r\nConnection: close\r\n\r\n";
        await stream.WriteAsync(Encoding.ASCII.GetBytes(response), token).ConfigureAwait(false);
        if (!sendBody) return;
        file.Position = start;
        var buffer = new byte[65536];
        while (count > 0)
        {
            var read = await file.ReadAsync(buffer.AsMemory(0, (int)Math.Min(count, buffer.Length)), token).ConfigureAwait(false);
            if (read == 0) return;
            await stream.WriteAsync(buffer.AsMemory(0, read), token).ConfigureAwait(false);
            count -= read;
        }
    }

    /// <summary>Counts one request against the window; false once the window is used up.</summary>
    internal bool AllowRequest()
    {
        var now = Environment.TickCount64;
        if (now - Interlocked.Read(ref _windowStarted) >= (long)RequestWindow.TotalMilliseconds)
        {
            Interlocked.Exchange(ref _windowStarted, now);
            Interlocked.Exchange(ref _windowCount, 0);
        }
        return Interlocked.Increment(ref _windowCount) <= MaxRequestsPerWindow;
    }

    /// <summary>Maps a request target to a file inside the folder, or null.</summary>
    internal string? Resolve(string target)
    {
        var path = target.Split('?', '#')[0];
        string decoded;
        try { decoded = Uri.UnescapeDataString(path); }
        catch (UriFormatException) { return null; }
        if (decoded.Contains('\0') || decoded.Contains(':')) return null;
        var segments = decoded.Replace('\\', '/').Split('/', StringSplitOptions.RemoveEmptyEntries);
        // Hidden files and folders (.env, .git, .ssh) are never served; neither is anything above the folder.
        if (segments.Any(segment => segment == ".." || segment.StartsWith('.'))) return null;
        string full;
        try { full = Path.GetFullPath(Path.Combine(_root, Path.Combine(segments))); }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException) { return null; }
        var comparison = OperatingSystem.IsLinux() ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase;
        if (!(full + Path.DirectorySeparatorChar).StartsWith(_root, comparison)) return null;
        if (Directory.Exists(full)) full = Path.Combine(full, "index.html");
        // A link (symbolic link or junction) inside the folder may lead anywhere: the same rule as outside reads, no link below the folder is
        // followed. The folder itself may be a link; the user chose it.
        if (Orchestration.OutsideReadPolicy.LinkBelow(_root, full) is not null) return null;
        return File.Exists(full) ? full : null;
    }

    /// <summary>
    /// Whether the request names this server: the Host header must be 127.0.0.1 with this port, exactly. A request without Host, or one naming
    /// another site, is not from a browser opening this address.
    /// </summary>
    internal bool IsOwnHost(string header)
    {
        foreach (var line in header.Split('\n'))
        {
            var trimmed = line.Trim();
            if (!trimmed.StartsWith("Host:", StringComparison.OrdinalIgnoreCase)) continue;
            return trimmed["Host:".Length..].Trim().Equals($"127.0.0.1:{Port}", StringComparison.OrdinalIgnoreCase);
        }
        return false;
    }

    private static async Task<string?> ReadHeaderAsync(NetworkStream stream, CancellationToken cancellationToken)
    {
        var buffer = new byte[8192];
        var total = 0;
        while (total < buffer.Length)
        {
            var read = await stream.ReadAsync(buffer.AsMemory(total), cancellationToken).ConfigureAwait(false);
            if (read == 0) break;
            total += read;
            var text = Encoding.ASCII.GetString(buffer, 0, total);
            if (text.Contains("\r\n\r\n", StringComparison.Ordinal) || text.Contains("\n\n", StringComparison.Ordinal)) return text;
        }
        return total > 0 ? Encoding.ASCII.GetString(buffer, 0, total) : null;
    }

    private static async Task WriteAsync(NetworkStream stream, int code, string reason, string type, byte[] body, bool includeBody, CancellationToken token)
    {
        var head = $"HTTP/1.1 {code} {reason}\r\nContent-Type: {type}\r\nContent-Length: {body.Length}\r\nCache-Control: no-store\r\nX-Content-Type-Options: nosniff\r\nConnection: close\r\n\r\n";
        await stream.WriteAsync(Encoding.ASCII.GetBytes(head), token).ConfigureAwait(false);
        if (includeBody) await stream.WriteAsync(body, token).ConfigureAwait(false);
    }

    internal static string ContentType(string file) => Path.GetExtension(file).ToLowerInvariant() switch
    {
        ".html" or ".htm" => "text/html; charset=utf-8",
        ".js" or ".mjs" => "text/javascript; charset=utf-8",
        ".css" => "text/css; charset=utf-8",
        ".json" or ".map" => "application/json; charset=utf-8",
        ".svg" => "image/svg+xml",
        ".png" => "image/png",
        ".jpg" or ".jpeg" => "image/jpeg",
        ".gif" => "image/gif",
        ".webp" => "image/webp",
        ".ico" => "image/x-icon",
        ".wasm" => "application/wasm",
        ".mp3" => "audio/mpeg",
        ".m4a" => "audio/mp4",
        ".aac" => "audio/aac",
        ".flac" => "audio/flac",
        ".ogg" => "audio/ogg",
        ".wav" => "audio/wav",
        ".mp4" => "video/mp4",
        ".webm" => "video/webm",
        ".woff" => "font/woff",
        ".woff2" => "font/woff2",
        ".ttf" => "font/ttf",
        ".glb" => "model/gltf-binary",
        ".stl" => "model/stl",
        ".obj" => "model/obj",
        ".gltf" => "model/gltf+json",
        ".txt" or ".md" => "text/plain; charset=utf-8",
        _ => "application/octet-stream",
    };

    public ValueTask DisposeAsync()
    {
        lock (_clientsGate) return new(_dispose ??= DisposeCoreAsync());
    }

    private async Task DisposeCoreAsync()
    {
        _stop.Cancel();
        _listener.Stop();
        Task[] handlers;
        lock (_clientsGate)
        {
            handlers = _clients.Values.ToArray();
            foreach (var client in _clients.Keys) client.Dispose();
        }
        try { await _loop.ConfigureAwait(false); } catch (Exception) { }
        try { await Task.WhenAll(handlers).WaitAsync(TimeSpan.FromSeconds(5)).ConfigureAwait(false); }
        catch (Exception ex) when (ex is OperationCanceledException or IOException or ObjectDisposedException or TimeoutException) { }
        lock (_clientsGate) _clients.Clear();
        _stop.Dispose();
    }
}
