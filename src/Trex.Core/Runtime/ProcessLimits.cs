namespace Trex.Core.Runtime;

/// <summary>
/// Hard limits that no caller can turn off. A child process or tool call that never ends would stop the whole request,
/// so an infinite or oversized timeout is always replaced by these ceilings.
/// </summary>
public static class ProcessLimits
{
    /// <summary>The longest any one child process may run.</summary>
    public static readonly TimeSpan HardLifetime = TimeSpan.FromMinutes(60);

    /// <summary>The longest it may run while one of its commands is still receiving a download.</summary>
    public static readonly TimeSpan DownloadLifetime = TimeSpan.FromHours(6);

    /// <summary>The longest a child process may stay silent (no output on stdout or stderr) before it is killed.</summary>
    public static readonly TimeSpan MaximumSilence = TimeSpan.FromMinutes(10);

    /// <summary>The longest any one MCP tool call may run.</summary>
    public static readonly TimeSpan ToolCall = TimeSpan.FromMinutes(15);

    /// <summary>The requested timeout, or <paramref name="ceiling"/> when it is infinite, not positive or longer than the ceiling.</summary>
    public static TimeSpan Clamp(TimeSpan requested, TimeSpan ceiling) =>
        requested == Timeout.InfiniteTimeSpan || requested <= TimeSpan.Zero || requested > ceiling ? ceiling : requested;
}
