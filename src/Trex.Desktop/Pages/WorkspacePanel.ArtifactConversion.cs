using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using Trex.Core.Attachments;
using Trex.Core.Connections;
using Trex.Core.Memory;
using Trex.Desktop.Ui;

namespace Trex.Desktop.Pages;

public sealed partial class WorkspacePanel
{
    private static readonly SemaphoreSlim BlenderConversions = new(1);

    private async Task ConvertBlenderPreviewAsync(string path, string input, CancellationToken token)
    {
        var core = _workspace.Core;
        try
        {
            if (core.SafeMode || !core.Settings.Permissions.ReadFiles || !core.Settings.Permissions.RunCommands || !core.Settings.Approvals.AllowCommands)
                throw new InvalidOperationException("Preview conversion requires file and command access.");
            var blender = core.ProductionTools.Inspect(ProductionTools.FindDefinition("blender")!).Executable
                ?? throw new InvalidOperationException("Install Blender in Tools to create a geometry preview.");
            MemorySelectedFiles.DemandRegular(input);
            var file = new FileInfo(input);
            if (file.Length > 64 * 1024 * 1024) throw new InvalidDataException("This scene exceeds the 64 MB conversion limit.");
            var extension = file.Extension.ToLowerInvariant();
            var stamp = PreviewStamp(input);
            var identity = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes($"{input}|{stamp}|{blender}|{File.GetLastWriteTimeUtc(blender).Ticks}|glb-v3-color")));
            var root = Path.Combine(core.Platform.Paths.CacheRoot, "artifact-geometry");
            var cached = Path.Combine(root, identity + ".glb");
            if (!File.Exists(cached) && !await _window.ConfirmAsync("Create a local geometry preview?",
                "Blender will read the scene with automatic scripts disabled and save a GLB copy in T-Rex’s cache. Blender may read assets referenced by the scene.",
                "Create preview", "Cancel")) return;
            token.ThrowIfCancellationRequested();
            await BlenderConversions.WaitAsync(token);
            try
            {
                if (core.SafeMode || !core.Settings.Permissions.ReadFiles || !core.Settings.Permissions.RunCommands || !core.Settings.Approvals.AllowCommands)
                    throw new InvalidOperationException("Preview conversion permission changed.");
                if (!File.Exists(cached))
                {
                    Directory.CreateDirectory(root);
                    MemorySelectedFiles.DemandRegular(root);
                    var temporary = Path.Combine(root, Guid.NewGuid().ToString("N") + ".glb");
                    try
                    {
                        static string PythonPath(string fileName) =>
                            $"__import__('base64').b64decode('{Convert.ToBase64String(Encoding.UTF8.GetBytes(fileName))}').decode('utf-8')";
                        var import = extension switch
                        {
                            ".fbx" => $"bpy.ops.wm.read_factory_settings(use_empty=True); bpy.ops.import_scene.fbx(filepath={PythonPath(input)}, use_image_search=False, use_anim=False, use_custom_props=False); ",
                            ".ply" => $"bpy.ops.wm.read_factory_settings(use_empty=True); bpy.ops.wm.ply_import(filepath={PythonPath(input)}); ",
                            _ => "",
                        };
                        var arguments = new List<string> { "--background", "--factory-startup", "--disable-autoexec" };
                        if (extension == ".blend") arguments.Add(input);
                        arguments.AddRange(["--python-exit-code", "1", "--python-expr",
                            $"import bpy; {import}bpy.ops.export_scene.gltf(filepath={PythonPath(temporary)}, export_format='GLB', export_animations=False, export_materials='EXPORT')"]);
                        var result = await core.Runner.RunAsync(new()
                        {
                            FileName = blender, WorkingDirectory = root, Timeout = TimeSpan.FromSeconds(45), MaxCaptureChars = 4096,
                            Arguments = arguments,
                            Label = "Blender geometry preview",
                        }, token);
                        if (!result.Succeeded || PreviewStamp(input) != stamp) throw new InvalidDataException("Blender could not create a preview of the selected revision.");
                        _ = await Task.Run(() => StlMesh.ReadGltf(temporary, token), token);
                        File.Move(temporary, cached);
                        foreach (var old in new DirectoryInfo(root).EnumerateFiles("*.glb").OrderByDescending(item => item.LastWriteTimeUtc).Skip(24))
                            try { old.Delete(); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
                    }
                    finally { if (File.Exists(temporary)) File.Delete(temporary); }
                }
            }
            finally { BlenderConversions.Release(); }
            token.ThrowIfCancellationRequested();
            if (PreviewStamp(input) == stamp)
            {
                _pinnedVersion = true;
                ShowPreview(path, cached, geometryConversion: true);
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException or ArgumentException or InvalidOperationException
            or NotSupportedException or System.Text.Json.JsonException)
        { _window.Toast("Geometry preview unavailable", ex.Message, ToastKind.Info); }
    }

    private async Task OpenExternallyAsync(string path)
    {
        try
        {
            MemorySelectedFiles.DemandRegular(path);
            if (!File.Exists(path)) throw new FileNotFoundException("This artifact is no longer at its saved path.");
            if (!await _window.ConfirmAsync("Open in a native app?",
                $"Open {Path.GetFileName(path)} outside T-Rex. The receiving app uses its own trust settings.", "Open", "Cancel")) return;
            MemorySelectedFiles.DemandRegular(path);
            var format = ArtifactFormats.For(path);
            var core = _workspace.Core;
            if (format.NativeTool is "blender" && ProductionTools.FindDefinition(format.NativeTool) is { } tool
                && core.ProductionTools.Inspect(tool).Executable is { } executable)
            {
                var start = new ProcessStartInfo(executable) { WorkingDirectory = Path.GetDirectoryName(path)!, UseShellExecute = false, CreateNoWindow = true };
                start.ArgumentList.Add("--disable-autoexec");
                start.ArgumentList.Add(path);
                using var process = Process.Start(start);
            }
            else core.Platform.OpenPath(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception)
        { _window.Toast("Could not open the file", ex.Message, ToastKind.Error); }
    }
}
