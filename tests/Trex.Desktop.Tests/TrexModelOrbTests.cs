using Trex.Core;
using Trex.Core.Agents;
using Trex.Core.Platform;
using Trex.Core.Sessions;
using Trex.Core.Settings;
using Trex.Desktop.Pages;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Styling;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Xunit;

namespace Trex.Desktop.Tests;

public sealed class TrexModelOrbTests
{
    [AvaloniaFact]
    public void Enabled_idle_orbs_remain_visible_without_session_and_unknown_is_not_healthy()
    {
        using var fixture = new Fixture();
        var before = ModelOrbProjection.Build(fixture.Workspace, false, fixture.Now);
        Assert.Equal(new[] { "codex", "claude-code" }, before.Select(item => item.AgentId));
        Assert.All(before, item => Assert.Equal(ModelOrbState.Unknown, item.State));
        var strip = new ModelStatusOrbs(fixture.Workspace); var host = new Window { Width = 300, Height = 180, Content = strip }; host.Show(); host.UpdateLayout();
        try { Assert.Equal(2, strip.GetVisualDescendants().OfType<Button>().Count()); Assert.True(strip.IsVisible); }
        finally { host.Close(); }
    }

    [AvaloniaFact]
    public void Observed_parallel_starts_update_only_matching_configured_models_and_never_native_children()
    {
        using var fixture = new Fixture();
        var session = fixture.Session(); fixture.Start(session, "codex", "c", "source-model");
        Assert.Equal(new[] { ModelOrbState.Running, ModelOrbState.Unknown }, ModelOrbProjection.Build(fixture.Workspace, true, fixture.Now).Select(item => item.State));
        fixture.Start(session, "claude-code", "r", "review-model");
        Assert.All(ModelOrbProjection.Build(fixture.Workspace, true, fixture.Now), item => Assert.Equal(ModelOrbState.Running, item.State));
        RuntimeEvents.Append(session, new() { Kind = RuntimeEventKind.SubAgentStarted, RunId = "r", ParentId = "r", Agent = "Codex", Model = "source-model", NativeId = "child" });
        Assert.Equal(2, ModelOrbProjection.Build(fixture.Workspace, true, fixture.Now).Count);
        Assert.All(ModelOrbProjection.Build(fixture.Workspace, false, fixture.Now), item => Assert.NotEqual(ModelOrbState.Running, item.State));
    }

    [AvaloniaFact]
    public void Structured_rate_limit_and_fallback_stay_with_correct_identity()
    {
        using var fixture = new Fixture(); var session = fixture.Session(); fixture.Start(session, "codex", "c", "source-model");
        fixture.Core.Registry.RegisterRunResult("codex", new() { Outcome = RunOutcome.Failed, Reason = "HTTP429", Failure = new(AgentAvailabilityState.RateLimited) });
        RuntimeEvents.Append(session, new() { Kind = RuntimeEventKind.Error, Agent = "Codex", RunId = "c", ParentId = "c", State = "Failed", At = fixture.Now });
        fixture.Start(session, "claude-code", "fallback", "review-model");
        var rows = ModelOrbProjection.Build(fixture.Workspace, true, fixture.Now);
        Assert.Equal(ModelOrbState.RateLimited, rows[0].State); Assert.Equal(ModelOrbState.Running, rows[1].State);
    }

    [AvaloniaFact]
    public void Completion_is_brief_and_session_switch_retains_configured_orbs()
    {
        using var fixture = new Fixture(); var session = fixture.Session(); fixture.Start(session, "codex", "c", "source-model");
        RuntimeEvents.Append(session, new() { Kind = RuntimeEventKind.AgentCompleted, Agent = "Codex", RunId = "c", ParentId = "c", State = "Ok", At = fixture.Now });
        Assert.Equal(ModelOrbState.Completed, ModelOrbProjection.Build(fixture.Workspace, false, fixture.Now).First().State);
        Assert.Equal(ModelOrbState.Unknown, ModelOrbProjection.Build(fixture.Workspace, false, fixture.Now.AddSeconds(7)).First().State);
        fixture.Workspace.ShowSession(new Session { Status = SessionStatus.Unverified });
        Assert.Equal(2, ModelOrbProjection.Build(fixture.Workspace, false, fixture.Now).Count);
    }

