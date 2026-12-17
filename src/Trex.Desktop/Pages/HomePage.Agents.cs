using Trex.Core.Agents;
using Trex.Core.Sessions;
using Trex.Core.Orchestration;
using Trex.Desktop.Ui;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Shapes;
using Avalonia.Layout;
using Avalonia.LogicalTree;
using Avalonia.Media;
using Trex.Core.Settings;

namespace Trex.Desktop.Pages;

public sealed partial class HomePage
{
    /// <summary>Gold used for the Leader star; amber outline for the Backup Leader. Readable on light and dark surfaces.</summary>
    internal static readonly IBrush LeaderGold = new SolidColorBrush(Color.Parse("#F5B301"));
    internal static readonly IBrush BackupAmber = new SolidColorBrush(Color.Parse("#D99A2B"));

    private readonly Button _refreshModels = new();
    private bool _refreshingModels;

    private Control AgentsHeader()
    {
        _refreshModels.Classes.Add("inline");
        _refreshModels.Content = Kit.Icon(Icons.Refresh, 14);
        ToolTip.SetTip(_refreshModels, "Refresh models");
        AutomationProperties.SetName(_refreshModels, "Refresh models");
        _refreshModels.Click += (_, _) => _ = RefreshAllModelsAsync();
        var title = Kit.Text("Agents", "caption", "Text2Brush");
        title.VerticalAlignment = VerticalAlignment.Center;
        // One row: the label, the refresh control and the agents' circles beside them.
        _agentRoster.Margin = new Thickness(10, 0, 0, 0);
        _agentRoster.VerticalAlignment = VerticalAlignment.Center;
        var row = Kit.Row(4, title, _refreshModels, _agentRoster);
        row.Margin = new Thickness(Kit.Space5, 6, 0, 8);
        return row;
    }

    /// <summary>Refreshes model discovery for every agent on the team, then redraws the cards.</summary>
    internal async Task RefreshAllModelsAsync()
    {
        if (_refreshingModels) return;
        _refreshingModels = true;
        _refreshModels.IsEnabled = false;
        ToolTip.SetTip(_refreshModels, "Refreshing models...");
        try
        {
            var ids = Workspace.Members().Select(member => member.Id).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
            var results = await Task.WhenAll(ids.Select(id => Workspace.RefreshModelsAsync(id)));
            var failed = ids.Zip(results).Where(pair => pair.Second is null or { Status: not (ModelDiscoveryStatus.Ok or ModelDiscoveryStatus.Empty) }).ToArray();
            if (failed.Length > 0)
                Window.Toast("Some model lists did not refresh", string.Join("\n", failed.Select(pair =>
                    $"{Workspace.Core.Registry.Get(pair.First)?.Name ?? pair.First}: {pair.Second?.Message ?? "no answer"}")), ToastKind.Info);
        }
        finally
        {
            _refreshingModels = false;
            _refreshModels.IsEnabled = true;
            ToolTip.SetTip(_refreshModels, "Refresh models");
            _rosterSignature = "";
            RefreshAgentRoster();
        }
    }

    /// <summary>Complete model label (family and version) for an agent card. The provider model ID stays unchanged.</summary>
    internal string CardModelLabel(TeamMember member)
    {
        var catalog = Workspace.Core.Models.Cached(member.Id, member.Provider?.Id ?? "")?.Models ?? Workspace.Core.Models.Cached(member.Id)?.Models ?? [];
        var model = member.Model is { Length: > 0 } id ? catalog.FirstOrDefault(item => item.Id == id) : null;
        var label = model is not null ? ModelLabels.Complete(model) : member.Model is { Length: > 0 } raw ? ModelLabels.FromId(raw) ?? raw : "Auto model";
        var effort = member.Effort ?? model?.DefaultEffort;
        if (effort is { Length: > 0 }) label += " · " + ModelPicker.EffortText(effort);
        return label;
    }

