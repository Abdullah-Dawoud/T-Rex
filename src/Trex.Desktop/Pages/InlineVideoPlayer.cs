using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Trex.Core.Memory;
using Trex.Desktop.Ui;
using Avalonia.Controls;
using Avalonia.Platform;
using Avalonia.Threading;

namespace Trex.Desktop.Pages;

/// <summary>Local-only playback through the existing native WebView2/system media decoder; no HTTP server or external browser.</summary>
public sealed class InlineVideoPlayer : UserControl, IDisposable
{
    private readonly MainWindow _window;
    private readonly string _path, _hash;
    private readonly bool _audio;
    private readonly Border _host = new() { MinHeight = 320, HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Stretch };
    private readonly TextBlock _status = Kit.Text("Opening verified video…", "caption");
    private NativeWebView? _view;
    private FileStream? _source;
    private Trex.Core.Runtime.LocalWebServer? _mediaServer;
    private Uri? _document;
    private readonly CancellationTokenSource _cancel = new();
    private bool _disposed;
    private readonly bool _expanded;
    private static int _expandedVerification;
    private bool _verificationStarted;
    public Task Completion { get; }
    public string PlaybackState { get; private set; } = "Opening";
    public string LastPlaybackEvidence { get; private set; } = "";

    public InlineVideoPlayer(MainWindow window, string path, string hash, bool expanded = false)
    {
        _window = window; _path = path; _hash = hash; _expanded = expanded;
        _audio = IsAudio(path);
        if (_audio) { _host.MinHeight = 0; _host.Height = 110; _status.Text = "Opening verified audio…"; }
        if (expanded && !_audio) _host.MinHeight = 600;
        // The picture takes every spare pixel. Controls are three icon buttons and one status line in a single slim row.
        var controls = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*"), ColumnSpacing = 6, Margin = new Avalonia.Thickness(0, 2, 0, 0) };
        controls.Children.Add(Kit.Row(0,
            Kit.IconButton(Icons.Play, "Play or pause", () => _ = Command("const v=document.querySelector('video,audio'); v.paused?v.play():v.pause();")),
            Kit.IconButton(Icons.Pause, "Mute or unmute", () => _ = Command("const v=document.querySelector('video,audio');v.muted=!v.muted;")),
            Kit.IconButton(Icons.Expand, _audio ? "Expand audio" : "Expand video", Expand)));
        _status.VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center;
        _status.TextTrimming = Avalonia.Media.TextTrimming.CharacterEllipsis;
        _status.MaxLines = 1;
        Grid.SetColumn(_status, 1); controls.Children.Add(_status);
        var layout = new DockPanel();
        DockPanel.SetDock(controls, Dock.Bottom);
        layout.Children.Add(controls); layout.Children.Add(_host);
        Content = layout;
        Avalonia.Automation.AutomationProperties.SetName(this, _audio ? "Inline audio player" : "Inline video player");
        AttachedToVisualTree += (_, _) => Dispatcher.UIThread.Post(() => { if (!_disposed) this.BringIntoView(); }, DispatcherPriority.Background);
        DetachedFromVisualTree += (_, _) => Dispose();
        _window.Dialogs.PropertyChanged += Overlay;
        _window.Palette.PropertyChanged += Overlay;
        Completion = LoadAsync();
    }

