using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using Trex.Core.Sessions;
using Trex.Desktop.Ui;

namespace Trex.Desktop.Pages;

/// <summary>
/// What the live header reads. Kept separate from the control so the states are checkable without a window.
/// </summary>
public sealed record LiveHeaderState(string Label, string DotBrush, bool Animating)
{
    /// <summary>
    /// The header for the current run, read from the run's own status: Working while the run is live, Stalled once the
    /// engine's own silence limit has passed, "Finished in …" when it delivered a result, and "Stopped after …" when it
    /// ended without one. A status this does not know says nothing rather than saying the run stopped, because a header
    /// that guesses "Stopped" over a run that is queued or working is the worst thing it can say.
    /// </summary>
    /// <param name="status">The run's status. The header no longer infers an ending from a sentence or a flag.</param>
    /// <param name="reviewClean">Whether the finished run's review was a clean pass. The colour reads that fact, not the phase word.</param>
    public static LiveHeaderState From(SessionStatus? status, bool stalled, string doneIn, bool reviewClean = false, bool reviewing = false, bool declined = false)
    {
        if (status is not { } value) return new("", "Text3Brush", Animating: false);
        // A chat waiting for an answer is not working. It says what it needs, offers no Stop, and does not animate: the header used to
        // read "Working" with a Stop button and a frozen clock beside a row that said "waiting for your answer".
        if (value is SessionStatus.WaitingForInput or SessionStatus.WaitingForApproval)
            return new(SessionStatusText.Label(value), "WarningBrush", Animating: false);
        // A review that is running is work, and it keeps its clock and its Stop, but the header says what the run is doing instead of
        // "Working" over a row that says "Reviewing the saved result".
        if (reviewing) return new("Reviewing", "AccentBrush", Animating: true);
        // Paused and Stopping are active statuses, so the arm below called them "Working" while the column and the card beside them said "Paused":
        // the app's own log shows record Paused, drawn Paused, working false, label Working in one line. A run that is paused is not working, and the
        // header says the word the rest of the screen says.
        if (value is SessionStatus.Paused or SessionStatus.Stopping)
            return new(value == SessionStatus.Paused ? "Paused" : "Stopping", "WarningBrush", Animating: false);
        if (SessionStatusText.IsActive(value))
            return stalled ? new("Stalled", "DangerBrush", Animating: false)
                           : new("Working", "AccentBrush", Animating: true);
        if (SessionStatusText.IsSuccessful(value))
            return new((doneIn.Length > 0 ? "Completed in " : "Completed") + doneIn,
                reviewClean ? "SuccessBrush" : "WarningBrush", Animating: false);
        // Every status that ends a run without a delivered result, named one by one. No arm below stands for "anything
        // else stopped": a state added later has to be given a word here before the header will claim it ended.
        // One run, one word: the header says the same word the body and the card say, from the status itself. A run that
        // never started has no duration to report, because nothing ran.
        if (value is SessionStatus.Failed or SessionStatus.StartFailed or SessionStatus.Partial or SessionStatus.Unverified
            or SessionStatus.Cancelled or SessionStatus.Interrupted or SessionStatus.ExecutionReview)
        {
            var word = SessionStatusText.Label(value, declined: declined);
            var timed = doneIn.Length > 0 && value is not SessionStatus.StartFailed;
            return new(timed ? word + " after " + doneIn : word, "WarningBrush", Animating: false);
        }
        return new("", "Text3Brush", Animating: false);
    }
}

/// <summary>
/// The live header pinned above the feed: a pulse, the state, the step that is running now, the counters and a stop
/// control while work is in flight. When the run ends it settles on "Finished in …" and stops moving.
/// </summary>
public sealed class LiveActivityHeader : Border
{
    private readonly Workspace _workspace;
    private readonly TextBlock _label = Kit.Text("", "small"), _step = Kit.Text("", "caption", "Text2Brush"),
        _clock = Kit.Text("", "mono", "Text3Brush"), _counter = Kit.Text("", "caption", "Text3Brush"),
        _quiet = Kit.Text("", "caption", "DangerBrush"),
        _team = Kit.Text("", "caption", "Text3Brush");
    private readonly Border _dot = new() { Width = 8, Height = 8, CornerRadius = new CornerRadius(4), VerticalAlignment = VerticalAlignment.Center };
    private readonly LiveActivityClock _live = new();
    private readonly DispatcherTimer _tick = new() { Interval = TimeSpan.FromMilliseconds(250) };
    private LiveHeaderState _state = LiveHeaderState.From(null, false, "");
    private bool _working;
    private bool _simple;
    private double _pulse = 1;
    private string _doneIn = "", _sessionId = "";
    private string _stateLogged = "";

