using Trex.Core.Orchestration;
using Trex.Core.Sessions;

namespace Trex.Tests;

/// <summary>
/// Work order item 89: a queued message for an agent is claimed by the task that reads it, so two tasks of the same agent never both
/// receive it and a failed task does not hand it to every later task. A retry of the same task still sees it.
/// </summary>
public sealed class InboxClaimTests
{
    private static RequestEngine.ChatItem Message(string to, string text) =>
        new() { Message = new AgentMessage { From = "Leader", To = to, Type = MessageType.Question, Text = text } };

    [Fact]
    public async Task Two_concurrent_tasks_of_one_agent_receive_a_message_exactly_once()
    {
        var chat = new List<RequestEngine.ChatItem> { Message("Codex", "Use the shared config."), Message("Claude Code", "Other agent.") };
        var gate = new object();
        var results = await Task.WhenAll(Enumerable.Range(1, 2).Select(index => Task.Run(() =>
        {
            lock (gate) return RequestEngine.ClaimInbox(chat, "Codex", "task-" + index);
        })));
        Assert.Equal(1, results.Sum(inbox => inbox.Count));
        Assert.Equal("QUEUED", chat[1].State);
    }

    [Fact]
    public void A_failed_task_keeps_its_claim_for_its_own_retry_only()
    {
        var chat = new List<RequestEngine.ChatItem> { Message("Codex", "Use the shared config.") };
        Assert.Single(RequestEngine.ClaimInbox(chat, "codex", "task-1"));
        // task-1 failed: the message stays CLAIMED, not DELIVERED.
        Assert.Empty(RequestEngine.ClaimInbox(chat, "Codex", "task-2"));
        Assert.Single(RequestEngine.ClaimInbox(chat, "Codex", "task-1"));
    }
}
