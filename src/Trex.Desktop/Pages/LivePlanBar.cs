using Trex.Core.Runtime;
using Trex.Core.Sessions;
using Trex.Desktop.Ui;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;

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
    private readonly Popup _curtain;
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
        // The whole bar is one hit target (a transparent background makes empty areas clickable), and the task list
        // opens as a floating curtain over the content below, so opening it never moves the conversation.
        _progress.IsHitTestVisible = false;
        var surface = new Border { Background = Brushes.Transparent, Child = Kit.Column(6, header, _progress), Cursor = new Cursor(StandardCursorType.Hand) };
        var sheet = new Border { Padding = new Thickness(12, 10), CornerRadius = new CornerRadius(8), BorderThickness = new Thickness(1),
            Child = new ScrollViewer { MaxHeight = 360, HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled, Content = _list } };
        sheet.Classes.Add("panel");
        _curtain = new Popup
        {
            Placement = PlacementMode.Bottom, PlacementTarget = this, IsLightDismissEnabled = true,
            OverlayInputPassThroughElement = this, Child = sheet, ShouldUseOverlayLayer = true,
        };
        Child = new Panel { Children = { surface, _curtain } };
        surface.PointerPressed += (_, e) =>
        {
            if (!e.GetCurrentPoint(this).Properties.IsLeftButtonPressed) return;
            e.Handled = true;
            Toggle();
        };
        surface.KeyDown += (_, e) => { if (e.Key is Key.Enter or Key.Space) { e.Handled = true; Toggle(); } };
        surface.Focusable = true;
        _curtain.Closed += (_, _) => { _expanded = false; _chevron.RenderTransform = new RotateTransform(0); };
    }

    /// <summary>True while the floating task list is open.</summary>
    public bool IsExpanded => _expanded;

    public void Toggle()
    {
        _expanded = !_expanded;
        if (_expanded)
        {
            sheetWidth();
            if (_pendingPlan is { } plan) BuildList(plan);
            _curtain.IsOpen = true;
        }
        else _curtain.IsOpen = false;
        _chevron.RenderTransform = new RotateTransform(_expanded ? 180 : 0);
        void sheetWidth() { if (_curtain.Child is Border sheet && Bounds.Width > 0) sheet.Width = Bounds.Width; }
    }

    /// <summary>The counters shown in the collapsed bar, as one line.</summary>
    public static string SummaryLine(PlanSnapshot plan)
    {
        var left = Math.Max(0, plan.Total - plan.Completed - plan.Cancelled - plan.Skipped);
        return $"Plan · {plan.Completed} of {plan.Total} done · {left} left";
    }

    /// <summary>The task the bar names as active: the first running one, else the first one being checked.</summary>
    public static PlanTaskView? ActiveTask(PlanSnapshot plan) =>
        plan.Phases.SelectMany(phase => phase.Tasks).FirstOrDefault(view => view.Status == PlanStatus.Running)
        ?? plan.Phases.SelectMany(phase => phase.Tasks).FirstOrDefault(view => view.Status == PlanStatus.AwaitingVerification);

    public static string StatusWord(PlanStatus status) => status switch
    {
        PlanStatus.Completed => "Completed",
        PlanStatus.Running or PlanStatus.AwaitingVerification => "In Progress",
        PlanStatus.Failed => "Failed",
        PlanStatus.Blocked => "Blocked",
        PlanStatus.Cancelled or PlanStatus.Skipped => "Skipped",
        _ => "Pending",
    };

    /// <summary>Shows the bar for a session that has a plan and unfinished work or is still running.</summary>
    public void Refresh(Session? session, bool running)
    {
        if (session is null || session.Tasks.Count == 0 || !running && !PlanSnapshot.Build(session).Unfinished)
        {
            IsVisible = false;
            return;
        }
        var plan = PlanSnapshot.Build(session);
        IsVisible = true;
        _summary.Text = SummaryLine(plan);
        _progress.Maximum = Math.Max(1, plan.Total);
        _progress.Value = plan.Completed;
        var active = ActiveTask(plan);
        _active.Text = active is null ? (running ? "Planning the next step…" : "Paused")
            : $"Now: {Redactor.Redact(active.Task.Label)} · {Elapsed(active.Task)}";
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
            var tone = view.Status switch
            {
                PlanStatus.Completed => Tone.Success, PlanStatus.Running or PlanStatus.AwaitingVerification => Tone.Accent,
                PlanStatus.Failed => Tone.Danger, PlanStatus.Blocked => Tone.Warning, _ => Tone.Neutral,
            };
            var title = Kit.Text($"{number}. {Redactor.Redact(view.Task.Label)}", "small");
            title.TextWrapping = TextWrapping.Wrap;
            title.VerticalAlignment = VerticalAlignment.Center;
            var agent = view.Task.Agent.Length > 0 ? _agentName(view.Task.Agent) : "";
            var row = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto"), ColumnSpacing = 8 };
            row.Children.Add(Kit.Column(0, title, agent.Length > 0 ? Kit.Text(agent, "caption", "Text3Brush") : null));
            var badge = Kit.Badge(StatusWord(view.Status), tone);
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
