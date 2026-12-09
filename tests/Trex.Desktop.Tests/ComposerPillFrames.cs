using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Styling;
using Avalonia.VisualTree;
using Trex.Core;
using Trex.Core.Agents;
using Trex.Core.Platform;
using Trex.Core.Runtime;
using Trex.Core.Settings;
using Xunit;

namespace Trex.Desktop.Tests;

/// <summary>
/// Frames for the composer's model pill: a configured model, the pill's short form, and the tooltip that carries the rest.
/// Rendered through the headless renderer, skipped unless TREX_PILL_FRAMES_OUT is set.
/// </summary>
public sealed class ComposerPillFrames
{
    [AvaloniaFact]
    public void Render_composer_pill_frames()
    {
        var output = Environment.GetEnvironmentVariable("TREX_PILL_FRAMES_OUT");
        if (string.IsNullOrWhiteSpace(output)) return;
        Directory.CreateDirectory(output);
        var label = Environment.GetEnvironmentVariable("TREX_PILL_FRAMES_LABEL") ?? "pill";

        var root = Path.Combine(Path.GetTempPath(), "trex-pill-frames-" + Guid.NewGuid().ToString("N"));
        var project = Path.Combine(root, "project");
        Directory.CreateDirectory(project);
        var core = new TrexCore(PlatformFactory.Create(Path.Combine(root, "profile")));
        core.Settings.FirstRunComplete = true;
        core.Settings.CheckForUpdates = false;
        var adapter = new FixtureModelAdapter(core.Platform);
        var adapters = (List<IAgentAdapter>)core.Registry.Adapters;
        adapters.Clear();
        adapters.Add(adapter);
        core.Settings.EnabledAgents.Add(adapter.Id);
        core.Settings.AgentOptions[adapter.Id] = new AgentOptions { Model = "claude-sonnet-4-5", CustomModel = true };
        var workspace = new Workspace(core, null);
        workspace.OpenProject(project);

        var originalTheme = Application.Current!.RequestedThemeVariant;
        try
        {
            foreach (var (width, height) in new[] { (1200, 820), (900, 700) })
            foreach (var theme in new[] { ThemeVariant.Light, ThemeVariant.Dark })
            {
                Application.Current.RequestedThemeVariant = theme;
                var main = new MainWindow(workspace) { Width = width, Height = height };
                main.Navigate("home");
                main.Show();
                Avalonia.Threading.Dispatcher.UIThread.RunJobs();
                main.UpdateLayout();
                Avalonia.Threading.Dispatcher.UIThread.RunJobs();
                main.UpdateLayout();
                var pill = main.GetVisualDescendants().OfType<Button>().FirstOrDefault(button => AutomationProperties.GetName(button) == "Models");
                if (pill is not null) ToolTip.SetIsOpen(pill, true);
                Avalonia.Threading.Dispatcher.UIThread.RunJobs();
                main.UpdateLayout();
                using (main.CaptureRenderedFrame()) { }
                main.InvalidateVisual();
                main.UpdateLayout();
                Avalonia.Threading.Dispatcher.UIThread.RunJobs();
                using var bitmap = main.CaptureRenderedFrame();
                bitmap!.Save(Path.Combine(output, $"{label}-{theme.Key}-{width}.png"), Avalonia.Media.Imaging.PngBitmapEncoderOptions.Default);
                if (pill is not null)
                {
                    var tip = ToolTip.GetTip(pill) as string ?? "";
                    File.WriteAllText(Path.Combine(output, $"{label}-{theme.Key}-{width}-tooltip.txt"),
                        "pill: " + string.Join(" | ", pill.GetVisualDescendants().OfType<TextBlock>().Select(block => block.Text)) + "\ntooltip: " + tip);
                    ToolTip.SetIsOpen(pill, false);
                }
                main.Close();
            }
        }
        finally
        {
            Application.Current.RequestedThemeVariant = originalTheme;
            workspace.Shutdown();
        }
    }

    private sealed class FixtureModelAdapter(IPlatformService platform) : CliAgentAdapter(new ProcessRunner(platform), platform)
    {
        public override string Id => "pill-frame-fixture";
        public override string Name => "Fixture model agent";
        public override string Provider => "OpenCode (many providers)";
        public override string Description => "Fixture for the composer pill frame.";
        public override IReadOnlySet<Capability> Capabilities { get; } = new HashSet<Capability>();
        protected override string[] CommandNames => [];
        public override AgentSetupInfo Setup { get; } = new() { OfficialUrl = "https://example.invalid" };
        public override string DataDestination(string? model) => "In-process fixture";
        public override AgentDetection Detect(IPlatformService _) => new() { Id = Id, Name = Name, Status = AgentStatus.Supported, Path = "fixture" };
        public override Task<AgentRunResult> RunAsync(AgentDetection _, AgentInvocation __, CancellationToken cancellationToken) =>
            Task.FromResult(new AgentRunResult { Outcome = RunOutcome.Ok, Text = "fixture" });
    }
}
