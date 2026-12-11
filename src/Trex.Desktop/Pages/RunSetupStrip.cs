using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using Trex.Core.Agents;
using Trex.Core.Orchestration;
using Trex.Core.Sessions;
using Trex.Core.Skills;
using Trex.Desktop.Ui;

namespace Trex.Desktop.Pages;

/// <summary>One skill as the strip names it: the id is what a press acts on, the name is what the person reads.</summary>
public sealed record RunSetupSkill(string Id, string Name);

/// <summary>One agent and the skills it was given (or could be given). Empty means it reads no skill for this run.</summary>
public sealed record RunSetupAgent(string Name, IReadOnlyList<RunSetupSkill> Skills);

/// <summary>
/// What the skills strip says, before a request and while one runs. It is text only, so a test reads the same words the page
/// draws, and the two shapes share one vocabulary: "no skill" for an agent with nothing, one line per agent before a run and
/// one row while it runs.
/// </summary>
public sealed record RunSetupSnapshot(
    bool Running, bool Ready, int Programs, int Tools, int InstalledSkills,
    IReadOnlyList<RunSetupSkill> ActiveSkills, IReadOnlyList<RunSetupAgent> Agents)
{
    /// <summary>The plan half of the strip is not built yet, and it says so instead of leaving a blank line.</summary>
    public const string PlanNone = "None yet. T-Rex plans when the request needs one.";
    /// <summary>Activation is not execution: a skill switched on is read when the agent builds, not run when it is switched on.</summary>
    public const string Footer = "Agents read a skill when they build. Switching one on does not run it.";
    public const string NoSkill = "no skill";
    public const string ReadinessLabel = "Ready";
    public const string NotReadyLabel = "Not ready";

    public static string Plural(int count, string word) => count == 1 ? "1 " + word : count + " " + word + "s";

    /// <summary>"5 programs · 0 tools · 1 skill installed"</summary>
    public string CountsLine => $"{Plural(Programs, "program")} · {Plural(Tools, "tool")} · {Plural(InstalledSkills, "skill")} installed";

    public string ReadinessLine => Ready ? ReadinessLabel : NotReadyLabel;

    /// <summary>"Skills active · 1"</summary>
    public string ActiveLine => "Skills active · " + ActiveSkills.Count;

    /// <summary>One line per agent before a run: "Codex · Code Review", or "OpenCode · no skill".</summary>
    public IReadOnlyList<string> AgentLines => Agents.Select(AgentLine).ToList();

    public static string AgentLine(RunSetupAgent agent) =>
        agent.Name + " · " + (agent.Skills.Count == 0 ? NoSkill : string.Join(", ", agent.Skills.Select(skill => skill.Name)));

    /// <summary>
    /// The strip before a request: what is installed, what the next request would use, and which agent can read each skill.
    /// <paramref name="canRead"/> is the engine's own rule for that agent, so the strip cannot promise a skill the run will withhold.
    /// </summary>
    public static RunSetupSnapshot Before(IReadOnlyList<RunSetupSkill> active,
        IReadOnlyList<(string Name, Func<RunSetupSkill, bool> CanRead)> agents,
        int programs, int tools, int installedSkills, bool ready) =>
        new(false, ready, programs, tools, installedSkills, active,
            agents.Select(agent => new RunSetupAgent(agent.Name, active.Where(agent.CanRead).ToList())).ToList());

    /// <summary>
    /// The strip during a run. It reads the session record the engine writes as it dispatches, so it says what the run was
    /// actually given rather than what the composer has equipped. A skill switched off during the run is no longer listed.
    /// </summary>
    public static RunSetupSnapshot During(Session session, IReadOnlyList<string> agentNames,
        IReadOnlyList<RunSetupSkill> installed, IReadOnlySet<string> switchedOff)
    {
        var given = new Dictionary<string, List<RunSetupSkill>>(StringComparer.Ordinal);
        var order = new List<RunSetupSkill>();
        foreach (var item in session.Events)
        {
            if (item.Kind != RuntimeEventKind.SkillUsed || item.Source != RuntimeEventSource.Trex) continue;
            if (!item.Title.StartsWith(RunSetupReading.SuppliedPrefix, StringComparison.Ordinal)) continue;
            var name = item.Title[RunSetupReading.SuppliedPrefix.Length..].Trim();
            if (name.Length == 0) continue;
            var skill = installed.FirstOrDefault(candidate => candidate.Name.Equals(name, StringComparison.OrdinalIgnoreCase))
                ?? new RunSetupSkill("", name);
            if (skill.Id.Length > 0 && switchedOff.Contains(skill.Id)) continue;
            var list = given.TryGetValue(item.Agent, out var have) ? have : given[item.Agent] = [];
            if (list.All(existing => !existing.Name.Equals(skill.Name, StringComparison.OrdinalIgnoreCase))) list.Add(skill);
            if (order.All(existing => !existing.Name.Equals(skill.Name, StringComparison.OrdinalIgnoreCase))) order.Add(skill);
        }
        // The roster's own order first, then any agent the record names that the roster does not show.
        var names = agentNames.Concat(given.Keys.Where(name => !agentNames.Contains(name))).Distinct(StringComparer.Ordinal).ToList();
        return new(true, false, 0, 0, 0, order, names.Select(name => new RunSetupAgent(name, given.GetValueOrDefault(name) ?? [])).ToList());
    }
}