    public static async Task<FileStream> OpenVerifiedAsync(string path, string hash, CancellationToken token)
    {
        MemorySelectedFiles.DemandRegular(path);
        if ((!IsVideo(path) && !IsAudio(path)) || hash.Length is not (0 or 64)) throw new InvalidDataException("Playback requires a supported local media file.");
        var source = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 65536, FileOptions.Asynchronous);
        try
        {
            if (source.Length is < 16 or > Trex.Core.Attachments.PreviewLimits.MaxVideoBytes) throw new InvalidDataException("Video exceeds playback limits.");
            if (hash.Length > 0)
            {
                var actual = Convert.ToHexString(await SHA256.HashDataAsync(source, token).ConfigureAwait(false));
                if (!actual.Equals(hash, StringComparison.OrdinalIgnoreCase)) throw new InvalidDataException("Video changed since creation; playback was refused.");
            }
            return source;
        }
        catch { source.Dispose(); throw; }
    }

    private async Task LoadAsync()
    {
        try
        {
            var source = await Task.Run(() => OpenVerifiedAsync(_path, _hash, _cancel.Token), _cancel.Token);
            if (_disposed) { source.Dispose(); return; }
            _source = source;
            if (OperatingSystem.IsWindows() && Thread.CurrentThread.GetApartmentState() != ApartmentState.STA)
            {
                PlaybackState = "Unavailable"; _status.Text = "Native playback requires the desktop UI thread. Headless checks cannot verify playback."; return;
            }
            _mediaServer = Trex.Core.Runtime.LocalWebServer.StartMedia(_path, Document);
            _document = _mediaServer.MediaPage;
            _view = new NativeWebView();
            _view.AdapterCreated += (_, _) => _window.Workspace.Core.Log.Write("inline_media_adapter", new { file = _path });
            _view.EnvironmentRequested += (_, e) =>
            {
                if (e is WindowsWebView2EnvironmentRequestedEventArgs windows)
                    windows.UserDataFolder = Path.Combine(_window.Workspace.Core.Platform.Paths.CacheRoot, "media-webview");
            };
            _view.NavigationStarted += (_, e) => { if (e.Request is { } uri && uri != _document && uri.AbsoluteUri != "about:blank") e.Cancel = true; };
            _view.NewWindowRequested += (_, e) => e.Handled = true;
            _view.NavigationCompleted += (_, e) =>
            {
                _window.Workspace.Core.Log.Write("inline_media_navigation", new { success = e.IsSuccess, file = _path });
                if (!e.IsSuccess) { PlaybackState = "Failed"; _status.Text = "Video player could not load. Open file or retry playback."; }
                else _ = Command("window.reportPlaybackState?.();");
            };
            _view.WebMessageReceived += (_, e) => Receive(e.Body);
            _host.Child = _view;
            _view.Navigate(_document);
            // Metadata, not the navigation event, establishes decoder readiness.
            _ = MetadataDeadline();
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or InvalidOperationException or NotSupportedException or ArgumentException or System.Net.Sockets.SocketException)
        { PlaybackState = "Failed"; _status.Text = "Video playback unavailable: " + ex.Message; CloseBackend(); }
    }

    public static async Task SaveDocumentAsync(string folder, string file, string html, CancellationToken token)
    {
        if (Directory.Exists(folder)) MemorySelectedFiles.DemandRegular(folder); else Directory.CreateDirectory(folder);
        MemorySelectedFiles.DemandRegular(folder);
        if (!Path.GetFullPath(file).StartsWith(Path.GetFullPath(folder).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar,StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("Playback document must stay in its cache folder.");
        var temporary = Path.Combine(folder,".player-" + Guid.NewGuid().ToString("N") + ".tmp");
        try
        {
            token.ThrowIfCancellationRequested();
            if (!File.Exists(file))
            {
                await File.WriteAllTextAsync(temporary,html,new UTF8Encoding(false),token).ConfigureAwait(false);
                token.ThrowIfCancellationRequested();
                try { File.Move(temporary,file,false); }
                catch (IOException) when (File.Exists(file)) { /* Another preview atomically published the same immutable document. */ }
            }
            MemorySelectedFiles.DemandRegular(file);
            if (await File.ReadAllTextAsync(file,token).ConfigureAwait(false) != html) throw new InvalidDataException("Playback document integrity changed.");
        }
        finally { if (File.Exists(temporary)) File.Delete(temporary); }
    }

    private async Task MetadataDeadline()
    {
        try { await Task.Delay(TimeSpan.FromSeconds(20), _cancel.Token); if (!_disposed && PlaybackState == "Opening") { PlaybackState = "Failed"; _status.Text = "Video decoder did not become ready within 20 seconds. Reopen the preview to retry."; _window.Workspace.Core.Log.Write("inline_media_timeout", new { file = _path }); CloseBackend(); } }
        catch (OperationCanceledException) { }
    }

    private void Receive(string? message)
    {
        if (_disposed || message is null || message.Length > 4096) return;
        try
        {
            using var json = JsonDocument.Parse(message);
            var kind = json.RootElement.GetProperty("event").GetString();
            if (kind is not ("metadata" or "playing" or "pause" or "seeked" or "volumechange" or "error" or "verification")) return;
            LastPlaybackEvidence = message;
            PlaybackState = kind == "error" ? "Failed" : kind == "metadata" ? "Ready" : kind ?? "Ready";
            _status.Text = kind == "error" ? "The system decoder could not play this media. Export the original or retry." : (_audio ? "Audio" : "Video") + " ready · play, seek and volume controls are inside the preview.";
            _window.Workspace.Core.Log.Write("inline_media_playback", new { file = _path, expanded = _expanded, evidence = message });
            if (kind == "error") Dispatcher.UIThread.Post(CloseBackend);
            if (kind == "metadata" && !_verificationStarted && Environment.GetEnvironmentVariable("TREX_VERIFY_MEDIA_PLAYBACK") == "1")
            {
                _verificationStarted = true;
                _ = Command("window.verifyPlayback();");
            }
            if (kind == "verification" && Environment.GetEnvironmentVariable("TREX_VERIFY_MEDIA_PLAYBACK_EXIT") == "1")
            {
                if (!_expanded && Interlocked.CompareExchange(ref _expandedVerification, 1, 0) == 0) Dispatcher.UIThread.Post(Expand);
                else if (_expanded) Dispatcher.UIThread.Post(() => _window.Close());
            }
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException or KeyNotFoundException) { }
    }

    private async Task Command(string script)
    {
        if (_view is null || _disposed) return;
        try { await _view.InvokeScript(script).WaitAsync(TimeSpan.FromSeconds(5)); }
        catch (Exception ex) when (ex is InvalidOperationException or TimeoutException or NotSupportedException) { _status.Text = "Playback command could not complete. Retry after the video loads."; }
    }

    public void Expand()
    {
        if (_disposed) return;
        _ = Command("document.querySelector('video,audio').pause();");
        var player = new InlineVideoPlayer(_window, _path, _hash, true);
        var expanded = new Window { Title = _audio ? "T-Rex audio" : "T-Rex video", Width = 1120, Height = _audio ? 300 : 760, Content = player };
        expanded.Closed += (_, _) => player.Dispose(); expanded.Show(_window);
    }

    private void Overlay(object? sender, Avalonia.AvaloniaPropertyChangedEventArgs e)
    { if (_view is not null) _view.IsVisible = !_window.Dialogs.IsVisible && !_window.Palette.IsVisible; }

    public void Dispose()
    {
        if (_disposed) return; _disposed = true; _cancel.Cancel();
        _window.Dialogs.PropertyChanged -= Overlay; _window.Palette.PropertyChanged -= Overlay;
        // NativeWebView destroys its adapter on detach, releasing native decoder and browser resources.
        CloseBackend(); PlaybackState = "Closed";
    }

    private void CloseBackend()
    {
        _view?.Stop(); _host.Child = null; _view = null;
        if (_mediaServer is { } server) { _mediaServer = null; _ = server.DisposeAsync(); }
        _source?.Dispose(); _source = null;
    }

    public static string Document(Uri source)
    {
        if ((!source.IsFile && !(source.Scheme == Uri.UriSchemeHttp && source.IsLoopback))
            || (!IsVideo(source.LocalPath) && !IsAudio(source.LocalPath))) throw new ArgumentException("Playback requires a local MP4, WebM or supported audio file.");
        var encoded = WebUtility.HtmlEncode(source.AbsoluteUri);
        var audio = IsAudio(source.LocalPath);
        var tag = audio ? "audio" : "video";
        return """
            <!doctype html><html><head><meta charset="utf-8"><meta http-equiv="Content-Security-Policy" content="default-src 'none'; media-src 'self' file:; style-src 'unsafe-inline'; script-src 'nonce-trexplayer'; connect-src 'none'; object-src 'none'; base-uri 'none'"><style>html,body{margin:0;background:#10151d;height:100%;color:white}video{width:100%;height:100%;object-fit:contain}</style></head><body>
            """ + "<" + tag + " controls playsinline preload=\"metadata\" style=\"width:100%\" src=\"" + encoded + "\"></" + tag + ">" + """
            <script nonce="trexplayer">
            const v=document.querySelector('video,audio');
            const send=(event,extra={})=>{const body=JSON.stringify({event,time:v.currentTime,duration:Number.isFinite(v.duration)?v.duration:0,paused:v.paused,volume:v.volume,muted:v.muted,width:v.videoWidth,height:v.videoHeight,frames:v.getVideoPlaybackQuality?.().totalVideoFrames??0,...extra});if(window.chrome?.webview)window.chrome.webview.postMessage(body);else if(window.invokeCSharpAction)window.invokeCSharpAction(body)};
            for(const event of ['loadedmetadata','playing','pause','seeked','volumechange','error'])v.addEventListener(event,()=>send(event==='loadedmetadata'?'metadata':event));
            window.reportPlaybackState=()=>{if(v.error)send('error',{code:v.error.code});else if(v.readyState>=1)send('metadata');};
            window.verifyPlayback=async()=>{try{v.muted=true;const start=v.currentTime;await v.play();await new Promise(r=>setTimeout(r,700));const progressed=v.currentTime>start;v.pause();v.currentTime=Math.min(2,Math.max(0,v.duration-.5));v.volume=.35;await new Promise(r=>setTimeout(r,400));send('verification',{decoded:v.tagName==='AUDIO'?progressed:v.getVideoPlaybackQuality?.().totalVideoFrames>0});}catch(e){send('error',{detail:String(e).slice(0,200)})}};
            </script></body></html>
            """;
    }
    public static bool IsAudio(string path) => Path.GetExtension(path).ToLowerInvariant() is ".wav" or ".mp3" or ".flac" or ".ogg" or ".m4a" or ".aac";
    private static bool IsVideo(string path) => Path.GetExtension(path).ToLowerInvariant() is ".mp4" or ".webm";
}
