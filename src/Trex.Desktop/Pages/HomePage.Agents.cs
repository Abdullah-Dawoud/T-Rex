using Trex.Core.Agents;
using Trex.Core.Sessions;
using Trex.Core.Orchestration;
using Trex.Desktop.Ui;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Trex.Core.Settings;

namespace Trex.Desktop.Pages;

public sealed partial class HomePage
{
    /// <summary>Gold used for the Leader star; amber outline for the Backup Leader. Readable on light and dark surfaces.</summary>
    internal static readonly IBrush LeaderGold = new SolidColorBrush(Color.Parse("#F5B301"));
    internal static readonly IBrush BackupAmber = new SolidColorBrush(Color.Parse("#D99A2B"));

    private AgentOrbStrip? _agents;

    /// <summary>The agents' circles and the refresh control, at the end of the status row.</summary>
    private Control AgentsHeader()
    {
        _agents = new AgentOrbStrip(Window, Workspace, new AgentOrbOptions
        {
            UseText = "In this chat",
            UseTip = "Use this agent in this chat. The choice belongs to this chat only; other chats keep their own agents.",
            UseName = item => "Use " + item.Name + " in this chat",
            OffText = "Off in this chat",
            IsUsed = id => Workspace.UsesAgentInChat(id),
            Use = (id, on) => Workspace.SetChatAgent(id, on, Workspace.Members().Select(member => member.Id).Distinct(StringComparer.OrdinalIgnoreCase).ToArray()),
            Role = item => RoleBox(item.Id, item.Name),
            Mark = item => IsLeader(item) ? AgentOrbStrip.Glyph(Icons.Star, LeaderGold, filled: true) : null,
            CardBorder = item => IsLeader(item) ? LeaderGold : null,
            Settings = item => WorkSettings(item.Id, item.Name),
            ModelTip = "Click to choose the model and how hard it thinks.",
            ChooseModel = async item =>
            {
                if (Workspace.Core.Registry.Get(item.AgentId) is { } adapter) await ModelPicker.ShowAsync(Window, Workspace, [adapter], Workspace.Project);
                return item.Id;
            },
            ModelAgents = () => Workspace.Members().Select(member => member.Id),
            Redraw = RefreshAgentRoster,
            RedrawSoon = RefreshAgentRosterSoon,
        }) { Margin = new Thickness(Kit.Space5, 4, Kit.Space4, 4) };
        return _agents;
    }

    private bool IsLeader(AgentOrbItem item) => OrchestrationRoles.RoleOf(Workspace.Settings, item.Id) == AgentRole.Leader;

    /// <summary>Complete model label (family and version) for an agent card. The provider model ID stays unchanged.</summary>
    internal string CardModelLabel(TeamMember member) =>
        AgentOrbStrip.ModelLabel(Workspace.Core, member.Id, member.Model, member.Provider?.Id ?? "", member.Effort);

    private bool _rosterPending;

    /// <summary>Coalesces bursts of agent, scan, settings and session events into one roster update per frame or so.</summary>
    private void RefreshAgentRosterSoon()
    {
        if (_rosterPending) return;
        _rosterPending = true;
        Avalonia.Threading.DispatcherTimer.RunOnce(() => { _rosterPending = false; RefreshAgentRoster(); }, TimeSpan.FromMilliseconds(120));
    }