    [AvaloniaFact]
    public void Model_waiting_and_unknown_model_evidence_are_not_spread_to_other_models()
    {
        using var fixture = new Fixture(); var session = fixture.Session(); fixture.Start(session, "codex", "c", "source-model");
        session.Tasks.Add(new() { Id = "task", Title = "Source review", State = TaskState.Waiting, Note = "Waiting for source approval" });
        Assert.Equal(ModelOrbState.Waiting, ModelOrbProjection.Build(fixture.Workspace, true, fixture.Now).First().State);
        Assert.Equal("Waiting for source approval", ModelOrbProjection.Build(fixture.Workspace, true, fixture.Now).First().Blocker);
        session.Events.Clear(); fixture.Start(session, "codex", "unmatched", "some-other-model");
        Assert.All(ModelOrbProjection.Build(fixture.Workspace, true, fixture.Now), item => Assert.NotEqual(ModelOrbState.Running, item.State));
    }

    [AvaloniaTheory]
    [InlineData(300, false)]
    [InlineData(720, true)]
    public void Orbs_wrap_keep_keyboard_focus_and_show_compact_details(double width, bool dark)
    {
        using var fixture = new Fixture(); var session = fixture.Session(); fixture.Start(session, "codex", "c", "source-model");
        var strip = new ModelStatusOrbs(fixture.Workspace); var host = new Window { Width = width, Height = 220, Content = strip };
        var theme = Application.Current!.RequestedThemeVariant; Application.Current.RequestedThemeVariant = dark ? ThemeVariant.Dark : ThemeVariant.Light;
        host.Show(); host.UpdateLayout();
        try
        {
            var buttons = strip.GetVisualDescendants().OfType<Button>().ToArray(); Assert.Equal(2, buttons.Length);
            Assert.All(buttons, button => { Assert.True(button.Focusable); Assert.Equal(button.Width, button.Height); Assert.True(button.Bounds.Width >= 36); Assert.Contains("Unknown", AutomationProperties.GetName(button)); });
            buttons[0].Focus(); Assert.True(buttons[0].IsFocused); Assert.True(ToolTip.GetIsOpen(buttons[0]));
            host.KeyPress(Key.Tab, RawInputModifiers.None, PhysicalKey.None, null);
            host.KeyRelease(Key.Tab, RawInputModifiers.None, PhysicalKey.None, null);
            Assert.True(buttons[1].IsFocused);
            buttons[0].RaiseEvent(new RoutedEventArgs(Button.ClickEvent)); Assert.Equal(session.Events.First().Id, fixture.Workspace.SelectedRuntimeEventId);
            var folder = Environment.GetEnvironmentVariable("TREX_ORB_VISUAL_OUTPUT");
            if (folder is not null) { using var frame = host.CaptureRenderedFrame(); Assert.NotNull(frame); frame.Save(Path.Combine(folder, $"orbs-{width}-{(dark ? "dark" : "light")}.png"), Avalonia.Media.Imaging.PngBitmapEncoderOptions.Default); }
            Assert.All(buttons, button => Assert.InRange(button.TranslatePoint(default, host)!.Value.X + button.Bounds.Width, 0, width));
        }
        finally { host.Close(); Application.Current.RequestedThemeVariant = theme; }
    }

    [AvaloniaFact]
    public void Orb_projection_does_not_change_usage_or_session_evidence()
    {
        using var fixture = new Fixture(); var session = fixture.Session(); fixture.Start(session, "codex", "c", "source-model");
        session.Runs.Add(new() { RunId = "c", AgentId = "codex", Model = "source-model", Provider = "OpenAI", Usage = new() { InputTokens = 4, OutputTokens = 2 } });
        var before = System.Text.Json.JsonSerializer.Serialize(UsageLedger.Contributions(session));
        _ = ModelOrbProjection.Build(fixture.Workspace, true, fixture.Now);
        Assert.Equal(before, System.Text.Json.JsonSerializer.Serialize(UsageLedger.Contributions(session)));
    }

