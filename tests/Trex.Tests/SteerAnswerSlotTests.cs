using System.Collections.Concurrent;
using System.Diagnostics;
using System.Reflection;
using Trex.Core.Orchestration;

namespace Trex.Tests;

// Work order item 108: the steering answer took the leader's only dispatch slot, so it waited for the running call to finish.
public sealed class SteerAnswerSlotTests
{
    [Fact]
    public async Task A_correction_during_a_single_slot_run_does_not_wait_for_that_run()
    {
        using var box = new Sandbox("steer-slot");
        var prompts = Path.Combine(box.Root, "prompts");
        Environment.SetEnvironmentVariable("FAKE_PROMPT_DIR", prompts);
        var core = box.Core();
        core.Settings.Leader = "codex";
        var profile = core.SettingsStore.LoadProject(box.Project);
        var engine = core.CreateRequest(box.Project, "Write brief.txt", new ScriptedHost(), core.BuildMembers(profile, agentIds: ["codex"]), profile, [], []);
        var gates = (ConcurrentDictionary<string, SemaphoreSlim>)typeof(RequestEngine)
            .GetField("_dispatchGates", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(engine)!;
        var leaderGate = gates.GetOrAdd(engine.Leader.Id, _ => new SemaphoreSlim(1));
        await leaderGate.WaitAsync(); // the leader's run holds its only slot

        var reply = engine.Steer("use plain words");
        Assert.Equal(SteerKind.Correction, reply.Kind);
        Assert.StartsWith("Noted.", reply.Text);
        using var patience = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        var clock = Stopwatch.StartNew();
        var answer = await engine.AnswerSteerAsync("use plain words", patience.Token);

        Assert.Null(answer);
        Assert.True(clock.Elapsed < TimeSpan.FromSeconds(5), $"Waited {clock.Elapsed} for the busy leader.");
        Assert.Equal(0, leaderGate.CurrentCount); // still held by the run
        Assert.False(Directory.Exists(prompts) && Directory.GetFiles(prompts).Length > 0, "No leader call was made for the reply.");
        leaderGate.Release();
    }
}
