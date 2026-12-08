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
public sealed record LiveHeaderState(string Label, string DotBrush, bool StopVisible, bool Animating)
{
    /// <summary>
    /// The header for the current run: Working while it moves, Stalled only once the engine's own silence limit has
    /// passed, "Finished in …" once it delivered a result, and "Stopped after …" when it did not, which then stays put.
    /// </summary>
    /// <summary>
    /// Whether the phase names a result that was delivered. The word the app shows is "Finished" since the vocabulary
    /// work; "Completed" and "Output Ready" are the older names, kept so a session saved before the rename still
    /// reads as delivered rather than as stopped.
    /// </summary>
    /// A delivered result whose review was skipped or failed reads "Finished · <review outcome>", so it is delivered too.
    private static bool Delivered(string phase) => phase is "Finished" or "Completed" or "Output Ready"
        || phase.StartsWith("Finished · ", StringComparison.Ordinal);

    /// <param name="reviewClean">Whether the finished run's review was a clean pass. The colour reads that fact, not the phase word.</param>
    public static LiveHeaderState From(bool running, bool stalled, string phase, string doneIn, bool reviewClean = false)
    {
        if (running && stalled) return new("Stalled", "DangerBrush", StopVisible: true, Animating: false);
        if (running) return new("Working", "AccentBrush", StopVisible: true, Animating: true);
        // Any phase that is not running has finished, whatever the run called it. The old allow-list of phase names
        // missed the review variants, so the label came back empty and the header hid itself exactly when the review
        // was skipped or failed (finding 217). Green is kept for a result whose review also finished.
        // "Done" is a word for success, so a run that did not deliver says "Stopped after" instead (finding 235).
        // Output Ready is a delivered result - the review outcome is carried separately - so it keeps "Done in".
        if (doneIn.Length > 0)
            return new((Delivered(phase) ? "Finished in " : "Stopped after ") + doneIn,
                Delivered(phase) && reviewClean ? "SuccessBrush" : "WarningBrush", StopVisible: false, Animating: false);
        return new("", "Text3Brush", StopVisible: false, Animating: false);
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
    private readonly Button _stop;
    private readonly LiveActivityClock _live = new();
    private readonly DispatcherTimer _tick = new() { Interval = TimeSpan.FromMilliseconds(250) };
    private LiveHeaderState _state = LiveHeaderState.From(false, false, "", "");
    private bool _working;
    private bool _simple;
    private double _pulse = 1;
    private string _doneIn = "", _sessionId = "";

    public LiveActivityHeader(Workspace workspace)
    {
        _workspace = workspace;
        // One threshold for the header and the engine: silence is only a stall when the engine would stop the call.
        _live.QuietAfter = LiveActivityClock.StallAfter(workspace.Settings.TimeLimits.StallMinutes);
        Classes.Add("panel");
        Margin = new Thickness(Kit.Space4, 4, Kit.Space4, 4);
        Padding = new Thickness(12, 8);
        _stop = Kit.Button("Stop", () => _ = StopAsync(), "subtle", Icons.Stop, "Stop this run");
        _stop.IsVisible = false;
        _label.FontWeight = FontWeight.SemiBold;
        _quiet.IsVisible = false;
        AutomationProperties.SetName(_stop, "Stop this run");
        var line = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,Auto,*,Auto,Auto,Auto"), ColumnSpacing = 8 };
        line.Children.Add(_dot);
        var name = Kit.Row(6, _label, _step);
        Grid.SetColumn(name, 1); line.Children.Add(name);
        Grid.SetColumn(_clock, 3); line.Children.Add(_clock);
        Grid.SetColumn(_counter, 4); line.Children.Add(_counter);
        Grid.SetColumn(_stop, 5); line.Children.Add(_stop);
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
        Apply(_workspace.Session, HomeLiveProjection.Build(_workspace.Session!, _workspace.IsRunning).State);
    }

    /// <summary>Stops the run through the same confirmation the rest of the app uses.</summary>
    private async Task StopAsync()
    {
        if (!await _workspace.ConfirmStopAsync()) return;
        _workspace.Cancel();
    }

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
    internal static string QuietLine(TimeSpan quiet, string step) =>
        "No update for " + HomeLiveView.ClockText(quiet) + "."
        + (step.Length > 0 ? " Last heard: " + step + "." : "");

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
    public bool StopVisible => _stop.IsVisible;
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
        var running = live && session is { Status: SessionStatus.Running } && phase is not ("Waiting" or "Paused" or "Queued");
        if (_working && !running && _doneIn.Length == 0)
            _doneIn = TaskContributionProjection.Duration(_workspace.Engine?.LiveElapsedSeconds ?? _live.Elapsed.TotalSeconds);
        if (!_working) _doneIn = running ? "" : _doneIn;
        _working = running;
        SyncLimits();
        _live.Work(running, DateTimeOffset.UtcNow);
        Apply(session, phase);
        if (running) { if (!_tick.IsEnabled) _tick.Start(); }
        else _tick.Stop();
    }

