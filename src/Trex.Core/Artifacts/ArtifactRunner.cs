using System.Diagnostics;
using Trex.Core.Agents;
using Trex.Core.Connections;
using Trex.Core.Platform;
using Trex.Core.Runtime;

namespace Trex.Core.Artifacts;

/// <summary>What running an artifact through an external tool does.</summary>
public enum ArtifactRunKind
{
    /// <summary>A tool renders the artifact to an image (for example a Blender scene camera render).</summary>
    Render,
    /// <summary>A tool converts the artifact to a format T-Rex can preview (for example CAD to STL).</summary>
    Convert,
    /// <summary>A runtime executes the file and its output is captured (scripts).</summary>
    Execute,
}

/// <summary>How T-Rex would run one artifact: which tool, why and what it produces.</summary>
public sealed record ArtifactRunPlan(ArtifactRunKind Kind, string ToolId, string ToolName, string Action, string Description, string? Executable)
{
    public bool ToolAvailable => Executable is not null;
}

public enum ArtifactRunStatus { Succeeded, Failed, ToolMissing, TimedOut, Cancelled }

/// <summary>
/// Outcome of a real external run. <see cref="Outputs"/> lists files the tool actually created;
/// nothing is reported as rendered or executed unless the process ran and the output exists.
/// </summary>
public sealed record ArtifactRunResult(ArtifactRunStatus Status, ArtifactRunPlan Plan, string CommandLine, int? ExitCode,
    string Stdout, string Stderr, IReadOnlyList<string> Outputs, TimeSpan Duration, string Message)
{
    public bool Succeeded => Status == ArtifactRunStatus.Succeeded;
}

/// <summary>
/// Runs or renders artifacts T-Rex cannot display itself, using installed applications in headless mode,
/// and captures their output for the Side Panel. Opening a file in an editor is never treated as a run.
/// </summary>
public sealed class ArtifactRunner(IPlatformService platform, ProcessRunner runner, ProductionTools? tools)
{
    public static readonly TimeSpan DefaultTimeout = TimeSpan.FromMinutes(3);

    private static readonly Dictionary<string, (ArtifactRunKind Kind, string Tool, string Action, string Description)> Formats = new(StringComparer.OrdinalIgnoreCase)
    {
        [".blend"] = (ArtifactRunKind.Render, "blender", "Render with Blender", "Renders frame 1 from the scene camera in the background (scripts in the file stay disabled)."),
        [".scad"] = (ArtifactRunKind.Render, "openscad", "Render with OpenSCAD", "Builds the model and renders a PNG view."),
        [".fcstd"] = (ArtifactRunKind.Convert, "freecad", "Convert with FreeCAD", "Exports the document's solids to STL for the 3D viewer."),
        [".step"] = (ArtifactRunKind.Convert, "freecad", "Convert with FreeCAD", "Reads the STEP solid and exports STL for the 3D viewer."),
        [".stp"] = (ArtifactRunKind.Convert, "freecad", "Convert with FreeCAD", "Reads the STEP solid and exports STL for the 3D viewer."),
        [".iges"] = (ArtifactRunKind.Convert, "freecad", "Convert with FreeCAD", "Reads the IGES geometry and exports STL for the 3D viewer."),
        [".igs"] = (ArtifactRunKind.Convert, "freecad", "Convert with FreeCAD", "Reads the IGES geometry and exports STL for the 3D viewer."),
        [".brep"] = (ArtifactRunKind.Convert, "freecad", "Convert with FreeCAD", "Reads the BREP shape and exports STL for the 3D viewer."),
        [".dxf"] = (ArtifactRunKind.Render, "inkscape", "Render with Inkscape", "Imports the drawing and exports a PNG."),
        [".py"] = (ArtifactRunKind.Execute, "python", "Run with Python", "Runs the script in its folder and captures its output."),
        [".ps1"] = (ArtifactRunKind.Execute, "powershell", "Run with PowerShell", "Runs the script with -NoProfile in its folder and captures its output."),
        [".js"] = (ArtifactRunKind.Execute, "node", "Run with Node.js", "Runs the script in its folder and captures its output."),
        [".mjs"] = (ArtifactRunKind.Execute, "node", "Run with Node.js", "Runs the script in its folder and captures its output."),
    };

    /// <summary>Extensions the runner knows how to hand to an external tool.</summary>
    public static IReadOnlyCollection<string> SupportedExtensions => Formats.Keys;

    /// <summary>The plan for a file, or null when T-Rex has no external runner for its type.</summary>
    public ArtifactRunPlan? Plan(string path)
    {
        if (!Formats.TryGetValue(Path.GetExtension(path), out var format)) return null;
        var name = format.Tool switch
        {
            "python" => "Python", "powershell" => "PowerShell", "node" => "Node.js",
            _ => ProductionTools.FindDefinition(format.Tool)?.Name ?? format.Tool,
        };
        return new ArtifactRunPlan(format.Kind, format.Tool, name, format.Action, format.Description, Locate(format.Tool));
    }

    private string? Locate(string tool) => tool switch
    {
        "python" => platform.FindExecutable("python") ?? platform.FindExecutable("python3") ?? platform.FindExecutable("py"),
        "powershell" => platform.FindExecutable("pwsh") ?? platform.FindExecutable("powershell"),
        "node" => platform.FindExecutable("node"),
        _ => ProductionTools.FindDefinition(tool) is { } definition
            ? tools?.Inspect(definition).Executable ?? ToolLocator.Locate(platform, definition.Id, definition.Commands) : null,
    };

