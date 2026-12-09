using Trex.Core;
using Trex.Core.Agents;
using Trex.Core.Platform;
using Trex.Core.Runtime;
using Trex.Core.Teams;
using Trex.Desktop.Pages;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.LogicalTree;
using Avalonia.Styling;
using Xunit;

namespace Trex.Desktop.Tests;

public sealed class ProfessionalTeamsUiTests
{
    [AvaloniaTheory]
    [InlineData("codex", AuthState.Unknown, "Installed · check connection", "Agent is installed; check its sign-in and connection in Agents.")]
    [InlineData("codex", AuthState.SignedOut, "Needs account", "Installed agent needs sign-in. Check its account in Agents.")]
    [InlineData("codex", AuthState.SignedIn, "Ready", "Codex sign-in was checked (ChatGPT).")]
    [InlineData("opencode", AuthState.NotRequired, "Ready", "OpenCode is installed; no account is required.")]
    public void Agent_requirement_requires_checked_auth_or_explicit_no_account(string agentId, AuthState authState, string expectedBadge, string expectedDetail)
    {
        var root = Path.Combine(Path.GetTempPath(), "professional-agent-readiness-" + Guid.NewGuid().ToString("N"));
        var core = new TrexCore(PlatformFactory.Create(root)); core.Settings.FirstRunComplete = true; core.Settings.CheckForUpdates = false;
        var adapter = new TeamAgentAdapter(core.Platform, agentId);
        ((List<IAgentAdapter>)core.Registry.Adapters).Clear();
        ((List<IAgentAdapter>)core.Registry.Adapters).Add(adapter);
        core.Settings.EnabledAgents.Clear(); core.Settings.EnabledAgents.Add(agentId);
        core.Registry.Detect(agentId);
        var workspace = new Workspace(core, null); workspace.Auth[agentId] = new AuthCheck(authState, Identity: authState == AuthState.SignedIn ? "ChatGPT" : "");
        var main = new MainWindow(workspace);
        try
        {
            var page = main.Page<TeamsPage>("teams");
            page.OpenSetup("software-builder");
            var text = page.View.GetLogicalDescendants().OfType<TextBlock>().Select(block => block.Text ?? "").ToArray();
            Assert.Contains(expectedBadge, text);
            Assert.Contains(expectedDetail, text);
        }
        finally { main.Close(); workspace.Shutdown(); }
    }

    [AvaloniaFact]
    public async Task Ai_team_card_does_not_call_supported_agent_ready_before_current_session_auth_check()
    {
        var root = Path.Combine(Path.GetTempPath(), "ai-team-auth-readiness-" + Guid.NewGuid().ToString("N"));
        var core = new TrexCore(PlatformFactory.Create(root)); core.Settings.FirstRunComplete = true; core.Settings.CheckForUpdates = false;
        var adapter = new TeamAgentAdapter(core.Platform, "codex");
        ((List<IAgentAdapter>)core.Registry.Adapters).Clear();
        ((List<IAgentAdapter>)core.Registry.Adapters).Add(adapter);
        var workspace = new Workspace(core, null); var main = new MainWindow(workspace);
        try
        {
            await workspace.ScanAsync();
            Assert.Equal(AuthState.Unknown, workspace.Auth[adapter.Id].State);
            var page = main.Page<AgentsPage>("agents");
            var text = page.View.GetLogicalDescendants().OfType<TextBlock>().Select(block => block.Text ?? "").ToArray();
            // The scan found the agent and knows nothing about its account yet, so the card says what it does not know rather than
            // claiming a sign-in is needed, and it must not call the agent ready on the strength of a check that never ran.
            // Read the card's own status word, the badge that carries the two values it was decided from: the facts row prints
            // "Sign-in not checked" as well, so a search over the page's text cannot tell which of the two lines said what.
            var statusWord = Assert.Single(page.View.GetLogicalDescendants().OfType<Border>()
                .Where(badge => ToolTip.GetTip(badge) is string tip && tip.StartsWith("Rests on ", StringComparison.Ordinal))
                .Select(badge => AutomationProperties.GetName(badge) ?? ""));
            Assert.Equal("Sign-in not checked", statusWord);
            Assert.DoesNotContain("Needs sign-in", text);
            Assert.DoesNotContain("Ready", text);
        }
        finally { main.Close(); workspace.Shutdown(); }
    }

