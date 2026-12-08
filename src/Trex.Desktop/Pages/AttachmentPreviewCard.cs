using Trex.Core;
using Trex.Core.Attachments;
using Trex.Core.Memory;
using Trex.Desktop.Ui;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;

namespace Trex.Desktop.Pages;

/// <summary>A retained, bounded local preview. Detachment cancels work and releases decoded pixels.</summary>
public sealed class AttachmentPreviewCard : Border, IDisposable
{
    private readonly TrexCore _core;
    private readonly Attachment _attachment;
    private readonly ContentControl _poster = new() { Width = 72, Height = 54, IsHitTestVisible = false };
    private readonly TextBlock _metadata = Kit.Text("Reading file…", "caption");
    private readonly TextBlock _status = Kit.Text("", "caption");
    private CancellationTokenSource? _load;
    private ImagePreview? _image;
    public string PreviewState { get; private set; } = "Pending";
    public Task Completion { get; private set; } = Task.CompletedTask;

    public AttachmentPreviewCard(TrexCore core, Attachment attachment, Action open, Action? remove = null)
    {
        _core = core; _attachment = attachment;
        _metadata.MaxWidth = 180; _status.MaxWidth = 180; _status.MaxLines = 2;
        CornerRadius = new CornerRadius(8); BorderThickness = new Thickness(1);
        Margin = new Thickness(0, 0, 6, 6);
        this.Res(BorderBrushProperty, "BorderBrush"); this.Res(BackgroundProperty, "Surface2Brush");
        ResetPoster();
        var name = Kit.Text(attachment.Name, "small").Trimmed(180);
        var button = new Button { Padding = new Thickness(8, 6), Content = Kit.Row(8, _poster, Kit.Column(2, name, _metadata, _status)) };
        button.Classes.Add("subtle"); button.Click += (_, _) => open();
        AutomationProperties.SetName(button, "Preview " + attachment.Name);
        ToolTip.SetTip(button, "Open larger preview in the workspace panel");
        Child = remove is null ? button : Kit.Row(0, button, Kit.IconButton(Icons.Close, "Remove " + attachment.Name, remove));
        AttachedToVisualTree += (_, _) => Start();
        DetachedFromVisualTree += (_, _) => Dispose();
    }

    public void Start()
    {
        if (_load is not null) return;
        _load = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        Completion = LoadAsync(_load);
    }

    private async Task LoadAsync(CancellationTokenSource operation)
    {
        var token = operation.Token;
        ImagePreview? decoded = null;
        try
        {
            PreviewState = "Loading";
            if (!_core.Settings.Permissions.ReadFiles) throw new UnauthorizedAccessException("File access is disabled.");
            var size = await Task.Run(() => { MemorySelectedFiles.DemandRegular(_attachment.Path); return new FileInfo(_attachment.Path).Length; }, token).WaitAsync(token);
            token.ThrowIfCancellationRequested();
            _metadata.Text = AttachmentService.KindLabel(_attachment.Kind) + " · " + FormatSize(size);
            string? poster = _attachment.Kind == AttachmentKind.Image ? _attachment.Path : null;
            if (_attachment.Kind == AttachmentKind.Video)
            {
                var video = await AttachmentVideoPoster.LoadAsync(_core, _attachment.Path, token);
                token.ThrowIfCancellationRequested();
                poster = video.PosterPath;
                if (video.Duration is { } duration) _metadata.Text += " · " + duration.ToString(@"hh\:mm\:ss");
                _status.Text = "Video poster unavailable · Open video";
                ToolTip.SetTip(_status, video.Detail);
            }
            if (poster is not null)
            {
                var preview = ImagePreview.LoadAsync(poster, token, 192);
                try { decoded = await preview.WaitAsync(token); }
                catch (OperationCanceledException) { _ = DisposeLatePreviewAsync(preview); throw; }
                token.ThrowIfCancellationRequested();
                if (!ReferenceEquals(_load, operation)) return;
                decoded.ShowThumbnail("Attachment thumbnail, " + _attachment.Name);
                _image = decoded; decoded = null; _poster.Content = _image;
                _status.Text = _attachment.Kind == AttachmentKind.Video ? "Video poster · Open preview" : "Open preview";
            }
            else if (_attachment.Kind != AttachmentKind.Video) _status.Text = "Open preview";
            PreviewState = "Complete";
        }
        catch (OperationCanceledException)
        {
            if (ReferenceEquals(_load, operation)) { PreviewState = "Cancelled"; _status.Text = "Preview took too long · Open file"; }
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException or ArgumentException or NotSupportedException or System.Security.SecurityException or InvalidOperationException)
        {
            if (ReferenceEquals(_load, operation))
            {
                PreviewState = "Unavailable";
                // A permission that is off is not a broken file, and the card is the only place that says so.
                _status.Text = ex is UnauthorizedAccessException ? "Preview needs file access, which is off" : "Preview unavailable · Open file";
                _metadata.Text = AttachmentService.KindLabel(_attachment.Kind);
            }
        }
        finally { decoded?.Dispose(); }
    }

    private void ResetPoster() => _poster.Content = Kit.Icon(_attachment.Kind == AttachmentKind.Video ? Icons.Play : Icons.Copy, 26);
    private static async Task DisposeLatePreviewAsync(Task<ImagePreview> preview)
    {
        try { (await preview).Dispose(); }
        catch (Exception) { /* The card already displays its terminal fallback. */ }
    }
    public void Dispose()
    {
        var operation = _load; _load = null;
        operation?.Cancel(); operation?.Dispose();
        _image?.Dispose(); _image = null; ResetPoster();
        PreviewState = "Cancelled";
    }

    private static string FormatSize(long bytes) => bytes switch
    {
        >= 1024 * 1024 => $"{bytes / 1024d / 1024:0.#} MB",
        >= 1024 => $"{bytes / 1024d:0} KB",
        _ => $"{bytes} bytes",
    };
}
