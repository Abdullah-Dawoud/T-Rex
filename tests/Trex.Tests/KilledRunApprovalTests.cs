using System.Text.Json;
using System.Text.Json.Serialization;
using Trex.Core.Runtime;
using Trex.Core.Sessions;
using Xunit;

namespace Trex.Tests;

/// <summary>
/// Built from the real events of a chat whose app was killed while a write approval was open (session 20261209-062456-05caa1). On screen
/// that chat still said "Waiting for your approval to change files" with no Allow or Deny anywhere, while tests built from a constructed
/// "state = Waiting" approval passed. This one loads the recorded events.
/// </summary>
public sealed class KilledRunApprovalTests
{
    private static Session Recorded()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "Trex.slnx"))) directory = directory.Parent;
        Assert.NotNull(directory);
        var text = File.ReadAllText(Path.Combine(directory!.FullName, "tests", "Trex.Tests", "fixtures", "approve1-events.json"));
        var options = new JsonSerializerOptions
        {
            PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower,
            PropertyNameCaseInsensitive = true,
            Converters = { new JsonStringEnumConverter(JsonNamingPolicy.SnakeCaseLower) },
        };
        var events = JsonSerializer.Deserialize<List<RuntimeEvent>>(text, options);
        Assert.NotNull(events);
        var session = new Session { Id = "20261209-062456-05caa1", Status = SessionStatus.Running, Mode = "build", Request = "Create approve1.txt" };
        foreach (var item in events!) session.Events.Add(item);
        // The line RequestEngine writes into the timeline when it asks for the approval (RequestEngine.cs, the Approval entry). The session
        // screen draws it as stored, so a chat whose app was killed showed it in the present tense.
        session.Timeline.Add(new TimelineEntry { Kind = TimelineKind.Approval, Text = "Waiting for your approval to change files" });
        return session;
    }

    [Fact]
    public void The_recorded_chat_really_has_an_approval_the_old_predicate_could_not_see()
    {
        var session = Recorded();

        var approvals = session.Events.Where(item => item.Kind == RuntimeEventKind.ApprovalRequired).ToArray();
        Assert.NotEmpty(approvals);
        // What the recorded file holds: the approval carries no state, so a match on "Waiting" found nothing.
        Assert.All(approvals, item => Assert.Equal("", item.State));
        Assert.Contains(session.Events, item => item.Kind == RuntimeEventKind.Status && item.NativeType == "scheduler_wait" && item.State == "Waiting");
    }

    [Fact]
    public void An_approval_answered_by_a_second_titled_event_is_not_open_when_the_app_stops()
    {
        var root = Path.Combine(Path.GetTempPath(), "trex-answered-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        var store = new SessionStore(root);
        var session = Recorded();
        // The shape recorded in session 20261209-064446-c2aac3: the answer is another approval_required event with its own title and no state,
        // so nothing about the first event changes when the person decides.
        session.Events.Add(new RuntimeEvent { Kind = RuntimeEventKind.ApprovalRequired, Title = "You allowed file changes" });
        Assert.True(store.Save(session));

        Assert.True(store.MarkStopped(session));

        var saved = store.Load(session.Id);
        Assert.NotNull(saved);
        // The person already answered, so nothing may be recorded as an approval that ran out.
        Assert.DoesNotContain(saved!.Events, item => item.Kind == RuntimeEventKind.ApprovalUsed);
    }

    [Fact]
    public void A_saved_chat_with_an_unanswered_approval_reads_as_waiting_until_a_decision_follows()
    {
        // The rule the header, the plan line and the numbers column all read. A chat loaded from disk has no live approval to look at, so the
        // record decides: the ask it saved is open until a decision follows it in the same chat.
        var saved = Recorded();
        Assert.True(SessionStore.HasOpenApproval(saved));

        saved.Events.Add(new RuntimeEvent { Kind = RuntimeEventKind.ApprovalRequired, Title = "You allowed file changes" });

        Assert.False(SessionStore.HasOpenApproval(saved));
    }

    [Fact]
    public void Marking_the_recorded_chat_stopped_closes_the_approval_and_the_wait_it_was_drawn_from()
    {
        var root = Path.Combine(Path.GetTempPath(), "trex-killed-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        var store = new SessionStore(root);
        var session = Recorded();
        Assert.True(store.Save(session));

        Assert.True(store.MarkStopped(session));

        var saved = store.Load(session.Id);
        Assert.NotNull(saved);
        Assert.Contains(saved!.Events, item => item.Kind == RuntimeEventKind.ApprovalUsed && item.State == "Expired");
        // Events are immutable, so the recorded Waiting rows stay in the file as evidence. What matters is what the Activity list draws from
        // them: a wait row appears only for a pending wait, and none may be pending after a kill.
        Assert.Contains(saved!.Events, item => item.Kind == RuntimeEventKind.Status && item.NativeType == "scheduler_wait" && item.State == "Resolved"
            && item.Title == "Wait ended");
        Assert.Empty(RuntimeEvents.PendingWaits(saved.Events));
        // The line the session screen draws may not claim a wait either.
        Assert.DoesNotContain(saved.Timeline, entry => entry.Text.StartsWith("Waiting for ", StringComparison.Ordinal));
        Assert.Contains(saved.Timeline, entry => entry.Text == "Stopped waiting for your approval to change files");
        Assert.Equal(SessionStatus.Interrupted, saved.Status);
    }
}
