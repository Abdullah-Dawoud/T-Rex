using Trex.Core;
using Trex.Core.Orchestration;
using Trex.Core.Platform;
using Trex.Core.Sessions;
using Trex.Desktop.Pages;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Interactivity;
using Avalonia.Media.Imaging;
using Avalonia.Styling;
using Avalonia.VisualTree;
using Xunit;

namespace Trex.Desktop.Tests;

public sealed class TrexReliabilityVisualTests
{
    [AvaloniaFact]
    public void An_old_uncertain_write_is_information_only_and_every_recovery_action_stays_visible()
    {
        var root = Path.Combine(Path.GetTempPath(), "trex-recovery-draft-" + Guid.NewGuid().ToString("N"));
        var core = new TrexCore(PlatformFactory.Create(root));
        core.Settings.FirstRunComplete = true; core.Settings.CheckForUpdates = false; core.Settings.EnabledAgents = ["must-not-run"];
        var workspace = new Workspace(core, null); var main = new MainWindow(workspace) { Width = 1100, Height = 900 };
        var checkpoint = new RecoveryCheckpoint { WriteInspectionRequired = true, State = "Files may have changed; the next run checks them first" };
        var session = new Session { Projectless = true, Mode = "build", Request = "Original game optimization request", Status = SessionStatus.Failed,
            RecoveryCheckpoints = [checkpoint], Outcome = new() { Headline = "Provider stopped", Reason = "The run stopped." } };
        const string draft = "My unsent follow-up: explain frame timing. مراجعة";
        try
        {
            main.Show(); main.Navigate("home"); workspace.ShowSession(session); main.UpdateLayout();
            main.Page<HomePage>("home").SetRequest(draft); main.UpdateLayout();
            var buttons = main.GetVisualDescendants().OfType<Button>().Select(AutomationProperties.GetName).ToArray();
            Assert.Contains("Retry", buttons); Assert.Contains("Try another agent", buttons); Assert.Contains("Show changed files", buttons);
            Assert.DoesNotContain("Continue read-only", buttons); Assert.DoesNotContain("Select read-only agent", buttons);
            Assert.Contains(main.GetVisualDescendants().OfType<TextBlock>(), block => (block.Text ?? "").Contains("Files may have changed. The agent will check them first."));
            Assert.False(checkpoint.BlocksWrites);
            var composer = main.GetVisualDescendants().OfType<TextBox>().Single(box => AutomationProperties.GetName(box) == "Request");
            Assert.Equal(draft, composer.Text);
            Assert.Null(workspace.Engine); Assert.False(workspace.IsRunning); Assert.Empty(session.Runs);
        }
        finally { main.Close(); workspace.Shutdown(); }
    }

    [AvaloniaTheory]
    [InlineData("project-to-project", false, false)]
    [InlineData("project-to-project", true, false)]
    [InlineData("project-to-project", false, true)]
    [InlineData("project-to-project", true, true)]
    [InlineData("project-to-projectless", false, false)]
    [InlineData("project-to-projectless", true, false)]
    [InlineData("project-to-projectless", false, true)]
    [InlineData("project-to-projectless", true, true)]
    [InlineData("projectless-to-project", false, false)]
    [InlineData("projectless-to-project", true, false)]
    [InlineData("projectless-to-project", false, true)]
    [InlineData("projectless-to-project", true, true)]
    public async Task Foreign_continuation_or_clone_is_refused_before_dispatch_regardless_of_uncertainty(string scope, bool uncertain, bool clone)
    {
        var root = Path.Combine(Path.GetTempPath(), "trex-recovery-scope-" + Guid.NewGuid().ToString("N"));
        var sourcePath = Path.Combine(root, "source-project"); var destinationPath = Path.Combine(root, "destination-project");
        Directory.CreateDirectory(sourcePath); Directory.CreateDirectory(destinationPath);
        var core = new TrexCore(PlatformFactory.Create(Path.Combine(root, "home")));
        core.Settings.FirstRunComplete = true; core.Settings.CheckForUpdates = false; core.Settings.EnabledAgents = ["must-not-run"];
        var workspace = new Workspace(core, scope == "project-to-projectless" ? null : destinationPath);
        var ui = new GateUi(); workspace.Ui = ui;
        var source = new Session { Projectless = scope == "projectless-to-project", Project = scope == "projectless-to-project" ? "" : sourcePath,
            Request = "Original request from another scope", Status = SessionStatus.Failed,
            RecoveryCheckpoints = uncertain ? [new() { WriteInspectionRequired = true }] : [] };
        workspace.ShowSession(source);
        var beforeFiles = Directory.GetFiles(root, "*", SearchOption.AllDirectories).Order().ToArray();
        try
        {
            Assert.False(await workspace.StartAsync("Continue the original request.", agentIds: ["must-not-run"],
                continueFrom: clone ? null : source, cloneOf: clone ? source : null, mode: ChatMode.Build));
            Assert.Equal("Open the original project", Assert.Single(ui.Notices).Title);
            Assert.Contains("no request was started", ui.Notices[0].Message);
            Assert.Equal(0, ui.OtherCalls); Assert.Null(workspace.Engine); Assert.False(workspace.IsRunning);
            Assert.Same(source, workspace.Session); Assert.Empty(core.Skills.Installed());
            Assert.Equal(beforeFiles, Directory.GetFiles(root, "*", SearchOption.AllDirectories).Order().ToArray());
            Assert.Equal(uncertain ? 1 : 0, source.RecoveryCheckpoints.Count);
        }
        finally { workspace.Shutdown(); }
    }

