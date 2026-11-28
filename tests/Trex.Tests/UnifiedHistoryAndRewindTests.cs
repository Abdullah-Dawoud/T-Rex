using Trex.Core.Memory;
using Trex.Core.Sessions;

namespace Trex.Tests;

public sealed class UnifiedHistoryAndRewindTests
{
    private static readonly DateTimeOffset T0 = new(2026, 3, 1, 9, 0, 0, TimeSpan.Zero);

    private static ImportedConversation Chat(string provider, string id, DateTimeOffset at, params (string Role, string Text, int? Minute)[] messages) =>
        new(provider, id, "File A work", at, messages.Select((m, i) => new ImportedMessage($"{id}-{i}", m.Role, m.Text, m.Minute is { } minute ? T0.AddMinutes(minute) : null)).ToList());

    [Fact]
    public void Imports_from_three_tools_merge_oldest_to_newest_and_keep_provenance()
    {
        // Imported newest-first on purpose: the merge must not depend on import order.
        var antigravity = Chat("antigravity", "ag1", T0.AddMinutes(60), ("user", "Run the tests for src/File A.cs", 60), ("assistant", "All tests pass. Latest state: green.", 61));
        var claude = Chat("claude", "cl1", T0.AddMinutes(30), ("user", "We decided to use SQLite for File A.", 30), ("assistant", "Switched storage in src/Store.cs.", 31));
        var codex = Chat("codex", "cx1", T0, ("user", "Start File A project", 0), ("assistant", "Created File A.cs", 1));
        var timeline = ImportedTimelineBuilder.Build([antigravity, claude, codex]);
        Assert.Equal(["codex", "claude", "antigravity"], timeline.Providers.OrderBy(p => Array.IndexOf(new[] { "codex", "claude", "antigravity" }, p)));
        Assert.Equal(T0, timeline.First);
        Assert.Equal(T0.AddMinutes(61), timeline.Latest);
        Assert.Equal(timeline.Entries.OrderBy(e => e.At).Select(e => e.Text), timeline.Entries.Select(e => e.Text));
        Assert.Equal("Start File A project", timeline.Entries[0].Text);
        Assert.Contains("claude", timeline.Entries.Single(e => e.Text.StartsWith("We decided")).Providers);
        Assert.Contains("src/Store.cs", timeline.Entries.SelectMany(e => e.Files));
        var summary = ImportedTimelineBuilder.Summarize(timeline);
        Assert.True(summary.IndexOf("Start File A", StringComparison.Ordinal) < summary.IndexOf("Latest state: ", StringComparison.Ordinal));
        Assert.Contains("Decisions in order", summary);
        Assert.Contains("All tests pass", summary[summary.IndexOf("Latest state: ", StringComparison.Ordinal)..]);
    }

    [Fact]
    public void The_same_exchange_seen_in_two_tools_appears_once_with_both_sources()
    {
        var a = Chat("codex", "a", T0, ("user", "Add a login page", 0), ("assistant", "Added login.html", 2));
        var b = Chat("claude", "b", T0.AddMinutes(1), ("user", "add a  LOGIN page", 1), ("assistant", "Added login.html", 3));
        var timeline = ImportedTimelineBuilder.Build([a, b]);
        Assert.Equal(2, timeline.Entries.Count);
        Assert.Equal(2, timeline.DuplicatesFolded);
        Assert.Equal(["claude", "codex"], timeline.Entries[0].Providers.Order());
        Assert.Equal(T0, timeline.Entries[0].At); // the earliest sighting wins
    }

    [Fact]
    public void Untimed_messages_keep_their_place_inside_their_conversation()
    {
        var timeline = ImportedTimelineBuilder.Build([Chat("opencode", "o", T0, ("user", "one", null), ("assistant", "two", null), ("user", "three", null))]);
        Assert.Equal(["one", "two", "three"], timeline.Entries.Select(e => e.Text));
        Assert.All(timeline.Entries, e => Assert.False(e.TimeKnown));
    }