/// <summary>Reads the strip's two states out of the workspace. Every rule here is one the engine already applies at dispatch.</summary>
public static class RunSetupReading
{
    /// <summary>The engine writes one of these per skill per dispatch; the strip reads them back as the run's own record.</summary>
    public const string SuppliedPrefix = "Skill supplied: ";

    /// <summary>
    /// Whether this agent can be given this skill: the per-agent pin in Settings, and the provider the skill declares.
    /// A skill not pinned to anyone goes to every compatible agent. This mirrors <c>RequestEngine.SkillWithheldReason</c>.
    /// </summary>
    public static bool CanRead(InstalledSkill skill, TeamMember member, IReadOnlyDictionary<string, IReadOnlySet<string>> pins)
    {
        if (pins.TryGetValue(skill.Id, out var pinned) && pinned.Count > 0 && !pinned.Contains(member.Id)) return false;
        if (!SkillManager.ProviderCompatible(skill.Manifest, member.Adapter)) return false;
        if (skill.PermissionChoices.Values.Any(choice => choice == PermissionChoice.Deny)) return false;
        return true;
    }

    /// <summary>The strip before a request, read from the workspace.</summary>
    public static RunSetupSnapshot Before(Workspace workspace, string draft)
    {
        var members = workspace.Members().DistinctBy(member => member.Id).ToArray();
        var installed = workspace.Core.Skills.Installed();
        var pins = SkillProfiles.AgentsBySkill(workspace.Settings.AgentSkills);
        var active = workspace.EffectiveSkills(draft)
            .Where(skill => skill.DisabledReason.Length == 0)
            .Select(skill => new RunSetupSkill(skill.Id, skill.Manifest.Name))
            .ToList();
        var installedById = installed.ToDictionary(skill => skill.Id, StringComparer.OrdinalIgnoreCase);
        var agents = members.Select(member => (member.Name, CanRead: (Func<RunSetupSkill, bool>)(skill =>
                installedById.TryGetValue(skill.Id, out var found) && CanRead(found, member, pins)))).ToList();
        var installedStates = new[]
        {
            AgentReadiness.InstalledReady, AgentReadiness.InstalledAuthRequired, AgentReadiness.InstalledBroken,
            AgentReadiness.Checking, AgentReadiness.SignInNotChecked, AgentReadiness.InstalledUnverified,
        };
        var programs = members.Count(member => installedStates.Contains(workspace.Readiness(member.Id)));
        var ready = members.Any(member => workspace.Readiness(member.Id) == AgentReadiness.InstalledReady);
        var tools = workspace.Core.ToolServers().Count(server => server.Enabled);
        return RunSetupSnapshot.Before(active, agents, programs, tools, installed.Count, ready);
    }

    /// <summary>The strip during a run, or null when no run is live.</summary>
    public static RunSetupSnapshot? During(Workspace workspace)
    {
        if (workspace.Session is not { } session) return null;
        if (!SessionStatusText.IsActive(session.Status)) return null;
        var installed = workspace.Core.Skills.Installed()
            .Select(skill => new RunSetupSkill(skill.Id, skill.Manifest.Name)).ToList();
        var names = workspace.Members().DistinctBy(member => member.Id).Select(member => member.Name).ToList();
        return RunSetupSnapshot.During(session, names, installed, workspace.RunSkillsOff);
    }
}

/// <summary>
/// The skills strip on Home: what is installed and what the request will use before a run, and what the run was actually
/// given while it runs. The page decides when it shows; this control only draws the snapshot it is handed.
/// </summary>
public sealed class RunSetupStrip : Border
{
    private readonly StackPanel _column = Kit.Column(4);