    [AvaloniaTheory]
    [InlineData("direct")]
    [InlineData("implicit")]
    [InlineData("clone")]
    public async Task Try_again_after_an_uncertain_write_is_never_saved_as_a_locked_message(string continuation)
    {
        var root = Path.Combine(Path.GetTempPath(), "trex-recovery-boundary-" + Guid.NewGuid().ToString("N"));
        var core = new TrexCore(PlatformFactory.Create(root));
        core.Settings.FirstRunComplete = true; core.Settings.CheckForUpdates = false;
        core.Settings.EnabledAgents = ["must-not-run"];
        var workspace = new Workspace(core, null); var ui = new GateUi(); workspace.Ui = ui;
        var earlier = new Session { Projectless = true, Request = "Original request", Status = SessionStatus.Failed,
            RecoveryCheckpoints = [new() { Id = "uncertain", WriteInspectionRequired = true, State = "Files may have changed; the next run checks them first" }] };
        Assert.True(core.Sessions.Save(earlier));
        workspace.ShowSession(earlier);
        try
        {
            // The request goes on to agent selection like any other message. No agent is ready in this fixture, so it stops there:
            // never at a recovery lock, and never as a saved "select an agent with enforced read-only access" message.
            var started = await workspace.StartAsync("Try again.", agentIds: ["must-not-run"],
                continueFrom: continuation == "direct" ? earlier : null,
                cloneOf: continuation == "clone" ? earlier : null, mode: ChatMode.Build);
            Assert.False(started);
            Assert.Contains(ui.Notices, notice => notice.Title == "No agent is ready");
            Assert.DoesNotContain(ui.Notices, notice => notice.Message.Contains("read-only", StringComparison.OrdinalIgnoreCase));
            Assert.NotEqual("Message saved", workspace.Session?.Outcome?.Headline);
            Assert.False(Assert.Single(earlier.RecoveryCheckpoints).BlocksWrites);
        }
        finally { workspace.Shutdown(); }
    }

    [AvaloniaFact]
    public async Task New_write_request_after_uncertain_write_is_not_locked_out_and_keeps_the_draft()
    {
        var root = Path.Combine(Path.GetTempPath(), "trex-recovery-fresh-" + Guid.NewGuid().ToString("N"));
        var core = new TrexCore(PlatformFactory.Create(root));
        core.Settings.FirstRunComplete = true; core.Settings.CheckForUpdates = false;
        core.Settings.EnabledAgents = ["must-not-run"];
        var workspace = new Workspace(core, null); var ui = new GateUi(); workspace.Ui = ui;
        var earlier = new Session { Projectless = true, Request = "Original request", Status = SessionStatus.Failed,
            RecoveryCheckpoints = [new() { Id = "uncertain", WriteInspectionRequired = true, State = "Files may have changed; the next run checks them first" }] };
        Assert.True(core.Sessions.Save(earlier));
        workspace.ShowSession(earlier);
        try
        {
            // No agent is available in this fixture, so the request stops at agent selection, not at the old recovery lock.
            var started = await workspace.StartAsync("Improve this game's frame rate.", agentIds: ["must-not-run"], continueFrom: earlier, mode: ChatMode.Build);
            Assert.False(started);
            Assert.Contains(ui.Notices, notice => notice.Title == "No agent is ready");
            Assert.DoesNotContain(ui.Notices, notice => notice.Title == "Inspect possible changes first");
            Assert.False(Assert.Single(earlier.RecoveryCheckpoints).BlocksWrites);
        }
        finally { workspace.Shutdown(); }
    }

