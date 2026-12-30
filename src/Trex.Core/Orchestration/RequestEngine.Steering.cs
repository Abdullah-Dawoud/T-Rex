using System.Collections.Concurrent;
using System.Diagnostics;
using System.Text;
using System.Text.RegularExpressions;
using Trex.Core.Agents;
using Trex.Core.Runtime;
using Trex.Core.Sessions;

namespace Trex.Core.Orchestration;

public enum SteerKind { Status, Correction }

/// <summary>What T-Rex answers to a message sent while a request is running.</summary>
public sealed record SteerReply(SteerKind Kind, string Text, LiveMessage Message);

/// <summary>
/// Live steering: a message sent during a run never waits for the run to end and never stops it.
/// A status question is answered at once from real telemetry. Any other message is a course correction:
/// it goes into the running agent's own conversation, and to every agent call that starts afterwards, ahead of the original goal.
/// </summary>
public sealed partial class RequestEngine
{
    /// <summary>The agent currently leading this request.</summary>
    public TeamMember Leader => _leader;

    private readonly List<(DateTimeOffset At, string Text)> _steering = [];
    private LiveInput? _liveInput;
    private LiveInput _live => LazyInitializer.EnsureInitialized(ref _liveInput, () => new LiveInput { Waiting = TakeUnread });

    /// <summary>The most text of one call that is shown and saved while it works.</summary>
    private const int PublicTextLimit = 65_536;
    private readonly ConcurrentDictionary<string, AgentLiveState> _liveAgents = new(StringComparer.Ordinal);

    private static readonly Regex StatusQuestion = new(
        @"\b(are\s+you\s+(still\s+)?(working|running|stuck|there|alive|frozen|hung)|still\s+(working|running|going|stuck)|(is|are)\s+(it|this|everything)\s+(stuck|frozen|hung|working|running)|what('?s|\s+is)\s+(the\s+)?(status|progress|happening|going\s+on)|how\s+(long|far|much\s+longer)|any\s+update|what\s+are\s+you\s+doing|where\s+are\s+(we|you))\b"
        // A message that is only the word ("status", "progress?", "status update") asks about the run. A sentence that merely ends with
        // the word ("fix the build status", "save your progress") is an instruction and reaches the agents.
        + @"|^\W*(the\s+)?(status|progress)(\s+(update|report|check))?\s*[?.!]*\s*$",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Compiled, TimeSpan.FromMilliseconds(100));

    /// <summary>True for a question about the run itself ("are you still working or stuck?"), not an instruction.</summary>
    public static bool IsStatusInquiry(string message)
    {
        var text = message.Trim();
        if (text.Length == 0 || text.Length > 240) return false;
        try { return StatusQuestion.IsMatch(text); }
        catch (RegexMatchTimeoutException) { return false; }
    }

    /// <summary>The most characters of one live correction that reach the agents.</summary>
    internal const int MaximumSteeringLength = 1500;

    /// <summary>
    /// The correction as agents and the timeline receive it: redacted first (so a cut never leaves part of a secret), then cut to the
    /// limit with an explicit marker, so an agent never follows a sentence that silently stops mid-thought.
    /// </summary>
    internal static string SteeringText(string message)
    {
        var text = Redactor.Redact(message.Trim());
        return text.Length <= MaximumSteeringLength ? text
            : text[..MaximumSteeringLength] + $" [Message truncated by T-Rex: the remaining {text.Length - MaximumSteeringLength} characters were not included.]";
    }

    /// <summary>Corrections given so far in this run, oldest first.</summary>
    public IReadOnlyList<string> SteeringNotes { get { lock (_steering) return _steering.Select(item => item.Text).ToList(); } }

    /// <summary>Handles one message sent while the request runs. Never aborts or resets running work.</summary>
    public SteerReply Steer(string message)
    {
        var text = message.Trim();
        if (IsStatusInquiry(text))
        {
            var report = StatusReport();
            var asked = Place(Redactor.Redact(text), read: true, report);
            Save();
            return new(SteerKind.Status, report, asked);
        }
        var stored = SteeringText(text);
        // Its place is taken before anyone reads it, so the answer to it can only come after it.
        var placed = Place(stored, read: false);
        lock (_steering)
        {
            _steering.Add((DateTimeOffset.UtcNow, stored));
            if (_steering.Count > 12) _steering.RemoveAt(0);
        }
        AddTimeline(TimelineKind.Input, "You (live): " + stored);
        Save();
        var delivered = _live.Post(stored);
        if (delivered > 0) lock (Session) placed.Read = true;
        var running = Tasks().Count(task => task.State is TaskState.Running or TaskState.Starting or TaskState.Verifying);
        return new(SteerKind.Correction, delivered > 0 ? "Sent to the agent that is working now." : running > 0
            ? "Noted. The work already running continues without losing progress; every step that starts from now on follows your update."
            : "Noted. The next step follows your update.", placed);
    }

