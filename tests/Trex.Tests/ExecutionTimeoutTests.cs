using Trex.Core;
using Trex.Core.Orchestration;
using Trex.Core.Runtime;

namespace Trex.Tests;

/// <summary>
/// Review item 2: the execution timeout the user sets has to narrow the per-call agent timeout. It used to send 0, which the settings
/// reader turns into an infinite timeout, so the first time a user set a limit the agent ran with no limit at all.
/// </summary>
public sealed class ExecutionTimeoutTests
{
    [Fact]
    public void An_execution_limit_narrows_the_agent_timeout_instead_of_removing_it()
    {
        using var box = new Sandbox("execution-timeout");
        var core = new TrexCore(box.Platform);
        var profile = core.SettingsStore.LoadProject(box.Project);
        var members = core.BuildMembers(profile, agentIds: ["codex"]);
        core.Settings.TimeLimits.ExecutionSeconds = 600;

        var engine = core.CreateRequest(box.Project, "Read the fixture", new ScriptedHost(), members, profile, [], []);

        Assert.Equal(TimeSpan.FromMinutes(10), engine.Options.AgentTimeout);
    }

    [Fact]
    public void No_execution_limit_keeps_the_agent_timeout_open()
    {
        using var box = new Sandbox("execution-timeout-unset");
        var core = new TrexCore(box.Platform);
        var profile = core.SettingsStore.LoadProject(box.Project);
        var members = core.BuildMembers(profile, agentIds: ["codex"]);
        core.Settings.TimeLimits.ExecutionSeconds = null;

        var engine = core.CreateRequest(box.Project, "Read the fixture", new ScriptedHost(), members, profile, [], []);

        Assert.Equal(Timeout.InfiniteTimeSpan, engine.Options.AgentTimeout);
    }
}
