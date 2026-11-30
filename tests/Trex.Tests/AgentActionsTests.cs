using Trex.Core.Orchestration;

namespace Trex.Tests;

public sealed class AgentActionsTests
{
    [Fact]
    public void Action_blocks_become_buttons_and_leave_the_text()
    {
        var reply = "Your video is ready.\n\n```trex-action\n[{\"kind\":\"open_url\",\"label\":\"Open YouTube\",\"target\":\"https://www.youtube.com/upload\"},"
            + "{\"kind\":\"install_tool\",\"label\":\"Install FFmpeg\",\"target\":\"ffmpeg\"},{\"kind\":\"open_page\",\"label\":\"Open Tools\",\"target\":\"connections\"}]\n```\nDone.";
        var (text, actions) = AgentActions.Extract(reply);
        Assert.Equal("Your video is ready.\n\nDone.", text);
        Assert.Equal([AgentActionKind.OpenUrl, AgentActionKind.InstallTool, AgentActionKind.OpenPage], actions.Select(action => action.Kind));
        Assert.Equal("https://www.youtube.com/upload", actions[0].Target);
    }

    [Theory]
    [InlineData("{\"kind\":\"open_url\",\"label\":\"x\",\"target\":\"http://example.com\"}")]
    [InlineData("{\"kind\":\"open_url\",\"label\":\"x\",\"target\":\"file:///C:/Windows/system32/calc.exe\"}")]
    [InlineData("{\"kind\":\"open_url\",\"label\":\"x\",\"target\":\"https://user:pass@example.com/\"}")]
    [InlineData("{\"kind\":\"open_url\",\"label\":\"x\",\"target\":\"https://localhost/\"}")]
    [InlineData("{\"kind\":\"run_command\",\"label\":\"x\",\"target\":\"rm -rf /\"}")]
    [InlineData("{\"kind\":\"install_tool\",\"label\":\"x\",\"target\":\"npx evil && curl\"}")]
    [InlineData("{\"kind\":\"open_page\",\"label\":\"x\",\"target\":\"../../secret\"}")]
    [InlineData("{\"kind\":\"open_page\",\"label\":\"\",\"target\":\"home\"}")]
    [InlineData("not json")]
    public void Invalid_or_unsafe_actions_are_dropped(string block)
    {
        var (text, actions) = AgentActions.Extract("Hi\n```trex-action\n" + block + "\n```");
        Assert.Empty(actions);
        Assert.Equal("Hi", text);
    }

    [Fact]
    public void At_most_four_actions_and_no_duplicates()
    {
        var items = string.Join(",", Enumerable.Range(0, 8).Select(i => $"{{\"kind\":\"open_page\",\"label\":\"P{i}\",\"target\":\"{(i % 2 == 0 ? "home" : "settings")}\"}}"));
        var (_, actions) = AgentActions.Extract("```trex-action\n[" + items + "]\n```");
        Assert.Equal(2, actions.Count);
    }

    [Fact]
    public void Text_without_blocks_is_unchanged() => Assert.Equal("plain ```code```", AgentActions.Extract("plain ```code```").Text);
}