    [AvaloniaFact]
    public void Known_adapter_idle_and_auth_failure_do_not_invent_model_health_or_execution()
    {
        using var fixture = new Fixture();
        fixture.Core.Registry.RegisterRunResult("codex", new() { Outcome = RunOutcome.Ok, Text = "Checked fixture" });
        var idle = ModelOrbProjection.Build(fixture.Workspace, false, fixture.Now).First();
        Assert.Equal(ModelOrbState.Idle, idle.State); Assert.Contains("not confirmed", idle.IdentityNote);
        fixture.Core.Registry.RegisterRunResult("codex", new() { Outcome = RunOutcome.AuthRequired, Reason = "Sign in required" });
        Assert.Equal(ModelOrbState.Unavailable, ModelOrbProjection.Build(fixture.Workspace, false, fixture.Now).First().State);
        fixture.Core.Settings.EnabledAgents.Remove("claude-code");
        Assert.Single(ModelOrbProjection.Build(fixture.Workspace, false, fixture.Now));
    }

    [AvaloniaFact]
    public void Two_models_under_one_provider_remain_separate_and_rate_signal_is_not_spread()
    {
        using var fixture = new Fixture();
        var path = Path.Combine(Path.GetTempPath(), "trex-orb-project-" + Guid.NewGuid().ToString("N")); Directory.CreateDirectory(path);
        var profile = fixture.Core.SettingsStore.LoadProject(path); profile.AgentOptions["codex"] = new() { Model = "other-model" }; fixture.Core.SettingsStore.SaveProject(profile);
        fixture.Workspace.OpenProject(path);
        var session = fixture.Session(); fixture.Start(session, "codex", "first", "source-model");
        RuntimeEvents.Append(session, new() { Kind = RuntimeEventKind.Error, Agent = "Codex", RunId = "first", ParentId = "first", State = "Failed", At = fixture.Now });
        fixture.Start(session, "codex", "second", "other-model");
        fixture.Core.Registry.RegisterRunResult("codex", new() { Outcome = RunOutcome.Failed, Failure = new(AgentAvailabilityState.RateLimited) });
        RuntimeEvents.Append(session, new() { Kind = RuntimeEventKind.Status, Agent = "Codex", RunId = "second", Title = "Agent availability: RateLimited", Source = RuntimeEventSource.Trex });
        RuntimeEvents.Append(session, new() { Kind = RuntimeEventKind.Error, Agent = "Codex", RunId = "second", ParentId = "second", State = "Failed", At = fixture.Now });
        var rows = ModelOrbProjection.Build(fixture.Workspace, true, fixture.Now).Where(item => item.AgentId == "codex").ToArray();
        Assert.Equal(2, rows.Length); Assert.NotEqual(rows[0].Key, rows[1].Key);
        Assert.Equal(ModelOrbState.Unknown, rows[0].State); Assert.Equal(ModelOrbState.RateLimited, rows[1].State);
    }

    [AvaloniaFact]
    public void Completing_one_parallel_run_does_not_hide_another_active_run_on_same_model()
    {
        using var fixture = new Fixture(); var session = fixture.Session(); fixture.Start(session, "codex", "older", "source-model"); fixture.Start(session, "codex", "newer", "source-model");
        RuntimeEvents.Append(session, new() { Kind = RuntimeEventKind.AgentCompleted, Agent = "Codex", RunId = "newer", ParentId = "newer", At = fixture.Now });
        Assert.Equal(ModelOrbState.Running, ModelOrbProjection.Build(fixture.Workspace, true, fixture.Now).First().State);
    }