    [AvaloniaFact]
    public void Team_setup_exposes_operational_contract_and_honest_states_at_compact_width()
    {
        var root = Path.Combine(Path.GetTempPath(), "professional-teams-ui-" + Guid.NewGuid().ToString("N"));
        var core = new TrexCore(PlatformFactory.Create(root)); core.Settings.FirstRunComplete = true; core.Settings.CheckForUpdates = false;
        var workspace = new Workspace(core, null); var main = new MainWindow(workspace);
        var page = main.Page<TeamsPage>("teams");
        var host = new Window { Content = page.View, Width = 720, Height = 820 }; host.Show();
        try
        {
            foreach (var theme in new[] { ThemeVariant.Light, ThemeVariant.Dark, App.HighContrast })
            foreach (var width in new[] { 720, 1280 })
            {
                Application.Current!.RequestedThemeVariant = theme;
                host.Width = width;
                page.OpenSetup("ui-ux-design"); host.UpdateLayout();
                var text = page.View.GetLogicalDescendants().OfType<TextBlock>().Select(block => block.Text ?? "").ToArray();
                Assert.Contains("Responsibilities", text);
                Assert.Contains("Quality gates", text);
                Assert.Contains("Memory priorities", text);
                Assert.Contains("Handoff", text);
                Assert.Contains("Needs setup", text);
                Assert.DoesNotContain(page.View.GetLogicalDescendants(), control => control is ProgressBar);
                using var bitmap = host.CaptureRenderedFrame(); Assert.NotNull(bitmap);
                var directory = new DirectoryInfo(AppContext.BaseDirectory);
                while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "Trex.slnx"))) directory = directory.Parent;
                var output = Path.Combine(directory!.FullName, "reports", "tirex-professional-ui"); Directory.CreateDirectory(output);
                bitmap.Save(Path.Combine(output, $"teams-{theme.Key}-{width}.png"), Avalonia.Media.Imaging.PngBitmapEncoderOptions.Default);
            }
        }
        finally { host.Close(); main.Close(); workspace.Shutdown(); }
    }

    [AvaloniaFact]
    public void Saved_project_department_overlay_is_visible_in_setup()
    {
        var root = Path.Combine(Path.GetTempPath(), "professional-overlay-ui-" + Guid.NewGuid().ToString("N"));
        var projectPath = Path.Combine(root, "project"); Directory.CreateDirectory(projectPath);
        var core = new TrexCore(PlatformFactory.Create(Path.Combine(root, "home"))); core.Settings.FirstRunComplete = true; core.Settings.CheckForUpdates = false;
        var profile = core.SettingsStore.LoadProject(projectPath); profile.Department = "ui-ux-design"; profile.DepartmentOverride = new() { Name = "Project design studio" }; core.SettingsStore.SaveProject(profile);
        var workspace = new Workspace(core, projectPath); var main = new MainWindow(workspace);
        try
        {
            var page = main.Page<TeamsPage>("teams"); _ = page.View;
            page.OpenSetup("ui-ux-design");
            Assert.Contains(page.View.GetLogicalDescendants().OfType<TextBlock>(), block => block.Text == "Project design studio");
            Assert.Equal("ui-ux-design", workspace.Project!.Department);
        }
        finally { main.Close(); workspace.Shutdown(); }
    }

    private sealed class TeamAgentAdapter(IPlatformService platform, string id) : CliAgentAdapter(new ProcessRunner(platform), platform)
    {
        public override string Id => id;
        public override string Name => id == "opencode" ? "OpenCode" : "Codex";
        public override string Provider => "Fixture";
        public override string Description => "Fixture agent for team readiness projection.";
        public override IReadOnlySet<Capability> Capabilities { get; } = new HashSet<Capability> { Capability.ReadFiles, Capability.WriteFiles };
        protected override string[] CommandNames => [];
        public override AgentSetupInfo Setup { get; } = new() { OfficialUrl = "https://example.invalid" };
        public override PrivacyKind PrivacyFor(string? model) => PrivacyKind.Local;
        public override string DataDestination(string? model) => "In-process fixture";
        public override AgentDetection Detect(IPlatformService platform) => new() { Id = Id, Name = Name, Status = AgentStatus.Supported, Path = "fixture", Version = "1.0" };
        public override Task<AgentDetection> CheckHealthAsync(AgentDetection detection, CancellationToken cancellationToken) => Task.FromResult(detection);
        public override Task<AgentRunResult> RunAsync(AgentDetection detection, AgentInvocation invocation, CancellationToken cancellationToken) =>
            Task.FromResult(new AgentRunResult { Outcome = RunOutcome.Ok, Text = "fixture" });
    }
}