    public LiveActivityHeader(Workspace workspace)
    {
        _workspace = workspace;
        // One threshold for the header and the engine: silence is only a stall when the engine would stop the call.
        _live.QuietAfter = LiveActivityClock.StallAfter(workspace.Settings.TimeLimits.StallMinutes);
        Classes.Add("panel");
        Margin = new Thickness(Kit.Space4, 4, Kit.Space4, 4);
        Padding = new Thickness(12, 6, 8, 6);
        _label.FontWeight = FontWeight.SemiBold;
        _quiet.IsVisible = false;
        var line = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,Auto,*,Auto,Auto"), ColumnSpacing = 8 };
        line.Children.Add(_dot);
        var name = Kit.Row(6, _label, _step);
        Grid.SetColumn(name, 1); line.Children.Add(name);
        Grid.SetColumn(_clock, 3); line.Children.Add(_clock);
        Grid.SetColumn(_counter, 4); line.Children.Add(_counter);
        Child = Kit.Column(4, line, _team, _quiet);
        _dot.Res(Border.BackgroundProperty, "Text3Brush");
        _tick.Tick += (_, _) => Tick();
        IsVisible = false;
    }

    /// <summary>
    /// The simple view shows the state and the stop control, nothing else. The step name, the clock, the counter and
    /// the quiet line belong to the detailed view; hiding them leaves the same header, only quieter.
    /// </summary>
    public void SetSimple(bool simple)
    {
        if (_simple == simple) return;
        _simple = simple;
        Apply(_workspace.Session);
    }

    /// <summary>Stops the run through the same confirmation the rest of the app uses.</summary>
    /// <summary>The label the header shows: Working, Stalled, Done in … or empty when there is nothing live.</summary>
    public string StateText => _label.Text ?? "";
    public string StepText => _step.Text ?? "";
    public string ClockText => _clock.Text ?? "";
    public string CounterText => _counter.Text ?? "";
    public string QuietText => _quiet.IsVisible ? _quiet.Text ?? "" : "";
    public string TeamText => _team.IsVisible ? _team.Text ?? "" : "";

    /// <summary>Quiet for this long is worth a line, in normal colour. Red is kept for a real stall.</summary>
    internal static readonly TimeSpan QuietNoticeAfter = TimeSpan.FromSeconds(20);

    /// <summary>
    /// The line under the state while nothing has arrived. It reports what is measured, how long the app has heard
    /// nothing, and names the last thing it did hear as the last thing, not as the current step. It never claims the
    /// agent is still working: the only evidence for that is an event, and the whole point of this line is that none came.
    /// </summary>
    /// <summary>
    /// What the line under the run says when nothing has come back. It carries no duration: the run's own clock is on the
    /// row above, and two numbers for one wait read as a bug. It names when the last thing arrived and what it was, and
    /// when the run has stalled it says that plainly instead of repeating that the agent is working.
    /// </summary>
    /// <param name="last">The newest thing the run recorded, or empty.</param>
    /// <param name="at">When that thing was recorded. Without it the line names no event at all.</param>
    /// <param name="agent">The agent, when the run has stalled and this line is the one place its name still belongs.</param>
    internal static string QuietLine(string last, DateTimeOffset? at = null, string agent = "") =>
        (agent.Length > 0 ? "Nothing has come back from " + agent : "No update")
        + (at is { } when ? " since " + when.ToLocalTime().ToString("HH:mm") : "")
        + (last.Length > 0 && at is not null ? ": " + last : "") + ".";

    /// <summary>
    /// The newest thing the run recorded, and when. Silence is measured from this, so it is the same evidence the plan bar
    /// reads: a warning that says nothing is happening may only appear when nothing has happened.
    /// </summary>
    internal static (DateTimeOffset? At, string Title) NewestActivity(Session? session)
    {
        if (session is null) return (null, "");
        RuntimeEvent? newest = null;
        foreach (var item in session.Events)
            if (newest is null || item.At >= newest.At) newest = item;
        if (newest is null) return (null, "");
        // The sentence the feed uses for the same event, from the same projection, so the two surfaces cannot say one
        // event two ways.
        var groups = ActivityProjection.Build([newest]);
        return (newest.At, groups.Count > 0 ? ActivityProjection.DisplayTitle(groups[^1]) : newest.Title);
    }

