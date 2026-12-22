using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.LogicalTree;
using Avalonia.Media;
using Avalonia.Threading;
using Trex.Core.Agents;
using Trex.Core.Orchestration;
using Trex.Core.Spino;
using Trex.Desktop.Spino;
using Trex.Desktop.Ui;

namespace Trex.Desktop.Pages;

/// <summary>
/// T-Rex's own row of agent circles and the card behind each one, on the Spino side: the same control, with what is different here. One
/// model answers at a time, so ticking an agent takes the tick off the others, and instead of the team's roles an agent can be Spino's
/// backup, which answers when the chosen model can't.
/// </summary>
public sealed partial class SpinoPage
{
    private AgentOrbStrip? _agents;
    private bool _agentsPending;
    /// <summary>The model Spino last used from each agent, so ticking it again brings that one back.</summary>
    private readonly Dictionary<string, string> _lastModels = new(StringComparer.OrdinalIgnoreCase);

    private AgentOrbStrip BuildAgentsRow()
    {
        _agents = new AgentOrbStrip(Window, Workspace, new AgentOrbOptions
        {
            UseText = "Use in Spino",
            UseTip = "Spino answers with this one. One model works in Spino at a time, so this takes the tick off the others.",
            UseName = item => "Use " + item.Name + " in Spino",
            OffText = "Not used in Spino",
            IsUsed = id => id == UsedSource,
            Use = UseSource,
            Role = BackupBox,
            Mark = item => item.Id == BackupSource ? AgentOrbStrip.Glyph(Icons.Shield, HomePage.BackupAmber, filled: true) : null,
            Settings = item => (item.Name + " in Spino: speed and settings", SpinoSettingsPanel(item)),
            ModelTip = "Click to choose the model Spino answers with.",
            ChooseModel = async item =>
            {
                await ShowModelPickerAsync(item.Id);
                return UsedSource.Length > 0 ? UsedSource : item.Id;
            },
            MoreUsage = item => item.AgentId.Length == 0 ? TokensUsed(item.Id) : [],
            ModelAgents = () => _agentItems.Select(item => item.AgentId).Where(id => id.Length > 0),
            Redraw = RefreshAgentCircles,
            RedrawSoon = RefreshAgentCirclesSoon,
            OneAtATime = true,
            RosterMargin = new Thickness(0, 4, 0, 0),
        });
        Workspace.ScanChanged += RefreshAgentCirclesSoon;
        Workspace.SettingsChanged += RefreshAgentCirclesSoon;
        RefreshAgentCircles();
        return _agents;
    }

    private IReadOnlyList<AgentOrbItem> _agentItems = [];

    /// <summary>What Spino answers with now (a setting value), or empty when nothing can.</summary>
    private string Brain => SpinoBrains.Resolve(Workspace.Core, Workspace.Core.Settings.SpinoBrain);

    private string UsedSource => Brain is { Length: > 0 } brain ? SourceOf(brain) : "";
    private string BackupSource => Workspace.Core.Settings.SpinoBackupBrain is { Length: > 0 } backup ? SourceOf(backup) : "";

    /// <summary>Coalesces scan, settings and conversation events into one update; nothing is drawn while the Spino side isn't on screen.</summary>
    private void RefreshAgentCirclesSoon()
    {
        if (_agentsPending) return;
        _agentsPending = true;
        DispatcherTimer.RunOnce(() =>
        {
            _agentsPending = false;
            if (_modelChip.IsEffectivelyVisible) { RefreshAgentCircles(); RefreshModelChip(); }
        }, TimeSpan.FromMilliseconds(120));
    }