    internal void Tick()
    {
        if (!_working) { _tick.Stop(); return; }
        SyncLimits();
        _live.Work(true, DateTimeOffset.UtcNow);
        Apply(_workspace.Session, HomeLiveProjection.Build(_workspace.Session!, _workspace.IsRunning).State);
    }

    /// <summary>A length of time in words, so a duration never reads as a time of day.</summary>
    internal static string Spoken(TimeSpan span)
    {
        var total = (int)Math.Round(span.TotalSeconds);
        var minutes = total / 60;
        var seconds = total % 60;
        return minutes > 0 ? minutes + " min " + seconds + " s" : seconds + " s";
    }

    /// <summary>The person's own time limits decide when quiet becomes a stall, not a constant in this file.</summary>
    private void SyncLimits()
    {
        var limits = _workspace.Settings.TimeLimits;
        _live.MonitorInactivity = limits.MonitorInactivity;
        _live.QuietAfter = limits.MonitorInactivity && limits.StallMinutes > 0
            ? TimeSpan.FromMinutes(Math.Clamp(limits.StallMinutes, 1, 720)) : Timeout.InfiniteTimeSpan;
    }

    private void Apply(Session? session, string phase)
    {
        var snapshot = session is null ? null : HomeLiveProjection.Build(session, _workspace.IsRunning);
        var step = snapshot?.Steps.LastOrDefault(item => item.Active)?.Title
            ?? (snapshot?.Steps.Length > 0 ? snapshot.Steps[^1].Title : "");
        Apply(_working, _live.Stalled, phase, _doneIn, step, snapshot?.Steps.Length ?? 0,
            _workspace.Engine is { } engine ? TimeSpan.FromSeconds(engine.LiveElapsedSeconds) : _live.Elapsed, _live.QuietFor,
            WorkingLine(session, id => _workspace.Core.Registry.Get(id)?.Name ?? id), PlanProgress(session),
            reviewClean: session?.Status is SessionStatus.Complete or SessionStatus.CompleteWithFallback);
    }

    /// <summary>
    /// Renders one header state. Everything it needs is passed in, so the same code path serves the live workspace and
    /// a check of what the header reads in each state.
    /// </summary>
    internal void Apply(bool working, bool stalled, string phase, string doneIn, string step, int count, TimeSpan elapsed, TimeSpan quiet, string workingLine = "", string planProgress = "", bool reviewClean = false)
    {
        var state = LiveHeaderState.From(working, stalled, phase, doneIn, reviewClean);
        _state = state;
        IsVisible = state.Label.Length > 0;
        if (!IsVisible) return;
        _label.Text = state.Label;
        _label.Res(TextBlock.ForegroundProperty, state.Label == "Stalled" ? "DangerBrush" : "TextBrush");
        _dot.Res(Border.BackgroundProperty, state.DotBrush);
        _step.Text = working ? step : "";
        _step.IsVisible = !_simple && _step.Text.Length > 0;
        _clock.Text = working ? HomeLiveView.ClockText(elapsed) : "";
        _clock.IsVisible = !_simple && _clock.Text.Length > 0;
        // While a plan exists the header says where the run is in it; with no plan the running count stays away and the
        // settled count is what the run took, not progress.
        _counter.Text = working ? planProgress : count > 0 ? count + (count == 1 ? " step" : " steps") : "";
        _counter.IsVisible = !_simple && _counter.Text.Length > 0;
        _stop.IsVisible = state.StopVisible;
        // Who is working when the plan says so; the Auto team line stays for a run with no running task of its own.
        _team.Text = working ? (workingLine.Length > 0 ? workingLine : TeamLine(_workspace.AutoTeamLabel)) : "";
        _team.IsVisible = !_simple && _team.Text.Length > 0;
        _quiet.IsVisible = !_simple && working && quiet >= QuietNoticeAfter;
        _quiet.Text = _quiet.IsVisible ? QuietLine(quiet, step) : "";
        _quiet.Res(TextBlock.ForegroundProperty, stalled ? "DangerBrush" : "Text2Brush");
        // The pulse is decoration: with reduced motion the dot holds a steady opacity instead of breathing.
        _pulse = state.Animating && TextShimmer.MotionEnabled
            ? 0.45 + 0.55 * (Math.Cos(Environment.TickCount64 / 1000.0 * Math.PI) + 1) / 2
            : 1;
        _dot.Opacity = _pulse;
    }
}
