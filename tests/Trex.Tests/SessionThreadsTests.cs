using Trex.Core.Sessions;

namespace Trex.Tests;

/// <summary>A side thread is a session tied to the first session of its parent chat; the list can tell the two apart.</summary>
public sealed class SessionThreadsTests
{
    private static SessionSummary Item(string id, string continuedFrom = "", string parent = "", int minutes = 0) => new()
    {
        Id = id, ContinuedFrom = continuedFrom, ParentSessionId = parent, Title = id, UpdatedAt = DateTimeOffset.UnixEpoch.AddMinutes(minutes),
    };

    [Fact]
    public void The_parent_id_survives_saving_and_listing()
    {
        using var box = new Sandbox("thread-store");
        var store = new SessionStore(box.Platform.Paths.Sessions);
        var thread = new Session { Request = "Look at this page.", ParentSessionId = "chat-1" };
        Assert.True(store.Save(thread));
        Assert.Equal("chat-1", store.Load(thread.Id)!.ParentSessionId);
        Assert.Equal("chat-1", store.List().Single(item => item.Id == thread.Id).ParentSessionId);
        Assert.True(SessionThreads.IsThread(store.List().Single()));
    }

    [Fact]
    public void A_chat_that_is_not_a_thread_has_no_parent()
    {
        Assert.Equal("", new Session().ParentSessionId);
        Assert.False(SessionThreads.IsThread(Item("a")));
    }

    [Fact]
    public void The_root_of_a_chat_is_its_first_session_however_many_turns_it_has()
    {
        var all = new[] { Item("a"), Item("b", "a"), Item("c", "b") };
        var byId = all.ToDictionary(item => item.Id);
        Assert.Equal("a", SessionThreads.RootId("c", byId));
        Assert.Equal("a", SessionThreads.RootId("a", byId));
    }

    [Fact]
    public void A_thread_is_listed_once_by_its_newest_turn_and_only_under_its_own_chat()
    {
        var all = new[]
        {
            Item("a"), Item("b", "a", minutes: 5),
            Item("t1", parent: "a", minutes: 1), Item("t1b", "t1", "a", minutes: 9), Item("t2", parent: "a", minutes: 3),
            Item("other"), Item("o1", parent: "other", minutes: 2),
        };
        Assert.Equal(["t1b", "t2"], SessionThreads.HeadsOf("a", all).Select(item => item.Id));
        Assert.Equal(["o1"], SessionThreads.HeadsOf("other", all).Select(item => item.Id));
        Assert.Empty(SessionThreads.HeadsOf("", all));
    }

    [Fact]
    public void A_thread_finds_its_chat_at_the_chats_newest_turn_never_at_another_thread()
    {
        var all = new[] { Item("a"), Item("b", "a", minutes: 5), Item("t1", parent: "a", minutes: 9), Item("x") };
        Assert.Equal("b", SessionThreads.ParentHead("a", all)!.Id);
        Assert.Null(SessionThreads.ParentHead("missing", all));
    }

    [Fact]
    public void A_session_reports_the_chat_it_belongs_to_and_a_thread_reports_the_chat_that_owns_it()
    {
        var all = new[] { Item("a"), Item("b", "a"), Item("t1", parent: "a"), Item("t2", "t1", "a") };
        Assert.Equal(("a", false), SessionThreads.ChatOf("b", all));
        Assert.Equal(("a", true), SessionThreads.ChatOf("t2", all));
        Assert.Equal(("a", true), SessionThreads.ChatOf("t1", all));
    }

    [Fact]
    public void A_thread_starts_with_a_short_brief_of_the_chat_that_opened_it()
    {
        Assert.Equal("", SessionThreads.ContextBrief(null));
        Assert.Equal("", SessionThreads.ContextBrief(new Session()));
        var chat = new Session();
        chat.Messages.Add(new() { Type = MessageType.Assignment, Text = "Fix the login page" });
        chat.Messages.Add(new() { Type = MessageType.ToolEvent, Text = "Write: a step nobody asked for" });
        chat.Messages.Add(new() { Type = MessageType.Answer, Text = "Login now redirects." });
        var brief = SessionThreads.ContextBrief(chat);
        Assert.Contains("Fix the login page", brief);
        Assert.Contains("Login now redirects.", brief);
        Assert.DoesNotContain("a step nobody asked for", brief);
        Assert.True(SessionThreads.ContextBrief(chat, 40).Length <= 41);
    }

    [Fact]
    public void An_owner_can_peek_at_the_last_steps_of_a_running_thread()
    {
        var session = new Session { Status = SessionStatus.Running };
        Assert.Contains("No steps recorded yet.", SessionThreads.Progress(session));
        for (var i = 1; i <= 9; i++) session.Messages.Add(new() { Type = MessageType.ToolEvent, Text = "step " + i });
        session.Messages.Add(new() { Type = MessageType.Answer, Text = "final answer must not show" });
        var peek = SessionThreads.Progress(session, 3);
        Assert.Contains("state: running", peek);
        Assert.Contains("step 9", peek);
        Assert.Contains("step 7", peek);
        Assert.DoesNotContain("step 6", peek);
        Assert.DoesNotContain("final answer", peek);
    }

    [Fact]
    public void A_thread_hands_back_its_end_and_not_its_steps()
    {
        var session = new Session { Status = SessionStatus.Complete, Outcome = new() { Headline = "Page built", Results = ["index.html"] } };
        session.Messages.Add(new() { Type = MessageType.ToolEvent, Text = "Write: a step nobody asked for" });
        session.Messages.Add(new() { Type = MessageType.Result, Text = "The page is in index.html." });
        var report = SessionThreads.Report(session);
        Assert.Contains("state: done", report);
        Assert.Contains("headline: Page built", report);
        Assert.Contains("answer: The page is in index.html.", report);
        Assert.DoesNotContain("a step nobody asked for", report);
        Assert.Contains("state: running", SessionThreads.Report(new Session { Status = SessionStatus.Running }));
        Assert.True(SessionThreads.Finished(SessionStatus.Failed));
        Assert.False(SessionThreads.Finished(SessionStatus.Running));
    }
}
