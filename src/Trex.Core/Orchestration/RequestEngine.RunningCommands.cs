using Trex.Core.Agents;
using Trex.Core.Runtime;
using Trex.Core.Sessions;

namespace Trex.Core.Orchestration;

public sealed partial class RequestEngine
{
    private readonly System.Collections.Concurrent.ConcurrentDictionary<string, RunningCommands> _commands = new(StringComparer.Ordinal);

    /// <summary>Asks a download's server how large the file is. Set by the app; without it a size comes from what the command prints.</summary>
    public Func<Uri, CancellationToken, Task<long?>>? DownloadSize { get; set; }

    /// <summary>Raised after every look while commands run, and once when the last one ends.</summary>
    public event Action? CommandsChanged;

    /// <summary>The commands this request's agents have running now, oldest first.</summary>
    public IReadOnlyList<RunningCommand> Commands => _commands.IsEmpty ? [] :
        _commands.SelectMany(run => run.Value.Now.Select(command => command with { Id = run.Key + "/" + command.Id })).OrderBy(command => command.Started).ToArray();

    /// <summary>Stops one running command. The agent is told it ended and goes on.</summary>
    public bool StopCommand(string id)
    {
        var split = id.IndexOf('/');
        return split > 0 && _commands.TryGetValue(id[..split], out var run) && run.Stop(id[(split + 1)..]);
    }

    private RunningCommands WatchCommands(string runId, string agent, int process, Action working, CancellationToken token)
    {
        var watch = new RunningCommands(agent, process, DownloadSize);
        _commands[runId] = watch;
        Background.FireAndLog(async () =>
        {
            using var timer = new PeriodicTimer(TimeSpan.FromSeconds(2));
            var shown = false;
            try
            {
                while (await timer.WaitForNextTickAsync(token).ConfigureAwait(false) && _commands.TryGetValue(runId, out var current) && ReferenceEquals(current, watch))
                {
                    if (watch.Look(token)) working();
                    var any = watch.Now.Count > 0;
                    if (any || shown) CommandsChanged?.Invoke();
                    shown = any;
                }
            }
            catch (OperationCanceledException) { }
            finally { ProgramWork.Forget(process); }
        }, "command_watch", _log);
        return watch;
    }

    private void ForgetCommands(string runId)
    {
        if (_commands.TryRemove(runId, out var gone) && gone.Now.Count > 0) CommandsChanged?.Invoke();
    }

    private static void NoteCommand(RunningCommands? commands, AgentActivity activity)
    {
        if (commands is null || activity.Surface != AgentSurface.Terminal || activity.Id.Length == 0) return;
        if (activity.Kind == ActivityKind.ToolStarted)
            commands.Started(activity.Id, activity.Command.Length > 0 ? activity.Command : activity.Detail.Length > 0 ? activity.Detail : activity.Text, activity.Purpose);
        else if (activity.Kind == ActivityKind.Output) commands.Printed(activity.Id, activity.Text);
        else if (activity.Kind == ActivityKind.ToolFinished) commands.Reported(activity.Id);
    }
}
