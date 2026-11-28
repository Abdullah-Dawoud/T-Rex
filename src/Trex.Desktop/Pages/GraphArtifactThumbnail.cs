using System.Security.Cryptography;
using Trex.Core.Attachments;
using Trex.Core.Memory;
using Avalonia.Controls;

namespace Trex.Desktop.Pages;

internal sealed class GraphArtifactThumbnail : ContentControl
{
    private static readonly SemaphoreSlim PreviewWorkers = new(3);
    private CancellationTokenSource? _load;

    public GraphArtifactThumbnail(AgentGraphNode artifact)
    {
        Height = 78;
        IsHitTestVisible = false;
        Avalonia.Automation.AutomationProperties.SetName(this, "Output thumbnail");
        Loaded += async (_, _) =>
        {
            if (_load is not null) return;
            using var load = new CancellationTokenSource();
            _load = load;
            try
            {
                await PreviewWorkers.WaitAsync(load.Token);
                try
                {
                    ImagePreview preview;
                    var svg = Path.GetExtension(artifact.ThumbnailPath).Equals(".svg", StringComparison.OrdinalIgnoreCase);
                    if (artifact.ThumbnailSha256.Length == 64 || svg)
                    {
                        var bytes = await Task.Run(() => ReadVerified(artifact), load.Token);
                        if (svg) bytes = await Task.Run(() => Trex.Desktop.Ui.StaticSvgRenderer.Render(
                            System.Text.Encoding.UTF8.GetString(bytes), load.Token), load.Token);
                        preview = await ImagePreview.LoadBytesAsync(bytes, load.Token, maxEdge: 192);
                    }
                    else preview = await ImagePreview.LoadAsync(artifact.ThumbnailPath, load.Token, maxEdge: 192);
                    if (load.IsCancellationRequested) preview.Dispose();
                    else
                    {
                        preview.ShowThumbnail(artifact.ThumbnailSha256.Length == 64 ? "Verified output thumbnail" : "Current project file thumbnail");
                        Content = preview;
                    }
                }
                finally { PreviewWorkers.Release(); }
            }
            catch (OperationCanceledException) when (load.IsCancellationRequested) { }
            catch (Exception ex) when (ex is IOException or InvalidDataException or ArgumentException
                or UnauthorizedAccessException or NotSupportedException)
            {
                if (!load.IsCancellationRequested) Content = Trex.Desktop.Ui.Kit.Text("Preview unavailable", "caption");
            }
            finally { if (_load == load) _load = null; }
        };
        Unloaded += (_, _) =>
        {
            _load?.Cancel();
            _load = null;
            (Content as ImagePreview)?.Dispose();
            Content = null;
        };
    }

    private static byte[] ReadVerified(AgentGraphNode artifact)
    {
        var path = artifact.ThumbnailPath;
        MemorySelectedFiles.DemandRegular(path);
        using var file = File.OpenRead(path);
        if (file.Length > FilePreviewService.MaxPreviewBytes) throw new InvalidDataException("Preview exceeds its size limit.");
        var bytes = new byte[(int)file.Length];
        file.ReadExactly(bytes);
        if (artifact.ThumbnailSha256.Length == 64
            && !Convert.ToHexString(SHA256.HashData(bytes)).Equals(artifact.ThumbnailSha256, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("Preview changed since it was recorded.");
        return bytes;
    }
}
