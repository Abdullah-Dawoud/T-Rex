using System.Text.Json.Nodes;
using Trex.Core.Sessions;

namespace Trex.Tests;

/// <summary>
/// Work order item 72: retention measured age from CreatedAt and counted positions before leaving running sessions out, so a conversation
/// started long ago and continued yesterday was deleted as unused, and the number kept could exceed MaxSessions.
/// </summary>
public sealed class SessionRetentionTests
{
    [Fact]
    public void A_session_created_long_ago_and_updated_today_survives_retention()
    {
        using var sandbox = new Sandbox("retention-updated");
        var store = new SessionStore(sandbox.Platform.Paths.Sessions);
        var continued = new Session { Request = "long conversation", Status = SessionStatus.Complete, CreatedAt = DateTimeOffset.UtcNow.AddDays(-200) };
        var unused = new Session { Request = "abandoned", Status = SessionStatus.Complete, CreatedAt = DateTimeOffset.UtcNow.AddDays(-200) };
        store.Save(continued);
        store.Save(unused);
        SetIndexTimes(sandbox.Platform.Paths.Sessions, unused.Id, DateTimeOffset.UtcNow.AddDays(-200));

        Assert.Equal(1, store.ApplyRetention(90, 500));
        Assert.Equal([continued.Id], store.List().Select(item => item.Id));
    }

    [Fact]
    public void The_kept_count_matches_MaxSessions_with_running_sessions_counted()
    {
        using var sandbox = new Sandbox("retention-count");
        var store = new SessionStore(sandbox.Platform.Paths.Sessions);
        var running = new Session { Request = "running", Status = SessionStatus.Running, OwnerPid = Environment.ProcessId };
        store.Save(running);
        for (var index = 0; index < 12; index++)
            store.Save(new Session { Request = "finished " + index, Status = SessionStatus.Complete });

        store.ApplyRetention(0, 10);
        var kept = store.List();
        Assert.Equal(10, kept.Count);
        Assert.Contains(kept, item => item.Id == running.Id);
    }

    [WindowsFact]
    public void A_read_only_session_file_does_not_stop_other_expired_sessions_from_being_removed()
    {
        // Work order item 74: an UnauthorizedAccessException from one delete escaped and aborted the whole pass.
        using var sandbox = new Sandbox("retention-read-only");
        var root = sandbox.Platform.Paths.Sessions;
        var store = new SessionStore(root);
        var stuck = new Session { Request = "read-only", Status = SessionStatus.Complete };
        var expired = new Session { Request = "expired", Status = SessionStatus.Complete };
        store.Save(stuck);
        store.Save(expired);
        SetIndexTimes(root, stuck.Id, DateTimeOffset.UtcNow.AddDays(-200));
        SetIndexTimes(root, expired.Id, DateTimeOffset.UtcNow.AddDays(-199));
        var stuckFile = Directory.EnumerateFiles(root, "*.json", SearchOption.AllDirectories).Single(file => Path.GetFileNameWithoutExtension(file) == stuck.Id);
        File.SetAttributes(stuckFile, FileAttributes.ReadOnly);
        try
        {
            Assert.Equal(1, store.ApplyRetention(90, 500));
            Assert.Equal(1, store.LastRetentionFailures);
            Assert.Equal([stuck.Id], store.List().Select(item => item.Id));
            Assert.True(File.Exists(stuckFile));
        }
        finally { File.SetAttributes(stuckFile, FileAttributes.Normal); }
    }

    /// <summary>Makes a saved session look last used at <paramref name="when"/> (Save always stamps the current time).</summary>
    internal static void SetIndexTimes(string sessionsRoot, string id, DateTimeOffset when)
    {
        var path = Path.Combine(sessionsRoot, "index.json");
        var index = JsonNode.Parse(File.ReadAllText(path))!.AsArray();
        var entry = index.Single(item => (string?)item!["id"] == id)!;
        entry["created_at"] = when;
        entry["updated_at"] = when;
        File.WriteAllText(path, index.ToJsonString());
    }
}