    private void RefreshAgentRoster()
    {
        using var perfTiming = PerfDiagnostics.Time("home.roster");
        PerfDiagnostics.Mark("home.roster");
        var members = Workspace.Members().DistinctBy(member => member.Id).ToArray();
        var canWork = Workspace.IsRunning && Workspace.Session?.Status == SessionStatus.Running
            && Workspace.PendingApprovals.Count == 0 && Workspace.Question is null;
        var items = members.Select(member =>
        {
            var live = Workspace.AgentStates.GetValueOrDefault(member.Id);
            var active = canWork && live?.State is AgentWorkState.Planning or AgentWorkState.Working or AgentWorkState.Answering or AgentWorkState.Reviewing;
            var look = AgentStatusDot.Map(Workspace.Readiness(member.Id), live?.State, active,
                Workspace.PendingApprovals.Any(approval => approval.Request.Agents.Contains(member.Name)),
                Workspace.ModelRouteProblemCached(member, Workspace.Project?.Path, RefreshAgentRosterSoon), Workspace.ExecutionEvidence(member), live?.Text ?? "");
            return new AgentOrbItem(member.Id, member.Id, member.Adapter.Name, member.Provider?.Name ?? member.Adapter.Provider, look, CardModelLabel(member),
                SummaryFor(member.Id), Workspace.Readiness(member.Id) == AgentReadiness.InstalledAuthRequired);
        }).ToArray();
        var settings = Workspace.Settings;
        _agents?.Show(items, $"{settings.Leader}|{settings.BackupAgent}|{settings.BackupEnabled}|{settings.BackupWorker}|{settings.BackupWorkerEnabled}"
            + "|chat:" + (Workspace.ChatAgents is null ? "*" : string.Join(",", Workspace.ChatAgents.Order())) + "|run:" + Workspace.IsRunning);
    }

    /// <summary>Up to two letters for an agent's circle: "Claude Code" reads CC, "Codex" reads Co.</summary>
    internal static string Initials(string name)
    {
        var words = name.Split([' ', '-', '_'], StringSplitOptions.RemoveEmptyEntries);
        if (words.Length >= 2) return (char.ToUpperInvariant(words[0][0]).ToString() + char.ToUpperInvariant(words[1][0])).Trim();
        if (words.Length == 1) return words[0].Length >= 2 ? char.ToUpperInvariant(words[0][0]) + words[0][1..2].ToLowerInvariant() : words[0].ToUpperInvariant();
        return "?";
    }

    /// <summary>Display names used everywhere for the four roles.</summary>
    internal static string RoleLabel(AgentRole role) => role switch
    {
        AgentRole.Leader => "Primary Leader",
        AgentRole.BackupLeader => "Backup Leader",
        AgentRole.BackupWorker => "Backup Worker",
        _ => "Normal Worker",
    };

    private Control RoleIcon(AgentRole role, bool enabled = true) => role switch
    {
        AgentRole.Leader => AgentOrbStrip.Glyph(Icons.Star, LeaderGold, filled: true),
        AgentRole.BackupLeader => AgentOrbStrip.Glyph(Icons.Shield, enabled ? BackupAmber : Brushes.Gray, filled: false, text: "L"),
        AgentRole.BackupWorker => AgentOrbStrip.Glyph(Icons.Shield, enabled ? BackupAmber : Brushes.Gray, filled: false, text: "W"),
        _ => Kit.Icon(Icons.Star, 14, "Text3Brush"),
    };