    /// <summary>
    /// Draws the circles: the agents T-Rex shows, in the same order, then any other one that is ready for Spino. A provider called
    /// directly shows once Spino has used it (or when it is the backup), so it can be ticked again.
    /// </summary>
    internal void RefreshAgentCircles()
    {
        if (_agents is null) return;
        var core = Workspace.Core;
        var settings = core.Settings;
        var brain = Brain;
        if (brain.Length > 0) _lastModels[SourceOf(brain)] = brain;
        var working = SpinoHost.Conversation?.Activity == SpinoActivity.Thinking;
        var members = Workspace.Members().DistinctBy(member => member.Id).ToArray();
        var items = new List<AgentOrbItem>();
        var ready = ModelSources();
        // What Spino was set to use shows even when it can't answer now (its key was removed), and says so.
        var chosen = new[] { brain, settings.SpinoBackupBrain }.Where(value => value.StartsWith(SpinoBrains.Api, StringComparison.Ordinal)).Select(SourceOf)
            .Select(id => (id, SpinoProviders.All(settings.Providers).FirstOrDefault(provider => provider.Id == id[4..])?.Name ?? id[4..]));
        foreach (var (id, name) in members.Select(member => (SourceFor(member.Id), member.Adapter.Name)).Concat(ready).Concat(chosen).DistinctBy(source => source.Item1, StringComparer.OrdinalIgnoreCase))
        {
            var model = ModelOf(id);
            var used = brain.Length > 0 && id == SourceOf(brain);
            if (id.StartsWith("api:", StringComparison.Ordinal))
            {
                if (!used && id != BackupSource && !_lastModels.ContainsKey(id)) continue;
                var direct = ready.All(source => source.Id != id) ? new AgentStatusDot.Look(AgentDotState.Failed, "DangerBrush", "No key saved for it. Add one in Spino's settings.")
                    : used && working ? new AgentStatusDot.Look(AgentDotState.Working, "InfoBrush", "Working: answering.")
                    : new AgentStatusDot.Look(AgentDotState.Ready, "SuccessBrush", "Called directly with your key.");
                items.Add(new AgentOrbItem(id, "", name, "Direct API", direct, SpinoBrains.Describe(model), DirectUsage(id)) { Initials = HomePage.Initials(name.Split(" (")[0]) });
                continue;
            }
            var agent = AgentOf(id);
            var member = members.FirstOrDefault(item => item.Id == agent);
            var readiness = Workspace.Readiness(agent);
            var look = AgentStatusDot.Map(readiness, AgentWorkState.Answering, used && working, false, "", member is null ? (false, false) : Workspace.ExecutionEvidence(member));
            var modelId = id == "opencode" ? model.Length > SpinoBrains.OpenCode.Length ? model[SpinoBrains.OpenCode.Length..] : "" : SpinoBrains.Split(model).Item2;
            items.Add(new AgentOrbItem(id, agent, name, core.Registry.Get(agent)?.Provider ?? name, look, AgentOrbStrip.ModelLabel(core, agent, modelId, showEffort: false),
                AgentUsageSummary.Build(agent, Workspace.AccountUsage.GetValueOrDefault(agent), []), readiness == AgentReadiness.InstalledAuthRequired));
        }
        _agentItems = items;
        _agents.Show(items, brain + "|" + settings.SpinoBackupBrain);
        // The row's place in the header goes with the chat, whatever the strip decides about an empty row.
        _agents.IsVisible = items.Count > 0 && _section == "Chat";
    }

    private static string SourceFor(string agentId) => agentId == "opencode" ? agentId : "agent:" + agentId;
    private static string AgentOf(string source) => source.StartsWith("agent:", StringComparison.Ordinal) ? source[6..] : source;

    /// <summary>
    /// The model a tick on this agent gives Spino: the one in use, else the one Spino last used from it, else the one chosen for the
    /// agent in T-Rex (its own default when none is), else the first it lists. Empty when it lists none yet.
    /// </summary>
    private string ModelOf(string source)
    {
        if (_lastModels.TryGetValue(source, out var last)) return last;
        var chosen = Workspace.Members().FirstOrDefault(member => SourceFor(member.Id) == source)?.Model ?? "";
        if (source.StartsWith("agent:", StringComparison.Ordinal)) return SpinoBrains.Agent + AgentOf(source) + "|" + chosen;
        if (source == "opencode" && chosen.Length > 0) return SpinoBrains.OpenCode + chosen;
        return ModelsFor(source).FirstOrDefault()?.Value ?? "";
    }

    private void UseSource(string source, bool on)
    {
        if (!on)
        {
            Window.Toast("Spino needs one model", "Tick another agent to switch to it.", ToastKind.Info);
            return;
        }
        if (ModelOf(source) is { Length: > 0 } model) ChooseModel(model);
        else _ = ShowModelPickerAsync(source);
    }

