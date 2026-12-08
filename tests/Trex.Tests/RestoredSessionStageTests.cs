using System.Text.Json;
using System.Text.Json.Nodes;
using Trex.Core;
using Trex.Core.Sessions;
using Xunit;

namespace Trex.Tests;

/// <summary>
/// A session file that does not record a status came back as Running, because that is the enum's zero value, so a restored
/// session reported a stage it never reached. The stage a restored session shows must come from the file.
/// </summary>
public sealed class RestoredSessionStageTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "trex-restored-" + Guid.NewGuid().ToString("N"));

    public RestoredSessionStageTests() => Directory.CreateDirectory(_root);
    public void Dispose() { try { Directory.Delete(_root, recursive: true); } catch (IOException) { } }

    [Fact]
    public void A_file_that_records_no_status_does_not_restore_as_running()
    {
        Write("no-status", new Session { Id = "no-status", Title = "Saved work", Status = SessionStatus.Complete }, dropStatus: true);
        var restored = new SessionStore(_root).Load("no-status");
        Assert.NotNull(restored);
        Assert.NotEqual(SessionStatus.Running, restored!.Status);
        Assert.Equal(SessionStatus.Interrupted, restored.Status);
    }

    [Fact]
    public void A_recorded_status_is_the_one_that_comes_back()
    {
        Write("with-status", new Session { Id = "with-status", Title = "Saved work", Status = SessionStatus.Complete });
        Assert.Equal(SessionStatus.Complete, new SessionStore(_root).Load("with-status")!.Status);
    }

    [Fact]
    public void Listing_reads_the_same_stage_as_loading()
    {
        Write("listed", new Session { Id = "listed", Title = "Saved work", Status = SessionStatus.Failed }, dropStatus: true);
        var summary = Assert.Single(new SessionStore(_root).List());
        Assert.Equal(SessionStatus.Interrupted, summary.Status);
    }

    [Fact]
    public void A_file_that_records_no_creation_time_does_not_restore_as_now()
    {
        var written = DateTimeOffset.UtcNow.AddDays(-30);
        Write("no-time", new Session { Id = "no-time", Title = "Saved work", Status = SessionStatus.Complete, CreatedAt = written }, drop: ["created_at", "updated_at"]);
        var restored = new SessionStore(_root).Load("no-time");
        Assert.Equal(default, restored!.CreatedAt);
        Assert.Equal(default, restored.UpdatedAt);
    }

    [Fact]
    public void A_recorded_creation_time_is_the_one_that_comes_back()
    {
        var written = DateTimeOffset.UtcNow.AddDays(-30);
        Write("with-time", new Session { Id = "with-time", Title = "Saved work", Status = SessionStatus.Complete, CreatedAt = written, UpdatedAt = written });
        var restored = new SessionStore(_root).Load("with-time");
        Assert.Equal(written, restored!.CreatedAt);
        Assert.Equal(written, restored.UpdatedAt);
    }

    private void Write(string id, Session session, bool dropStatus = false, string[]? drop = null)
    {
        var node = JsonNode.Parse(JsonSerializer.Serialize(session, Json.Options))!.AsObject();
        if (dropStatus) node.Remove("status");
        foreach (var field in drop ?? []) node.Remove(field);
        File.WriteAllText(Path.Combine(_root, id + ".json"), node.ToJsonString());
    }
}
