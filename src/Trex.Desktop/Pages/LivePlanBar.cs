using Trex.Core.Runtime;
using Trex.Core.Sessions;
using Trex.Desktop.Ui;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Interactivity;
using Avalonia.VisualTree;

namespace Trex.Desktop.Pages;

/// <summary>
/// The plan and progress bar pinned above the conversation from the moment the plan exists: total, done, left,
/// the active task with a live timer, and a numbered list that opens on click. It reads the live task states,
/// so it never waits for the run to finish.
/// </summary>
public sealed class LivePlanBar : Border
{
    private readonly Func<string, string> _agentName;
    private readonly TextBlock _summary = Kit.Text("", "small");
    private readonly TextBlock _active = Kit.Text("", "caption", "Text2Brush");
    private readonly ProgressBar _progress = new() { Minimum = 0, Maximum = 1, Height = 4 };
    private readonly StackPanel _list = Kit.Column(4);
    private readonly Control _chevron = Kit.Icon(Icons.ChevronDown, 14, "Text3Brush");
    private readonly Border _sheet;
    private bool _expanded;
    private string? _listKey;
    /// <summary>The plan the list was last asked to show; the list is built from it only while the curtain is open.</summary>
    private PlanSnapshot? _pendingPlan;

    /// <summary>How many times the task list was built. Used by tests.</summary>
    internal int ListBuilds { get; private set; }

    public LivePlanBar(Func<string, string> agentName)
    {
        _agentName = agentName;
        Classes.Add("panel");
        Margin = new Thickness(Kit.Space4, 4, Kit.Space4, 4);
        Padding = new Thickness(12, 8);
        IsVisible = false;
        Cursor = new Cursor(StandardCursorType.Hand);
        Avalonia.Automation.AutomationProperties.SetName(this, "Plan and progress");
        _summary.FontWeight = FontWeight.SemiBold;
        _active.TextTrimming = TextTrimming.CharacterEllipsis;
        var header = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto"), ColumnSpacing = 10 };
        header.Children.Add(_summary);
        Grid.SetColumn(_active, 1);
        _active.VerticalAlignment = VerticalAlignment.Center;
        header.Children.Add(_active);
        Grid.SetColumn(_chevron, 2);
        header.Children.Add(_chevron);
        _list.Margin = new Thickness(0);
        // The whole row is one hit target: a transparent background makes the empty space beside the words clickable, so a press anywhere on
        // the bar opens or closes the list instead of only the chevron at its end.
        _progress.IsHitTestVisible = false;
        Background = Brushes.Transparent;
        Focusable = true;
        // The list opens in the page rather than over it. As a floating sheet it painted underneath the Agents row beside it and that row
        // showed through the list, and a sheet that covers what it is meant to replace is worse than one that moves it: in the page, the list
        // pushes the rest of the page down and nothing behind it is left half visible.
        _sheet = new Border
        {
            Padding = new Thickness(12, 10), CornerRadius = new CornerRadius(8), BorderThickness = new Thickness(1),
            Margin = new Thickness(0, 6, 0, 0), IsVisible = false,
            Child = new ScrollViewer
            {
                MaxHeight = 360, HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled, Content = _list,
            },
        };
        _sheet.Classes.Add("panel");
        Child = Kit.Column(6, header, _progress, _sheet);
        // Tunnel, and handled events too: a child inside the row that answers the press must not make the row dead to it.
        AddHandler(PointerPressedEvent, RowPressed, RoutingStrategies.Tunnel, handledEventsToo: true);
        KeyDown += (_, e) => { if (e.Key is Key.Enter or Key.Space) { e.Handled = true; Toggle("key"); } };
    }

    private void RowPressed(object? sender, PointerPressedEventArgs e)
    {
        var point = e.GetCurrentPoint(this);
        if (!point.Properties.IsLeftButtonPressed && point.Properties.PointerUpdateKind != PointerUpdateKind.LeftButtonPressed) return;
        e.Handled = true;
        Toggle("toggled");
    }

