using Trex.Core.Agents;
using Trex.Core.Sessions;
using Trex.Core.Settings;
using Trex.Desktop.Ui;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Threading;

namespace Trex.Desktop.Pages;

public enum ModelOrbState { Unknown, Idle, Running, Waiting, RateLimited, Unavailable, Completed }

public sealed record ModelOrbItem(string Key, string AgentId, string Agent, string Provider, string Model,
    ModelOrbState State, string Task, string Activity, string Blocker, string EventId, string IdentityNote);

/// <summary>Read-only operational projection. Configured identity never establishes a live invocation or model health.</summary>
public static class ModelOrbProjection
{
    public static IReadOnlyList<ModelOrbItem> Build(Workspace workspace, bool live, DateTimeOffset now)
    {
        var result = new List<ModelOrbItem>();
        var session = workspace.Session;
        var events = session is null ? [] : RuntimeEvents.Snapshot(session);
        RunRecord[] records; TaskItem[] tasks;
        if (session is null) { records = []; tasks = []; }
        else lock (session) { records = session.Runs.ToArray(); tasks = session.Tasks.ToArray(); }
        foreach (var id in workspace.Settings.EnabledAgents.Distinct(StringComparer.OrdinalIgnoreCase))
        {
            if (workspace.Core.Registry.Get(id) is not { } adapter) continue;
            var global = workspace.Settings.AgentOptions.GetValueOrDefault(id) ?? new AgentOptions();
            var project = workspace.Project?.AgentOptions.GetValueOrDefault(id);
            var choices = new[] { global, project }.OfType<AgentOptions>()
                .GroupBy(options => (options.ProviderId, options.Model)).Select(group => group.First()).ToArray();
            foreach (var options in choices)
            {
                var provider = workspace.Settings.Providers.FirstOrDefault(item => item.Id == options.ProviderId);
                if (provider is null && adapter is ProviderAdapter) provider = workspace.Settings.Providers.FirstOrDefault();
                var providerName = provider?.Name ?? adapter.Provider;
                var model = options.Model is "" or "Auto" ? "" : options.Model;
                var key = string.Join('|', id, provider?.Id ?? "native", model);
                var starts = events.Where(item => item.Kind == RuntimeEventKind.AgentStarted && workspace.Core.Registry.Get(item.Agent)?.Id == id
                    && (item.Provider.Length == 0 || item.Provider == providerName)
                    && (model.Length == 0 ? item.Model is "" or "Auto" : item.Model == model)).ToArray();
                static bool Ends(RuntimeEvent item, RuntimeEvent start) => item.RunId == start.RunId && item.Agent == start.Agent
                    && item.NativeId.Length == 0 && item.Source is RuntimeEventSource.Trex or RuntimeEventSource.Synthetic
                    && item.Kind is RuntimeEventKind.AgentCompleted or RuntimeEventKind.Error && (item.ParentId.Length == 0 || item.ParentId == start.RunId);
                bool Ended(RuntimeEvent start) => events.Any(item => Ends(item, start));
                var start = live ? starts.LastOrDefault(item => !Ended(item)) ?? starts.LastOrDefault() : starts.LastOrDefault();
                var availability = workspace.Core.Registry.Availability(id).State;
                // Adapter health is not model verification. An untested configured identity stays unknown.
                var state = availability == AgentAvailabilityState.Healthy ? ModelOrbState.Idle : ModelOrbState.Unknown;
                var note = model.Length == 0 ? "Automatic selection; model not reported" : "Configured selection; model identity not confirmed";
                var shownModel = model.Length > 0 ? model : "Model not reported";
                var task = ""; var activity = ""; var blocker = ""; var eventId = "";
                if (start is not null)
                {
                    var observed = events.Where(item => item.RunId == start.RunId && start.RunId.Length > 0).ToArray();
                    var end = observed.LastOrDefault(item => Ends(item, start));
                    var record = records.LastOrDefault(item => item.RunId == start.RunId && item.AgentId == id);
                    var reported = record?.AdapterCalls.Select(item => item.ReportedModel).Where(item => item.Length > 0).Distinct().ToArray() ?? [];
                    if (reported.Length == 0 && record?.ModelReported == true) reported = [record.Model];
                    if (reported.Length > 0) { shownModel = string.Join(", ", reported.Take(3)); note = "Model reported by provider"; }
                    var last = observed.LastOrDefault(item => item.Agent == start.Agent && item.Kind is RuntimeEventKind.CommandStarted
                        or RuntimeEventKind.ToolStarted or RuntimeEventKind.McpCall or RuntimeEventKind.ToolCompleted or RuntimeEventKind.CommandCompleted
                        or RuntimeEventKind.TestStarted or RuntimeEventKind.ReviewStarted) ?? start;
                    task = tasks.FirstOrDefault(item => item.Id == start.TaskId)?.Label ?? start.Title;
                    activity = last.Title; eventId = last.Id;
                    if (end is null && live)
                    {
                        var waiting = tasks.Any(item => item.Id == start.TaskId && item.State == TaskState.Waiting)
                            || session?.Status is SessionStatus.Paused or SessionStatus.Stopping
                            || workspace.Question?.From == start.Agent
                            || last.Kind == RuntimeEventKind.McpCall && last.Source == RuntimeEventSource.Trex
                            || workspace.PendingApprovals.Any(item => item.Request.Agents.Contains(id) || item.Request.Agents.Contains(start.Agent));
                        state = waiting ? ModelOrbState.Waiting : ModelOrbState.Running;
                        if (waiting) blocker = workspace.Question?.From == start.Agent ? workspace.Question.Question
                            : workspace.PendingApprovals.FirstOrDefault(item => item.Request.Agents.Contains(id) || item.Request.Agents.Contains(start.Agent))?.Request.Title
                                ?? (session?.Status == SessionStatus.Paused ? "Task paused" : session?.Status == SessionStatus.Stopping ? "Stopping" : last.Kind == RuntimeEventKind.McpCall ? "Awaiting " + last.Title
                                    : tasks.FirstOrDefault(item => item.Id == start.TaskId)?.Note ?? "");
                    }
                    else if (end?.Kind == RuntimeEventKind.AgentCompleted && now >= end.At && now - end.At < TimeSpan.FromSeconds(6)) state = ModelOrbState.Completed;
                    else if (end?.Kind == RuntimeEventKind.Error)
                    {
                        // Registry signals are structured provider/transport evidence, never parsed assistant text.
                        var signalEvent = observed.LastOrDefault(item => item.Kind == RuntimeEventKind.Status && item.Source == RuntimeEventSource.Trex
                            && item.Title.StartsWith("Agent availability: ", StringComparison.Ordinal));
                        var latestAdapterStart = events.LastOrDefault(item => item.Kind == RuntimeEventKind.AgentStarted && workspace.Core.Registry.Get(item.Agent)?.Id == id);
                        var signal = signalEvent is not null && Enum.TryParse<AgentAvailabilityState>(signalEvent.Title[20..], out var typed) ? typed
                            : start == latestAdapterStart ? availability : AgentAvailabilityState.Unknown;
                        state = signal is AgentAvailabilityState.RateLimited or AgentAvailabilityState.UsageExhausted ? ModelOrbState.RateLimited
                            : signal is AgentAvailabilityState.AuthenticationRequired or AgentAvailabilityState.Disconnected or AgentAvailabilityState.NotResponding
                                or AgentAvailabilityState.TemporarilyUnavailable ? ModelOrbState.Unavailable : ModelOrbState.Unknown;
                        blocker = end.Detail.Length > 0 ? end.Detail : signalEvent?.Detail.Length > 0 ? signalEvent.Detail : signal.ToString(); eventId = end.Id;
                    }
                }
                else if (choices.Length == 1 && availability is AgentAvailabilityState.AuthenticationRequired or AgentAvailabilityState.Disconnected
                    or AgentAvailabilityState.NotResponding or AgentAvailabilityState.TemporarilyUnavailable or AgentAvailabilityState.UnsupportedCapability
                    or AgentAvailabilityState.AdapterConfigurationError)
                {
                    state = ModelOrbState.Unavailable;
                    blocker = workspace.Core.Registry.LastDetection(id)?.Reason ?? availability.ToString();
                }
                // A historical session is evidence, not a running process; elapsed completion feedback is transient.
                result.Add(new(key, id, adapter.Name, providerName, shownModel, state, task, activity, blocker, eventId, note));
            }
        }
        return result;
    }
}

