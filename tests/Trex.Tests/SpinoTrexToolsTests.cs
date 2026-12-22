using System.Text.Json;
using Trex.Core.Connections;
using Trex.Core.Orchestration;
using Trex.Core.Spino;

namespace Trex.Tests;

/// <summary>Spino and T-Rex may use each other, and never without the person agreeing first.</summary>
public sealed class SpinoTrexToolsTests
{
    private sealed class Inner : ISpinoTools
    {
        public List<string> Calls { get; } = [];
        public Task<JsonElement> CallAsync(string tool, object arguments, CancellationToken cancellationToken)
        { Calls.Add(tool); return Task.FromResult(JsonSerializer.SerializeToElement(new { ok = true })); }
        public Task<IReadOnlyList<McpToolDescription>> ListToolsAsync(CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<McpToolDescription>>([new McpToolDescription("open_app", "Opens an app.", "{}")]);
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    private sealed class Trex : ISpinoTrex
    {
        public List<string> Offered { get; } = [];
        public int Started { get; private set; }
        public Task<bool> OfferAsync(string request, CancellationToken cancellationToken) { Offered.Add(request); return Task.FromResult(true); }
        public Task<string?> StartAsync(CancellationToken cancellationToken) { Started++; return Task.FromResult<string?>(null); }
        public Task<SpinoTrexStatus> StatusAsync(CancellationToken cancellationToken) => Task.FromResult(new SpinoTrexStatus(true, "Site", "Running"));
    }

    [Fact]
    public async Task A_job_starts_only_after_the_person_has_answered()
    {
        var trex = new Trex();
        var tools = new SpinoTrexTools(new Inner(), trex);
        tools.PersonSpoke();
        // A model that skips the question gets the offer, not a start.
        await tools.CallAsync("trex_handoff", new { request = "build a site", start = true }, default);
        Assert.Equal(0, trex.Started);
        await tools.CallAsync("trex_handoff", new { request = "build a site", start = true }, default);
        Assert.Equal(0, trex.Started);
        tools.PersonSpoke();
        var answer = await tools.CallAsync("trex_handoff", new { request = "build a site", start = true }, default);
        Assert.Equal(1, trex.Started);
        Assert.True(answer.GetProperty("started").GetBoolean());
        // One yes starts one job.
        await tools.CallAsync("trex_handoff", new { request = "another", start = true }, default);
        Assert.Equal(1, trex.Started);
    }

    [Fact]
    public async Task Both_tools_are_listed_and_every_other_call_goes_through()
    {
        var inner = new Inner();
        var tools = new SpinoTrexTools(inner, new Trex());
        var names = (await tools.ListToolsAsync(default)).Select(tool => tool.Name).ToArray();
        Assert.Equal(["open_app", "trex_handoff", "trex_status"], names);
        Assert.All(names, name => Assert.Contains(name, SpinoModel.Offered));
        await tools.CallAsync("open_app", new { }, default);
        Assert.Equal(["open_app"], inner.Calls);
        Assert.True((await tools.CallAsync("trex_status", new { }, default)).GetProperty("working").GetBoolean());
    }

    [Fact]
    public void An_agent_can_offer_spino_a_step_and_the_reply_keeps_only_its_prose()
    {
        var (text, actions) = AgentActions.Extract("Done.\n```trex-action\n{\"kind\":\"ask_spino\",\"label\":\"Let Spino do it\",\"target\":\"Open the report\\nin Word\"}\n```");
        Assert.Equal("Done.", text);
        var action = Assert.Single(actions);
        Assert.Equal(AgentActionKind.AskSpino, action.Kind);
        Assert.Equal("Open the report in Word", action.Target);
        // As the protocol writes it, on one line.
        Assert.Single(AgentActions.Extract("Sure. ```trex-action {\"kind\":\"ask_spino\",\"label\":\"Go\",\"target\":\"Open Paint\"}```").Actions);
    }

    [Fact]
    public void The_rules_sent_with_every_message_stay_small()
    {
        Assert.InRange(SpinoModel.Instructions(DateTime.Now).Length, 1000, 6400);
        Assert.InRange(SpinoModel.ShortInstructions(DateTime.Now).Length, 500, 3400);
    }
}
