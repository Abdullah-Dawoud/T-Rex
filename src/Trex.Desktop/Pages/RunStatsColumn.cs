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
    private readonly TextBlock _tokens = Kit.Text("", "small", "TextBrush");
    private readonly TextBlock _rate = Kit.Text("", "caption", "Text3Brush");
    private readonly TextBlock _added = Kit.Text("", "small", "SuccessBrush"), _removed = Kit.Text("", "small", "DangerBrush");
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
        Child = Kit.Column(9,
            _state,
            _time,
            _tokens,
            _rate,
            Kit.Row(4, _added, _removed),
            _partial);
        _tick.Tick += (_, _) => Sync();
        IsVisible = false;
    }

    /// <summary>The figures as the column shows them, for the acceptance check that reads them without a window.</summary>
    public string TimeText => _time.Text ?? "";
    public string TokensText => _tokens.Text ?? "";
    public string RateText => _rate.Text ?? "";
    public string PartialText => _partial.IsVisible ? _partial.Text ?? "" : "";
    public string LinesText => (_added.Text ?? "") + (_removed.Text ?? "");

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
        if (_running) { if (!_tick.IsEnabled) _tick.Start(); } else _tick.Stop();
        var usage = snapshot.Usage;
        _state.Text = _running ? "Working" : snapshot.State;
        // The time is the request's, from the send: the same number the finished state settles on.
        _time.Text = usage.Elapsed.TotalSeconds >= 1 ? HomeLiveView.ClockText(usage.Elapsed) : "";
        _tokens.Text = usage.TokensText.Length > 0 ? usage.TokensText + " tokens" : "";
        _rate.Text = usage.RateText.Length > 0 ? usage.RateText + "/s average" : "";
        _added.Text = usage.Added > 0 ? "+" + usage.Added : "";
        _removed.Text = usage.Removed > 0 ? "\u2212" + usage.Removed : "";
        // A total missing a run says so, rather than reading as the whole request.
        _partial.Text = usage.Partial && usage.Tokens > 0 ? "partial" : "";
        _partial.IsVisible = _partial.Text.Length > 0;
    }
}