    /// <summary>The team line under the state, or empty when the request was not given an Auto team.</summary>
    internal static string TeamLine(string teams) => teams.Length == 0 ? "" : "Auto team · " + teams;

    /// <summary>
    /// Where the run is in its plan, when there is a plan: "step 3 of 5". A plan has a known total, so the number is
    /// honest (finding 216). With no plan there is no total, so nothing is said - a bare running count reads as
    /// progress and is not one.
    /// </summary>
    internal static string PlanProgress(Session? session)
    {
        if (session is null || session.Tasks.Count == 0) return "";
        var total = session.Tasks.Count;
        var finished = session.Tasks.Count(task => task.State is TaskState.Done or TaskState.Failed or TaskState.Cancelled or TaskState.Skipped);
        var at = Math.Min(finished + 1, total);
        return "step " + at + " of " + total;
    }

    /// <summary>
    /// Who is working right now, read from the plan's own task states (finding 236). The app knew this and did not say
    /// it in the header, so in team work the person could not tell who was running. Empty when nobody is.
    /// </summary>
    internal static string WorkingLine(Session? session, Func<string, string>? name = null)
    {
        if (session is null) return "";
        var agents = session.Tasks
            .Where(task => (task.State is TaskState.Running or TaskState.Verifying) && task.Agent.Length > 0)
            .Select(task => name?.Invoke(task.Agent) ?? task.Agent)
            .Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        if (agents.Length == 0) return "";
        if (agents.Length == 1) return agents[0] + " is working";
        var shown = string.Join(", ", agents.Take(3));
        return shown + (agents.Length > 3 ? $" and {agents.Length - 3} more" : "") + " are working";
    }
    /// <summary>The dot's current opacity: it moves while work runs and holds still when it does not.</summary>
    public double Pulse => _pulse;

    /// <summary>Reads the workspace and updates the header. Called on every live refresh and on the header's own tick.</summary>
    public void Sync()
    {
        var session = _workspace.Session;
        if (session is null || session.Id != _sessionId)
        {
            _sessionId = session?.Id ?? "";
            _doneIn = "";
            SyncLimits();
            _live.Work(false, DateTimeOffset.UtcNow);
        }
        var live = _workspace.IsRunning;
        var phase = session is null ? "" : HomeLiveProjection.Build(session, live).State;
        var running = live && session is { Status: SessionStatus.Running } && phase is not ("Waiting" or "Paused");
        // The header reads the elapsed value the stats column reads, from the same projection, so one run cannot show two
        // different lengths of time. Words here because the header is a sentence; the column keeps its clock.
        if (_working && !running && _doneIn.Length == 0 && session is not null)
            _doneIn = Spoken(HomeLiveProjection.Build(session, false).Usage.Elapsed);
        if (!_working) _doneIn = running ? "" : _doneIn;
        _working = running;
        SyncLimits();
        _live.Work(running, DateTimeOffset.UtcNow);
        FeedNewestEvent(session);
        Apply(session);
        if (running) { if (!_tick.IsEnabled) _tick.Start(); }
        else _tick.Stop();
    }

    internal void Tick()
    {
        if (!_working) { _tick.Stop(); return; }
        SyncLimits();
        _live.Work(true, DateTimeOffset.UtcNow);
        FeedNewestEvent(_workspace.Session);
        Apply(_workspace.Session);
    }

    /// <summary>A length of time in words, so a duration never reads as a time of day.</summary>
    internal static string Spoken(TimeSpan span)
    {
        // Whole seconds from the same rule the clock uses, so the two never disagree by a second.
        var total = (int)HomeLiveView.ElapsedSeconds(span);
        var minutes = total / 60;
        var seconds = total % 60;
        return minutes > 0 ? minutes + " min " + seconds + " s" : seconds + " s";
    }

    private DateTimeOffset? _lastActivity;

    /// <summary>An event the run recorded is activity, whatever kind it was: it resets the silence clock.</summary>
    private void FeedNewestEvent(Session? session)
    {
        if (NewestActivity(session) is not { At: { } at } newest) return;
        if (_lastActivity is { } seen && at <= seen) return;
        _lastActivity = at;
        _live.Event(DateTimeOffset.UtcNow);
    }

