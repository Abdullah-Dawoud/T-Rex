using Trex.Core.Agents;
using Trex.Core.Runtime;

namespace Trex.Core.Connections;

/// <summary>
/// Stops the agents' hold on the mouse and keyboard. Computer control runs inside a connected tool server, so T-Rex cannot take the pointer back
/// itself: what it can do is end the server's process tree, which is the only thing injecting input, and refuse further computer-control calls
/// until the user turns the switch back on. Three things call this: the take-over hotkey, Stop on a running request, and turning the Computer
/// control switch off. Every release is logged with the reason it happened.
/// </summary>
public sealed class ComputerControlGuard(TrexLog? log = null)
{
    private readonly object _gate = new();
    private readonly Dictionary<string, Func<CancellationToken, ValueTask>> _sessions = new(StringComparer.Ordinal);

    /// <summary>True from a release until the user turns computer control back on.</summary>
    public bool Released { get; private set; }

    /// <summary>What a computer-control call is told while control is released.</summary>
    public const string Refusal =
        "Computer control was stopped, so T-Rex did not touch the mouse or keyboard. Turn Computer control off and on again in Permissions to allow it, and say so in your reply.";

    /// <summary>True for a connected server that injects input into this computer: T-Rex's reviewed computer-control tools.</summary>
    public static bool IsComputerControl(McpServerSpec server) =>
        Orchestration.CapabilityRouting.KnownTools.TryGetValue(server.SkillId, out var kind) && kind == Orchestration.ToolServerKind.Computer;

    /// <summary>The line a call gets instead of running while control is released, or null when the call may run.</summary>
    public static string? RefusalFor(McpServerSpec server, ComputerControlGuard? guard) =>
        guard is { Released: true } && IsComputerControl(server) ? Refusal : null;

    /// <summary>Registers a running tool server whose process injects input. Disposing the result stops tracking it.</summary>
    public IDisposable Track(string server, Func<CancellationToken, ValueTask> stop)
    {
        lock (_gate) _sessions[server] = stop;
        return new Registration(this, server);
    }

    /// <summary>
    /// Ends every tracked computer-control server and refuses new calls until <see cref="Resume"/>. Returns how many servers were stopped; a server
    /// that fails to stop is logged and does not stop the others.
    /// </summary>
    public async Task<int> ReleaseAsync(string reason, CancellationToken cancellationToken = default)
    {
        KeyValuePair<string, Func<CancellationToken, ValueTask>>[] sessions;
        lock (_gate)
        {
            Released = true;
            sessions = _sessions.ToArray();
        }
        var stopped = 0;
        foreach (var (server, stop) in sessions)
        {
            try { await stop(cancellationToken).ConfigureAwait(false); stopped++; }
            catch (Exception ex) { log?.Write("computer_control_stop_failed", new { server, error = Redactor.Redact(ex.Message) }); }
        }
        log?.Write("computer_control_released", new { reason, servers = sessions.Length, stopped });
        return stopped;
    }

    /// <summary>The user turned computer control back on: calls may run again.</summary>
    public void Resume()
    {
        lock (_gate)
        {
            if (!Released) return;
            Released = false;
        }
        log?.Write("computer_control_resumed", new { });
    }

    private void Untrack(string server)
    {
        lock (_gate) _sessions.Remove(server);
    }

    private sealed class Registration(ComputerControlGuard guard, string server) : IDisposable
    {
        private int _disposed;
        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposed, 1) == 0) guard.Untrack(server);
        }
    }
}