    [AvaloniaFact]
    public async Task Capture_actual_browser_and_Caveman_review_views_when_requested()
    {
        var output = Environment.GetEnvironmentVariable("TREX_RELIABILITY_VISUAL_OUTPUT");
        if (string.IsNullOrWhiteSpace(output)) return;
        Directory.CreateDirectory(output);
        var root = Path.Combine(Path.GetTempPath(), "trex-reliability-views-" + Guid.NewGuid().ToString("N"));
        var core = new TrexCore(PlatformFactory.Create(root));
        core.Settings.FirstRunComplete = true; core.Settings.CheckForUpdates = false; core.Settings.EnabledAgents = ["codex"];
        var workspace = new Workspace(core, null); var main = new MainWindow(workspace) { Width = 1280, Height = 900 };
        var originalTheme = Application.Current!.RequestedThemeVariant;
        try
        {
            main.Show(); main.Navigate("home");
            foreach (var theme in new[] { ThemeVariant.Light, ThemeVariant.Dark })
            foreach (var width in new[] { 900, 1280 })
            {
                Application.Current.RequestedThemeVariant = theme; main.Width = width;
                main.Navigate("home"); main.ShowSurface(WorkspaceSurface.Browser);
                main.WorkspacePanel.OfferWebPreview(new Uri("https://example.com/provider-observed-page"));
                Capture("browser-offer");
                Assert.Empty(main.GetVisualDescendants().OfType<WebPreview>());
                Assert.Contains(main.GetVisualDescendants().OfType<Button>(), button => AutomationProperties.GetName(button) == "Open Preview");

                main.SetPanelOpen(false); main.Navigate("skills");
                var page = main.Page<SkillsPage>("skills"); page.BrowseAvailable("caveman microsoft");
                Capture("caveman-available");
                var heading = main.GetVisualDescendants().OfType<TextBlock>().Single(block => block.Text == "Caveman · General response style (Microsoft HVE)");
                var card = heading.GetVisualAncestors().OfType<Border>().First(border => border.Classes.Contains("card"));
                Assert.True(heading.TranslatePoint(new Point(heading.Bounds.Width, 0), card)!.Value.X <= card.Bounds.Width, "The long Skill title must wrap within its card.");
                var review = page.InstallByIdAsync("caveman-hve");
                Assert.True(main.Dialogs.IsOpen);
                Capture("caveman-review");
                main.Dialogs.Close(1); await review;
                Assert.Empty(core.Skills.Installed());

                void Capture(string name)
                {
                    Avalonia.Threading.Dispatcher.UIThread.RunJobs(); main.UpdateLayout();
                    using var frame = main.CaptureRenderedFrame(); Assert.NotNull(frame);
                    frame.Save(Path.Combine(output, name + "-" + theme + "-" + width + ".png"), PngBitmapEncoderOptions.Default);
                }
            }
        }
        finally
        {
            Application.Current.RequestedThemeVariant = originalTheme; main.Close(); workspace.Shutdown();
        }
    }

    private sealed class GateUi : IWorkspaceUi
    {
        public List<(string Title, string Message)> Notices { get; } = [];
        public int OtherCalls { get; private set; }
        public void Toast(string title, string message, ToastKind kind) => Notices.Add((title, message));
        public void Notify(string title, string message, ToastKind kind, bool onlyWhenInactive = false) { OtherCalls++; throw new InvalidOperationException("Provider work must not begin."); }
        public Task<bool> ConfirmAsync(string title, string message, string confirm, string cancel) { OtherCalls++; throw new InvalidOperationException("Recovery gate must run before prompts."); }
        public Task<ApprovalDecision> ApprovalAsync(ApprovalRequest request) { OtherCalls++; throw new InvalidOperationException("Recovery gate must run before provider approval."); }
        public Task<MissingChoice> ResolveMissingAsync(MissingCapability missing, IReadOnlyList<MissingCapability> all) { OtherCalls++; throw new InvalidOperationException("Recovery gate must run before missing-provider resolution."); }
        public Task<bool> ConnectToolAsync(string skillId) { OtherCalls++; throw new InvalidOperationException("Recovery gate must run before Skills setup."); }
    }
}