    [AvaloniaFact]
    public void Gateway_wait_is_observed_and_native_child_failure_cannot_end_parent_model()
    {
        using var fixture = new Fixture(); var session = fixture.Session(); fixture.Start(session, "codex", "root", "source-model");
        RuntimeEvents.Append(session, new() { Kind = RuntimeEventKind.McpCall, Source = RuntimeEventSource.Trex, Agent = "Codex", RunId = "root", Title = "Local read" });
        Assert.Equal(ModelOrbState.Waiting, ModelOrbProjection.Build(fixture.Workspace, true, fixture.Now).First().State);
        RuntimeEvents.Append(session, new() { Kind = RuntimeEventKind.ToolCompleted, Source = RuntimeEventSource.Trex, Agent = "Codex", RunId = "root", Title = "Local read finished" });
        RuntimeEvents.Append(session, new() { Kind = RuntimeEventKind.Error, Source = RuntimeEventSource.Provider, Agent = "Codex", RunId = "root", ParentId = "root", NativeId = "child", Detail = "rate limited" });
        RuntimeEvents.Append(session, new() { Kind = RuntimeEventKind.Status, Source = RuntimeEventSource.Agent, Agent = "Codex", RunId = "root", Title = "Agent availability: RateLimited" });
        Assert.Equal(ModelOrbState.Running, ModelOrbProjection.Build(fixture.Workspace, true, fixture.Now).First().State);
    }

    [AvaloniaFact]
    public void Actual_Activity_restores_original_circle_primitive_without_model_cards()
    {
        using var fixture = new Fixture(); var main = new MainWindow(fixture.Workspace);
        var activity = new RuntimeActivityView(main, showNavigation: false); var host = new Window { Width = 380, Height = 650, Content = activity }; host.Show(); host.UpdateLayout();
        try
        {
            var orbs = Assert.Single(activity.GetVisualDescendants().OfType<ModelStatusOrbs>());
            var buttons = orbs.GetVisualDescendants().OfType<Button>().ToArray(); Assert.Equal(2, buttons.Length);
            Assert.All(buttons, button => Assert.Contains(button.GetVisualDescendants().OfType<Border>(), border => border.Width == 28 && border.CornerRadius.TopLeft == 14));
            var folder = Environment.GetEnvironmentVariable("TREX_ORB_VISUAL_OUTPUT");
            if (folder is not null)
            {
                using (var frame = host.CaptureRenderedFrame()) frame!.Save(Path.Combine(folder, "activity-restored.png"), Avalonia.Media.Imaging.PngBitmapEncoderOptions.Default);
                host.Content = new ActivityPanel(fixture.Workspace); host.UpdateLayout();
                using var original = host.CaptureRenderedFrame(); original!.Save(Path.Combine(folder, "activity-original-source.png"), Avalonia.Media.Imaging.PngBitmapEncoderOptions.Default);
            }
            host.Content = activity; activity.SetTab("Usage"); host.UpdateLayout(); Assert.False(orbs.IsVisible);
            activity.SetTab("Activity"); host.UpdateLayout(); Assert.True(orbs.IsVisible);
            Assert.Equal(buttons, orbs.GetVisualDescendants().OfType<Button>().ToArray());
        }
        finally { host.Close(); main.Close(); }
    }

    private sealed class Fixture : IDisposable
    {
        public TrexCore Core { get; } = new(PlatformFactory.Create(Path.Combine(Path.GetTempPath(), "trex-orb-" + Guid.NewGuid().ToString("N"))));
        public Workspace Workspace { get; }
        public DateTimeOffset Now { get; } = DateTimeOffset.UtcNow;
        public Fixture() { Core.Settings.FirstRunComplete = true; Core.Settings.CheckForUpdates = false; Core.Settings.EnabledAgents = ["codex", "claude-code"]; Core.Settings.AgentOptions["codex"].Model = "source-model"; Core.Settings.AgentOptions["claude-code"].Model = "review-model"; Workspace = new Workspace(Core, null); }
        public Session Session() { var session = new Session { Status = SessionStatus.Running, Project = Workspace.Project?.Path ?? "" }; Workspace.ShowSession(session); return session; }
        public void Start(Session session, string id, string run, string model) => RuntimeEvents.Append(session, new() { Kind = RuntimeEventKind.AgentStarted, Agent = Core.Registry.Get(id)!.Name, Provider = Core.Registry.Get(id)!.Provider, Model = model, RunId = run, TaskId = "task", Title = "Inspect source", At = Now });
        public void Dispose() => Workspace.Shutdown();
    }
}
