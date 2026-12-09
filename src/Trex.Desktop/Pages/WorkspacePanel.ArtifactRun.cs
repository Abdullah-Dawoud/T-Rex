using System.Security.Cryptography;
using System.Text;
using Trex.Core.Artifacts;
using Trex.Core.Attachments;
using Trex.Desktop.Ui;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;

namespace Trex.Desktop.Pages;

/// <summary>
/// Runs or renders artifacts that T-Rex cannot display itself through the matching installed application,
/// then shows the captured result (image, 3D mesh, console output) inside the Side Panel.
/// </summary>
public sealed partial class WorkspacePanel
{
    private ArtifactRunner? _artifactRunner;
    private CancellationTokenSource? _artifactRun;
    internal ArtifactRunner ArtifactRunner => _artifactRunner ??= new ArtifactRunner(_workspace.Core.Platform, _workspace.Core.Runner, _workspace.Core.ProductionTools);
    /// <summary>Completes when the latest artifact run has been shown (used by tests).</summary>
    public Task ArtifactRunCompletion { get; private set; } = Task.CompletedTask;
    public ArtifactRunResult? LastArtifactRun { get; private set; }

    internal string ArtifactRunFolder(string path)
    {
        var hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(Path.GetFullPath(path).ToLowerInvariant())))[..16];
        return Path.Combine(_workspace.Core.Platform.Paths.DataRoot, "cache", "artifact-runs", hash);
    }

    /// <summary>Primary action for files T-Rex previews through another application, or null.</summary>
    private Control? ArtifactRunButton(string path)
    {
        if (ArtifactRunner.Plan(path) is not { } plan) return null;
        var button = Kit.Button(plan.Action, () => RunArtifact(path), plan.ToolAvailable ? "primary" : "subtle",
            plan.Kind == ArtifactRunKind.Execute ? Icons.Play : Icons.Eye,
            plan.ToolAvailable ? plan.Description : $"{plan.ToolName} is not installed. {plan.Description}");
        button.Name = "ArtifactRunButton";
        AutomationProperties.SetName(button, plan.Action);
        return button;
    }

    public void RunArtifact(string path)
    {
        _artifactRun?.Cancel();
        _artifactRun?.Dispose();
        var cancellation = _artifactRun = new CancellationTokenSource();
        var plan = ArtifactRunner.Plan(path);
        // "Stop this preview", so it cannot read as a second Stop for the chat run when both are on screen.
        var stop = Kit.Button("Stop this preview", () => cancellation.Cancel(), "subtle", Icons.Stop, "Stop this preview");
        stop.Name = "ArtifactRunStop";
        var progress = new ProgressBar { IsIndeterminate = true, Height = 3, MinHeight = 3 };
        _preview.Content = new Border { Padding = new Thickness(16), Child = Kit.Column(10, PreviewHeader(path),
            Kit.Text($"{plan?.Action ?? "Running"} · {plan?.ToolName}", "small"), progress,
            Kit.Text(plan?.Description ?? "", "caption", "Text2Brush"), stop) };
        ArtifactRunCompletion = RunArtifactAsync(path, cancellation.Token);
    }

    private async Task RunArtifactAsync(string path, CancellationToken token)
    {
        ArtifactRunResult result;
        try
        {
            result = await Task.Run(() => ArtifactRunner.RunAsync(path, ArtifactRunFolder(path), token), CancellationToken.None);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException or InvalidOperationException)
        {
            _preview.Content = Kit.Column(8, PreviewHeader(path), Kit.Badge("Could not run", Tone.Danger), Kit.Selectable(Trex.Core.Runtime.Redactor.Redact(ex.Message), "small"));
            return;
        }
        LastArtifactRun = result;
        _workspace.Core.Log.Write("artifact_run", new { tool = result.Plan.ToolId, status = result.Status.ToString(), exit = result.ExitCode, outputs = result.Outputs.Count });
        await ShowArtifactRunAsync(path, result);
    }

    private async Task ShowArtifactRunAsync(string path, ArtifactRunResult result)
    {
        var (label, tone) = result.Status switch
        {
            ArtifactRunStatus.Succeeded => (result.Plan.Kind switch { ArtifactRunKind.Render => "Rendered", ArtifactRunKind.Convert => "Converted", _ => "Executed" }, Tone.Success),
            ArtifactRunStatus.ToolMissing => ("Tool not installed", Tone.Warning),
            ArtifactRunStatus.TimedOut => ("Timed out", Tone.Danger),
            ArtifactRunStatus.Cancelled => ("Stopped", Tone.Warning),
            _ => ("Failed", Tone.Danger),
        };
        var summary = Kit.Row(8, Kit.Badge(label, tone), Kit.Text(result.Message, "small"));
        var facts = Kit.Text(string.Join(" · ", new[] { result.Plan.ToolName, result.ExitCode is { } code ? "exit " + code : "",
            result.Duration > TimeSpan.Zero ? TaskContributionProjection.Precise(result.Duration.TotalSeconds) : "", result.Outputs.Count > 0 ? $"{result.Outputs.Count} output file(s)" : "" }
            .Where(part => part.Length > 0)), "caption", "Text2Brush");
        var column = Kit.Column(10, PreviewHeader(path), summary, facts);
        foreach (var output in result.Outputs.Take(4))
        {
            var extension = Path.GetExtension(output).ToLowerInvariant();
            try
            {
                if (AttachmentService.Classify(output) == AttachmentKind.Image)
                {
                    var image = await ImagePreview.LoadAsync(output, CancellationToken.None);
                    image.Height = 340;
                    _previewImages.Add(image);
                    column.Children.Add(image);
                }
                else if (extension == ".stl")
                {
                    var mesh = await Task.Run(() => StlMesh.Read(output, CancellationToken.None));
                    var viewer = new MeshPreview(mesh) { Height = 360 };
                    column.Children.Add(Kit.Text($"3D preview · {mesh.TriangleCount:N0} triangles · drag to rotate, wheel to zoom", "caption", "Text2Brush"));
                    column.Children.Add(viewer);
                }
            }
            catch (Exception ex) when (ex is IOException or InvalidDataException or ArgumentException or InvalidOperationException or NotSupportedException)
            {
                column.Children.Add(Kit.Text("Output could not be displayed: " + Trex.Core.Runtime.Redactor.Redact(ex.Message), "caption", "WarningBrush"));
            }
        }
        if (result.Stdout.Trim().Length > 0 || result.Stderr.Trim().Length > 0)
        {
            var console = new StringBuilder();
            if (result.Stdout.Trim().Length > 0) console.AppendLine(result.Stdout.TrimEnd());
            if (result.Stderr.Trim().Length > 0) console.AppendLine().AppendLine("stderr:").AppendLine(result.Stderr.TrimEnd());
            var text = Kit.Selectable(console.ToString().Length > 60_000 ? console.ToString()[^60_000..] : console.ToString(), "mono");
            text.TextWrapping = TextWrapping.Wrap;
            text.Name = "ArtifactRunOutput";
            var box = new Border { Child = new ScrollViewer { Content = text, MaxHeight = 320 }, Padding = new Thickness(10, 8), CornerRadius = new CornerRadius(6) };
            box.Res(Border.BackgroundProperty, "TerminalSurfaceBrush");
            var outputSection = Ui.Disclosure.Create("Console output", box, open: result.Plan.Kind == ArtifactRunKind.Execute || !result.Succeeded);
            column.Children.Add(outputSection);
        }
        if (result.CommandLine.Length > 0) column.Children.Add(Ui.Disclosure.Create("Command", Kit.Selectable(result.CommandLine, "mono")));
        column.Children.Add(Kit.Wrap(
            Kit.Button("Run again", () => RunArtifact(path), "subtle", Icons.Refresh),
            result.Outputs.Count > 0 ? Kit.Button("Open output folder", () => _workspace.Core.Platform.OpenPath(Path.GetDirectoryName(result.Outputs[0])!), "subtle", Icons.Folder) : null,
            Kit.Button("Open in " + result.Plan.ToolName, () => _ = OpenExternallyAsync(path), "subtle", Icons.External)));
        _preview.Content = new ScrollViewer { Content = new Border { Padding = new Thickness(16), Child = column } };
    }
}
