using System.Text.Json;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using Trex.Core.Runtime;
using Trex.Desktop.Ui;

namespace Trex.Desktop.Pages;

/// <summary>What the page reports back: either it drew the model, or it could not and why, in a short code.</summary>
internal sealed record MeshViewerReport(bool Ready, int Triangles, int Textures, bool Animated, double FrameMs, string? Code, string Sentence);

/// <summary>
/// The 3D viewer. The model is drawn by the bundled three.js page in the system web view, on the graphics card, instead of by a
/// software renderer walking every triangle on the UI thread. The page reports a state and a code and nothing else: every sentence a
/// person reads is written here, so no engine or loader message can reach them.
/// </summary>
internal sealed class WebMeshPreview : UserControl, IDisposable
{
    /// <summary>The largest model this viewer opens. Above it the file is refused before it is read.</summary>
    internal const long MaximumBytes = 256L * 1024 * 1024;

    /// <summary>
    /// False in headless tests, where no thread can host a web view: the built-in viewer is what those tests are about, and this is the
    /// same switch DocumentWebView carries for the same reason. A machine whose web engine cannot start still goes through CreateAsync,
    /// which reports "no-engine" and falls back to the built-in viewer, so this changes nothing for a person.
    /// </summary>
    internal static bool UseNativeView { get; set; } = true;

    private readonly NativeWebView _view = new();
    private readonly LocalWebServer? _server;
    private readonly DispatcherTimer _poll;
    private readonly TaskCompletionSource<MeshViewerReport> _report = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly string _extension;
    private int _polls;
    private bool _disposed;

    /// <summary>Whether this viewer can open the file at all: a 3D format it carries a loader for, within its size.</summary>
    internal static bool CanShow(string path, out string extension)
    {
        extension = Path.GetExtension(path).ToLowerInvariant();
        return UseNativeView && MeshLoaderFor(extension) is not null && File.Exists(path) && new FileInfo(path).Length <= MaximumBytes;
    }

    /// <summary>The loader the bundled page uses for an extension, or null when it has none.</summary>
    internal static string? MeshLoaderFor(string extension) => extension switch
    {
        ".glb" or ".gltf" => "gltf",
        ".stl" => "stl",
        ".obj" => "obj",
        ".ply" => "ply",
        ".fbx" => "fbx",
        _ => null,
    };