    /// <summary>
    /// The card's role: gold star for the Primary Leader, amber shield "L" for the Backup Leader, amber shield "W" for the Backup
    /// Worker, hollow star for a Normal Worker.
    /// </summary>
    private AgentOrbRoleBox RoleBox(string id, string name)
    {
        var settings = Workspace.Settings;
        var role = OrchestrationRoles.RoleOf(settings, id);
        var enabled = role switch { AgentRole.BackupLeader => settings.BackupEnabled, AgentRole.BackupWorker => settings.BackupWorkerEnabled, _ => true };
        var tip = role switch
        {
            AgentRole.Leader => $"{name} is the Primary Leader. It plans, assigns and reviews the work.",
            AgentRole.BackupLeader => enabled
                ? $"{name} is the Backup Leader. It works as a normal worker and becomes Leader only if the Primary Leader fails."
                : $"{name} is set as Backup Leader, but promotion is turned off in AI Team settings. It works as a normal worker.",
            AgentRole.BackupWorker => enabled
                ? $"{name} is the Backup Worker. It waits in reserve and replaces a failed worker on a compatible task. It never becomes Leader."
                : $"{name} is set as Backup Worker, but replacement is turned off in AI Team settings. It works as a normal worker.",
            _ => $"{name} is a Normal Worker. Click to choose its role.",
        };

        void Apply(AgentRole next)
        {
            if (next == AgentRole.Leader) OrchestrationRoles.SetLeader(settings, id);
            else if (next == AgentRole.Member) OrchestrationRoles.SetRole(settings, id, AgentRole.Member);
            else if (!OrchestrationRoles.SetRole(settings, id, next) || OrchestrationRoles.RoleOf(settings, id) != next)
            { Window.Toast("Role not changed", "The Primary Leader cannot also hold a backup role.", ToastKind.Info); return; }
            Workspace.SaveSettings();
            _agents?.Invalidate();
            Avalonia.Threading.Dispatcher.UIThread.Post(RefreshAgentRoster);
        }

        AgentOrbRole Choice(AgentRole value, string detail) => new(value.ToString(), RoleLabel(value), detail, () => RoleIcon(value));
        string Holder(string holder) => holder.Length == 0 || holder.Equals(id, StringComparison.OrdinalIgnoreCase) ? ""
            : $" Replaces {Workspace.Core.Registry.Get(holder)?.Name ?? holder} in this role.";
        var leaderId = settings.Leader.Equals("auto", StringComparison.OrdinalIgnoreCase) ? "" : settings.Leader;
        return new AgentOrbRoleBox(name + " role", "Role for " + name + ": " + RoleLabel(role), role.ToString(), RoleIcon(role, enabled), tip,
        [
            Choice(AgentRole.Leader, "Plans, assigns and reviews. One per team." + Holder(leaderId)),
            Choice(AgentRole.BackupLeader, "Works as a normal worker. Promoted to Leader only if the Primary Leader fails, then continues from the saved progress." + Holder(settings.BackupAgent)),
            Choice(AgentRole.BackupWorker, "Waits in reserve. Replaces a failed worker on a compatible task, in priority order (first added is tried first). Several agents can be Backup Workers. Never becomes Leader."),
            Choice(AgentRole.Member, "Receives tasks by confidence, consumption and ability. They never activate a backup role."),
        ], key => Apply(Enum.Parse<AgentRole>(key)))
        {
            Foot = settings.BackupEnabled && settings.BackupWorkerEnabled ? null
                : Kit.Text((!settings.BackupEnabled ? "Backup Leader promotion is off. " : "") + (!settings.BackupWorkerEnabled ? "Backup Worker replacement is off. " : "")
                    + "Change this in AI Team > Advanced.", "caption", "WarningBrush"),
        };
    }

    /// <summary>
    /// The one sub-agent template shared by every provider: an on/off toggle and a type/model dropdown, each shown only when the agent
    /// has a documented switch for it. An agent without sub-agent support gets a single "Not available" line.
    /// </summary>
    private Control SubagentSection(IAgentAdapter adapter, AgentOptions options)
    {
        var support = adapter.Subagents;
        var column = Kit.Column(6, Kit.Text("Sub-agents", "small"));
        if (!support.Native)
        {
            column.Children.Add(Kit.Text("Not available", "caption", "Text2Brush"));
            return column;
        }
        if (support.CanDisable)
        {
            var toggle = Kit.Toggle("Sub-agents", options.SubagentsEnabled, on => { options.SubagentsEnabled = on; Workspace.SaveSettings(); RefreshAgentRosterSoon(); });
            AutomationProperties.SetName(toggle, "Sub-agents for " + adapter.Name);
            column.Children.Add(toggle);
        }
        if (support.CanChooseModel)
        {
            var models = Workspace.Core.Models.Cached(adapter.Id)?.Models ?? [];
            var choices = new List<(string, string)> { ("", "Agent default") };
            choices.AddRange(models.Select(model => (model.Id, ModelLabels.Complete(model))));
            if (options.SubagentModel.Length > 0 && choices.All(choice => choice.Item1 != options.SubagentModel)) choices.Add((options.SubagentModel, options.SubagentModel));
            var combo = Kit.Combo(choices, options.SubagentModel, value => { options.SubagentModel = value; Workspace.SaveSettings(); }, 240);
            AutomationProperties.SetName(combo, "Sub-agent type for " + adapter.Name);
            column.Children.Add(combo);
        }
        return column;
    }

