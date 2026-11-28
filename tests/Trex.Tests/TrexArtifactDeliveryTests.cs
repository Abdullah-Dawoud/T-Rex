using Trex.Core.Attachments;
using Trex.Core.Sessions;

namespace Trex.Tests;

public sealed class TrexArtifactDeliveryTests
{
    [Fact]
    public void Saved_output_keeps_ownership_and_revisions_after_reload()
    {
        using var box = new Sandbox();
        var path = Path.Combine(box.Project, "report.md");
        var session = new Session { Project = box.Project };
        var task = new TaskItem { Id = "report", Agent = "writer", Attempts = 2 };
        File.WriteAllText(path, "# Draft");
        Assert.True(ArtifactDelivery.Observe(session, path, task, intermediate: true));
        Assert.True(ArtifactDelivery.Observe(session, path, task, intermediate: false));
        Assert.Empty(Assert.Single(session.Artifacts).Revisions);
        File.AppendAllText(path, "\nFinal revision");
        Assert.True(ArtifactDelivery.Observe(session, path, task, intermediate: false));
        Assert.False(ArtifactDelivery.Observe(session, path, null, intermediate: false));
        var store = new SessionStore(box.Platform.Paths.Sessions);
        store.Save(session);
        var saved = Assert.Single(ArtifactDelivery.Files(store.Load(session.Id)!));
        Assert.Equal("writer", saved.ProducingAgent);
        Assert.Equal(2, saved.Attempt);
        Assert.Equal("report", saved.TaskId);
        Assert.False(saved.Intermediate);
        Assert.Equal(7, Assert.Single(saved.Revisions).Bytes);
        Assert.False(ArtifactDelivery.Observe(session, Path.Combine(box.Home, "outside.md"), task, intermediate: false));
    }

    [Theory]
    [InlineData("scene.blend", ArtifactViewer.NativeProject)]
    [InlineData("scene.glb", ArtifactViewer.Mesh)]
    [InlineData("recording.webm", ArtifactViewer.Media)]
    [InlineData("recording.mp3", ArtifactViewer.Media)]
    [InlineData("index.html", ArtifactViewer.Text)]
    [InlineData("data.xlsx", ArtifactViewer.Document)]
    [InlineData("design.svg", ArtifactViewer.Vector)]
    [InlineData("unknown.bin", ArtifactViewer.External)]
    public void Preview_route_uses_format_even_without_media_metadata(string name, ArtifactViewer viewer) =>
        Assert.Equal(viewer, ArtifactFormats.For(name).Viewer);
}
