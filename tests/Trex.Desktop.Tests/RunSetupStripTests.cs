using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Trex.Core;
using Trex.Core.Agents;
using Trex.Core.Orchestration;
using Trex.Core.Platform;
using Trex.Core.Runtime;
using Trex.Core.Skills;
using Trex.Desktop.Pages;
using Xunit;

namespace Trex.Desktop.Tests;

/// <summary>
/// The skills strip is the visible half of discovery and activation: what is installed, what the next request would use, and
/// which agent can read each skill. These tests hold its two shapes to their words, including the rule the engine already applies
/// at dispatch: a skill pinned to one agent is read by that agent and reads "no skill" on every other.
/// </summary>
public sealed class RunSetupStripTests
{
    private static readonly RunSetupSkill CodeReview = new("requesting-code-review", "Code Review");

    private static readonly (string Name, Func<RunSetupSkill, bool> CanRead)[] Roster =
    [
        ("OpenCode", _ => false),
        ("Codex", skill => skill.Id == CodeReview.Id),
        ("Claude Code", _ => false),
        ("Gemini CLI", _ => false),
        ("Hermes", _ => false),
    ];

    private static RunSetupSnapshot Before() =>
        RunSetupSnapshot.Before([CodeReview], Roster, programs: 5, tools: 0, installedSkills: 1, ready: true);

    private static (Window Window, RunSetupStrip Strip) Render(RunSetupSnapshot snapshot)
    {
        var strip = new RunSetupStrip();
        strip.Show(snapshot, null);
        var window = new Window { Width = 820, Height = 400, Content = strip };
        window.Show();
        Dispatcher.UIThread.RunJobs();
        return (window, strip);
    }

    private static string[] Lines(Window window) =>
        window.GetVisualDescendants().OfType<TextBlock>().Where(block => block.IsVisible)
            .Select(block => block.Text ?? "").Where(text => text.Length > 0).ToArray();

    [AvaloniaFact]
    public void The_strip_before_a_run_shows_the_counts_the_plan_and_one_line_per_agent()
    {
        var snapshot = Before();
        // The words first, because that is what the page draws.
        Assert.Equal("5 programs · 0 tools · 1 skill installed", snapshot.CountsLine);
        Assert.Equal("Ready", snapshot.ReadinessLine);
        Assert.Equal("Skills active · 1", snapshot.ActiveLine);
        Assert.Equal(
            ["OpenCode · no skill", "Codex · Code Review", "Claude Code · no skill", "Gemini CLI · no skill", "Hermes · no skill"],
            snapshot.AgentLines);

        var (window, strip) = Render(snapshot);
        try
        {
            Assert.True(strip.IsVisible);
            var lines = Lines(window);
            Assert.Contains(RunSetupSnapshot.ReadinessLabel, lines);
            Assert.Contains("5 programs · 0 tools · 1 skill installed", lines);
            Assert.Contains("Plan", lines);
            Assert.Contains(RunSetupSnapshot.PlanNone, lines);
            Assert.Contains("Skills active · 1", lines);
            Assert.Contains("Code Review", lines);
            foreach (var line in snapshot.AgentLines) Assert.Contains(line, lines);
            Assert.Contains(RunSetupSnapshot.Footer, lines);
            // Before a run nothing on the strip is a switch: the run has not chosen its skills yet.
            Assert.Empty(strip.GetVisualDescendants().OfType<Button>());
            Assert.Equal("Skills and setup", AutomationProperties.GetName(strip));
        }
        finally { window.Close(); }
    }

    [AvaloniaFact]
    public void A_skill_pinned_to_one_agent_reads_no_skill_on_every_other_agent()
    {
        // The rule the engine applies at dispatch, read from the same code the strip uses.
        var root = Path.Combine(Path.GetTempPath(), "trex-setup-strip-" + Guid.NewGuid().ToString("N"));
        var core = new TrexCore(PlatformFactory.Create(root));
        var codex = core.Registry.Adapters.Single(adapter => adapter.Id == "codex");
        var opencode = core.Registry.Adapters.Single(adapter => adapter.Id == "opencode");
        var skill = new InstalledSkill
        {
            Id = CodeReview.Id, Enabled = true,
            Manifest = new SkillManifest { Id = CodeReview.Id, Name = CodeReview.Name, Description = "Reviews a change." },
        };
        IReadOnlyDictionary<string, IReadOnlySet<string>> pins = new Dictionary<string, IReadOnlySet<string>>
        {
            [skill.Id] = new HashSet<string> { codex.Id },
        };
        var pinned = new TeamMember(codex, null, null, true, PrivacyKind.Local);
        var other = new TeamMember(opencode, null, null, true, PrivacyKind.Local);
        Assert.True(RunSetupReading.CanRead(skill, pinned, pins));
        Assert.False(RunSetupReading.CanRead(skill, other, pins));

        var snapshot = RunSetupSnapshot.Before([CodeReview],
            [("Codex", _ => RunSetupReading.CanRead(skill, pinned, pins)), ("OpenCode", _ => RunSetupReading.CanRead(skill, other, pins))],
            programs: 2, tools: 0, installedSkills: 1, ready: true);
        Assert.Equal(["Codex · Code Review", "OpenCode · no skill"], snapshot.AgentLines);

        var (window, _) = Render(snapshot);
        try
        {
            var lines = Lines(window);
            Assert.Contains("Codex · Code Review", lines);
            Assert.Contains("OpenCode · no skill", lines);
            // The pinned skill is named once, in the active line's chip, and never on an agent that cannot read it.
            Assert.DoesNotContain("OpenCode · Code Review", lines);
        }
        finally { window.Close(); }
    }

