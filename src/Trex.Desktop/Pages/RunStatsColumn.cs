using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using Trex.Desktop.Ui;

namespace Trex.Desktop.Pages;

/// <summary>
/// The request's own totals, in a fixed place at the right of the flow. It is text, not a panel: no background, no border,
/// no fill. It does not scroll with the activity and it updates in place, so the figures hold still while the lines move.
/// Every number is cumulative from the moment the request was sent, and a run that reported nothing leaves the total
/// partial instead of being counted as a silent zero.
/// </summary>
public sealed class RunStatsColumn : Border
{
    private readonly Workspace _workspace;
    private readonly TextBlock _state = Kit.Text("", "caption", "Text3Brush");
    private readonly TextBlock _time = Kit.Text("", "subtitle", "TextBrush");
    private readonly TextBlock _timeLabel = Kit.Text("", "caption", "Text3Brush");
    private readonly TextBlock _waited = Kit.Text("", "caption", "Text3Brush");
    private readonly TextBlock _partial = Kit.Text("", "caption", "WarningBrush");
    private readonly DispatcherTimer _tick = new() { Interval = TimeSpan.FromSeconds(1) };
    private bool _running;

    public RunStatsColumn(Workspace workspace)
    {
        _workspace = workspace;
        Width = 196;
        Padding = new Thickness(18, 4, 6, 4);
        VerticalAlignment = VerticalAlignment.Top;
        _time.FontSize = 19;
        _time.FontWeight = FontWeight.SemiBold;
        // The column is the result: the state and the time. Tokens and throughput are cost telemetry and live behind "Verification and
        // changes" with the verification, and the file counts live in Changes as "1 file · +1 -0". A bare "+1" here, in link colour, with no
        // label and nothing on click, was a control that looked pressable and was not: the same class of lie as a status that is not true.
        Child = Kit.Column(9,
            _state,
            _time,
            _timeLabel,
            _waited,
            _partial);
        _tick.Tick += (_, _) => Sync();
        IsVisible = false;
    }

    /// <summary>The figures as the column shows them, for the acceptance check that reads them without a window.</summary>
    public string TimeText => _time.Text ?? "";
    public string TimeLabelText => _timeLabel.IsVisible ? _timeLabel.Text ?? "" : "";
    public string WaitedText => _waited.IsVisible ? _waited.Text ?? "" : "";
    public string PartialText => _partial.IsVisible ? _partial.Text ?? "" : "";

    /// <summary>Reads the request and updates every figure in place. Called on each page refresh and on the column's own tick.</summary>
    public void Sync()
    {
        var session = _workspace.Session;
        IsVisible = session is not null;
        if (session is null) { _running = false; _tick.Stop(); return; }
        var live = _workspace.IsRunning;
        // The same rule the header uses: a chat parked on the person is waiting, not queued, and not working.
        var snapshot = HomeLiveProjection.Build(session, live, _workspace.OpenChatAwaitsThePerson);
        // A chat waiting for an answer is not working. Same rule as the live header, so the two cannot disagree: the phase already says
        // Waiting, and this column used to call it "Working" with a frozen clock beside a row that said "waiting for your answer".
        _running = live && session.Status == Trex.Core.Sessions.SessionStatus.Running
            && snapshot.State is not ("Waiting" or "Paused" or "Queued");
        // The column also ticks while the run is parked on the person: "Waited on you" is the number they are costing themselves while they decide,
        // so it counts up every second instead of freezing at the value of the first draw and jumping when they answer.
        var waitingOnPerson = live && snapshot.State is "Waiting" or "Paused";
        if (_running || waitingOnPerson) { if (!_tick.IsEnabled) _tick.Start(); } else _tick.Stop();
        var usage = snapshot.Usage;
        _state.Text = _running ? "Working" : snapshot.State;
        // The time is the request's, from the send: the same number the finished state settles on.
        _time.Text = usage.Elapsed.TotalSeconds >= 1 ? HomeLiveView.ClockText(usage.Elapsed) : "";
        // The number is always named: it is working time, never the wall clock, and a record that shows no waited line still says so.
        _timeLabel.Text = _time.Text?.Length > 0 ? "Working time" : "";
        _timeLabel.IsVisible = _timeLabel.Text.Length > 0;
        // The time above is working time. What the person spent deciding is named beside it, so neither number passes for the other.
        _waited.Text = usage.Waited.TotalSeconds >= 1 ? "Waited on you " + HomeLiveView.ClockText(usage.Waited) : "";
        _waited.IsVisible = _waited.Text.Length > 0;
        // A total missing a run says so, rather than reading as the whole request.
        _partial.Text = usage.Partial && usage.Tokens > 0 ? "partial" : "";
        _partial.IsVisible = _partial.Text.Length > 0;
    }
}
