using Trex.Core.Agents;
using Trex.Core.Connections;

namespace Trex.Tests;

/// <summary>
/// Computer control runs inside a connected tool server, so the only way T-Rex can give the pointer back is to end that server's process tree and
/// refuse further calls. These tests prove the release reaches every running server, survives one that fails to stop, and is undone only when the
/// user turns the switch back on.
/// </summary>
public sealed class ComputerControlGuardTests
{
    [Fact]
    public async Task A_release_stops_every_running_computer_server_and_refuses_the_next_call()
    {
        var guard = new ComputerControlGuard();
        var stops = new List<string>();
        using var first = guard.Track("windows-mcp", _ => { stops.Add("windows-mcp"); return ValueTask.CompletedTask; });
        using var second = guard.Track("second-mcp", _ => { stops.Add("second-mcp"); return ValueTask.CompletedTask; });

        Assert.False(guard.Released);
        Assert.Equal(2, await guard.ReleaseAsync("hotkey"));
        Assert.True(guard.Released);
        Assert.Equal(["windows-mcp", "second-mcp"], stops);
        Assert.Contains("did not touch the mouse or keyboard", ComputerControlGuard.Refusal);
    }

    [Fact]
    public async Task A_server_that_fails_to_stop_does_not_stop_the_others()
    {
        var guard = new ComputerControlGuard();
        var stopped = false;
        using var broken = guard.Track("broken-mcp", _ => throw new InvalidOperationException("the process is already gone"));
        using var working = guard.Track("working-mcp", _ => { stopped = true; return ValueTask.CompletedTask; });

        Assert.Equal(1, await guard.ReleaseAsync("permission off"));
        Assert.True(stopped);
        Assert.True(guard.Released);
    }

    [Fact]
    public async Task Turning_computer_control_back_on_allows_calls_again()
    {
        var guard = new ComputerControlGuard();
        using var session = guard.Track("windows-mcp", _ => ValueTask.CompletedTask);
        await guard.ReleaseAsync("stop");
        guard.Resume();
        Assert.False(guard.Released);
    }

    [Fact]
    public async Task A_server_that_already_finished_is_not_stopped_by_a_later_release()
    {
        var guard = new ComputerControlGuard();
        var stops = 0;
        var registration = guard.Track("windows-mcp", _ => { stops++; return ValueTask.CompletedTask; });
        registration.Dispose();

        Assert.Equal(0, await guard.ReleaseAsync("hotkey"));
        Assert.Equal(0, stops);
        Assert.True(guard.Released);
    }

    [Fact]
    public async Task A_computer_control_call_is_refused_while_control_is_released()
    {
        var windows = new McpServerSpec("windows-mcp", "/usr/bin/windows-mcp", [], new Dictionary<string, string>(), SkillId: "windows-mcp");
        var notes = new McpServerSpec("notes", "/usr/bin/notes", [], new Dictionary<string, string>(), SkillId: "notes-mcp");
        var guard = new ComputerControlGuard();

        Assert.True(ComputerControlGuard.IsComputerControl(windows));
        Assert.False(ComputerControlGuard.IsComputerControl(notes));
        Assert.Null(ComputerControlGuard.RefusalFor(windows, guard));
        Assert.Null(ComputerControlGuard.RefusalFor(windows, null));

        await guard.ReleaseAsync("hotkey");
        Assert.Equal(ComputerControlGuard.Refusal, ComputerControlGuard.RefusalFor(windows, guard));
        // Every other connected server keeps working: the release is about the mouse and keyboard, not about the agent.
        Assert.Null(ComputerControlGuard.RefusalFor(notes, guard));

        guard.Resume();
        Assert.Null(ComputerControlGuard.RefusalFor(windows, guard));
    }
}
