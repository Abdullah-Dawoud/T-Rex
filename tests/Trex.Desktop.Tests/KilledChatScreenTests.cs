using System.Text.Json;
using System.Text.Json.Serialization;
using Trex.Core.Runtime;
using Trex.Core.Sessions;
using Trex.Desktop.Pages;
using Xunit;

namespace Trex.Desktop.Tests;

/// <summary>
/// What the screen says about a chat whose app was killed with a write approval open, read from the events that chat really recorded (session
/// 20261209-062456-05caa1). On that chat the header already read "Interrupted" while the Activity list inside it still drew "Waiting for your
/// approval to change files", and nothing on the screen could have answered it.
/// </summary>
public sealed class KilledChatScreenTests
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
        session.Timeline.Add(new TimelineEntry { Kind = TimelineKind.Approval, Text = "Waiting for your approval to change files" });
        return session;
    }

    private static bool DrawsAWait(Session session) => HomeLiveProjection.TimelineGroups(session.Events.ToArray())
        .Any(group => group.Representative.NativeType == "scheduler_wait" && group.Representative.State == "Waiting");

    [Fact]
    public void The_recorded_chat_draws_the_wait_while_nothing_has_closed_it()
    {
        // The precondition: this is the row the person saw. Without it the next assertion would pass on a screen that never drew a wait at all.
        Assert.True(DrawsAWait(Recorded()));
    }

    [Fact]
    public void After_the_kill_the_header_reads_Interrupted_and_no_row_claims_a_wait()
    {
        var root = Path.Combine(Path.GetTempPath(), "trex-killed-screen-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        var store = new SessionStore(root);
        var session = Recorded();
        Assert.True(store.Save(session));
        Assert.True(store.MarkStopped(session));

        var saved = store.Load(session.Id);
        Assert.NotNull(saved);
        Assert.Equal("Interrupted", LiveHeaderState.From(saved!.Status, false, "").Label);
        Assert.False(DrawsAWait(saved));
        // The line the session screen draws as stored text may not claim a wait either.
        Assert.DoesNotContain(saved.Timeline, entry => entry.Text.StartsWith("Waiting for ", StringComparison.Ordinal));
    }
}