    [Fact]
    public void Refresh_stores_one_current_timeline_per_project_and_replaces_it_on_the_next_import()
    {
        using var box = new Sandbox();
        var store = new MemoryStore(Path.Combine(box.Home, "memory.db"));
        var project = store.Project(box.Project);
        var grant = MemoryGrant.User(project.Id);
        var ingestion = new MemoryIngestion(store);
        ingestion.Import(grant, Chat("codex", "cx", T0, ("user", "Start File A project", 0)));
        var first = UnifiedTimelineMemory.Refresh(store, grant);
        Assert.NotNull(first);
        ingestion.Import(grant, Chat("claude", "cl", T0.AddMinutes(30), ("user", "We decided to use SQLite.", 30)));
        var second = UnifiedTimelineMemory.Refresh(store, grant);
        Assert.NotNull(second);
        Assert.Contains("claude", second!.Content);
        Assert.Contains("codex", second.Content);
        Assert.Null(store.Get(grant, first!.Id));
        Assert.Single(store.Search(grant, "unified history", 10).Where(hit => hit.Record.Tags.Contains(UnifiedTimelineMemory.Tag)));
    }

    [Fact]
    public void Split_removes_the_target_and_later_turns_or_keeps_the_target()
    {
        var turns = Enumerable.Range(1, 4).Select(i => new Session { Id = "t" + i, Request = "m" + i }).ToList();
        var undo = ConversationRewind.Split(turns, "t2", keepTarget: false)!.Value;
        Assert.Equal(["t1"], undo.Kept.Select(s => s.Id));
        Assert.Equal(["t2", "t3", "t4"], undo.Removed.Select(s => s.Id));
        var rewind = ConversationRewind.Split(turns, "t2", keepTarget: true)!.Value;
        Assert.Equal(["t1", "t2"], rewind.Kept.Select(s => s.Id));
        Assert.Equal(["t3", "t4"], rewind.Removed.Select(s => s.Id));
        Assert.Null(ConversationRewind.Split(turns, "missing", true));
    }

    [Fact]
    public async Task Rewind_deletes_later_turns_from_the_store_and_detaches_the_providers_own_thread()
    {
        using var box = new Sandbox();
        var store = new SessionStore(Path.Combine(box.Home, "sessions"));
        var turns = new List<Session>();
        for (var i = 1; i <= 3; i++)
        {
            var turn = new Session { Id = "turn" + i, Request = "message " + i, ContinuedFrom = i > 1 ? "turn" + (i - 1) : "", CreatedAt = T0.AddMinutes(i) };
            turn.Runs.Add(new RunRecord { RunId = "r" + i, NativeConversationId = Guid.NewGuid(), NativeConversationModel = "m" });
            Assert.True(store.Save(turn));
            turns.Add(turn);
        }
        var result = await new ConversationRewind(store, null!).RewindAsync(turns, "turn2", keepTarget: true, project: null, restoreFiles: false);
        Assert.True(result.Ok);
        Assert.Equal(["turn3"], result.Removed.Select(s => s.Id));
        Assert.Null(store.Load("turn3"));
        Assert.NotNull(store.Load("turn1"));
        var last = store.Load("turn2")!;
        Assert.All(last.Runs, run => { Assert.Null(run.NativeConversationId); Assert.Null(run.NativeConversationModel); });
        Assert.Equal("turn2", result.Kept[^1].Id);
    }

    [Fact]
    public void The_earliest_snapshot_among_removed_turns_is_the_restore_point()
    {
        var removed = new[]
        {
            new Session { Id = "b", CreatedAt = T0.AddMinutes(2), SnapshotRef = "refs/agex/snapshots/b" },
            new Session { Id = "a", CreatedAt = T0.AddMinutes(1), SnapshotRef = "" },
            new Session { Id = "c", CreatedAt = T0.AddMinutes(3), SnapshotRef = "refs/agex/snapshots/c" },
        };
        Assert.Equal("refs/agex/snapshots/b", ConversationRewind.EarliestSnapshot(removed));
        Assert.Null(ConversationRewind.EarliestSnapshot([new Session { Id = "z" }]));
    }
}