    /// <summary>Confidence, consumption and sub-agent controls, for the card's settings icon.</summary>
    private (string Tip, Control Panel) WorkSettings(string id, string name)
    {
        var settings = Workspace.Settings;
        var options = settings.AgentOptions.TryGetValue(id, out var existing) ? existing : settings.AgentOptions[id] = new AgentOptions();
        var isBackup = OrchestrationRoles.IsBackupWorker(settings, id);
        Control Slide(string label, string tip, int minimum, int value, Action<int> changed, int step = 5)
        {
            var text = Kit.Text($"{label}: {value}%", "small");
            var slider = new Slider { Minimum = minimum, Maximum = 100, Value = value, TickFrequency = step, IsSnapToTickEnabled = true, Width = 240 };
            slider.ValueChanged += (_, e) => { var next = (int)Math.Round(e.NewValue / step) * step; text.Text = $"{label}: {next}%"; changed(next); };
            ToolTip.SetTip(slider, tip);
            AutomationProperties.SetName(slider, label + " for " + name);
            return Kit.Column(2, text, slider);
        }
        var panel = Kit.Column(10, Kit.Text(name + " work settings", "body"));
        if (isBackup)
            panel.Children.Add(Kit.Text("This agent is the Backup Worker. Confidence and consumption never give it tasks; it only replaces failed workers.", "caption", "WarningBrush"));
        // Confidence and consumption: 10 to 100 in steps of 10. A project value, when set, wins over the global one.
        var project = Workspace.Project;
        var resolved = RoutingResolver.Resolve(settings, project, id);
        var projectOverride = project?.AgentRouting.GetValueOrDefault(id);
        void SaveRouting(Action<AgentRoutingOverride?> project_, Action global)
        {
            if (project is not null && projectOverride is not null) { project_(projectOverride); Workspace.Core.SettingsStore.SaveProject(project); }
            else { global(); Workspace.SaveSettings(); }
        }
        panel.Children.Add(Slide("Confidence", "Above 70: hard and complex tasks. 50 to 70: moderately complex. 25 to 50: routine and simple. Below 25: very simple, repetitive, parallel filler.",
            RoutingScale.Minimum, resolved.Confidence, value => SaveRouting(local => local!.Confidence = value, () => options.Confidence = value), RoutingScale.Step));
        panel.Children.Add(Slide("Consumption", "The share of this agent's quota T-Rex may spend. When the provider reports it used up, the agent gets no more tasks and the router moves on.",
            RoutingScale.Minimum, resolved.Consumption, value => SaveRouting(local => local!.Consumption = value, () => options.Consumption = value), RoutingScale.Step));
        panel.Children.Add(Kit.Text(resolved.Explain, "caption", "Text3Brush"));
        if (project is not null)
        {
            var scope = new CheckBox { Content = "Use different values for this project", IsChecked = projectOverride is not null };
            scope.IsCheckedChanged += (_, _) =>
            {
                if (scope.IsChecked == true) project.AgentRouting[id] = new AgentRoutingOverride { Confidence = resolved.Confidence, Consumption = resolved.Consumption };
                else project.AgentRouting.Remove(id);
                Workspace.Core.SettingsStore.SaveProject(project);
            };
            panel.Children.Add(scope);
        }
        // Measured beside the user's number; it never replaces it.
        var counters = Workspace.Core.Ledger.Counters(id);
        var quota = Workspace.Core.Ledger.QuotaUsedPercent(id);
        panel.Children.Add(Kit.Text(AgentUsageText.Tasks(counters, quota), "caption", "Text3Brush"));
        // Cost is a separate fact from work, so it gets its own line rather than sitting in the task block.
        if (AgentUsageText.Tokens(counters.Calls, counters.TokensUsed) is { Length: > 0 } tokensText)
            panel.Children.Add(Kit.Text(tokensText, "caption", "Text3Brush"));
        if (Workspace.Core.Registry.Get(id) is { } adapter) panel.Children.Add(SubagentSection(adapter, options));
        return ($"Confidence {resolved.Confidence}% · consumption {resolved.Consumption}%", panel);
    }
}
