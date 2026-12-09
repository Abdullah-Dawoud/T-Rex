using Trex.Core.Attachments;
using Trex.Desktop.Pages;
using Trex.Desktop.Ui;
using Xunit;

namespace Trex.Desktop.Tests;

/// <summary>
/// The 3D viewer opens every format it carries a loader for, and the one format it cannot read at all keeps Blender as its only route.
/// Every failure the page can report maps to a sentence T-Rex wrote, never to anything an engine or a loader said.
/// </summary>
public sealed class MeshViewerRoutingTests
{
    [Theory]
    [InlineData("part.stl", "stl")]
    [InlineData("part.STL", "stl")]
    [InlineData("part.obj", "obj")]
    [InlineData("part.glb", "gltf")]
    [InlineData("part.gltf", "gltf")]
    [InlineData("part.fbx", "fbx")]
    [InlineData("part.ply", "ply")]
    public void A_3d_format_routes_to_the_viewer_with_the_loader_that_reads_it(string name, string loader)
    {
        var format = ArtifactFormats.For(name);
        Assert.Equal(ArtifactViewer.Mesh, format.Viewer);
        Assert.Equal(loader, format.Loader);
    }

    [Fact]
    public void A_Blender_project_stays_a_conversion_because_nothing_can_read_it_directly()
    {
        var format = ArtifactFormats.For("scene.blend");
        Assert.Equal(ArtifactViewer.NativeProject, format.Viewer);
        Assert.Equal("blender", format.NativeTool);
    }

    [Fact]
    public void A_format_with_no_viewer_says_nothing_about_a_viewer()
    {
        foreach (var name in new[] { "part.fcstd", "part.xcf", "part.step", "part.iges" })
        {
            var format = ArtifactFormats.For(name);
            Assert.NotEqual(ArtifactViewer.Mesh, format.Viewer);
            Assert.Equal("", format.Loader);
        }
    }

    [Theory]
    [InlineData(null, ".stl")]
    [InlineData("no-engine", ".stl")]
    [InlineData("no-webgl", ".glb")]
    [InlineData("empty", ".obj")]
    [InlineData("unreadable", ".glb")]
    [InlineData("unreadable", ".fbx")]
    [InlineData("unreadable", ".ply")]
    [InlineData("unsupported-format", ".xyz")]
    public void Every_failure_the_page_reports_becomes_a_sentence_with_no_engine_words(string? code, string extension)
    {
        var sentence = WebMeshPreview.SentenceFor(code, extension);
        Assert.False(string.IsNullOrWhiteSpace(sentence));
        Assert.EndsWith(".", sentence, StringComparison.Ordinal);
        foreach (var leak in new[] { "undefined", "null", "exception", "error", "KHR", "dictionary", "bufferView", "accessor", "webgl", "three.js" })
            Assert.DoesNotContain(leak, sentence, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void An_FBX_that_cannot_be_read_names_the_versions_that_would_work()
    {
        var sentence = WebMeshPreview.SentenceFor("unreadable", ".fbx");
        Assert.Contains("FBX 7", sentence, StringComparison.Ordinal);
    }

    [Fact]
    public void The_viewer_only_claims_the_formats_it_has_a_loader_for()
    {
        Assert.Equal("gltf", WebMeshPreview.MeshLoaderFor(".glb"));
        Assert.Equal("fbx", WebMeshPreview.MeshLoaderFor(".fbx"));
        Assert.Null(WebMeshPreview.MeshLoaderFor(".blend"));
        Assert.Null(WebMeshPreview.MeshLoaderFor(".step"));
    }

    [Fact]
    public void The_build_carries_the_whole_viewer()
    {
        var names = MeshViewerAssets.Names();
        Assert.Contains("mesh-viewer/viewer.html", names);
        Assert.Contains("mesh-viewer/vendor/three.module.js", names);
        Assert.Contains("mesh-viewer/vendor/three.core.js", names);
        Assert.Contains(names, name => name.EndsWith("GLTFLoader.js", StringComparison.Ordinal));
        Assert.Contains(names, name => name.EndsWith("FBXLoader.js", StringComparison.Ordinal));
        Assert.Contains(names, name => name.EndsWith("draco_decoder.wasm", StringComparison.Ordinal));
        Assert.Contains(names, name => name.EndsWith("LICENSE-three.txt", StringComparison.Ordinal));
    }
}