/// <summary>The original Activity avatar circles, retained as a compact persistent model strip.</summary>
public sealed class ModelStatusOrbs : UserControl
{
    private readonly Workspace _workspace;
    private readonly WrapPanel _row = new() { Orientation = Orientation.Horizontal };
    private readonly Dictionary<string, Button> _buttons = new(StringComparer.Ordinal);
    private readonly DispatcherTimer _clock = new() { Interval = TimeSpan.FromSeconds(1) };
    private bool _pending;

    public ModelStatusOrbs(Workspace workspace)
    {
        _workspace = workspace;
        Content = _row;
        AutomationProperties.SetName(this, "Model status");
        _clock.Tick += (_, _) => { if (IsVisible) Refresh(); };
        AttachedToVisualTree += (_, _) =>
        {
            workspace.SessionChanged += Refresh; workspace.ProjectChanged += Refresh; workspace.SettingsChanged += Refresh;
            workspace.ScanChanged += Refresh; workspace.RuntimeChanged += RefreshSoon; workspace.AgentChanged += AgentChanged;
            _clock.Start(); Refresh();
        };
        DetachedFromVisualTree += (_, _) =>
        {
            _clock.Stop(); workspace.SessionChanged -= Refresh; workspace.ProjectChanged -= Refresh; workspace.SettingsChanged -= Refresh;
            workspace.ScanChanged -= Refresh; workspace.RuntimeChanged -= RefreshSoon; workspace.AgentChanged -= AgentChanged;
        };
        Refresh();
    }