    /// <summary>How long the run has recorded nothing, from the newest event's own time. The one measure the warning uses.</summary>
    internal TimeSpan Silence(Session? session) => QuietFor(session);

    /// <summary>How long the run has recorded nothing, from the newest event's own time.</summary>
    private TimeSpan QuietFor(Session? session)
    {
        if (NewestActivity(session) is not { At: { } at }) return TimeSpan.Zero;
        var now = DateTimeOffset.UtcNow;
        return now > at ? now - at : TimeSpan.Zero;
    }

    /// <summary>The person's own time limits decide when quiet becomes a stall, not a constant in this file.</summary>
    private void SyncLimits()
    {
        var limits = _workspace.Settings.TimeLimits;
        _live.MonitorInactivity = limits.MonitorInactivity;
        _live.QuietAfter = limits.MonitorInactivity && limits.StallMinutes > 0
            ? TimeSpan.FromMinutes(Math.Clamp(limits.StallMinutes, 1, 720)) : Timeout.InfiniteTimeSpan;
    }

    private void Apply(Session? session)
    {
        var snapshot = session is null ? null : HomeLiveProjection.Build(session, _workspace.IsRunning);
        var step = snapshot?.Steps.LastOrDefault(item => item.Active)?.Title
            ?? (snapshot?.Steps.Length > 0 ? snapshot.Steps[^1].Title : "");
        var quiet = _working ? QuietFor(session) : TimeSpan.Zero;
        // A step that is in flight is not quiet: it is busy, and the line says so with how long it has been running.
        var busy = session?.Tasks.FirstOrDefault(task => task.State is TaskState.Running or TaskState.Verifying);
        var busyStep = busy?.Title ?? "";
        var busyFor = busy?.Started is { } startedAt && DateTimeOffset.UtcNow > startedAt ? DateTimeOffset.UtcNow - startedAt : TimeSpan.Zero;
        var commands = _working ? _workspace.RunningCommands : [];
        var stalled = _live.MonitorInactivity && _live.QuietAfter != Timeout.InfiniteTimeSpan && quiet > _live.QuietAfter && !commands.Any(command => command.Working);
        // An approval that is waiting on the person is a waiting state, whatever the run's own status says: the engine keeps the session
        // Running while it waits for the answer, so the header read "Working" with a live Stop and a clock beside a card asking for a decision.
        var awaiting = _workspace.OpenChatAwaitsThePerson;
        // The clock and the Stop belong to a run this app is actually running. A record whose owner is gone is not Working, whatever its
        // stored status says, so the header runs the same ownership test the store runs before it draws either of them. A saved chat with an
        // unanswered approval reads as waiting on the person; any other saved chat that still says Running reads Interrupted.
        var working = _working && session is { } open && _workspace.RunningSessionIds.Contains(open.Id);
        var status = _workspace.DrawnStatus(session, awaiting);
        Apply(working, stalled, status, _doneIn, step, snapshot?.Steps.Length ?? 0,
            _workspace.Engine is { } engine ? TimeSpan.FromSeconds(engine.LiveElapsedSeconds) : _live.Elapsed, quiet,
            WorkingLine(session, id => _workspace.Core.Registry.Get(id)?.Name ?? id), PlanProgress(session),
            reviewClean: session?.Status is SessionStatus.Complete or SessionStatus.CompleteWithFallback,
            lastHeard: NewestActivity(session).Title, lastHeardAt: NewestActivity(session).At, busyStep: busyStep, busyFor: busyFor,
            awaitingApproval: awaiting, commands: commands,
            reviewing: snapshot?.State is WorkflowPhase.Reviewing or WorkflowPhase.OutputReadyReviewing, declined: session?.EndedByDenial == true);
    }

