using Trex.Core.Agents;
using Trex.Core.Runtime;

namespace Trex.Tests;

/// <summary>
/// Work order item 50: when Claude Code refuses the user's access level, T-Rex runs the call once more one level lower, but only when the
/// refused run did nothing. A run that used a tool before the refusal reports possible side effects and is never launched a second time.
/// The plain refusal still moves one level down, as before.
/// </summary>
public sealed class ClaudeRefusalRetryTests
{
    private static async Task<(AgentRunResult Result, string[] Launches)> RunAsync(Sandbox box, string mode)
    {
        box.Mode("claude", mode);
        var adapter = new ClaudeCodeAdapter(new ProcessRunner(box.Platform), box.Platform);
        var result = await adapter.RunAsync(new() { Id = adapter.Id, Name = adapter.Name, Path = Sandbox.FakeAgentPath },
            new() { Prompt = "Write a.txt", WorkingDirectory = box.Project, AllowWrites = true, AllowCommands = true, NativeAccess = NativeAccessLevel.Full }, default);
        return (result, box.FakeLog().Where(line => line.StartsWith("claude|", StringComparison.Ordinal)).ToArray());
    }

    [Fact]
    public async Task A_run_that_used_a_tool_before_the_refusal_is_not_launched_again()
    {
        using var box = new Sandbox("claude-tool-refusal");
        var (result, launches) = await RunAsync(box, "tool-then-refusal");
        Assert.Single(launches);
        Assert.False(result.Success);
        Assert.True(result.SideEffectsPossible);
        Assert.False(result.FallbackEligible);
        Assert.Equal("", result.AccessNotice);
    }

    [Fact]
    public async Task A_refusal_before_any_tool_still_runs_once_one_level_lower()
    {
        using var box = new Sandbox("claude-plain-refusal");
        var (result, launches) = await RunAsync(box, "refusal");
        Assert.Equal(2, launches.Length);
        Assert.Contains("bypassPermissions", launches[0]);
        Assert.Contains("acceptEdits", launches[1]);
        Assert.True(result.Success, result.Reason);
        Assert.Contains("Claude Code refused Full access", result.AccessNotice);
    }
}
