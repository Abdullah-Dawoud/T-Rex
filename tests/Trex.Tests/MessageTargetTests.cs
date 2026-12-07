using Trex.Core.Agents;
using Trex.Core.Orchestration;
using Trex.Core.Platform;
using Trex.Core.Runtime;

namespace Trex.Tests;

/// <summary>
/// Work order item 60: message delivery looked the addressee up in the request's members only, so a message to a spare agent enabled
/// during the request was dropped without a record. It now resolves like the rest of the engine, and an unknown addressee is logged.
/// </summary>
public sealed class MessageTargetTests
{
    [Fact]
    public void A_message_to_a_spare_enabled_during_the_request_finds_its_agent()
    {
        var platform = PlatformFactory.Create(Path.GetTempPath());
        var runner = new ProcessRunner(platform);
        var codex = new TeamMember(new CodexAdapter(runner, platform), null, null, true, PrivacyKind.Cloud);
        var claude = new TeamMember(new ClaudeCodeAdapter(runner, platform), null, null, true, PrivacyKind.Cloud);

        Assert.Same(claude, RequestEngine.MessageTarget([codex], [claude], claude.Name));
        Assert.Same(codex, RequestEngine.MessageTarget([codex], [claude], codex.Name));
        Assert.Null(RequestEngine.MessageTarget([codex], [], claude.Name));
    }

    [Fact]
    public void An_undeliverable_message_is_recorded_in_the_timeline()
    {
        var root = FindRoot();
        var source = File.ReadAllText(Path.Combine(root, "src", "Trex.Core", "Orchestration", "RequestEngine.cs"));
        var at = source.IndexOf("var target = MessageTarget(_options.Members, spares, item.Message.To);", StringComparison.Ordinal);
        Assert.True(at > 0);
        var block = source[at..source.IndexOf("continue;", at, StringComparison.Ordinal)];
        Assert.Contains("item.State = \"NOT_DELIVERED\"", block);
        Assert.Contains("AddTimeline(TimelineKind.Warning", block);
    }

    private static string FindRoot()
    {
        var root = new DirectoryInfo(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, "Trex.slnx"))) root = root.Parent;
        return root!.FullName;
    }
}

/// <summary>
/// Work order item 61: messages past the eighth mailbox turn were marked NOT_DELIVERED and never surfaced. They are now named in
/// the timeline and in the final summary.
/// </summary>
public sealed class MailboxLimitTests
{
    [Fact]
    public void Messages_over_the_limit_are_named_in_the_summary_without_their_text()
    {
        var note = RequestEngine.MailboxLimitNote([("Codex", "Claude Code"), ("Codex", "Claude Code"), ("Gemini", "Codex")]);
        Assert.Equal("3 agent message(s) were not delivered because this request used all 8 message turns: Codex to Claude Code (2); Gemini to Codex.", note);
        Assert.Equal("", RequestEngine.MailboxLimitNote([]));
    }
}