    /// <summary>Command arguments for a plan. Output files go to <paramref name="outputFolder"/>, never next to the source.</summary>
    public static IReadOnlyList<string> Arguments(ArtifactRunPlan plan, string path, string outputFolder) => plan.ToolId switch
    {
        "blender" => ["--background", "--factory-startup", "--disable-autoexec", path,
            "--render-output", Path.Combine(outputFolder, "render_####"), "--render-format", "PNG", "--render-frame", "1"],
        "openscad" => ["-o", Path.Combine(outputFolder, "render.png"), "--imgsize=1200,900", "--autocenter", "--viewall", "--render", path],
        "freecad" => [Path.Combine(outputFolder, "export_stl.py")],
        "inkscape" => [path, "--export-type=png", "--export-filename=" + Path.Combine(outputFolder, "render.png")],
        "python" => ["-I", path],
        "powershell" => ["-NoLogo", "-NoProfile", "-NonInteractive", "-ExecutionPolicy", "Bypass", "-File", path],
        "node" => [path],
        _ => [path],
    };

    /// <summary>FreeCAD macro that exports every visible solid to one STL file. Paths are passed as Python string literals.</summary>
    internal static string FreeCadExportScript(string source, string target) => $$"""
        import FreeCAD, Part, Mesh, os
        source = {{PythonString(source)}}
        target = {{PythonString(target)}}
        extension = os.path.splitext(source)[1].lower()
        shapes = []
        if extension == ".fcstd":
            document = FreeCAD.openDocument(source)
            document.recompute()
            for item in document.Objects:
                shape = getattr(item, "Shape", None)
                if shape is not None and not shape.isNull() and len(shape.Faces) > 0:
                    shapes.append(shape)
        else:
            shape = Part.Shape()
            shape.read(source)
            shapes.append(shape)
        if not shapes:
            raise SystemExit("No solid or surface geometry found.")
        mesh = Mesh.Mesh()
        for shape in shapes:
            mesh.addFacets(shape.tessellate(0.1))
        mesh.write(target)
        print("Exported %d facets to STL" % mesh.CountFacets)
        """;

    private static string PythonString(string value) => "r'" + value.Replace("'", "\\'") + "'";

    public async Task<ArtifactRunResult> RunAsync(string path, string outputFolder, CancellationToken cancellationToken, TimeSpan? timeout = null)
    {
        var plan = Plan(path) ?? throw new NotSupportedException("T-Rex has no external runner for " + Path.GetExtension(path) + " files.");
        if (plan.Executable is null)
            return new(ArtifactRunStatus.ToolMissing, plan, "", null, "", "", [], TimeSpan.Zero,
                $"{plan.ToolName} is not installed or not found. Install it (Connections > Production tools) to {plan.Action.ToLowerInvariant()}.");
        if (!File.Exists(path)) throw new FileNotFoundException("The artifact no longer exists.", path);
        Directory.CreateDirectory(outputFolder);
        foreach (var stale in Directory.EnumerateFiles(outputFolder)) File.Delete(stale);
        if (plan.ToolId == "freecad")
            await File.WriteAllTextAsync(Path.Combine(outputFolder, "export_stl.py"), FreeCadExportScript(path, Path.Combine(outputFolder, "model.stl")), cancellationToken).ConfigureAwait(false);
        var watch = Stopwatch.StartNew();
        var result = await runner.RunAsync(new ProcessRequest
        {
            FileName = plan.Executable, Arguments = Arguments(plan, path, outputFolder),
            WorkingDirectory = Path.GetDirectoryName(Path.GetFullPath(path)) ?? outputFolder,
            Timeout = timeout ?? DefaultTimeout, Label = plan.Action, MaxCaptureChars = 512 * 1024,
        }, cancellationToken).ConfigureAwait(false);
        watch.Stop();
        var outputs = Directory.EnumerateFiles(outputFolder)
            .Where(file => !file.EndsWith("export_stl.py", StringComparison.OrdinalIgnoreCase))
            .OrderBy(file => file, StringComparer.OrdinalIgnoreCase).ToArray();
        var status = cancellationToken.IsCancellationRequested ? ArtifactRunStatus.Cancelled
            : result.Outcome == ProcessOutcome.TimedOut ? ArtifactRunStatus.TimedOut
            : result.Succeeded && (plan.Kind == ArtifactRunKind.Execute || outputs.Length > 0) ? ArtifactRunStatus.Succeeded
            : ArtifactRunStatus.Failed;
        var message = status switch
        {
            ArtifactRunStatus.Succeeded => plan.Kind switch
            {
                ArtifactRunKind.Render => $"Rendered with {plan.ToolName}.",
                ArtifactRunKind.Convert => $"Converted with {plan.ToolName}.",
                _ => $"Ran with {plan.ToolName}. Exit code {result.ExitCode ?? 0}.",
            },
            ArtifactRunStatus.TimedOut => $"{plan.ToolName} did not finish within {(timeout ?? DefaultTimeout).TotalMinutes:0} minutes and was stopped.",
            ArtifactRunStatus.Cancelled => "Stopped. The process was terminated.",
            _ => result.Succeeded ? $"{plan.ToolName} finished but produced no output file." : $"{plan.ToolName} failed" + (result.ExitCode is { } code ? $" with exit code {code}." : ": " + result.ErrorMessage),
        };
        return new(status, plan, Redactor.Redact(result.CommandLine), result.ExitCode, Redactor.Redact(result.Stdout), Redactor.Redact(result.Stderr), outputs, watch.Elapsed, message);
    }
}