    /// <summary>The card's role box, for the one role there is here: the backup.</summary>
    private AgentOrbRoleBox BackupBox(AgentOrbItem item)
    {
        var settings = Workspace.Core.Settings;
        var isBackup = item.Id == BackupSource;
        Control Shield(bool on) => on ? AgentOrbStrip.Glyph(Icons.Shield, HomePage.BackupAmber, filled: false) : Kit.Icon(Icons.Shield, 14, "Text3Brush");
        var models = ModelsFor(item.Id).Select(choice => (choice.Value, choice.Label)).ToList();
        var own = ModelOf(item.Id);
        if (own.Length > 0 && models.All(model => model.Value != own)) models.Insert(0, (own, item.Label));
        if (isBackup && models.All(model => model.Value != settings.SpinoBackupBrain)) models.Insert(0, (settings.SpinoBackupBrain, SpinoBrains.Describe(settings.SpinoBackupBrain)));
        models.RemoveAll(model => model.Value == Brain);   // the model in use can't be its own backup
        var pick = isBackup ? settings.SpinoBackupBrain : models.Any(model => model.Value == own) ? own : models.FirstOrDefault().Value ?? "";
        Control? foot = null;
        if (models.Count > 1)
        {
            var combo = Kit.Combo(models, pick, value => { pick = value; if (item.Id == BackupSource) SetBackup(value); }, 240);
            AutomationProperties.SetName(combo, "Backup model from " + item.Name);
            foot = Kit.Column(4, Kit.Text("Backup model", "caption", "Text2Brush"), combo);
        }
        var replaces = !isBackup && settings.SpinoBackupBrain.Length > 0 ? " Replaces " + SpinoBrains.Describe(settings.SpinoBackupBrain) + "." : "";
        return new AgentOrbRoleBox(item.Name + " as Spino's backup", "Backup for Spino, " + item.Name + ": " + (isBackup ? "on" : "off"), isBackup ? "Backup" : "None", Shield(isBackup),
            isBackup ? $"{item.Name} is Spino's backup, with {SpinoBrains.Describe(settings.SpinoBackupBrain)}. It answers only when the chosen model can't."
                : $"{item.Name} isn't Spino's backup. Click to make it answer when the chosen model can't.",
        [
            new("Backup", "Backup", "Answers only when the chosen model can't. One backup at a time." + replaces, () => Shield(true)),
            new("None", "Not a backup", "Spino uses it only when you tick it.", () => Shield(false)),
        ], key => SetBackup(key != "Backup" ? "" : pick.Length > 0 ? pick : Brain));
    }

    /// <summary>Keeps the model that answers when the chosen one can't; empty for none.</summary>
    internal void SetBackup(string value)
    {
        var core = Workspace.Core;
        if (value.Length > 0 && value == Brain)
            Window.Toast("Choose a different model", "The model Spino answers with cannot also be its own backup.", ToastKind.Info);
        else
        {
            core.Settings.SpinoBackupBrain = value;
            core.SaveSettings(core.Settings);
            SpinoHost.ApplySettings();
        }
        _agents?.Invalidate();
        // After the box that asked has closed, so the open card can follow.
        Dispatcher.UIThread.Post(RefreshAgentCircles);
    }

    /// <summary>
    /// The card's settings icon: how an answer from here travels, how fast it was in this chat, and what can be changed about it. The
    /// team's settings (confidence, consumption, sub-agents) have nothing to act on here. Read when it opens.
    /// </summary>
    private Control SpinoSettingsPanel(AgentOrbItem item)
    {
        var panel = Kit.Column(10);
        panel.AttachedToVisualTree += (_, _) =>
        {
            panel.Children.Clear();
            panel.Children.Add(Kit.Text(item.Name + " in Spino", "body"));
            foreach (var line in RouteAndSpeed(item)) panel.Children.Add(Wrapped(line, "small"));
            if (Workspace.Core.Registry.Get(item.AgentId) is CodexAdapter or ClaudeCodeAdapter or OpenCodeAdapter)
            {
                var settings = Workspace.Core.Settings;
                panel.Children.Add(Kit.SettingRow("Keep it running", "Between requests, so answers start sooner.",
                    Kit.Toggle("Keep it running", settings.SpinoWarmAgent, on => { settings.SpinoWarmAgent = on; Workspace.Core.SaveSettings(settings); })));
            }
        };
        return panel;
    }