    /// <summary>
    /// The bar going away takes the list with it: a run that ends must not leave the list hanging open, and the next plan must not appear
    /// with a list already expanded that the person never opened for it.
    /// </summary>
    private void Collapse()
    {
        IsVisible = false;
        Close("hidden");
    }

    /// <summary>Closes the list and leaves the bar where it is. Every close names its reason, so a session reads in order.</summary>
    public void Close(string reason)
    {
        if (!_expanded) return;
        _expanded = false;
        _sheet.IsVisible = false;
        Unhook();
        _chevron.RenderTransform = new RotateTransform(0);
        Log?.Invoke("plan_list_close", new { reason });
    }

    /// <summary>Where the list's open and close lines go: one line each, carrying the reason.</summary>
    public Action<string, object?>? Log { get; set; }

    /// <summary>Raised once the list has opened, so the page can keep a question's answers in view after the layout moved.</summary>
    public Action? Opened { get; set; }

    /// <summary>True while the task list is open.</summary>
    public bool IsExpanded => _expanded;

    /// <summary>
    /// Opens or closes the list. The reasons are the person's press on the row, Escape, a run that ended, a question arriving and the bar
    /// going away. Nothing else closes it: in particular a press anywhere else in the window is left alone, because a handler that closes a
    /// panel on the way into a press takes the press from whatever it landed on.
    /// </summary>
    public void Toggle(string reason = "toggled")
    {
        if (_expanded) { Close(reason); return; }
        _expanded = true;
        if (_pendingPlan is { } plan) BuildList(plan);
        _sheet.IsVisible = true;
        Hook();
        _chevron.RenderTransform = new RotateTransform(180);
        Log?.Invoke("plan_list_open", new { reason });
        Opened?.Invoke();
    }

    private TopLevel? _root;
    private bool _hooked;

    /// <summary>
    /// While the list is open, Escape closes it, observed at the window so it works wherever the focus is. There is deliberately no press
    /// handler at the window: a handler that closes the list on the way into a press takes that press from the control under it. With the
    /// list open and a question waiting, that was a press on Allow once which closed the list and answered nothing, and the card then moved
    /// up under the pointer so the next press landed on empty space.
    /// </summary>
    private void Hook()
    {
        _root ??= TopLevel.GetTopLevel(this);
        if (_root is null || _hooked) return;
        _root.AddHandler(KeyDownEvent, WindowKey, RoutingStrategies.Tunnel, handledEventsToo: true);
        _hooked = true;
    }

    private void Unhook()
    {
        if (_root is not null && _hooked) _root.RemoveHandler(KeyDownEvent, WindowKey);
        _hooked = false;
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        Unhook();
        _root = null;
        base.OnDetachedFromVisualTree(e);
    }

    private void WindowKey(object? sender, KeyEventArgs e)
    {
        if (!_expanded || e.Key != Key.Escape) return;
        e.Handled = true;
        Toggle("escape");
    }

    /// <summary>The line the bar shows beside the counters, for the check that reads it without a window.</summary>
    public string ActiveText => _active.Text ?? "";
    public string SummaryText => _summary.Text ?? "";

    /// <summary>The counters shown in the collapsed bar, as one line.</summary>
    public static string SummaryLine(PlanSnapshot plan, bool interrupted = false)
    {
        // A run nothing owns says so here too, in the header's word: "1 left" read like work still being done on a screen that said it had stopped.
        if (interrupted) return $"Plan · Interrupted · {plan.Completed} of {plan.Total} done";
        var left = Math.Max(0, plan.Total - plan.Completed - plan.Cancelled - plan.Skipped);
        return $"Plan · {plan.Completed} of {plan.Total} done · {left} left";
    }

    /// <summary>The task the bar names as active: the first running one, else the first one being checked.</summary>
    public static PlanTaskView? ActiveTask(PlanSnapshot plan) =>
        plan.Phases.SelectMany(phase => phase.Tasks).FirstOrDefault(view => view.Status == PlanStatus.Running)
        ?? plan.Phases.SelectMany(phase => phase.Tasks).FirstOrDefault(view => view.Status == PlanStatus.AwaitingVerification);