    /// <summary>
    /// Renders one header state. Everything it needs is passed in, so the same code path serves the live workspace and
    /// a check of what the header reads in each state.
    /// </summary>
    internal void Apply(bool working, bool stalled, SessionStatus? status, string doneIn, string step, int count, TimeSpan elapsed, TimeSpan quiet, string workingLine = "", string planProgress = "", bool reviewClean = false, string lastHeard = "", DateTimeOffset? lastHeardAt = null, string busyStep = "", TimeSpan busyFor = default, bool awaitingApproval = false, bool reviewing = false, bool declined = false, IReadOnlyList<Trex.Core.Runtime.RunningCommand>? commands = null)
    {
        // A wait on the person ends the working state: no clock, no step, no Stop. Both waiting states are read the same way.
        if (awaitingApproval) { working = false; status = SessionStatus.WaitingForApproval; }
        var state = LiveHeaderState.From(status, stalled, doneIn, reviewClean, reviewing, declined);
        // One line per change of what the header draws, carrying the chat and the record's own status, so a sighting on screen can be matched to
        // a record without a debugger. A header that reads Working for a chat nothing owns becomes a fact in the log instead of a story.
        // The ledger's phase and the cards waiting on the person are logged with the state: "Waited on you" counts the ledger's Waiting phase, so a figure
        // that stops while a card is open shows here as phase Active with a pending card.
        var ledgerPhase = _workspace.Session is { Timing: { } timing } ? timing.Phase.ToString() : "none";
        var pendingCards = _workspace.PendingApprovals.Count(item => item.SessionId == _sessionId);
        var signature = $"{_sessionId}|{status}|{working}|{awaitingApproval}|{state.Label}|{ledgerPhase}|{pendingCards}";
        if (signature != _stateLogged)
        {
            _stateLogged = signature;
            _workspace.Core.Log.Write("header_state", new
            {
                chat = _sessionId,
                record = _workspace.Session is { } openChat && openChat.Id == _sessionId ? openChat.Status.ToString() : "none",
                owned = _workspace.RunningSessionIds.Contains(_sessionId),
                awaiting = awaitingApproval,
                drawn = status?.ToString() ?? "",
                label = state.Label,
                working,
                ledgerPhase,
                pendingCards,
            });
        }
        _state = state;
        IsVisible = state.Label.Length > 0;
        if (!IsVisible) return;
        _label.Text = state.Label;
        _label.Res(TextBlock.ForegroundProperty, state.Label == "Stalled" ? "DangerBrush" : "TextBrush");
        _dot.Res(Border.BackgroundProperty, state.DotBrush);
        _step.Text = working ? step : "";
        _step.IsVisible = !_simple && _step.Text.Length > 0;
        if (working && commands is { Count: > 0 } running)
        {
            if (state.Label == "Working") _label.Text = RunningWorkText.State(running);
            _step.Text = RunningWorkText.Step(running);
            _step.IsVisible = !_simple && _step.Text.Length > 0;
        }
        _clock.Text = working ? HomeLiveView.ClockText(elapsed) : "";
        _clock.IsVisible = !_simple && _clock.Text.Length > 0;
        // While a plan exists the header says where the run is in it; with no plan the running count stays away and the
        // settled count is what the run took, not progress.
        _counter.Text = working ? planProgress : count > 0 ? count + (count == 1 ? " step" : " steps") : "";
        _counter.IsVisible = !_simple && _counter.Text.Length > 0;
        // Who is working when the plan says so; the Auto team line stays for a run with no running task of its own.
        _team.Text = working ? (workingLine.Length > 0 ? workingLine : TeamLine(_workspace.AutoTeamLabel)) : "";
        // A stalled run is not working, so the line that says an agent is working goes while it is stalled.
        _team.IsVisible = !_simple && !stalled && _team.Text.Length > 0;
        // One step, one clock: the row above already names the step and shows its elapsed time, so while a step is in
        // flight this line adds nothing and stays away. It exists for the other case, silence with nothing in flight.
        var waiting = working && commands is { Count: > 0 };
        _quiet.IsVisible = !_simple && working && (waiting || quiet >= QuietNoticeAfter && busyStep.Length == 0);
        _quiet.Text = _quiet.IsVisible
            ? waiting ? RunningWorkText.Next(commands!) : QuietLine(lastHeard, lastHeardAt, stalled ? (workingLine.Length > 0 ? workingLine.Replace(" is working", "") : _workspace.AutoTeamLabel) : "")
            : "";
        _quiet.Res(TextBlock.ForegroundProperty, stalled ? "DangerBrush" : "Text2Brush");
        // The pulse is decoration: with reduced motion the dot holds a steady opacity instead of breathing.
        _pulse = state.Animating && TextShimmer.MotionEnabled
            ? 0.45 + 0.55 * (Math.Cos(Environment.TickCount64 / 1000.0 * Math.PI) + 1) / 2
            : 1;
        _dot.Opacity = _pulse;
    }
}