    /// <summary>
    /// The other reason an agent reads "no skill", and the good case beside it. Both use test doubles: a real adapter's capability set
    /// is a moving target (the skill-delivery change adds Capability.Skills to OpenCode, Gemini CLI and Hermes), and a case written
    /// against whichever adapter happens to lack it today goes stale the moment a patch gives it the capability. The rule itself does
    /// not move: with nothing pinned, an agent that declares it reads skill instructions is given the skill, and one that does not
    /// declares nothing is given none.
    /// </summary>
    [AvaloniaFact]
    public void With_nothing_pinned_an_agent_that_declares_skills_reads_the_skill_and_one_that_does_not_reads_none()
    {
        var root = Path.Combine(Path.GetTempPath(), "trex-setup-strip-" + Guid.NewGuid().ToString("N"));
        var core = new TrexCore(PlatformFactory.Create(root));
        var reads = new FixtureAdapter(core.Platform, "fixture-reads-skills", "Reads Skills", readsSkills: true);
        var doesNot = new FixtureAdapter(core.Platform, "fixture-no-skills", "No Skills", readsSkills: false);
        var skill = new InstalledSkill
        {
            Id = CodeReview.Id, Enabled = true,
            Manifest = new SkillManifest { Id = CodeReview.Id, Name = CodeReview.Name, Description = "Reviews a change." },
        };
        var none = new Dictionary<string, IReadOnlySet<string>>();
        var capable = new TeamMember(reads, null, null, true, PrivacyKind.Local);
        var incapable = new TeamMember(doesNot, null, null, true, PrivacyKind.Local);

        // Nobody pinned it, so the provider's own declaration decides, and it decides both ways.
        Assert.True(RunSetupReading.CanRead(skill, capable, none));
        Assert.False(RunSetupReading.CanRead(skill, incapable, none));
        // A pin does not help the agent that cannot read skill instructions, and it does not hurt the one that can.
        var pinnedToIncapable = new Dictionary<string, IReadOnlySet<string>> { [skill.Id] = new HashSet<string> { doesNot.Id } };
        Assert.False(RunSetupReading.CanRead(skill, capable, pinnedToIncapable));
        // Pinning only narrows: a skill pinned to an agent that cannot read skill instructions is still not given to it.
        Assert.False(RunSetupReading.CanRead(skill, incapable, new Dictionary<string, IReadOnlySet<string>> { [skill.Id] = new HashSet<string> { doesNot.Id } }));

        var snapshot = RunSetupSnapshot.Before([CodeReview],
            [("Reads Skills", _ => RunSetupReading.CanRead(skill, capable, none)), ("No Skills", _ => RunSetupReading.CanRead(skill, incapable, none))],
            programs: 2, tools: 0, installedSkills: 1, ready: true);
        Assert.Equal(["Reads Skills · Code Review", "No Skills · no skill"], snapshot.AgentLines);

        var (window, _) = Render(snapshot);
        try
        {
            var lines = Lines(window);
            Assert.Contains("Reads Skills · Code Review", lines);
            Assert.Contains("No Skills · no skill", lines);
        }
        finally { window.Close(); }
    }

    /// <summary>A test double: an agent whose only difference is whether it declares that it reads skill instructions.</summary>
    private sealed class FixtureAdapter(IPlatformService platform, string id, string name, bool readsSkills)
        : CliAgentAdapter(new ProcessRunner(platform), platform)
    {
        public override string Id => id;
        public override string Name => name;
        public override string Provider => "Test";
        public override string Description => "A test double, not an installed agent.";
        public override IReadOnlySet<Capability> Capabilities { get; } = readsSkills
            ? new HashSet<Capability> { Capability.ReadFiles, Capability.Planning, Capability.Skills }
            : new HashSet<Capability> { Capability.ReadFiles, Capability.Planning };
        protected override string[] CommandNames => [];
        public override AgentSetupInfo Setup { get; } = new() { OfficialUrl = "https://example.invalid" };
        public override PrivacyKind PrivacyFor(string? model) => PrivacyKind.Local;
        public override string DataDestination(string? model) => "Test";
        public override AgentDetection Detect(IPlatformService platform) => new() { Id = Id, Name = Name, Status = AgentStatus.NotInstalled };
        public override Task<AgentDetection> CheckHealthAsync(AgentDetection detection, CancellationToken cancellationToken) => Task.FromResult(detection);
        public override Task<AgentRunResult> RunAsync(AgentDetection detection, AgentInvocation invocation, CancellationToken cancellationToken) =>
            Task.FromResult(new AgentRunResult { Outcome = RunOutcome.Failed, Reason = "A test double never runs." });
    }
}