    public static string StatusWord(PlanStatus status) => PlanStatusWords.Look(status).Text;

    /// <summary>Shows the bar for a session that has a plan and unfinished work or is still running.</summary>
    public void Refresh(Session? session, bool running, bool awaiting = false)
    {
        if (session is null || session.Tasks.Count == 0) { Collapse(); return; }
        // Whether the run is still going is the session's own status. The engine's running flag outlives the run by the
        // time it takes to wind down, and while it did the bar said "Planning the next step…" under a header that already
        // said "Finished in …": a finished run announced as planning work it had already done.
        var live = running && Trex.Core.Sessions.SessionStatusText.IsActive(session.Status);
        // A card left open after the run ended is not a wait on the person either: the record says the run is over.
        awaiting &= Trex.Core.Sessions.SessionStatusText.IsActive(session.Status);
        var plan = PlanSnapshot.Build(session);
        // A run that has ended takes the list with it. The bar itself may stay on screen showing what the plan did - that is the finished
        // record - but an open list over a finished run is a panel nobody asked for, and the next plan would inherit it.
        if (!SessionStatusText.IsActive(session.Status)) Close("terminal");
        if (!live && !plan.Unfinished) { Collapse(); return; }
        IsVisible = true;
        _summary.Text = SummaryLine(plan, session.Status == Trex.Core.Sessions.SessionStatus.Interrupted);
        _progress.Maximum = Math.Max(1, plan.Total);
        _progress.Value = plan.Completed;
        var active = ActiveTask(plan);
        // A run that has ended has no next step to plan, so the line goes rather than guessing "Planning…" or "Paused":
        // the summary above it already says how many steps are done and how many are left.
        // "Planning the next step" is only true while a step is still to come. With every step done the run is finishing,
        // not planning, and the line goes: the summary above it already says the plan is complete.
        // The step is named here; the time belongs to the run header, which is the one place a person reads the clock.
        // A chat parked on the person is not planning anything: it is waiting for them, and the line says so. Same rule as the header.
        _active.Text = active is not null ? $"Now: {Redactor.Redact(active.Task.Label)}"
            : awaiting ? "Waiting for you" : live && plan.Unfinished ? "Planning the next step…" : "";
        _active.IsVisible = _active.Text.Length > 0;
        // The list lives in a closed popup most of the time: remember the plan and build the list only when it is (or becomes) visible.
        _pendingPlan = plan;
        if (_expanded) BuildList(plan);
    }

    private void BuildList(PlanSnapshot plan)
    {
        var listKey = string.Join("\n", plan.Phases.SelectMany(phase => phase.Tasks).Select(view => $"{view.Task.Label}|{view.Task.Agent}|{view.Status}"));
        if (listKey == _listKey && _list.Children.Count > 0) return;
        _listKey = listKey;
        ListBuilds++;
        _list.Children.Clear();
        var number = 0;
        foreach (var view in plan.Phases.SelectMany(phase => phase.Tasks))
        {
            number++;
            var (word, tone) = PlanStatusWords.Look(view.Status);
            var title = Kit.Text($"{number}. {Redactor.Redact(view.Task.Label)}", "small");
            title.TextWrapping = TextWrapping.Wrap;
            title.VerticalAlignment = VerticalAlignment.Center;
            var agent = view.Task.Agent.Length > 0 ? _agentName(view.Task.Agent) : "";
            var row = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto"), ColumnSpacing = 8 };
            row.Children.Add(Kit.Column(0, title, agent.Length > 0 ? Kit.Text(agent, "caption", "Text3Brush") : null));
            var badge = Kit.Badge(word, tone);
            Grid.SetColumn(badge, 1);
            row.Children.Add(badge);
            _list.Children.Add(row);
        }
    }

    private static string Elapsed(TaskItem task)
    {
        if (task.Started is not { } started) return "0s";
        var span = DateTimeOffset.UtcNow - started;
        return TaskContributionProjection.Duration(span.TotalSeconds);
    }
}
