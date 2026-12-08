using System.Security.Cryptography;
using Trex.Core.Sessions;
using Trex.Desktop.Ui;
using Avalonia;
using Avalonia.Controls;

namespace Trex.Desktop.Pages;

/// <summary>Persisted artifact identities reuse the existing Files/Preview owners and bounded image decoder.</summary>
public sealed class GeneratedArtifactView : UserControl
{
    private readonly ContentControl _picture = new() { MinHeight = 80 };
    private readonly CancellationTokenSource _cancel = new();
    private ImagePreview? _image;
    private InlineVideoPlayer? _video;
    public Task Completion { get; }

    public GeneratedArtifactView(MainWindow window, Artifact artifact, Session? origin = null)
    {
        origin ??= window.Workspace.Session;
        var status = Kit.Text("Opening your file…", "caption");
        var details = Kit.Column(8, Kit.Text(artifact.MediaType + (artifact.Operation.Length > 0 ? " · " + OperationWords(artifact.Operation) : ""), "small"),
            Kit.Selectable(artifact.Path, "small"), Kit.Text("SHA-256 · " + artifact.Sha256, "caption"),
            Kit.Text(artifact.Detail, "small"));
        Content = Kit.Card(Kit.Column(12, Kit.Text(artifact.Name, "subtitle"), _picture, status,
            Kit.Text($"{artifact.Width} × {artifact.Height}" + (artifact.Bytes is { } bytes ? $" · {bytes:N0} bytes" : "") + (artifact.DurationSeconds is { } duration ? $" · {duration:0.##} seconds" : ""), "small"),
            Kit.Wrap(Kit.Button("Open in Preview", () => window.WorkspacePanel.Open(artifact.Path), "subtle"),
                Kit.Button("Open in Files", () => window.ShowSurface(WorkspaceSurface.Files), "subtle"),
                window.WorkspacePanel.ArtifactActions(artifact.Path, includePreview: false),
                ImageAction(),
                Kit.Button("Regenerate", () => _ = RegenerateAsync(), "subtle")),
            new Expander { Header = "Identity and origin", Content = details }), 16);
        DetachedFromVisualTree += (_, _) => { _cancel.Cancel(); _image?.Dispose(); _video?.Dispose(); };
        Avalonia.Automation.AutomationProperties.SetName(this, "Generated artifact " + artifact.Name);
        Completion = LoadAsync();
        Button ImageAction()
        {
            var button = Kit.Button("Full-resolution image", () => _ = OpenImageAsync(), "subtle");
            button.IsVisible = artifact.MediaType.StartsWith("image/", StringComparison.Ordinal); return button;
        }
        async Task RegenerateAsync()
        {
            if (origin is null || window.Workspace.IsRunning) { window.Toast("A request is running", "Run it again when the request finishes.", ToastKind.Info); return; }
            try { await window.Workspace.StartAsync(origin.Request, continueFrom: origin, mode: Trex.Core.Orchestration.ChatMode.Build); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException or ArgumentException) { window.Toast("Regenerate failed", ex.Message, ToastKind.Error); }
        }
        async Task OpenImageAsync()
        {
            if (!artifact.MediaType.StartsWith("image/", StringComparison.Ordinal)) return;
            try
            {
                var bytes = await Task.Run(() =>
                {
                    Trex.Core.Memory.MemorySelectedFiles.DemandRegular(artifact.Path);
                    if (new FileInfo(artifact.Path).Length > Trex.Core.Attachments.FilePreviewService.MaxPreviewBytes) throw new InvalidDataException("Image exceeds its viewer limit.");
                    var value = File.ReadAllBytes(artifact.Path);
                    if (!Convert.ToHexString(SHA256.HashData(value)).Equals(artifact.Sha256, StringComparison.OrdinalIgnoreCase)) throw new InvalidDataException("Image changed since creation.");
                    return value;
                });
                if (artifact.MediaType == "image/svg+xml") bytes = await Task.Run(() => StaticSvgRenderer.Render(System.Text.Encoding.UTF8.GetString(bytes), _cancel.Token), _cancel.Token);
                var image = await ImagePreview.LoadBytesAsync(bytes, _cancel.Token, true);
                var viewer = new Window { Title = artifact.Name, Width = 1100, Height = 800, Content = image };
                viewer.Closed += (_, _) => image.Dispose(); viewer.Show(window);
            }
            catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException or NotSupportedException or OperationCanceledException) { window.Toast("The image could not be opened", ex.Message, ToastKind.Error); }
        }
        async Task LoadAsync()
        {
            try
            {
                var path = artifact.MediaType == "image/svg+xml" && artifact.PreviewPath.Length == 0 ? artifact.Path : artifact.PreviewPath;
                var snapshot = await Task.Run(() =>
                {
                    Trex.Core.Memory.MemorySelectedFiles.DemandRegular(artifact.Path);
                    if (new FileInfo(artifact.Path).Length > Trex.Core.Attachments.PreviewLimits.MaxVideoBytes) throw new InvalidDataException("Artifact exceeds the preview identity bound.");
                    // Open once and keep the immutable image bytes used for both identity and rendering.
                    byte[]? original = null;
                    using var file = File.OpenRead(artifact.Path);
                    if (artifact.MediaType.StartsWith("image/"))
                    {
                        if (file.Length > Trex.Core.Attachments.FilePreviewService.MaxPreviewBytes) throw new InvalidDataException("Image exceeds its preview bound.");
                        using var buffer = new MemoryStream(); file.CopyTo(buffer); original = buffer.ToArray();
                    }
                    var hash = original is null ? SHA256.HashData(file) : SHA256.HashData(original);
                    if (artifact.Sha256.Length > 0 && !Convert.ToHexString(hash).Equals(artifact.Sha256, StringComparison.OrdinalIgnoreCase)) throw new InvalidDataException("Artifact changed since creation. Open Files to inspect the current version.");
                    byte[]? picture = path == artifact.Path ? original : null;
                    if (path.Length > 0 && path != artifact.Path && artifact.PreviewSha256.Length > 0)
                    {
                        Trex.Core.Memory.MemorySelectedFiles.DemandRegular(path);
                        if (new FileInfo(path).Length > Trex.Core.Attachments.FilePreviewService.MaxPreviewBytes) throw new InvalidDataException("Preview exceeds its identity bound.");
                        picture = File.ReadAllBytes(path);
                        if (!Convert.ToHexString(SHA256.HashData(picture)).Equals(artifact.PreviewSha256, StringComparison.OrdinalIgnoreCase)) throw new InvalidDataException("Artifact preview changed since creation. Open the original in Files.");
                    }
                    return (original, picture);
                }, _cancel.Token);
                if (artifact.MediaType == "video/mp4" || artifact.MediaType.StartsWith("audio/", StringComparison.Ordinal) && InlineVideoPlayer.IsAudio(artifact.Path))
                {
                    _video = new InlineVideoPlayer(window, artifact.Path, artifact.Sha256);
                    _picture.Content = _video; await _video.Completion;
                    status.Text = "Saved. The player shows whether it plays."; return;
                }
                if (path.Length == 0) { status.Text = "Saved media file. Open in Files to inspect the original."; return; }
                var picture = snapshot.picture ?? throw new InvalidDataException("Preview identity is missing. Open the original in Files.");
                if (Path.GetExtension(path).Equals(".svg", StringComparison.OrdinalIgnoreCase)) picture = await Task.Run(() => StaticSvgRenderer.Render(System.Text.Encoding.UTF8.GetString(picture), _cancel.Token), _cancel.Token);
                _image = await ImagePreview.LoadBytesAsync(picture, _cancel.Token);
                if (_cancel.IsCancellationRequested) { _image.Dispose(); return; }
                _image.Height = 300; _picture.Content = _image; status.Text = "Preview shown. This does not check what the file contains.";
                if (artifact.MediaType == "image/svg+xml")
                {
                    if (snapshot.original is null || snapshot.original.Length > Trex.Core.Attachments.PreviewLimits.MaxSvgCharacters * 4L) throw new InvalidDataException("SVG source exceeds its disclosure bound.");
                    var source = System.Text.Encoding.UTF8.GetString(snapshot.original);
                    if (source.Length > Trex.Core.Attachments.PreviewLimits.MaxSvgCharacters) throw new InvalidDataException("SVG source exceeds its disclosure bound.");
                    details.Children.Add(new Expander { Header = "View source", Content = new ScrollViewer { MaxHeight = 260, Content = Kit.Selectable(source, "mono") } });
                }
            }
            catch (OperationCanceledException) { }
            catch (Exception error) when (error is IOException or InvalidDataException or UnauthorizedAccessException or NotSupportedException or ArgumentException)
            { status.Text = "Preview failed: " + error.Message + " Open Files to review or retry."; }
        }
    }

    public static Control? Build(MainWindow window, Session session)
    {
        var artifacts = session.Artifacts.Where(item => item.MediaType.Length > 0).OrderByDescending(item => item.MediaType == "video/mp4")
            .GroupBy(item => item.PreviewPath.Length > 0 ? item.PreviewPath : item.Path).Select(group => group.First()).Take(8).ToArray();
        return artifacts.Length == 0 ? null : Kit.Column(16, artifacts.Select(item => (Control)new GeneratedArtifactView(window, item, session)).ToArray());
    }

    /// <summary>A stored operation value in words. A value this does not know is shown as stored.</summary>
    private static string OperationWords(string operation) => operation switch
    {
        "deleted" => "Deleted",
        "created" => "Created",
        "modified" => "Changed",
        "updated" => "Changed",
        _ => operation,
    };
}
