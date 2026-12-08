using System.Text.Json.Nodes;
using Trex.Core.Runtime;
using Trex.Core.Sessions;
using Xunit;

namespace Trex.Tests;

/// <summary>
/// The history index against the files it describes. <c>List</c> trusted <c>index.json</c> alone, <c>WriteIndex</c> swallowed its own
/// failures so a save reported success while the session stayed invisible, <c>ScanSessions</c> skipped an unreadable file with an empty
/// catch and a rebuild then wrote that shorter list back, and the scan accepted only the current schema so a rebuild dropped the history
/// written by older builds.
/// </summary>
public sealed class SessionIndexRecoveryTests
{
    private static Session NewSession(Sandbox box, string id, string request) =>
        new() { Id = id, Request = request, Project = box.Project, Status = SessionStatus.Complete };

    [Fact]
    public void A_session_file_the_index_does_not_list_still_appears_in_history()
    {
        using var box = new Sandbox("session-index-reconcile");
        var root = Path.Combine(box.Root, "sessions");
        var store = new SessionStore(root);
        Assert.True(store.Save(NewSession(box, "a", "First")));
        Assert.True(store.Save(NewSession(box, "b", "Second")));

        // The index write for "b" failed in an earlier run: the file is on disk and the index only knows about "a".
        var indexPath = Path.Combine(root, "index.json");
        var onlyA = new JsonArray();
        foreach (var entry in JsonNode.Parse(File.ReadAllText(indexPath))!.AsArray())
            if ((string?)entry!["id"] == "a") onlyA.Add(entry.DeepClone());
        File.WriteAllText(indexPath, onlyA.ToJsonString());

        var reopened = new SessionStore(root);
        Assert.Contains(reopened.List(), item => item.Id == "b");
        // The list repaired the index on the way out, so the next reader does not have to scan again.
        Assert.Contains(JsonNode.Parse(File.ReadAllText(indexPath))!.AsArray(), entry => (string?)entry!["id"] == "b");
    }

    [Fact]
    public void A_session_whose_index_write_failed_is_still_listed_and_says_so()
    {
        using var box = new Sandbox("session-index-warning");
        var root = Path.Combine(box.Root, "sessions");
        var log = new TrexLog(Path.Combine(box.Root, "logs"));
        var store = new SessionStore(root, log);
        Assert.True(store.Save(NewSession(box, "a", "First")));

        // The index path is a folder now: the session file can still be written, the index cannot.
        var indexPath = Path.Combine(root, "index.json");
        File.Delete(indexPath);
        Directory.CreateDirectory(indexPath);

        var session = NewSession(box, "b", "Second");
        Assert.True(store.Save(session));

        Assert.NotEqual("", session.PersistenceWarning);
        Assert.Contains("history list", session.PersistenceWarning);
        Assert.Contains("session_index_save_failed", File.ReadAllText(log.CurrentFile));
        // The session is not lost just because the list could not be updated.
        Assert.Contains(new SessionStore(root, log).List(), item => item.Id == "b");
    }

    [Fact]
    public void A_damaged_session_file_is_logged_kept_on_disk_and_not_dropped_by_a_rebuild()
    {
        using var box = new Sandbox("session-damaged-file");
        var root = Path.Combine(box.Root, "sessions");
        var log = new TrexLog(Path.Combine(box.Root, "logs"));
        var store = new SessionStore(root, log);
        Assert.True(store.Save(NewSession(box, "a", "First")));
        Assert.True(store.Save(NewSession(box, "b", "Second")));
        var damaged = Path.Combine(root, "b.json");
        File.WriteAllText(damaged, "{ truncated");

        var reopened = new SessionStore(root, log);
        var rebuilt = reopened.RebuildIndex();

        Assert.Contains(rebuilt, item => item.Id == "b");
        Assert.Contains(reopened.List(), item => item.Id == "b");
        // The file is left exactly as it is: the user's transcript is not the index's to throw away.
        Assert.True(File.Exists(damaged));
        Assert.Equal("{ truncated", File.ReadAllText(damaged));
        Assert.Contains("b", reopened.UnreadableSessions);
        Assert.Contains("session_file_unreadable", File.ReadAllText(log.CurrentFile));
    }

    [Fact]
    public void A_rebuild_keeps_sessions_written_by_an_older_build()
    {
        using var box = new Sandbox("session-old-schema");
        var root = Path.Combine(box.Root, "sessions");
        var store = new SessionStore(root);
        Assert.True(store.Save(NewSession(box, "old", "Written by an earlier build")));
        var file = Path.Combine(root, "old.json");
        var node = JsonNode.Parse(File.ReadAllText(file))!;
        node["schema_version"] = 1;
        File.WriteAllText(file, node.ToJsonString());

        // Nothing to read: the whole list has to come from the session files.
        File.Delete(Path.Combine(root, "index.json"));
        var reopened = new SessionStore(root);

        Assert.Contains(reopened.List(), item => item.Id == "old");
        Assert.Contains(reopened.RebuildIndex(), item => item.Id == "old");
        Assert.True(File.Exists(file));
    }

    [Fact]
    public void A_rebuild_never_shrinks_the_list_it_returns()
    {
        using var box = new Sandbox("session-rebuild-shrink");
        var root = Path.Combine(box.Root, "sessions");
        var store = new SessionStore(root);
        for (var index = 0; index < 5; index++) Assert.True(store.Save(NewSession(box, "s" + index, "Request " + index)));
        var before = store.List().Select(item => item.Id).ToHashSet(StringComparer.Ordinal);
        File.WriteAllText(Path.Combine(root, "s3.json"), "not json");

        var after = store.RebuildIndex().Select(item => item.Id).ToHashSet(StringComparer.Ordinal);
        Assert.Superset(before, after);
    }
}