    private bool _rosterPending;
    private string _cardSignature = "";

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
        var states = members.Select(member =>
        {
            var live = Workspace.AgentStates.GetValueOrDefault(member.Id);
            var active = canWork && live?.State is AgentWorkState.Planning or AgentWorkState.Working or AgentWorkState.Answering or AgentWorkState.Reviewing;
            var look = AgentStatusDot.Map(Workspace.Readiness(member.Id), live?.State, active,
                Workspace.PendingApprovals.Any(approval => approval.Request.Agents.Contains(member.Name)),
                Workspace.ModelRouteProblemCached(member, Workspace.Project?.Path, RefreshAgentRosterSoon), Workspace.ExecutionEvidence(member), live?.Text ?? "");
            var usage = SummaryFor(member.Id);
            return (Member: member, Look: look, Label: CardModelLabel(member), Usage: usage,
                SignIn: Workspace.Readiness(member.Id) == AgentReadiness.InstalledAuthRequired);
        }).ToArray();
        var settings = Workspace.Settings;
        var signature = string.Join("\n", states.Select(item => $"{item.Member.Id}|{item.Label}|{item.Look}|{item.SignIn}|{item.Usage.Evidence}|{item.Usage.UsedFraction}|{item.Usage.WeeklyTokens}"))
            + $"|{settings.Leader}|{settings.BackupAgent}|{settings.BackupEnabled}|{settings.BackupWorker}|{settings.BackupWorkerEnabled}"
            + "|chat:" + (Workspace.ChatAgents is null ? "*" : string.Join(",", Workspace.ChatAgents.Order())) + "|run:" + Workspace.IsRunning;
        if (signature == _rosterSignature && _agentRoster.Children.Count > 0) return;
        // An open card stays open: rebuilding the row would destroy the circle it hangs from. Its content is redrawn in place
        // (unless one of its own menus is open) and the row is rebuilt when the card closes.
        if (_agentRoster.Children.OfType<Button>().FirstOrDefault(button => button.Flyout is { IsOpen: true }) is { Flyout: Flyout card, Tag: string openId }
            && states.FirstOrDefault(item => item.Member.Id == openId) is { Member: not null } open)
        {
            if (signature != _cardSignature && !(card.Content as Control)!.GetLogicalDescendants().OfType<Button>().Any(button => button.Flyout is { IsOpen: true }))
            {
                _cardSignature = signature;
                card.Content = AgentCard(open.Member, open.Look, open.Label, open.Usage, open.SignIn);
            }
            return;
        }
        _rosterSignature = signature;
        _agentRoster.Children.Clear();
        foreach (var (member, look, label, usage, signIn) in states)
            _agentRoster.Children.Add(AgentOrb(member, look, label, usage, signIn));
        // An empty roster is not a row. With no agent there is nothing to list and nothing to refresh, and the heading over an
        // empty line read as a hole between the run and the request. The row appears the moment an agent does.
        _agentRoster.IsVisible = states.Length > 0;
        if (_agentsHeader is not null) _agentsHeader.IsVisible = states.Length > 0;
        foreach (var member in members)
            if (Workspace.Core.Registry.Get(member.Id) is IAccountUsageSource) MaybeRefreshUsage(member.Id);
    }

    /// <summary>
    /// One agent as a small circle in a row: its initials, a ring in its status colour, gold for the Leader, and a dimmed
    /// face when the agent is off for this chat. A click opens the agent's full card beside the circle, so the row stays
    /// small and every control the card had is still one click away.
    /// </summary>
    internal Control AgentOrb(TeamMember member, AgentStatusDot.Look look, string label, AgentUsageSummary usage, bool signIn)
    {
        const double size = 34;
        var role = OrchestrationRoles.RoleOf(Workspace.Settings, member.Id);
        var inChat = Workspace.UsesAgentInChat(member.Id);
        var face = new Border
        {
            Width = size, Height = size, CornerRadius = new CornerRadius(size / 2), BorderThickness = new Thickness(2),
            Child = new TextBlock
            {
                Text = Initials(member.Adapter.Name), FontSize = 12, FontWeight = FontWeight.SemiBold,
                HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
            },
        };
        face.Res(Border.BackgroundProperty, "SurfaceBrush");
        face.Res(Border.BorderBrushProperty, look.BrushKey);
        ((TextBlock)face.Child).Res(TextBlock.ForegroundProperty, "TextBrush");
        // The status dot keeps its name, so automation that asks an agent's state still finds it.
        var dot = new Ellipse { Width = 9, Height = 9, StrokeThickness = 2, Name = "StatusDot", HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Bottom };
        dot.Res(Shape.FillProperty, look.BrushKey);
        dot.Res(Shape.StrokeProperty, "AppBgBrush");
        var stack = new Grid { Width = size, Height = size };
        stack.Children.Add(face);
        stack.Children.Add(dot);
        if (role == AgentRole.Leader)
        {
            var star = RoleGlyph(Icons.Star, LeaderGold, filled: true);
            star.HorizontalAlignment = HorizontalAlignment.Right; star.VerticalAlignment = VerticalAlignment.Top;
            star.Margin = new Thickness(0, -4, -4, 0);
            stack.Children.Add(star);
        }
        var orb = new Button { Content = stack, Padding = new Thickness(0), Margin = new Thickness(0, 0, 10, 0), Background = Brushes.Transparent, BorderThickness = new Thickness(0), CornerRadius = new CornerRadius(size / 2) };
        orb.Classes.Add("agent-orb");
        orb.Opacity = inChat ? 1 : 0.45;
        ToolTip.SetTip(orb, member.Adapter.Name + " · " + label + "\n" + look.Tooltip + (inChat ? "" : "\nOff in this chat"));
        AutomationProperties.SetName(orb, member.Adapter.Name + " agent");
        AutomationProperties.SetHelpText(orb, look.State.ToString());
        // The card opens beside the circle, to its right. The roster redraws the circles whenever an agent's state
        // changes, so the card built here is the one for the state on screen.
        var flyout = new Flyout { Placement = PlacementMode.RightEdgeAlignedTop, ShowMode = FlyoutShowMode.Standard,
            Content = AgentCard(member, look, label, usage, signIn) };
        flyout.Closed += (_, _) => RefreshAgentRosterSoon();
        orb.Tag = member.Id;
        orb.Flyout = flyout;
        return orb;
    }

    /// <summary>The picker covers the card, so the card is reopened when the picker closes.</summary>
    private async Task ChooseModelAsync(TeamMember member)
    {
        await ModelPicker.ShowAsync(Window, Workspace, [member.Adapter], Workspace.Project);
        RefreshAgentRoster();
        if (_agentRoster.Children.OfType<Button>().FirstOrDefault(button => member.Id.Equals(button.Tag as string, StringComparison.Ordinal)) is { } orb)
            orb.Flyout?.ShowAt(orb);
    }

    /// <summary>Up to two letters for an agent's circle: "Claude Code" reads CC, "Codex" reads Co.</summary>
    internal static string Initials(string name)
    {
        var words = name.Split([' ', '-', '_'], StringSplitOptions.RemoveEmptyEntries);
        if (words.Length >= 2) return (char.ToUpperInvariant(words[0][0]).ToString() + char.ToUpperInvariant(words[1][0])).Trim();
        if (words.Length == 1) return words[0].Length >= 2 ? char.ToUpperInvariant(words[0][0]) + words[0][1..2].ToLowerInvariant() : words[0].ToUpperInvariant();
        return "?";
    }

    internal Control AgentCard(TeamMember member, AgentStatusDot.Look look, string label, AgentUsageSummary usage, bool signIn)
    {
        var dot = new Ellipse { Width = 8, Height = 8, VerticalAlignment = VerticalAlignment.Center };
        dot.Res(Shape.FillProperty, look.BrushKey);
        // The dot is tiny; a transparent host gives the tooltip a usable hover target.
        var dotHost = new Border { Child = dot, Padding = new Thickness(4), Background = Brushes.Transparent, VerticalAlignment = VerticalAlignment.Center, Name = "StatusDot" };
        ToolTip.SetTip(dotHost, look.Tooltip);
        AutomationProperties.SetName(dotHost, member.Adapter.Name + " status: " + look.Tooltip);
        AutomationProperties.SetHelpText(dotHost, look.State.ToString());

        var name = Kit.Text(member.Adapter.Name, "small");
        name.FontWeight = FontWeight.SemiBold;
        name.VerticalAlignment = VerticalAlignment.Center;

        var model = new Button { Content = Kit.Row(4, Kit.Text(label, "caption", "Text2Brush").Trimmed(200), Kit.Icon(Icons.ChevronDown, 11, "Text3Brush")), MaxWidth = 230 };
        model.Classes.Add("inline");
        model.Click += (_, _) => _ = ChooseModelAsync(member);
        ToolTip.SetTip(model, $"Model: {label}\nClick to choose the model and how hard it thinks.");
        AutomationProperties.SetName(model, "Choose model for " + member.Adapter.Name);

        var header = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,Auto,Auto,*,Auto") };
        void Put(Control control, int column) { Grid.SetColumn(control, column); header.Children.Add(control); }
        Put(dotHost, 0);
        Put(name, 1);
        Put(RoleButton(member), 2);
        Put(ChatUseToggle(member), 3);
        Put(UsageRing(member, usage, 24), 4);

        var content = Kit.Column(2, header, Kit.Row(2, model, TuneButton(member)));
        if (signIn && member.Adapter.Setup.CanSignIn && !Workspace.IsRunning)
            content.Children.Add(Kit.Button("Sign in", () => _ = Workspace.StartSignInAsync(member.Id), "link", Icons.Shield));
        var card = new Border { Child = content, Padding = new Thickness(10, 6, 8, 6), CornerRadius = new CornerRadius(8), BorderThickness = new Thickness(1), MinWidth = 200 };
        card.Classes.Add("agent-card");
        card.Res(Border.BackgroundProperty, "SurfaceBrush");
        var role = OrchestrationRoles.RoleOf(Workspace.Settings, member.Id);
        if (role == AgentRole.Leader) card.BorderBrush = LeaderGold;
        else card.Res(Border.BorderBrushProperty, "BorderBrush");
        AutomationProperties.SetName(card, $"{member.Adapter.Name} agent card");
        return card;
    }

    /// <summary>"In this chat": turns the agent on or off for the chat on screen only. Another chat keeps its own choice.</summary>
    private Control ChatUseToggle(TeamMember member)
    {
        var use = new CheckBox { IsChecked = Workspace.UsesAgentInChat(member.Id), Content = Kit.Text("In this chat", "caption", "Text2Brush"), HorizontalAlignment = HorizontalAlignment.Right,
            MinHeight = 24, Margin = new Thickness(6, 0, 4, 0) };
        ToolTip.SetTip(use, "Use this agent in this chat. The choice belongs to this chat only; other chats keep their own agents.");
        AutomationProperties.SetName(use, "Use " + member.Adapter.Name + " in this chat");
        use.IsCheckedChanged += (_, _) =>
        {
            if ((use.IsChecked == true) == Workspace.UsesAgentInChat(member.Id)) return;
            Workspace.SetChatAgent(member.Id, use.IsChecked == true, Workspace.Members().Select(item => item.Id).Distinct(StringComparer.OrdinalIgnoreCase).ToArray());
            if (use.IsChecked != Workspace.UsesAgentInChat(member.Id)) use.IsChecked = Workspace.UsesAgentInChat(member.Id); // a refused change (last agent) snaps back
        };
        return use;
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
        AgentRole.Leader => RoleGlyph(Icons.Star, LeaderGold, filled: true),
        AgentRole.BackupLeader => RoleGlyph(Icons.Shield, enabled ? BackupAmber : Brushes.Gray, filled: false, text: "L"),
        AgentRole.BackupWorker => RoleGlyph(Icons.Shield, enabled ? BackupAmber : Brushes.Gray, filled: false, text: "W"),
        _ => Kit.Icon(Icons.Star, 14, "Text3Brush"),
    };

    /// <summary>
    /// One role control per card: gold star for the Primary Leader, amber shield "L" for the Backup Leader,
    /// amber shield "W" for the Backup Worker, hollow star for a Normal Worker. It opens an explicit choice,
    /// so choosing one role never sets another by accident.
    /// </summary>
    internal Button RoleButton(TeamMember member)
    {
        var settings = Workspace.Settings;
        var role = OrchestrationRoles.RoleOf(settings, member.Id);
        var button = new Button { Name = "RoleButton" };
        button.Classes.Add("inline");
        var enabled = role switch { AgentRole.BackupLeader => settings.BackupEnabled, AgentRole.BackupWorker => settings.BackupWorkerEnabled, _ => true };
        button.Content = RoleIcon(role, enabled);
        var name = member.Adapter.Name;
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
        ToolTip.SetTip(button, tip);
        AutomationProperties.SetName(button, "Role for " + name + ": " + RoleLabel(role));
        AutomationProperties.SetHelpText(button, role.ToString());

        void Apply(AgentRole next)
        {
            if (next == AgentRole.Leader) OrchestrationRoles.SetLeader(settings, member.Id);
            else if (next == AgentRole.Member) OrchestrationRoles.SetRole(settings, member.Id, AgentRole.Member);
            else if (!OrchestrationRoles.SetRole(settings, member.Id, next) || OrchestrationRoles.RoleOf(settings, member.Id) != next)
            { Window.Toast("Role not changed", "The Primary Leader cannot also hold a backup role.", ToastKind.Info); return; }
            Workspace.SaveSettings();
            _rosterSignature = "";
            Avalonia.Threading.Dispatcher.UIThread.Post(RefreshAgentRoster);
        }

        Control Choice(AgentRole value, string detail)
        {
            var radio = new RadioButton { GroupName = "role-" + member.Id, IsChecked = role == value,
                Content = Kit.Column(0, Kit.Row(6, RoleIcon(value), Kit.Text(RoleLabel(value), "small")), Kit.Text(detail, "caption", "Text2Brush")) };
            radio.IsCheckedChanged += (_, _) => { if (radio.IsChecked == true && role != value) { button.Flyout?.Hide(); Apply(value); } };
            AutomationProperties.SetName(radio, RoleLabel(value));
            return radio;
        }
        string Holder(string id) => id.Length == 0 || id.Equals(member.Id, StringComparison.OrdinalIgnoreCase) ? ""
            : $" Replaces {Workspace.Core.Registry.Get(id)?.Name ?? id} in this role.";
        var leaderId = settings.Leader.Equals("auto", StringComparison.OrdinalIgnoreCase) ? "" : settings.Leader;
        var panel = Kit.Column(8,
            Kit.Text(name + " role", "body"),
            Choice(AgentRole.Leader, "Plans, assigns and reviews. One per team." + Holder(leaderId)),
            Choice(AgentRole.BackupLeader, "Works as a normal worker. Promoted to Leader only if the Primary Leader fails, then continues from the saved progress." + Holder(settings.BackupAgent)),
            Choice(AgentRole.BackupWorker, "Waits in reserve. Replaces a failed worker on a compatible task, in priority order (first added is tried first). Several agents can be Backup Workers. Never becomes Leader."),
            Choice(AgentRole.Member, "Receives tasks by confidence, consumption and ability. They never activate a backup role."));
        if (!settings.BackupEnabled || !settings.BackupWorkerEnabled)
            panel.Children.Add(Kit.Text((!settings.BackupEnabled ? "Backup Leader promotion is off. " : "") + (!settings.BackupWorkerEnabled ? "Backup Worker replacement is off. " : "")
                + "Change this in AI Team > Advanced.", "caption", "WarningBrush"));
        panel.Width = 300;
        button.Flyout = new Flyout { Content = panel, Placement = PlacementMode.BottomEdgeAlignedLeft };
        return button;
    }

    private static Control RoleGlyph(string icon, IBrush brush, bool filled, string? text = null)
    {
        var path = new Avalonia.Controls.Shapes.Path { Data = Geometry.Parse(icon), Stroke = brush, StrokeThickness = 1.7, Fill = filled ? brush : Brushes.Transparent, StrokeJoin = PenLineJoin.Round };
        var grid = new Grid { Width = 15, Height = 15 };
        grid.Children.Add(new Viewbox { Child = new Canvas { Width = 24, Height = 24, Children = { path } }, Width = 15, Height = 15 });
        if (text is not null)
        {
            var letter = new TextBlock { Text = text, FontSize = 7.5, FontWeight = FontWeight.Bold, Foreground = brush, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 0, 1) };
            grid.Children.Add(letter);
        }
        return grid;
    }

    /// <summary>
    /// The one sub-agent template shared by every provider: an on/off toggle and a type/model dropdown, each shown only when the agent
    /// has a documented switch for it. An agent without sub-agent support gets a single "Not available" line.
    /// </summary>
    private Control SubagentSection(TeamMember member, AgentOptions options)
    {
        var support = member.Adapter.Subagents;
        var column = Kit.Column(6, Kit.Text("Sub-agents", "small"));
        if (!support.Native)
        {
            column.Children.Add(Kit.Text("Not available", "caption", "Text2Brush"));
            return column;
        }
        if (support.CanDisable)
        {
            var toggle = Kit.Toggle("Sub-agents", options.SubagentsEnabled, on => { options.SubagentsEnabled = on; Workspace.SaveSettings(); RefreshAgentRosterSoon(); });
            AutomationProperties.SetName(toggle, "Sub-agents for " + member.Adapter.Name);
            column.Children.Add(toggle);
        }
        if (support.CanChooseModel)
        {
            var models = Workspace.Core.Models.Cached(member.Id)?.Models ?? [];
            var choices = new List<(string, string)> { ("", "Agent default") };
            choices.AddRange(models.Select(model => (model.Id, ModelLabels.Complete(model))));
            if (options.SubagentModel.Length > 0 && choices.All(choice => choice.Item1 != options.SubagentModel)) choices.Add((options.SubagentModel, options.SubagentModel));
            var combo = Kit.Combo(choices, options.SubagentModel, value => { options.SubagentModel = value; Workspace.SaveSettings(); }, 240);
            AutomationProperties.SetName(combo, "Sub-agent type for " + member.Adapter.Name);
            column.Children.Add(combo);
        }
        return column;
    }

    /// <summary>Confidence, consumption and sub-agent controls in a flyout behind one small icon.</summary>
    private Control TuneButton(TeamMember member)
    {
        var id = member.Id;
        var settings = Workspace.Settings;
        var options = settings.AgentOptions.TryGetValue(id, out var existing) ? existing : settings.AgentOptions[id] = new AgentOptions();
        var isBackup = OrchestrationRoles.IsBackupWorker(settings, id);
        Control Slide(string label, string tip, int minimum, int value, Action<int> changed, int step = 5)
        {
            var text = Kit.Text($"{label}: {value}%", "small");
            var slider = new Slider { Minimum = minimum, Maximum = 100, Value = value, TickFrequency = step, IsSnapToTickEnabled = true, Width = 240 };
            slider.ValueChanged += (_, e) => { var next = (int)Math.Round(e.NewValue / step) * step; text.Text = $"{label}: {next}%"; changed(next); };
            ToolTip.SetTip(slider, tip);
            AutomationProperties.SetName(slider, label + " for " + member.Adapter.Name);
            return Kit.Column(2, text, slider);
        }
        var panel = Kit.Column(10, Kit.Text(member.Adapter.Name + " work settings", "body"));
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
        panel.Children.Add(SubagentSection(member, options));
        panel.Width = 280;
        var tune = new Button { Content = Kit.Icon(Icons.Settings, 13, "Text3Brush"), Name = "TuneButton" };
        tune.Classes.Add("inline");
        ToolTip.SetTip(tune, $"Confidence {resolved.Confidence}% · consumption {resolved.Consumption}%");
        AutomationProperties.SetName(tune, "Work settings for " + member.Adapter.Name);
        tune.Flyout = new Flyout { Content = panel, Placement = PlacementMode.BottomEdgeAlignedLeft };
        return tune;
    }
}