    private LiveMessage Place(string text, bool read, string reply = "")
    {
        lock (Session)
        {
            var message = new LiveMessage { Text = text, Read = read, Reply = reply, After = Session.EventSequence,
                Said = LiveMessage.Since(Session.LiveMessages, Session.PartialResponse) };
            Session.LiveMessages.Add(message);
            if (Session.LiveMessages.Count > 100) Session.LiveMessages.RemoveAt(0);
            return message;
        }
    }

    /// <summary>The messages no agent has read, marked as read: the caller hands them over.</summary>
    internal string TakeUnread()
    {
        lock (Session)
        {
            var unread = Session.LiveMessages.Where(message => !message.Read).ToList();
            foreach (var message in unread) message.Read = true;
            return string.Join("\n", unread.Select(message => message.Text));
        }
    }

    /// <summary>Corrections for the prompt of the next agent call. Empty when nobody steered.</summary>
    private string SteeringSection() => SteeringSince(DateTimeOffset.MinValue);

    /// <summary>The messages sent after a prompt was written. An agent that takes over, or tries again, has not seen them yet.</summary>
    private string SteeringSince(DateTimeOffset moment)
    {
        var unread = TakeUnread();
        lock (_steering)
        {
            var notes = _steering.Where(item => item.At > moment || unread.Contains(item.Text, StringComparison.Ordinal)).ToList();
            if (notes.Count == 0) return "";
            return "\nLIVE UPDATES FROM THE USER (newer than the goal above; follow them, and keep completed work):\n"
                + string.Join("\n", notes.Select(item => "- " + item.Text)) + "\n";
        }
    }

    /// <summary>Real telemetry: tasks, the active agent and command, elapsed time and process CPU.</summary>
    public string StatusReport()
    {
        var tasks = Tasks();
        var builder = new StringBuilder();
        var done = tasks.Count(task => task.State is TaskState.Done);
        var elapsed = TimeSpan.FromSeconds(LiveElapsedSeconds);
        builder.Append(Session.Status == SessionStatus.Paused ? "Paused. " : "Running. ");
        builder.Append($"Elapsed {Format(elapsed)}");
        if (tasks.Count > 0) builder.Append($"; {done} of {tasks.Count} tasks done");
        builder.AppendLine(".");
        foreach (var task in tasks.Where(task => task.State is TaskState.Running or TaskState.Starting or TaskState.Verifying))
        {
            var since = task.Started is { } started ? Format(DateTimeOffset.UtcNow - started) : "just now";
            builder.AppendLine($"Active: {task.Id} {Redactor.Redact(task.Title)} ({task.Agent}), {since}.");
        }
        foreach (var agent in _liveAgents.Values.Where(item => item.State is AgentWorkState.Working or AgentWorkState.Planning or AgentWorkState.Reviewing or AgentWorkState.Answering))
        {
            builder.AppendLine($"{agent.Name}: {Redactor.Redact(agent.Text)}");
        }
        var commands = Commands;
        foreach (var running in commands)
        {
            builder.Append($"Running now: {running.Title}, {Format(DateTimeOffset.UtcNow - running.Started)}.");
            foreach (var file in running.Downloads) builder.Append($" {file.Name}: {Trex.Core.Downloads.DownloadText.Progress(file.Bytes, file.Total, file.BytesPerSecond, file.Left)}.");
            builder.AppendLine();
        }
        SessionCommandEvidence? command;
        lock (Session) command = Session.CommandEvidence.LastOrDefault(item => !item.Finished);
        if (commands.Count == 0 && command is not null) builder.AppendLine("Command in flight: " + Redactor.Redact(command.Command.Length > 200 ? command.Command[..200] + "…" : command.Command));
        var quiet = TimeSpan.FromSeconds(Math.Max(0, (DateTimeOffset.UtcNow - LastProviderActivity).TotalSeconds));
        if (LastProviderActivity != default) builder.AppendLine($"Last reported activity {Format(quiet)} ago." + (quiet > TimeSpan.FromMinutes(3)
            ? (_options.StallLimit == Timeout.InfiniteTimeSpan ? " The stall guard is off." : $" A call that stays silent for {Format(_options.StallLimit)} is stopped; files it already wrote are saved.") : ""));
        return builder.ToString().TrimEnd();
    }

    private static string Format(TimeSpan span) => span.TotalHours >= 1 ? $"{(int)span.TotalHours}h {span.Minutes}m"
        : span.TotalMinutes >= 1 ? $"{(int)span.TotalMinutes}m {span.Seconds}s" : $"{Math.Max(0, (int)span.TotalSeconds)}s";

    private long _lastActivityTicks;
    /// <summary>When any agent last reported anything (UTC); default when none has.</summary>
    internal DateTimeOffset LastProviderActivity => _lastActivityTicks == 0 ? default : new DateTimeOffset(Interlocked.Read(ref _lastActivityTicks), TimeSpan.Zero);
    private void NoteActivity() => Interlocked.Exchange(ref _lastActivityTicks, DateTimeOffset.UtcNow.UtcTicks);
}