    public RunSetupStrip()
    {
        Name = "RunSetupStrip";
        Classes.Add("card");
        Padding = new Thickness(12, 10, 12, 10);
        HorizontalAlignment = HorizontalAlignment.Left;
        Child = _column;
        IsVisible = false;
        AutomationProperties.SetName(this, "Skills and setup");
    }

    /// <summary>What is drawn now, or null when the strip is hidden.</summary>
    public RunSetupSnapshot? Snapshot { get; private set; }

    /// <summary>Draws one snapshot. <paramref name="switchOff"/> is null before a run: a run has not chosen its skills yet.</summary>
    public void Show(RunSetupSnapshot snapshot, Action<string>? switchOff = null)
    {
        Snapshot = snapshot;
        _column.Children.Clear();
        _column.Spacing = snapshot.Running ? 6 : 4;
        if (snapshot.Running)
        {
            _column.Children.Add(ActiveRow(snapshot, switchOff));
            _column.Children.Add(AgentRow(snapshot, switchOff));
        }
        else
        {
            _column.Children.Add(ReadinessRow(snapshot));
            _column.Children.Add(PlanRow(snapshot));
            _column.Children.Add(ActiveRow(snapshot, null));
            foreach (var line in snapshot.AgentLines) _column.Children.Add(Kit.Text(line, "caption"));
            _column.Children.Add(Kit.Text(RunSetupSnapshot.Footer, "caption"));
        }
        IsVisible = true;
    }

    public void Hide()
    {
        Snapshot = null;
        _column.Children.Clear();
        IsVisible = false;
    }

    private static Control ReadinessRow(RunSetupSnapshot snapshot) => Kit.Row(6,
        snapshot.Ready ? Kit.Badge(RunSetupSnapshot.ReadinessLabel, Tone.Success) : Kit.Badge(RunSetupSnapshot.NotReadyLabel, Tone.Warning),
        Kit.Text(snapshot.CountsLine, "caption"));

    private static Control PlanRow(RunSetupSnapshot snapshot) => Kit.Row(8,
        Kit.Text("Plan", "caption"), Kit.Text(RunSetupSnapshot.PlanNone, "small"));

    private static Control ActiveRow(RunSetupSnapshot snapshot, Action<string>? switchOff)
    {
        var row = Kit.Row(6, Kit.Text(snapshot.ActiveLine, "small"));
        foreach (var skill in snapshot.ActiveSkills)
        {
            // Before a run the chip is a label: switching a skill on lives in the composer's Skills picker, never here.
            if (switchOff is null || skill.Id.Length == 0)
            {
                var label = Kit.Text(skill.Name, "caption");
                var pill = new Border { Child = label, VerticalAlignment = VerticalAlignment.Center };
                pill.Classes.Add("pill");
                row.Children.Add(pill);
                continue;
            }
            var captured = skill.Id;
            var button = Kit.Button(skill.Name, () => switchOff(captured), "inline",
                tooltip: "Switch " + skill.Name + " off for this run");
            button.Content = Kit.Text(skill.Name, "caption");
            row.Children.Add(button);
        }
        return row;
    }

    /// <summary>The agents in one row while a run is live. Pressing an agent's skill name switches that skill off for the run.</summary>
    private static Control AgentRow(RunSetupSnapshot snapshot, Action<string>? switchOff)
    {
        var row = new WrapPanel { Orientation = Orientation.Horizontal };
        foreach (var agent in snapshot.Agents)
        {
            var line = Kit.Row(4, Kit.Text(agent.Name, "caption"), Kit.Text("·", "caption"));
            if (agent.Skills.Count == 0) line.Children.Add(Kit.Text(RunSetupSnapshot.NoSkill, "caption"));
            else
                foreach (var skill in agent.Skills)
                {
                    if (switchOff is null || skill.Id.Length == 0) { line.Children.Add(Kit.Text(skill.Name, "caption")); continue; }
                    var captured = skill.Id;
                    var button = Kit.Button(skill.Name, () => switchOff(captured), "inline",
                        tooltip: "Switch " + skill.Name + " off for this run");
                    button.Content = Kit.Text(skill.Name, "caption");
                    AutomationProperties.SetName(button, "Switch off " + skill.Name + " for this run");
                    line.Children.Add(button);
                }
            line.Margin = new Thickness(0, 0, 14, 0);
            row.Children.Add(line);
        }
        return row;
    }
}
