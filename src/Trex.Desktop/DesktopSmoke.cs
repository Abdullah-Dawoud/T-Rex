using System.Text.Json;
using Trex.Core.Attachments;
using Trex.Core.Memory;
using Trex.Core.Projects;
using Trex.Desktop.Pages;
using Avalonia.Controls;
using Avalonia.Threading;
using Avalonia.VisualTree;

namespace Trex.Desktop;

internal static class DesktopSmoke
{
    internal static async Task RunAsync(MainWindow window)
    {
        Program.StartupLog("smoke_window_visible", window.IsVisible ? "true" : "false");
        try
        {
            var path = Environment.GetEnvironmentVariable("TREX_SMOKE_PREVIEW");
            if (string.IsNullOrWhiteSpace(path)) return;
            var dataRoot = window.Workspace.Core.Platform.Paths.DataRoot;
            if (!Path.IsPathFullyQualified(path) || !ProjectScanner.IsInside(dataRoot, path))
                throw new InvalidDataException("Preview smoke fixtures must be inside the explicit test profile.");
            MemorySelectedFiles.DemandRegular(path);
            var panel = window.WorkspacePanel;
            panel.Open(path);
            await panel.PreviewCompletion.WaitAsync(TimeSpan.FromSeconds(12));
            await Dispatcher.UIThread.InvokeAsync(window.UpdateLayout, DispatcherPriority.Loaded);
            var rendered = ArtifactFormats.For(path).Viewer switch
            {
                ArtifactViewer.Media => await VerifyMediaAsync(panel),
                ArtifactViewer.Image => panel.GetVisualDescendants().OfType<ImagePreview>().Any(item => item.IsVisible),
                // The web viewer draws the model, and the built-in renderer stands in when this machine has no web view to run it.
                ArtifactViewer.Mesh => panel.GetVisualDescendants().OfType<WebMeshPreview>().Any(item => item.IsVisible)
                    || panel.GetVisualDescendants().OfType<MeshPreview>().Any(item => item.IsVisible),
                ArtifactViewer.Text => panel.GetVisualDescendants().OfType<SelectableTextBlock>()
                    .Any(item => item.IsVisible && item.Text?.Contains("TREX_RENDER_PROBE", StringComparison.Ordinal) == true),
                _ => false,
            };
            var mesh = panel.GetVisualDescendants().OfType<WebMeshPreview>().FirstOrDefault()?.Report;
            var timing = mesh is { Ready: true } ? $"; frameMs={mesh.FrameMs:0.0}; triangles={mesh.Triangles}; animated={mesh.Animated}" : "";
            Program.StartupLog("smoke_preview", $"{Path.GetExtension(path)}; rendered={rendered}{timing}");
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidOperationException or TimeoutException
            or ArgumentException or NotSupportedException)
        {
            Program.StartupLog("smoke_preview_failed", error.Message);
        }
        finally
        {
            // A screenshot run keeps the window up for a moment so the drawn frame can be captured; an ordinary smoke run closes at once.
            if (int.TryParse(Environment.GetEnvironmentVariable("TREX_SMOKE_HOLD_MS"), out var hold) && hold > 0)
                await Task.Delay(Math.Min(hold, 30_000));
            window.Close();
        }
    }

    private static async Task<bool> VerifyMediaAsync(WorkspacePanel panel)
    {
        var player = panel.GetVisualDescendants().OfType<InlineVideoPlayer>().FirstOrDefault(item => item.IsVisible);
        if (player is null) return false;
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(22));
        try
        {
            while (player.PlaybackState is not ("Failed" or "Unavailable" or "Closed"))
            {
                if (player.PlaybackState == "verification")
                {
                    using var evidence = JsonDocument.Parse(player.LastPlaybackEvidence);
                    return evidence.RootElement.GetProperty("decoded").ValueKind == JsonValueKind.True;
                }
                await Task.Delay(80, deadline.Token);
            }
        }
        catch (OperationCanceledException) when (deadline.IsCancellationRequested) { }
        return false;
    }
}
