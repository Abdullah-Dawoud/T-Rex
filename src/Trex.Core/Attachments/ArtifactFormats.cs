namespace Trex.Core.Attachments;

public enum ArtifactViewer { External, Image, Vector, Mesh, Media, Text, Document, NativeProject }

/// <param name="Loader">The loader the bundled 3D viewer uses for this file, or empty when the viewer has none for it.</param>
public sealed record ArtifactFormat(ArtifactViewer Viewer, string Label, string NativeTool = "", int DeliveryOrder = 8, string Loader = "");

/// <summary>Read-only format routing shared by saved outputs and local file previews.</summary>
public static class ArtifactFormats
{
    public static ArtifactFormat For(string path) => Path.GetExtension(path).ToLowerInvariant() switch
    {
        ".blend" => new(ArtifactViewer.NativeProject, "Blender project", "blender", 1),
        ".fbx" => new(ArtifactViewer.Mesh, "3D model", DeliveryOrder: 0, Loader: "fbx"),
        ".ply" => new(ArtifactViewer.Mesh, "3D model", DeliveryOrder: 0, Loader: "ply"),
        ".fcstd" => new(ArtifactViewer.NativeProject, "FreeCAD project", "freecad", 1),
        ".scad" => new(ArtifactViewer.Text, "OpenSCAD source", "openscad", 2),
        ".xcf" => new(ArtifactViewer.NativeProject, "GIMP project", "gimp", 1),
        ".stl" => new(ArtifactViewer.Mesh, "3D model", DeliveryOrder: 0, Loader: "stl"),
        ".obj" => new(ArtifactViewer.Mesh, "3D model", DeliveryOrder: 0, Loader: "obj"),
        ".glb" or ".gltf" => new(ArtifactViewer.Mesh, "3D model", DeliveryOrder: 0, Loader: "gltf"),
        ".mp4" or ".webm" => new(ArtifactViewer.Media, "Video", DeliveryOrder: 0),
        ".wav" or ".mp3" or ".flac" or ".ogg" or ".m4a" or ".aac" => new(ArtifactViewer.Media, "Audio", DeliveryOrder: 0),
        ".svg" => new(ArtifactViewer.Vector, "Vector graphic", "inkscape", 2),
        _ => AttachmentService.Classify(path) switch
        {
            AttachmentKind.Image => new(ArtifactViewer.Image, "Image", DeliveryOrder: 2),
            AttachmentKind.Pdf or AttachmentKind.Office => new(ArtifactViewer.Document, "Document", DeliveryOrder: 3),
            AttachmentKind.Text => new(ArtifactViewer.Text, "Text or source", DeliveryOrder: 5),
            AttachmentKind.Video => new(ArtifactViewer.External, "Video", DeliveryOrder: 3),
            _ => new(ArtifactViewer.External, "File"),
        },
    };
}