    private WebMeshPreview(string modelPath, string extension, bool light, LocalWebServer server)
    {
        _extension = extension;
        _server = server;
        _view.HorizontalAlignment = HorizontalAlignment.Stretch;
        _view.VerticalAlignment = VerticalAlignment.Stretch;
        Content = _view;
        _poll = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(250) };
        _poll.Tick += (_, _) => _ = PollAsync();
        try
        {
            var theme = light ? "light" : "dark";
            // The page and the model both live under this run's random route, so the viewer is opened through UrlFor, never at the bare address.
            var address = new Uri(_server.UrlFor("viewer.html").AbsoluteUri + "?theme=" + theme + "&model=" + Uri.EscapeDataString(_server.UrlForFile(0).AbsolutePath));
            _view.Navigate(address);
            _poll.Start();
        }
        catch (Exception ex) { _report.TrySetResult(Unavailable(ex)); }
    }

    /// <summary>A viewer that never started: the person is told why instead of being left with an empty panel.</summary>
    private WebMeshPreview(string extension)
    {
        _extension = extension;
        _server = null;
        Content = _view;
        _poll = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(250) };
        _report.TrySetResult(Unavailable(new InvalidOperationException()));
    }

    /// <summary>Builds the viewer for one model. Never throws: a machine with no usable web engine reports why instead.</summary>
    internal static async Task<WebMeshPreview> CreateAsync(string cacheRoot, string modelPath, bool light, CancellationToken token)
    {
        var extension = Path.GetExtension(modelPath).ToLowerInvariant();
        LocalWebServer? server = null;
        try
        {
            var viewerRoot = await MeshViewerAssets.EnsureAsync(cacheRoot, token).ConfigureAwait(true);
            server = LocalWebServer.StartWithFiles(viewerRoot, [modelPath]);
            return new WebMeshPreview(modelPath, extension, light, server);
        }
        catch (Exception)
        {
            if (server is not null) _ = server.DisposeAsync().AsTask().ContinueWith(_ => { }, TaskScheduler.Default);
            return new WebMeshPreview(extension);
        }
    }

    private static MeshViewerReport Unavailable(Exception ex) => new(false, 0, 0, false, 0, "no-engine", SentenceFor("no-engine", ""));

    /// <summary>What the page said, once it has said it. Null while the model is still being read.</summary>
    internal MeshViewerReport? Report => _report.Task.IsCompletedSuccessfully ? _report.Task.Result : null;

    /// <summary>Completes once the page has drawn the model or said why it could not. Never faults.</summary>
    internal Task<MeshViewerReport> Completion => _report.Task;

    private async Task PollAsync()
    {
        if (_disposed || _report.Task.IsCompleted) { _poll.Stop(); return; }
        // Twenty seconds is far more than a model needs; after it, the machine is treated as unable to draw and the person is told so.
        if (++_polls > 80) { _poll.Stop(); _report.TrySetResult(Unavailable(new TimeoutException())); return; }
        string? raw;
        try { raw = await _view.InvokeScript("JSON.stringify(window.__trexViewer || null)").ConfigureAwait(true); }
        catch (Exception) { return; }
        if (string.IsNullOrWhiteSpace(raw) || raw is "null" or "\"null\"") return;
        var json = raw.Length > 1 && raw[0] == '"' ? JsonSerializer.Deserialize<string>(raw) : raw;
        if (string.IsNullOrWhiteSpace(json)) return;
        try
        {
            using var document = JsonDocument.Parse(json);
            var root = document.RootElement;
            var state = root.TryGetProperty("state", out var value) ? value.GetString() : null;
            if (state == "loading") return;
            if (state == "ready")
            {
                var triangles = root.TryGetProperty("triangles", out var t) && t.TryGetInt32(out var count) ? count : 0;
                var textures = root.TryGetProperty("textures", out var x) && x.TryGetInt32(out var maps) ? maps : 0;
                // Animated means a clip is actually playing, not that the file carries a skin: the page plays the first clip it finds.
                var animated = root.TryGetProperty("clips", out var s) && s.TryGetInt32(out var clips) && clips > 0;
                var frameMs = root.TryGetProperty("frameMs", out var f) && f.TryGetDouble(out var measured) ? measured : 0;
                _poll.Stop();
                _report.TrySetResult(new MeshViewerReport(true, triangles, textures, animated, frameMs, null, SentenceFor(null, _extension)));
                return;
            }
            if (state == "error")
            {
                var code = root.TryGetProperty("code", out var c) ? c.GetString() : null;
                _poll.Stop();
                _report.TrySetResult(new MeshViewerReport(false, 0, 0, false, 0, code, SentenceFor(code, _extension)));
            }
        }
        catch (JsonException) { }
    }

    internal void ResetView()
    {
        if (_disposed) return;
        try { _ = _view.InvokeScript("window.__trexReset && window.__trexReset()"); } catch (Exception) { }
    }

    /// <summary>
    /// The one sentence a person reads for a state. Every branch names what could not be read and what would work instead, and none of
    /// them repeats anything an engine or a loader said.
    /// </summary>
    internal static string SentenceFor(string? code, string extension) => code switch
    {
        "no-engine" => "This computer has no web view T-Rex can use, so the full 3D viewer cannot start. The built-in viewer can still show STL, OBJ and GLB models.",
        "no-webgl" => "This computer's web view cannot draw 3D. The built-in viewer can still show STL, OBJ and GLB models.",
        "empty" => "This file contains no triangles to show.",
        "unsupported-format" => $"T-Rex has no viewer for {Extension(extension)} files.",
        "unreadable" when extension == ".fbx" => "This FBX file could not be read. T-Rex reads FBX 7 and newer; an older file has to be exported again from the app that made it.",
        "unreadable" when extension is ".glb" or ".gltf" => "This glTF file could not be read. It may be damaged, or it may use a feature the viewer does not support.",
        "unreadable" when extension == ".ply" => "This PLY file could not be read. It may be damaged or incomplete.",
        "unreadable" => "This file could not be read as a 3D model. It may be damaged or incomplete.",
        _ => "This model could not be shown here.",
    };

    private static string Extension(string extension) => extension switch
    {
        ".glb" or ".gltf" => "glTF",
        ".stl" => "STL",
        ".obj" => "OBJ",
        ".ply" => "PLY",
        ".fbx" => "FBX",
        "" => "this",
        _ => extension.TrimStart('.').ToUpperInvariant(),
    };

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _poll.Stop();
        _report.TrySetResult(Unavailable(new ObjectDisposedException(nameof(WebMeshPreview))));
        try { (_view as IDisposable)?.Dispose(); } catch (Exception) { }
        if (_server is not null) _ = _server.DisposeAsync().AsTask().ContinueWith(_ => { }, TaskScheduler.Default);
    }
}