    private IEnumerable<string> RouteAndSpeed(AgentOrbItem item)
    {
        var direct = item.AgentId.Length == 0;
        yield return direct ? "Direct API · " + item.Name + " · fastest route" : item.Id == "opencode" ? "OpenCode, through Spino's own server on this computer"
            : "Each request is a turn of " + item.Name + ", with Spino's own short instructions and tools";
        if (item.Id != UsedSource) yield break;
        var timed = LoadedTimings();
        static string Seconds(double ms) => ms < 1000 ? $"{ms:0} ms" : $"{ms / 1000:0.0} s";
        var starts = timed.Where(t => t.FirstActionMs >= 0 || t.FirstWordMs >= 0)
            .Select(t => (double)(t.FirstActionMs >= 0 && (t.FirstWordMs < 0 || t.FirstActionMs < t.FirstWordMs) ? t.FirstActionMs : t.FirstWordMs)).ToList();
        if (starts.Count > 0) yield return $"In this chat it starts in {Seconds(starts.Average())} on average (last {starts.Count})";
        var totals = timed.Where(t => t.TotalMs >= 0).Select(t => (double)t.TotalMs).ToList();
        if (totals.Count > 0) yield return $"Done in {Seconds(totals.Average())} on average";
        if (starts.Count > 0 && starts.Average() > 4000 && !direct)
            yield return "An agent thinks before every step. For starts in a fraction of a second, choose a direct fast model (for example Groq).";
    }

    /// <summary>A direct model's use, in the shape every agent's usage has: the provider's own token counts, no limit.</summary>
    private AgentUsageSummary DirectUsage(string source)
    {
        var used = UsageOf(source);
        return new AgentUsageSummary(source, used.Requests > 0 ? UsageEvidence.ProviderTokens : UsageEvidence.Unavailable, null, "", [], [],
            used.Requests > 0 ? "" : "No tokens counted yet (the provider reports them after each answer).", null)
        {
            TokenWindows = used.Requests > 0
                ? [new("Today", used.InputToday + used.OutputToday, TimeSpan.FromDays(1)), new("In all", used.Input + used.Output, TimeSpan.MaxValue)] : [],
        };
    }

    private SpinoModelUsage UsageOf(string source) => SpinoUsage.For(SpinoBrains.Split(ModelOf(source)).Item2);

    private IEnumerable<string> TokensUsed(string source)
    {
        var used = UsageOf(source);
        if (used.Requests == 0) yield break;
        yield return $"Today: {used.RequestsToday:N0} answers · in {used.InputToday:N0} · out {used.OutputToday:N0} tokens";
        yield return $"In all: {used.Requests:N0} answers · in {used.Input:N0} · out {used.Output:N0} tokens";
    }

    /// <summary>The model's name at the top opens the card of the agent it comes from; with no model yet, the picker.</summary>
    private void ShowModelCard()
    {
        RefreshAgentCircles();
        if (_agentItems.Any(item => item.Id == UsedSource)) _agents?.OpenCard(UsedSource, _modelChip);
        else _ = ShowModelPickerAsync();
    }

    /// <summary>The circles' names, for tests.</summary>
    internal IReadOnlyList<string> AgentCircleNames => _agents?.Orbs.Select(orb => AutomationProperties.GetName(orb) ?? "").ToList() ?? [];

    /// <summary>The row of circles, for tests.</summary>
    internal AgentOrbStrip? AgentCircles => _agents;

    /// <summary>The usage lines in the card of the agent in use, for tests.</summary>
    internal IReadOnlyList<string> UsageLines()
    {
        RefreshAgentCircles();
        return _agentItems.FirstOrDefault(item => item.Id == UsedSource) is not { } used || _agents is null ? []
            : _agents.Card(used).GetLogicalDescendants().OfType<Button>().First(button => button.Name == "UsageRing").Flyout is Flyout { Content: Control usage }
                ? usage.GetLogicalDescendants().OfType<TextBlock>().Select(text => text.Text ?? "").ToList() : [];
    }

    private IReadOnlyList<SpinoTimings> LoadedTimings()
    {
        try { return CurrentHistory().Load(60).Where(e => !e.FromPerson && e.Timings is not null).Select(e => e.Timings!).TakeLast(10).ToList(); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return []; }
    }

    private static TextBlock Wrapped(string text, string style)
    {
        var block = Kit.Text(text, style);
        block.TextWrapping = TextWrapping.Wrap;
        return block;
    }
}