    private void AgentChanged(Trex.Core.Orchestration.AgentLiveState _) => RefreshSoon();
    private void RefreshSoon()
    {
        if (_pending) return; _pending = true;
        DispatcherTimer.RunOnce(() => { _pending = false; Refresh(); }, TimeSpan.FromMilliseconds(100));
    }

    public void Refresh()
    {
        using var perfTiming = PerfDiagnostics.Time("orbs.refresh");
        PerfDiagnostics.Mark("orbs.refresh");
        var items = ModelOrbProjection.Build(_workspace, _workspace.IsRunning, DateTimeOffset.UtcNow);
        var keys = items.Select(item => item.Key).ToHashSet(StringComparer.Ordinal);
        foreach (var key in _buttons.Keys.Where(key => !keys.Contains(key)).ToArray()) { _row.Children.Remove(_buttons[key]); _buttons.Remove(key); }
        for (var index = 0; index < items.Count; index++)
        {
            var item = items[index];
            if (!_buttons.TryGetValue(item.Key, out var button))
            {
                button = new Button { Width = 42, Height = 42, MinWidth = 42, MinHeight = 42, Padding = new Thickness(4), CornerRadius = new CornerRadius(21),
                    Margin = new Thickness(0, 0, 8, 6), Focusable = true, HorizontalContentAlignment = HorizontalAlignment.Center, VerticalContentAlignment = VerticalAlignment.Center };
                button.Classes.Add("subtle");
                button.Click += (_, _) => { if (button.Tag is ModelOrbItem selected && selected.EventId.Length > 0) _workspace.SelectRuntimeEvent(selected.EventId); ToolTip.SetIsOpen(button, true); };
                button.GotFocus += (_, _) => ToolTip.SetIsOpen(button, true);
                button.LostFocus += (_, _) => ToolTip.SetIsOpen(button, false);
                _buttons.Add(item.Key, button); _row.Children.Insert(Math.Min(index, _row.Children.Count), button);
            }
            if (Equals(button.Tag, item)) continue;
            button.Tag = item;
            var (glyph, brush) = item.State switch
            {
                ModelOrbState.Running => (Icons.Play, "AccentBrush"), ModelOrbState.Waiting => (Icons.Pause, "WarningBrush"),
                ModelOrbState.RateLimited => (Icons.History, "WarningBrush"), ModelOrbState.Unavailable => (Icons.Alert, "DangerBrush"),
                ModelOrbState.Completed => (Icons.Check, "SuccessBrush"), ModelOrbState.Idle => (Icons.Stop, "Text2Brush"),
                _ => (Icons.Question, "Text3Brush"),
            };
            var identity = Kit.Avatar(item.Agent, 28);
            var siblings = items.Where(other => other.AgentId == item.AgentId).ToArray();
            if (siblings.Length > 1 && identity.Child is TextBlock initials) initials.Text = item.Agent[..1] + (Array.IndexOf(siblings, item) + 1);
            var visual = new Grid { Width = 32, Height = 32 };
            visual.Children.Add(identity);
            var marker = new Border { Width = 15, Height = 15, CornerRadius = new CornerRadius(7.5), HorizontalAlignment = HorizontalAlignment.Right,
                VerticalAlignment = VerticalAlignment.Bottom, Child = Kit.Icon(glyph, 11, brush) };
            marker.Res(Border.BackgroundProperty, "SurfaceBrush"); visual.Children.Add(marker);
            button.Content = visual;
            button.Res(Button.BorderBrushProperty, brush); button.BorderThickness = new Thickness(item.State is ModelOrbState.Running or ModelOrbState.Waiting ? 2 : 1);
            var waitingOnYou = item.Blocker.Length > 0;
            AutomationProperties.SetName(button, $"{item.Agent} · {item.Model} · {Answer(item.State, waitingOnYou)}");
            var tip = Kit.Column(4, Kit.Text(item.Agent + " · " + item.Provider, "small"), Kit.Text(item.Model, "small"), Kit.Text(Answer(item.State, waitingOnYou), "small"));
            if (waitingOnYou) tip.Children.Add(Kit.Text(Safe(item.Blocker), "small"));
            if (item.Task.Length > 0) tip.Children.Add(Kit.Text("Working on: " + Safe(item.Task), "small"));
            if (item.Activity.Length > 0) tip.Children.Add(Kit.Text(Safe(item.Activity), "caption"));
            if (item.IdentityNote.Length > 0) tip.Children.Add(Kit.Text(item.IdentityNote, "caption"));
            tip.MaxWidth = 280; ToolTip.SetTip(button, tip);
        }
    }

    private static string Safe(string text) { var safe = Trex.Core.Runtime.Redactor.RedactPaths(text); return safe.Length > 160 ? safe[..160] + "…" : safe; }
    /// <summary>
    /// The one thing this strip is for: is the agent working, or is it waiting on the person?
    /// A state we cannot describe honestly says so rather than printing its stored name.
    /// </summary>
    public static string Answer(ModelOrbState state, bool waitingOnYou) => state switch
    {
        ModelOrbState.Running => "Working now",
        ModelOrbState.Waiting when waitingOnYou => "Waiting on you",
        ModelOrbState.Waiting => "Waiting",
        ModelOrbState.RateLimited => "Paused: the provider is rate limiting",
        ModelOrbState.Unavailable => "Not available right now",
        ModelOrbState.Completed => "Finished",
        ModelOrbState.Idle => "Ready, and not working now",
        _ => "T-Rex cannot tell whether it is working",
    };
}
