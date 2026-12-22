using System.Text.Json;
using Trex.Core.Connections;
using Trex.Core.Spino;

namespace Trex.Tests;

/// <summary>T-Rex's side panel for Spino: pages open in the person's browser, and in the panel only when the person asks for it.</summary>
public sealed class SpinoPanelToolsTests
{
    private sealed class Inner : ISpinoTools
    {
        public readonly List<(string Tool, string Arguments)> Calls = [];

        public Task<JsonElement> CallAsync(string tool, object arguments, CancellationToken cancellationToken)
        {
            Calls.Add((tool, JsonSerializer.Serialize(arguments)));
            return Task.FromResult(JsonSerializer.SerializeToElement(new { ok = true, opened = "browser" }));
        }

        public Task<IReadOnlyList<McpToolDescription>> ListToolsAsync(CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<McpToolDescription>>([new("open_url", "Open a web address.", "{}"), new("screen_state", "Look.", "{}")]);

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    private sealed class Panel : ISpinoPanel
    {
        public bool Available { get; set; } = true;
        public readonly List<string> Done = [];
        public string Refuse = "";

        public Task<string> OpenAsync(Uri address, CancellationToken cancellationToken)
        {
            Done.Add("open " + address.AbsoluteUri);
            return Task.FromResult(Refuse.Length > 0 ? "Refused: " + Refuse : "The page is open in Spino's side panel.");
        }

        public Task<string> ActAsync(string action, string target, string text, bool submit, CancellationToken cancellationToken)
        {
            Done.Add($"{action} {target} {text} {submit}".Trim());
            return Task.FromResult(action == "click" && target == "missing" ? "No visible element matches \"missing\"." : "done");
        }
    }

    private static JsonElement Args(object value) => JsonSerializer.SerializeToElement(value);

    [Fact]
    public async Task A_page_opens_in_the_persons_browser_and_in_the_panel_only_when_asked()
    {
        var inner = new Inner();
        var panel = new Panel();
        var tools = new SpinoPanelTools(inner, panel);

        await tools.CallAsync("open_url", Args(new { url = "https://example.com" }), CancellationToken.None);
        await tools.CallAsync("open_url", Args(new { url = "https://example.com", browser = "chrome" }), CancellationToken.None);
        Assert.Equal(2, inner.Calls.Count);
        Assert.Empty(panel.Done);

        var side = await tools.CallAsync("open_url", Args(new { url = "linkedin.com/jobs", browser = "panel" }), CancellationToken.None);
        Assert.True(side.GetProperty("ok").GetBoolean());
        Assert.Equal("T-Rex's side panel", side.GetProperty("opened").GetString());
        Assert.Equal(["open https://linkedin.com/jobs"], panel.Done);
        Assert.Equal(2, inner.Calls.Count);

        // With no T-Rex window to show it in, the page opens in the person's browser.
        panel.Available = false;
        await tools.CallAsync("open_url", Args(new { url = "https://example.com", browser = "panel" }), CancellationToken.None);
        Assert.Equal(3, inner.Calls.Count);
    }

    [Fact]
    public async Task A_page_the_panel_refuses_opens_in_the_persons_browser()
    {
        var inner = new Inner();
        var tools = new SpinoPanelTools(inner, new Panel { Refuse = "Browser access is off." });
        var answer = await tools.CallAsync("open_url", Args(new { url = "https://example.com", browser = "panel" }), CancellationToken.None);
        Assert.Equal("open_url", Assert.Single(inner.Calls).Tool);
        Assert.Equal("browser", answer.GetProperty("opened").GetString());
    }

    [Fact]
    public async Task Spino_works_in_the_side_page_without_the_mouse_and_hears_when_a_step_missed()
    {
        var panel = new Panel();
        var tools = new SpinoPanelTools(new Inner(), panel);
        var typed = await tools.CallAsync(SpinoPanelTools.PageTool, Args(new { action = "type", target = "Email", text = "me@example.com", submit = true }), CancellationToken.None);
        Assert.True(typed.GetProperty("ok").GetBoolean());
        var missed = await tools.CallAsync(SpinoPanelTools.PageTool, Args(new { action = "click", target = "missing" }), CancellationToken.None);
        Assert.False(missed.GetProperty("ok").GetBoolean());
        var wrong = await tools.CallAsync(SpinoPanelTools.PageTool, Args(new { action = "drag" }), CancellationToken.None);
        Assert.False(wrong.GetProperty("ok").GetBoolean());
        Assert.Equal(["type Email me@example.com True", "click missing  False"], panel.Done);
    }

    [Fact]
    public async Task The_model_is_offered_the_side_page_and_told_when_to_use_it()
    {
        var tools = new SpinoPanelTools(new Inner(), new Panel());
        var listed = await tools.ListToolsAsync(CancellationToken.None);
        Assert.Contains(listed, tool => tool.Name == SpinoPanelTools.PageTool);
        Assert.Contains("side panel", listed.Single(tool => tool.Name == "open_url").Description, StringComparison.Ordinal);
        Assert.Contains(SpinoPanelTools.PageTool, SpinoModel.Offered);
        Assert.True(SpinoPanelTools.InPanel("Panel") && !SpinoPanelTools.InPanel("") && !SpinoPanelTools.InPanel("chrome"));
    }
}
