using Trex.Core.Skills;
using Trex.Desktop.Ui;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Platform.Storage;

namespace Trex.Desktop.Pages;

/// <summary>
/// Skills: browse the curated catalog (search, filters, packs), look at the
/// details before installing, install with one click after a clear look at what
/// the skill may do, connect accounts, manage installed skills, update them, and
/// add your own.
/// </summary>
public sealed partial class SkillsPage(MainWindow window) : AppPage(window)
{
    private readonly WrapPanel _cards = new() { Orientation = Orientation.Horizontal };
    private readonly WrapPanel _packs = new() { Orientation = Orientation.Horizontal };
    private readonly StackPanel _installed = new() { Spacing = 10 };
    private readonly StackPanel _updates = new() { Spacing = 10 };
    private readonly WrapPanel _recommended = new() { Orientation = Orientation.Horizontal };
    private readonly WrapPanel _needsSetup = new() { Orientation = Orientation.Horizontal };
    private readonly TextBox _search = new() { PlaceholderText = "Search skills", MinWidth = 240 };
    private readonly TextBlock _count = Kit.Text("", "caption");
    private readonly Panel _filters = new StackPanel { Spacing = 8 };
    private readonly HashSet<string> _busy = [];
    private string _category = "All";
    private string _tier = "All";
    private string _trust = "All";
    private string _account = "Any";
    private string _cost = "All";
    private bool _thisSystemOnly = true;
    private CheckBox? _systemOnlyBox;
    private Button? _showAll;
    private TabItem? _installedTab;
    private string _sort = "Recommended";
    private string _context = "All";
    private TabControl? _tabs;

    public override string Id => "skills";
    public override string Title => "Skills";
    public override string Icon => Icons.Skills;

    private static readonly string[] Categories = ["All", "Developer", "Testing", "Debugging", "Security", "Git & GitHub", "Web", "Research", "Documents", "Data", "Design", "DevOps", "Productivity", "Efficiency", "Automation", "Routing & Providers"];
    private static readonly string[] Tiers = ["All", "Recommended", "Popular", "Community", "Advanced", "Requires account", "Needs another program"];

    protected override Control Build()
    {
        AutomationProperties.SetName(_search, "Search skills");
        _search.TextChanged += (_, _) => RefreshCatalog();
        BuildFilters();
        // The counter can name the skills the system filter is holding back; this is the one click that shows them.
        _showAll = Kit.Button("Show all skills", () => { if (_systemOnlyBox is not null) _systemOnlyBox.IsChecked = false; }, "link");
        _showAll.IsVisible = false;
        ToolTip.SetTip(_showAll, "Include skills that are made for other systems.");
        var packs = new Expander
        {
            Header = "Skill packs: install a ready-made selection",
            Content = Kit.Column(8, Kit.Text("A pack selects several skills at once. Skills you already have are not installed twice.", "caption"), _packs),
            HorizontalAlignment = HorizontalAlignment.Stretch,
        };
        var discover = Kit.Column(10, Kit.Row(12, _search, _count, _showAll), new Expander { Header = "Filters", Content = _filters }, _cards,
            Kit.Text("Every skill here is one fixed version, checked when it installs. Popularity comes from the repository's own record, with its date; T-Rex does not count downloads.", "caption"));
        _count.VerticalAlignment = VerticalAlignment.Center;
        discover.Margin = new Thickness(0, 10, 0, 0);
        var addOwn = BuildAddOwn();
        _tabs = new TabControl
        {
            SelectedIndex = Workspace.Core.Skills.Installed().Count == 0 ? 1 : 0,
            ItemsSource = new[]
            {
                _installedTab = new TabItem { Header = "Installed", Content = _installed },
                new TabItem { Header = "Available", Content = discover },
                new TabItem { Header = "Recommended", Content = _recommended },
                new TabItem { Header = "Needs setup", Content = _needsSetup },
                new TabItem { Header = "Advanced", Content = Kit.Column(16, packs, Kit.Text("Updates", "subtitle"), _updates, Kit.Text("Add your own", "subtitle"), addOwn) },
            },
        };
        var osProtected = Workspace.Core.Platform.SecureStore.IsOsProtected;
        // A warning with no consequence and no next step teaches people to ignore warnings. This one says who can read the
        // file and gives the one action that helps: showing where it is kept, so it can be kept off a shared machine.
        var keyNote = osProtected ? null : Kit.Column(6,
            Kit.Text(KeyStoreConsequence(osProtected), "small", "WarningBrush"),
            Kit.Wrap(Kit.Button(KeyStoreAction, () => Workspace.Core.Platform.RevealInFileManager(Workspace.Core.Platform.Paths.Secrets), "subtle", Icons.Folder)));
        var page = Kit.Column(12, Kit.PageHeader("Skills", Window.Workspace.Core.SafeMode ? "Safe mode is on: installed skills are not used until you restart normally." : Intro(osProtected)), keyNote, _tabs);
        Refresh();
        return Kit.Page(page, 1200);
    }

    public override void OnShown() => Refresh();

    /// <summary>
    /// Where account keys are kept, in the two states a computer can actually be in, read from the same store state Privacy &amp; Security reads
    /// (<see cref="Trex.Core.Platform.ISecureStore.IsOsProtected"/>). The intro used to promise the system key store on every machine, including
    /// one that has none and keeps the keys in a private file it cannot encrypt, so the page made a security promise its own settings page
    /// contradicted. The second form says which is true here and does not soften it.
    /// </summary>
    internal static string KeyStoreSentence(bool osProtected) => Trex.Core.Platform.SecureStoreWording.Sentence(osProtected);

    /// <summary>
    /// What the unencrypted store means for the person, in one sentence: who can read it. Empty when the system key store
    /// is in use, because then there is no consequence to state.
    /// </summary>
    internal static string KeyStoreConsequence(bool osProtected) => osProtected
        ? ""
        : "Anyone who can read files on this computer can read those keys. Keep this computer to yourself, or do not keep keys for anything that matters on it.";

    /// <summary>The one action that helps with an unencrypted store: showing where the file is kept.</summary>
    internal const string KeyStoreAction = "Show the folder it is kept in";

    /// <summary>The Skills page intro, with the key-store sentence this machine's store state earns.</summary>
    internal static string Intro(bool osProtected) =>
        "Skills teach the AI how to do a kind of work. Everything you install is checked before it runs. " + KeyStoreSentence(osProtected);

    /// <summary>
    /// The counter beside the search box, saying what it counts: how many of the tab's own skills survived the search and the filters, out of
    /// that tab's list. "73 of 75 skills" named neither the numerator nor the denominator, so a person on the Available tab read the 75 as
    /// available when it was the whole catalog.
    /// </summary>
    internal static string CountText(int matching, int total, int forOtherSystems = 0) =>
        matching == total ? $"All {total} skills"
        : forOtherSystems > 0 ? $"{matching} of {total} skills · {forOtherSystems} {(forOtherSystems == 1 ? "is" : "are")} for other systems"
        : $"{matching} of {total} skills match the search and filters";

    /// <summary>True when the search box is empty and every filter is at its default, so the system filter is the only thing narrowing the list.</summary>
    private bool NothingElseNarrows(string query) => query.Length == 0 && _category == "All" && _tier == "All" && _trust == "All"
        && _account == "Any" && _cost == "All" && _context == "All";

    /// <summary>Carry the composer's discovery query into the available catalog without changing its draft.</summary>
    public void BrowseAvailable(string query)
    {
        _ = View;
        if (_tabs is not null) _tabs.SelectedIndex = 1;
        _search.Text = query;
        RefreshCatalog();
    }

    private void BuildFilters()
    {
        _filters.Children.Clear();
        var systemOnly = new CheckBox { Content = "Only skills for this system", IsChecked = _thisSystemOnly };
        _systemOnlyBox = systemOnly;
        systemOnly.IsCheckedChanged += (_, _) => { _thisSystemOnly = systemOnly.IsChecked == true; RefreshCatalog(); };
        _filters.Children.Add(Kit.Wrap(
            Labeled("Category", Kit.Combo(Categories.Select(c => (c, c)), _category, value => { _category = value; RefreshCatalog(); }, 160)),
            Labeled("Tier", Kit.Combo(Tiers.Select(t => (t, t)), _tier, value => { _tier = value; RefreshCatalog(); }, 210)),
            Labeled("Trust", Kit.Combo([("All", "All"), ("Official", "Official"), ("Curated", "T-Rex Curated"), ("Community", "Community")], _trust, value => { _trust = value; RefreshCatalog(); }, 150)),
            Labeled("Context", Kit.Combo(new[] { "All", "Compatible with my agents", "Recommended for this project", "Recommended for this team", "Updates available", "Needs setup" }.Select(value => (value, value)), _context, value => { _context = value; RefreshCatalog(); }, 240)),
            Labeled("Account", Kit.Combo([("Any", "Any"), ("None", "No account needed"), ("Required", "Requires account")], _account, value => { _account = value; RefreshCatalog(); }, 170)),
            Labeled("Cost", Kit.Combo([("All", "All"), ("Free", "Free"), ("FreeTier", "Free tier"), ("Local", "Local"), ("Paid", "Paid")], _cost, value => { _cost = value; RefreshCatalog(); }, 130)),
            Labeled("Sort", Kit.Combo([("Recommended", "Recommended"), ("Popular", "Popular"), ("Updated", "Recently updated"), ("Name", "Name")], _sort, value => { _sort = value; RefreshCatalog(); }, 170)),
            systemOnly));
    }

    private static Control Labeled(string label, Control control)
    {
        var column = Kit.Column(2, Kit.Text(label, "caption"), control);
        column.Margin = new Thickness(0, 0, 12, 8);
        AutomationProperties.SetName(control, label);
        return column;
    }

    private void Refresh()
    {
        RefreshPacks();
        RefreshCatalog();
        RefreshInstalled();
        RefreshUpdates();
        RefreshSetupLists();
    }

    // ------------------------------------------------------------ catalog

    private string OsId => Workspace.Core.Platform.Os switch { Trex.Core.Platform.OsKind.Windows => "windows", Trex.Core.Platform.OsKind.MacOS => "macos", _ => "linux" };

    private bool MatchesTier(SkillManifest skill) => _tier switch
    {
        "Recommended" => skill.Recommended,
        "Popular" => skill.Popularity is { Value: > 0, AsOf.Length: > 0 },
        "Community" => skill.Trust == SkillTrust.Community,
        "Advanced" => skill.Tags.Contains("advanced"),
        "Requires account" => skill.RequiresAccount,
        "Requires local dependency" => skill.RequiredTools.Count > 0,
        _ => true,
    };

    private void RefreshCatalog()
    {
        _cards.Children.Clear();
        var installed = Workspace.Core.Skills.Installed().ToDictionary(skill => skill.Id);
        var query = _search.Text?.Trim() ?? "";
        var adapters = Workspace.Settings.EnabledAgents.Select(id => Workspace.Core.Registry.Get(id)).OfType<Trex.Core.Agents.IAgentAdapter>().ToArray();
        var team = Trex.Core.Teams.JobTeamCatalog.Get(Workspace.Settings.ActiveJobTeam);
        var teamSkills = team?.Requirements.Where(item => item.Kind == Trex.Core.Teams.RequirementKind.Skill).Select(item => item.Id).ToHashSet() ?? [];
        var updates = _context == "Updates available" ? Workspace.Core.Skills.AvailableUpdates().Select(item => item.Installed.Id).ToHashSet() : [];
        string[] projectFiles = [];
        if (_context == "Recommended for this project" && Workspace.Project is { } project)
        {
            try { projectFiles = Directory.EnumerateFiles(project.Path, "*", SearchOption.TopDirectoryOnly).Take(128).Select(Path.GetFileName).OfType<string>().ToArray(); }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
        }
        // The tab's own list, before the search and the filters. The rows and the counter both start from this one list, so a tab that narrows
        // what it lists narrows the counter with it instead of leaving it counting a set nobody is looking at.
        var tabSkills = Workspace.Core.Skills.Catalog().Skills;
        IEnumerable<SkillManifest> skills = tabSkills
            .Where(skill => _category == "All" || skill.Categories.Contains(_category))
            .Where(MatchesTier)
            .Where(skill => _context switch
            {
                "Compatible with my agents" => adapters.Any(adapter => SkillManager.ProviderCompatible(skill, adapter)),
                "Recommended for this team" => teamSkills.Contains(skill.Id),
                "Recommended for this project" => SkillManager.RecommendedForProject(skill, projectFiles),
                "Updates available" => updates.Contains(skill.Id),
                "Needs setup" => Workspace.Core.Skills.State(skill, installed.GetValueOrDefault(skill.Id), Workspace.Settings.EnabledAgents).Readiness != SkillReadiness.Ready,
                _ => true,
            })
            .Where(skill => _trust switch { "Official" => skill.Trust == SkillTrust.Verified, "Curated" => skill.Trust == SkillTrust.Curated, "Community" => skill.Trust == SkillTrust.Community, _ => true })
            // This tab is the catalog of skills you can get, so an installed skill belongs on the Installed tab.
            .Where(skill => !installed.ContainsKey(skill.Id))
            .Where(skill => _account switch { "None" => !skill.RequiresAccount, "Required" => skill.RequiresAccount, _ => true })
            .Where(skill => _cost switch
            {
                // "Free" means no cost at all, which includes local skills.
                "Free" => SkillCosts.Of(skill) is SkillCost.Free or SkillCost.Local,
                "FreeTier" => SkillCosts.Of(skill) == SkillCost.FreeTier,
                "Local" => SkillCosts.Of(skill) == SkillCost.Local,
                "Paid" => SkillCosts.Of(skill) == SkillCost.Paid,
                _ => true,
            })
            .Where(skill => !_thisSystemOnly || skill.SupportedPlatforms.Count == 0 || skill.SupportedPlatforms.Contains(OsId))
            .Where(skill => SkillManager.MatchesSearch(skill, query));
        skills = _sort switch
        {
            "Popular" => skills.OrderByDescending(skill => skill.Popularity?.Value ?? 0).ThenBy(skill => skill.Name),
            "Updated" => skills.OrderByDescending(skill => skill.LastUpdated, StringComparer.Ordinal),
            "Name" => skills.OrderBy(skill => skill.Name, StringComparer.CurrentCultureIgnoreCase),
            _ => skills.OrderByDescending(skill => skill.Recommended).ThenBy(skill => skill.Trust).ThenByDescending(skill => skill.Tags.Contains("popular")).ThenBy(skill => skill.Name, StringComparer.CurrentCultureIgnoreCase),
        };
        var list = skills.ToList();
        // What the system filter holds back, and only while nothing else is narrowing the list: an empty search box over a counter
        // that reads "73 of 75" leaves a person guessing what the other two are and whether their own skills are missing.
        var forOtherSystems = _thisSystemOnly && NothingElseNarrows(query)
            ? tabSkills.Count(skill => !installed.ContainsKey(skill.Id) && skill.SupportedPlatforms.Count > 0 && !skill.SupportedPlatforms.Contains(OsId)) : 0;
        _count.Text = CountText(list.Count, tabSkills.Count, forOtherSystems);
        if (_showAll is not null) _showAll.IsVisible = forOtherSystems > 0;
        // Routers and model providers are connections, not skills: they are set up per agent on the Agents page.
        var providers = Trex.Core.Agents.ProviderPresets.All.Where(provider => _category == "Routing & Providers"
            || ProviderMatches(query, provider.Name, provider.Notes)).ToList();
        if (providers.Count > 0)
        {
            var lines = Kit.Column(6, providers.Select(provider => (Control?)Kit.Column(2,
                Kit.Row(8, Kit.Text(provider.Name, "body"), Kit.Badge(provider.Cost switch { Trex.Core.Agents.CostLabel.Local => "LOCAL", Trex.Core.Agents.CostLabel.Paid => "PAID", Trex.Core.Agents.CostLabel.FreeTier => "FREE TIER", Trex.Core.Agents.CostLabel.Free => "FREE", _ => "Cost depends on providers" }, Tone.Neutral),
                    provider.NeedsKey ? Kit.Badge("API KEY REQUIRED", Tone.Info, Icons.Lock) : null),
                Kit.Text(provider.Notes, "caption"))).ToArray());
            foreach (var text in lines.Children.OfType<StackPanel>().SelectMany(item => item.Children.OfType<TextBlock>())) text.TextWrapping = Avalonia.Media.TextWrapping.Wrap;
            var info = Kit.Card(Kit.Column(8,
                Kit.Text("Routing & Providers", "subtitle"),
                Kit.Text("Routers and model providers are model connections. Add one on the Agents page and select it for T-Rex Models or another compatible agent. Nothing is routed through it until you select it.", "small"),
                lines,
                Kit.Button("Open on the Agents page", () => Window.Navigate("agents"), "primary", Icons.Agent)));
            ((TextBlock)((StackPanel)info.Child!).Children[1]).TextWrapping = Avalonia.Media.TextWrapping.Wrap;
            info.Width = 692;
            info.Margin = new Thickness(0, 0, 12, 12);
            _cards.Children.Add(info);
        }
        if (list.Count == 0)
        {
            if (providers.Count == 0) _cards.Children.Add(Kit.Text(installed.Count >= Workspace.Core.Skills.Catalog().Skills.Count ? "Every skill is installed. They are on the Installed tab." : "No skills match these filters.", "small"));
            return;
        }
        foreach (var skill in list)
        {
            // One bad entry must never break the page.
            try { _cards.Children.Add(Card(skill, installed.GetValueOrDefault(skill.Id))); }
            catch (Exception ex) { Workspace.Core.Log.Error("skill_card_failed", ex, new { id = skill.Id }); }
        }
    }

    private static Border CostBadge(SkillManifest skill)
    {
        var cost = SkillCosts.Of(skill);
        var badge = Kit.Badge(SkillCosts.Label(cost), cost is SkillCost.Local or SkillCost.Free ? Tone.Success : cost == SkillCost.FreeTier ? Tone.Info : Tone.Neutral, cost == SkillCost.Local ? Icons.Computer : null);
        ToolTip.SetTip(badge, SkillCosts.Explanation(cost));
        return badge;
    }

    private static Tone TrustTone(SkillTrust trust) => trust switch { SkillTrust.Verified or SkillTrust.Curated => Tone.Success, SkillTrust.Community => Tone.Warning, _ => Tone.Neutral };

    /// <summary>
    /// The one state badge used on both the Available and Installed tabs. A disabled, account,
    /// dependency or broken state wins; for a ready skill a denied permission is a warning and
    /// "ask each time", the state every new install starts in, is a neutral note.
    /// </summary>
    internal static (string Text, Tone Tone) StateLook(SkillState state, InstalledSkill? installed)
    {
        var look = ReadinessLook(state);
        if (state.Readiness != SkillReadiness.Ready || installed is null) return look;
        if (installed.PermissionChoices.Values.Any(choice => choice == PermissionChoice.Deny)) return ("Needs permission", Tone.Warning);
        if (installed.PermissionChoices.Values.Any(choice => choice == PermissionChoice.AskEachTime)) return ("Approval required", Tone.Neutral);
        return look;
    }

    private static (string, Tone) ReadinessLook(SkillState state) => state.Readiness switch
    {
        SkillReadiness.Ready => ("Configured", Tone.Info),
        SkillReadiness.AccountRequired => ("Account required", Tone.Warning),
        SkillReadiness.DependencyMissing => ("Needs another program", Tone.Warning),
        SkillReadiness.PlatformUnsupported => ("Not for this system", Tone.Neutral),
        SkillReadiness.AgentIncompatible => ("No compatible agent enabled", Tone.Neutral),
        SkillReadiness.Disabled => ("Installed (off)", Tone.Neutral),
        SkillReadiness.Broken => ("Needs attention", Tone.Danger),
        _ => ("Not installed", Tone.Neutral),
    };

    private static TextBlock OneLine(string text)
    {
        var line = Kit.Text(text, "caption");
        line.TextWrapping = Avalonia.Media.TextWrapping.NoWrap;
        line.TextTrimming = Avalonia.Media.TextTrimming.CharacterEllipsis;
        ToolTip.SetTip(line, text);
        return line;
    }

    private static TextBlock Clamped(string text, string style, int lines)
    {
        var block = Kit.Text(text, style);
        block.TextWrapping = Avalonia.Media.TextWrapping.Wrap;
        block.MaxLines = lines;
        block.TextTrimming = Avalonia.Media.TextTrimming.CharacterEllipsis;
        ToolTip.SetTip(block, text);
        return block;
    }

    private Control Card(SkillManifest skill, InstalledSkill? installed)
    {
        var state = Workspace.Core.Skills.State(skill, installed, Workspace.Settings.EnabledAgents);
        var (stateText, stateTone) = StateLook(state, installed);
        var risk = SkillText.Risk(skill);
        var busy = _busy.Contains(skill.Id);
        var heading = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*"), ColumnSpacing = 8 };
        heading.Children.Add(Kit.Icon(skill.Kind == SkillKind.Mcp ? Icons.Tool : Icons.Skills, 18, "AccentBrush"));
        var name = Kit.Text(skill.Name, "subtitle"); Grid.SetColumn(name, 1); heading.Children.Add(name);
        var body = Kit.Column(8,
            heading,
            // What it does comes first. Who made it and what a scan found are one line each; the whole of both is a pointer or "Details" away.
            Clamped(skill.Description, "small", 3),
            OneLine(string.Join(" · ", new[] { skill.Source is { } source ? source.Repository : "From this computer", skill.Author, SkillText.Version(skill.Version), skill.License }.Where(part => part.Length > 0))),
            CatalogScanText.Line(skill) is { } cardScan ? OneLine(cardScan) : null,
            Kit.Wrap(
                Kit.Badge(SkillText.Trust(skill.Trust), TrustTone(skill.Trust), Icons.Shield),
                // The Install button already says it is not installed.
                state.Readiness == SkillReadiness.NotInstalled ? null : Kit.Badge(stateText, stateTone),
                CostBadge(skill),
                skill.Auth?.Type == SkillAuthType.ApiKey ? Kit.Badge("Needs an API key", Tone.Info, Icons.Lock) : skill.RequiresAccount ? Kit.Badge("Requires account", Tone.Info) : null,
                skill.RequiredTools.Count > 0 ? Kit.Badge("Needs " + string.Join(", ", skill.RequiredTools.Select(tool => SkillManager.Tool(tool).Label)), Tone.Neutral) : null,
                Kit.Badge($"{risk} risk", risk == SkillRisk.High ? Tone.Warning : Tone.Neutral),
                skill.Kind == SkillKind.Mcp ? Kit.Badge("Connected tool", Tone.Neutral) : null),
            state.Readiness is SkillReadiness.DependencyMissing or SkillReadiness.AgentIncompatible or SkillReadiness.PlatformUnsupported or SkillReadiness.AccountRequired or SkillReadiness.Broken ? Kit.Text(state.Detail, "caption") : null,
            Kit.Row(8, PrimaryAction(skill, installed, state, busy),
                state.Readiness == SkillReadiness.Ready ? Kit.Button("Keep active", () => UseNow(skill.Id), "subtle", Icons.Send, "Use across messages until you remove it") : null,
                Kit.Button("Details", () => _ = DetailsAsync(skill), "subtle")));
        // Only a skill that is installed can be added to a team, and the button says what it does to which team.
        if (Workspace.Settings.ActiveJobTeam is { Length: > 0 } teamId && installed is not null)
        {
            var teamName = Workspace.Settings.Teams.FirstOrDefault(team => team.Id == teamId)?.Name ?? "this team";
            body.Children.Add(Kit.Button($"Add to {teamName}'s skills", () => _ = SetupSkillForTeamAsync(skill.Id, teamId), "subtle"));
        }
        var card = Kit.Card(body);
        card.Width = 340;
        card.Margin = new Thickness(0, 0, 12, 12);
        return card;
    }

    /// <summary>The one next step for a skill, as a button.</summary>
    private Control? PrimaryAction(SkillManifest skill, InstalledSkill? installed, SkillState state, bool busy)
    {
        Button? button = state.Readiness switch
        {
            SkillReadiness.NotInstalled => Kit.Button(busy ? "Installing..." : "Install", () => _ = InstallAsync(skill), "primary", Icons.Download),
            SkillReadiness.AccountRequired when installed is not null => Kit.Button(skill.Auth?.Type == SkillAuthType.ApiKey ? "Add key" : "Connect", () => _ = ConnectAsync(installed), "primary", Icons.Shield),
            SkillReadiness.DependencyMissing when state.MissingTools.FirstOrDefault(tool => tool.InstallUrl.Length > 0) is { } tool => Kit.Button($"Get {tool.Label}", () => Workspace.Core.Platform.OpenUrl(new Uri(tool.InstallUrl)), "", Icons.External, "Opens the official download page"),
            SkillReadiness.Disabled when installed is not null => Kit.Button("Turn on", () => { Workspace.Core.Skills.SetEnabled(installed.Id, true); Refresh(); }, ""),
            _ => null,
        };
        if (button is null) return installed is not null ? Kit.Badge(installed.Enabled ? "Installed" : "Installed (off)", installed.Enabled ? Tone.Success : Tone.Neutral) : null;
        button.IsEnabled = !busy;
        return button;
    }

    private void RefreshPacks()
    {
        _packs.Children.Clear();
        var catalog = Workspace.Core.Skills.Catalog();
        var installed = Workspace.Core.Skills.Installed().Select(skill => skill.Id).ToHashSet();
        foreach (var pack in catalog.Packs)
        {
            var missing = pack.Skills.Count(id => !installed.Contains(id));
            var names = pack.Skills.Select(id => catalog.Skills.FirstOrDefault(skill => skill.Id == id)?.Name ?? id);
            var captured = pack;
            var body = Kit.Column(6,
                Kit.Text(pack.Name, "body"),
                Kit.Text(pack.Description, "caption"),
                Kit.Text(string.Join(" · ", names), "caption"),
                missing == 0 ? Kit.Badge("All installed", Tone.Success) : Kit.Button($"Install {missing} skill{(missing == 1 ? "" : "s")}", () => _ = InstallPackAsync(captured), "subtle", Icons.Download));
            var card = Kit.Card(body, 12);
            card.Width = 270;
            card.Margin = new Thickness(0, 0, 10, 10);
            _packs.Children.Add(card);
        }
    }

    private async Task InstallPackAsync(SkillPack pack)
    {
        var catalog = Workspace.Core.Skills.Catalog();
        var installed = Workspace.Core.Skills.Installed().Select(skill => skill.Id).ToHashSet();
        var todo = pack.Skills.Where(id => !installed.Contains(id)).Select(id => catalog.Skills.FirstOrDefault(skill => skill.Id == id)).OfType<SkillManifest>()
            .Where(skill => Workspace.Core.Skills.CheckCompatibility(skill, Workspace.Settings.EnabledAgents).Installable).ToList();
        if (todo.Count == 0) { Window.Toast("Nothing to install", "Every skill in this pack is installed or not available for this system.", ToastKind.Info); return; }
        var list = Kit.Column(6, todo.Select(skill => (Control?)Kit.Text($"{skill.Name} · {SkillText.Trust(skill.Trust)} · {string.Join(", ", skill.Permissions.Select(SkillText.Permission))}{(skill.RequiresAccount ? " · requires an account (connect it afterwards)" : "")}", "small")).ToArray());
        var bytes = todo.Sum(skill => skill.Source is { } source ? source.Files.Sum(file => file.Size) + source.ExtraFiles.Sum(file => file.Size) : 0);
        var body = Kit.Column(10, Kit.Text($"{todo.Count} skills will be installed in this T-Rex profile, {Trex.Core.Downloads.PackageSize.Text(bytes)} together. All requested permissions start as Ask each time. Review each skill under Installed before granting broader access. Team attachment and provider tests remain separate.", "body"), list);
        if (await Window.Dialogs.ShowAsync($"Install {pack.Name}?", body, ["Install", "Cancel"]) != 0) return;
        var failures = new List<string>();
        var succeeded = 0;
        var notAttempted = new List<string>();
        for (var index = 0; index < todo.Count; index++)
        {
            var skill = todo[index];
            _busy.Add(skill.Id);
            try { await Workspace.Core.Skills.InstallAsync(skill, null, null, CancellationToken.None, ReviewSkillSecurityAsync); succeeded++; }
            catch (OperationCanceledException)
            {
                // The download can be cancelled from the Downloads panel; the rest of the pack is not attempted.
                notAttempted.AddRange(todo.Skip(index).Select(item => item.Name));
                break;
            }
            catch (Exception ex) when (ex is SkillException or IOException or UnauthorizedAccessException or HttpRequestException) { failures.Add($"{skill.Name}: {ex.Message}"); }
            finally { _busy.Remove(skill.Id); }
        }
        var (title, message, complete) = PackSummary(pack.Name, succeeded, failures, notAttempted);
        if (complete) Window.Toast(title, message, ToastKind.Info);
        else await Window.Dialogs.MessageAsync(title, message);
        Refresh();
    }

    /// <summary>What a pack install reports: the number installed, then what failed and what was not attempted.</summary>
    internal static (string Title, string Message, bool Complete) PackSummary(string pack, int succeeded, IReadOnlyList<string> failures, IReadOnlyList<string> notAttempted)
    {
        if (failures.Count == 0 && notAttempted.Count == 0)
            return ("Pack installed", $"{succeeded} skills from {pack} are installed. Review permissions, prerequisites and team attachment before use.", true);
        var lines = new List<string> { $"{succeeded} skill{(succeeded == 1 ? "" : "s")} from {pack} installed." };
        lines.AddRange(failures);
        if (notAttempted.Count > 0) lines.Add("Cancelled, not installed: " + string.Join(", ", notAttempted) + ".");
        return (notAttempted.Count > 0 ? "Pack installation cancelled" : "Some skills were not installed", string.Join("\n", lines), false);
    }

    /// <summary>Install flow for one catalog skill (used by the Teams setup).</summary>
    public Task InstallByIdAsync(string id) =>
        Workspace.Core.Skills.ManifestOf(id) is { } skill ? InstallAsync(skill) : Task.CompletedTask;

    /// <summary>Adds the skill to the next request's selection and opens Home.</summary>
    private void UseNow(string id)
    {
        Workspace.SetSkillOverride(id, true);
        Window.Navigate("home");
    }

    /// <summary>Connection test for an installed skill (used by Connections).</summary>
    public Task TestByIdAsync(string id) =>
        Workspace.Core.Skills.Installed().FirstOrDefault(skill => skill.Id == id) is { } skill ? TestConnectionAsync(skill) : Task.CompletedTask;

    public Task PermissionsByIdAsync(string id) =>
        Workspace.Core.Skills.Installed().FirstOrDefault(skill => skill.Id == id) is { } skill ? ReviewPermissionsAsync(skill) : Task.CompletedTask;

    public Task CheckServerByIdAsync(string id) =>
        Workspace.Core.Skills.Installed().FirstOrDefault(skill => skill.Id == id) is { } skill ? ProbeConnectionAsync(skill) : Task.CompletedTask;

    /// <summary>Removes an installed skill after confirmation (Disconnect in Connections).</summary>
    public Task RemoveByIdAsync(string id) =>
        Workspace.Core.Skills.Installed().FirstOrDefault(skill => skill.Id == id) is { } skill ? RemoveAsync(skill) : Task.CompletedTask;

    /// <summary>Details, connect and sign-in for one catalog skill (used by the Teams setup).</summary>
    public Task ShowByIdAsync(string id) =>
        Workspace.Core.Skills.ManifestOf(id) is { } skill ? DetailsAsync(skill) : Task.CompletedTask;

    public Task ConnectByIdAsync(string id) =>
        Workspace.Core.Skills.Installed().FirstOrDefault(skill => skill.Id == id) is not { } installed ? ShowByIdAsync(id)
        : installed.Manifest.Auth?.Type == SkillAuthType.CliLogin ? new ConnectionSignInFlow(Window).RunSkillAsync(installed.Manifest)
        : installed.Manifest.Auth?.Type == SkillAuthType.ApiKey ? ConnectAsync(installed)
        : ShowByIdAsync(id);

    private async Task DetailsAsync(SkillManifest skill)
    {
        var installed = Workspace.Core.Skills.Installed().FirstOrDefault(item => item.Id == skill.Id);
        var state = Workspace.Core.Skills.State(skill, installed, Workspace.Settings.EnabledAgents);
        var (stateText, _) = ReadinessLook(state);
        var source = SourceText(skill);
        var account = skill.Auth switch
        {
            { Type: SkillAuthType.ApiKey } auth => $"{auth.Label}. Stored in {Workspace.Core.Platform.SecureStore.Mechanism}, passed to the tool as an environment variable, never shown again or logged. {auth.Note}",
            { Type: SkillAuthType.CliLogin } auth => $"{auth.Label}. The tool keeps its own sign-in; T-Rex never sees it.",
            _ => "No account needed.",
        };
        var body = Kit.Column(8,
            Kit.Text(skill.Description, "body"),
            Fact("Status", null, Kit.Text(stateText + (state.Detail.Length > 0 ? " - " + state.Detail : ""), "small")),
            Fact("Trust", SkillText.TrustExplanation(skill.Trust), Kit.Text(SkillText.Trust(skill.Trust), "small")),
            Fact("Author", null, Kit.Text(skill.Author, "small")),
            Fact("Licence", null, Kit.Text(skill.License, "small")),
            Fact("Cost", null, Kit.Text($"{SkillCosts.Label(SkillCosts.Of(skill))}: {SkillCosts.Explanation(SkillCosts.Of(skill))}" + (skill.Auth?.Type == SkillAuthType.ApiKey ? " Needs an API key from the service." : ""), "small")),
            Fact("Version", null, Kit.Text($"{skill.Version} (updated {skill.LastUpdated})", "small")),
            Fact("Source", null, Kit.Text(source, "small")),
            CatalogScanText.Line(skill) is { } scanLine ? Fact("Scan", CatalogScanText.Note, Kit.Text(string.Join("\n", new[] { scanLine, CatalogScanText.Findings(skill) }.Where(text => text.Length > 0)), "small")) : null,
            skill.Modes.Count > 0 ? Fact("Supported modes", "Only modes recorded in this package's pinned source. Include the command in your message to choose a mode.", Kit.Text(ModeText(skill), "small")) : null,
            ReviewedInstructions(skill),
            Fact("Works on", null, Kit.Text(string.Join(", ", skill.SupportedPlatforms), "small")),
            Kit.Column(4, Kit.Text("Agent access", "caption"), ProviderCompatibility(skill, installed)),
            Fact("May", null, Kit.Text(skill.Permissions.Count == 0 ? "Only change how agents write." : string.Join(", ", skill.Permissions.Select(SkillText.Permission)), "small")),
            Fact("Account", null, Kit.Text(account, "small")),
            Fact("Needs", null, Kit.Text(skill.RequiredTools.Count == 0 ? "Nothing else." : string.Join(", ", skill.RequiredTools.Select(tool => SkillManager.Tool(tool).Label)), "small")),
            Fact("Risk", null, Kit.Text($"{SkillText.Risk(skill)}. {skill.RiskNote} {skill.CompatibilityNote}".Trim(), "small")),
            skill.Popularity is { } popularity ? Fact("Popularity", null, Kit.Text($"{popularity.Label}: {popularity.Value:N0} ({popularity.AsOf})", "small")) : null);
        var buttons = new List<(string Label, Func<Task> Action)>();
        if (installed is null && state.Readiness == SkillReadiness.NotInstalled) buttons.Add(("Install", () => InstallAsync(skill)));
        if (installed is not null && skill.Auth?.Type == SkillAuthType.ApiKey)
        {
            var connected = Workspace.Core.Skills.HasAccountKey(installed.Id, installed.Manifest);
            buttons.Add((connected ? "Change key" : "Add key", () => ConnectAsync(installed)));
            if (connected && skill.Auth.Test is not null) buttons.Add(("Test connection", () => TestConnectionAsync(installed)));
            if (connected) buttons.Add(("Disconnect", () => { Workspace.Core.Skills.Disconnect(installed.Id, installed.Manifest); Refresh(); return Task.CompletedTask; }));
        }
        if (installed is not null && skill.Auth?.Type == SkillAuthType.CliLogin) buttons.Add(("Sign in", () => CliSignInAsync(skill)));
        if (skill.Auth?.SetupUrl is { Length: > 0 } setupUrl) buttons.Add(("Open provider setup", () => { Workspace.Core.Platform.OpenUrl(new Uri(setupUrl)); return Task.CompletedTask; }));
        foreach (var tool in state.MissingTools.Where(tool => tool.InstallUrl.Length > 0)) buttons.Add(($"Get {tool.Label}", () => { Workspace.Core.Platform.OpenUrl(new Uri(tool.InstallUrl)); return Task.CompletedTask; }));
        if (installed is not null) buttons.Add((installed.Enabled ? "Turn off" : "Turn on", () => { Workspace.Core.Skills.SetEnabled(installed.Id, !installed.Enabled); Refresh(); return Task.CompletedTask; }));
        if (installed is not null && Workspace.Core.Skills.AvailableUpdates().Any(update => update.Installed.Id == installed.Id)) buttons.Add(("Review update", () => UpdateOneAsync(installed)));
        if (installed is not null && Workspace.Core.Skills.HasRollback(installed.Id)) buttons.Add(("Restore previous version", async () =>
        {
            if (!await Window.ConfirmAsync("Restore previous skill version?", "T-Rex verifies the retained package and restores its previous permissions. No script runs and no file is downloaded.", "Restore", "Cancel")) return;
            try { Workspace.Core.Skills.Rollback(installed.Id); Refresh(); }
            catch (Exception error) when (error is SkillException or IOException or UnauthorizedAccessException) { await ShowSetupFailureAsync(error, "Rollback"); }
        }));
        if (installed is not null) buttons.Add(("Remove", () => RemoveAsync(installed)));
        if (skill.Homepage.StartsWith("https://", StringComparison.Ordinal)) buttons.Add(("Open source", () => { Workspace.Core.Platform.OpenUrl(new Uri(skill.Homepage)); return Task.CompletedTask; }));
        buttons.Add(("Close", () => Task.CompletedTask));
        var choice = await Window.Dialogs.ShowAsync(skill.Name, new ScrollViewer { Content = body, MaxHeight = 520 }, buttons.Select(button => button.Label).ToArray());
        if (choice >= 0 && choice < buttons.Count) await buttons[choice].Action();
    }

    /// <summary>A label and a wrapping value, for the details view.</summary>
    private static Control Fact(string label, string? note, TextBlock value)
    {
        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("140,*"), ColumnSpacing = 12 };
        grid.Children.Add(Kit.Text(label, "body"));
        value.TextWrapping = Avalonia.Media.TextWrapping.Wrap;
        var right = Kit.Column(2, value, note is { Length: > 0 } ? Kit.Text(note, "caption") : null);
        Grid.SetColumn(right, 1);
        grid.Children.Add(right);
        return grid;
    }

    private async Task InstallAsync(SkillManifest skill)
    {
        var compatibility = Workspace.Core.Skills.CheckCompatibility(skill, Workspace.Settings.EnabledAgents);
        var choices = new Dictionary<SkillPermission, PermissionChoice>();
        var list = Kit.Column(8);
        foreach (var permission in skill.Permissions)
        {
            // Installation is not a blanket permission grant, including reviewed skills.
            var choice = Workspace.Core.Skills.Installed().FirstOrDefault(item => item.Id == skill.Id)?.PermissionChoices.GetValueOrDefault(permission, PermissionChoice.AskEachTime) ?? PermissionChoice.AskEachTime;
            choices[permission] = choice;
            var captured = permission;
            var combo = Kit.Combo([(PermissionChoice.AlwaysAllow, "Always allow"), (PermissionChoice.AskEachTime, "Ask each time"), (PermissionChoice.Deny, "Don't allow")], choice, value => choices[captured] = value, 170);
            list.Children.Add(Kit.SettingRow(SkillText.Permission(permission), SkillText.IsHighRisk(permission) ? "Higher risk" : null, combo));
        }
        if (skill.Permissions.Count == 0) list.Children.Add(Kit.Text("This skill only changes how agents write. It needs no permission.", "small"));
        TextBox? keyBox = null;
        if (skill.Auth is { Type: SkillAuthType.ApiKey } auth)
        {
            keyBox = new TextBox { PasswordChar = '•', PlaceholderText = auth.Label + " (optional now)", MinWidth = 280 };
            AutomationProperties.SetName(keyBox, auth.Label);
            list.Children.Add(Kit.SettingRow(auth.Label, "Stored in " + Workspace.Core.Platform.SecureStore.Mechanism + ". Never logged or shown again. You can also add it later.", keyBox));
            if (!Workspace.Core.Platform.SecureStore.IsOsProtected) list.Children.Add(Kit.Badge("This system has no keyring: the key would be kept in a private file that is not encrypted.", Tone.Warning, Icons.Alert));
        }
        var body = Kit.Column(10,
            Kit.Text(skill.Description, "body"),
            Kit.Text("Install and globally enable in this T-Rex profile: " + Trex.Core.Runtime.Redactor.ForReading(Workspace.Core.Platform.Paths.Skills) + ". This does not attach it to a team, and does not give it access to a project. Permission choices below apply to this skill across the profile.", "small"),
            skill.Trust == SkillTrust.Community ? Kit.Badge("Community skill: reviewed less deeply than Official or T-Rex Curated skills. Risky permissions start as 'Ask each time'.", Tone.Warning, Icons.Alert) : null,
            Kit.Text("Size: " + Trex.Core.Integrations.ToolFits.For(skill, Workspace.Core.Computer).Line, "small"),
            Kit.Text($"From {skill.Author} ({SkillText.Trust(skill.Trust)}), licence {skill.License}. " + SourceText(skill), "small"),
            skill.Modes.Count > 0 ? Kit.Text(ModeText(skill), "small") : null,
            ReviewedInstructions(skill),
            skill.CompatibilityNote.Length > 0 ? Kit.Text(skill.CompatibilityNote, "small") : null,
            skill.RiskNote.Length > 0 ? Kit.Text(skill.RiskNote, "small") : null,
            compatibility.Warnings.Count > 0 ? Kit.Text(string.Join(" ", compatibility.Warnings), "small") : null,
            Kit.Text("What this skill may do", "body"),
            list);
        foreach (var text in body.Children.OfType<TextBlock>()) text.TextWrapping = Avalonia.Media.TextWrapping.Wrap;
        if (await Window.Dialogs.ShowAsync($"Install {skill.Name}?", body, ["Install", "Cancel"]) != 0) return;
        _busy.Add(skill.Id);
        RefreshCatalog();
        try
        {
            var installed = await Workspace.Core.Skills.InstallAsync(skill, choices, null, CancellationToken.None, ReviewSkillSecurityAsync);
            if (keyBox is not null && !string.IsNullOrWhiteSpace(keyBox.Text) && skill.Auth is { } auth2) Workspace.Core.Skills.SetSecret(installed.Id, auth2.Secret, keyBox.Text.Trim());
            var state = Workspace.Core.Skills.State(skill, installed, Workspace.Settings.EnabledAgents);
            Window.Toast("Skill installed", $"{skill.Name} is installed and enabled. Team attachment, permissions and tool tests are separate. {state.Detail}", ToastKind.Info);
            if (skill.Auth?.Type == SkillAuthType.CliLogin) await CliSignInAsync(skill);
        }
        catch (OperationCanceledException) { Window.Toast("Installation cancelled", skill.Name, ToastKind.Info); }
        catch (SkillException ex) { await ShowSetupFailureAsync(ex, "Install"); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { await ShowSetupFailureAsync(ex, "Install"); }
        catch (HttpRequestException) { await Window.Dialogs.MessageAsync("The skill was not installed", "The skill source could not be reached. Check your internet connection and try again."); }
        finally
        {
            _busy.Remove(skill.Id);
            Refresh();
        }
    }

    private static string ModeText(SkillManifest skill) => "Modes: " + string.Join(", ", skill.Modes)
        + (skill.InvocationCommand.Length > 0 ? ". Invoke " + skill.InvocationCommand + " <mode> in your message." : ".")
        + " Selection and supply do not guarantee model obedience.";

    private static Control? ReviewedInstructions(SkillManifest skill)
    {
        if (skill.Id != ReviewedSkillPackages.CavemanId) return null;
        var text = new TextBox
        {
            IsReadOnly = true, AcceptsReturn = true, TextWrapping = Avalonia.Media.TextWrapping.Wrap,
            Text = System.Text.Encoding.UTF8.GetString(ReviewedSkillPackages.Payload(skill, "SKILL.md")!),
            MaxHeight = 240,
        };
        AutomationProperties.SetName(text, "Reviewed skill instructions");
        return new Expander { Header = "Read exact reviewed instructions", Content = text, HorizontalAlignment = HorizontalAlignment.Stretch };
    }

    private async Task ConnectAsync(InstalledSkill skill)
    {
        if (skill.Manifest.Auth is not { Type: SkillAuthType.ApiKey } auth) { await CliSignInAsync(skill.Manifest); return; }
        var box = new TextBox { PasswordChar = '•', PlaceholderText = auth.Label, MinWidth = 300 };
        AutomationProperties.SetName(box, auth.Label);
        var body = Kit.Column(8,
            Kit.Text($"Paste your {auth.Label}. {auth.Note}", "body"),
            Kit.Text("Saved in " + Workspace.Core.Platform.SecureStore.Mechanism + (Workspace.Core.Platform.SecureStore.IsOsProtected ? "." : ". Warning: this system has no keyring, so the file is private to your user but not encrypted."), "small"),
            auth.SetupUrl.Length > 0 ? Kit.Button("Create a key on the provider's site", () => Workspace.Core.Platform.OpenUrl(new Uri(auth.SetupUrl)), "link", Icons.External) : null,
            box);
        if (await Window.Dialogs.ShowAsync($"Connect {skill.Manifest.Name}", body, ["Save", "Cancel"]) != 0 || string.IsNullOrWhiteSpace(box.Text)) return;
        Workspace.Core.Skills.SetSecret(skill.Id, auth.Secret, box.Text.Trim());
        box.Text = "";
        if (auth.Test is not null) await TestConnectionAsync(skill);
        else Window.Toast("Key saved", $"{skill.Manifest.Name} has a key configured. It has not been checked yet.", ToastKind.Info);
        Refresh();
    }

    private async Task TestConnectionAsync(InstalledSkill skill)
    {
        var (success, message) = await Workspace.Core.Skills.TestConnectionAsync(skill.Id, skill.Manifest, CancellationToken.None);
        Workspace.Core.ConnectionChecks.Record(new Trex.Core.Connections.ConnectionCheck
        {
            SkillId = skill.Id, Agent = "trex", Ok = success, ToolSeen = false,
            Configuration = "api-auth|" + skill.Id + "|" + skill.Manifest.Version, Message = message,
        });
        Workspace.NotifyConnectionsChanged();
        Window.Toast(success ? $"{skill.Manifest.Name}: account ready" : $"{skill.Manifest.Name}: not connected", message, success ? ToastKind.Success : ToastKind.Error);
    }

    /// <summary>Runs the tool's own sign-in (for example 'vercel login') in a visible terminal.</summary>
    private async Task CliSignInAsync(SkillManifest skill)
    {
        if (skill.Auth is not { Type: SkillAuthType.CliLogin } auth) return;
        await new ConnectionSignInFlow(Window).RunSkillAsync(skill);
        Refresh();
    }

    private async Task RemoveAsync(InstalledSkill skill)
    {
        var teams = Workspace.Settings.TeamSkills.Where(pair => pair.Value.Contains(skill.Id)).Select(pair => pair.Key).ToList();
        if (!await Window.ConfirmAsync($"Remove {skill.Manifest.Name}?", "Its files and any key saved for it are deleted." + (teams.Count > 0 ? " Affected teams: " + string.Join(", ", teams) + ". Their references remain visible for repair." : ""), "Remove", "Cancel")) return;
        try { Workspace.Core.Skills.Remove(skill.Id); }
        catch (SkillRemovalException ex) { Window.Toast("Skill not removed", ex.Message, ToastKind.Error); }
        Refresh();
    }

    // ----------------------------------------------------------- installed

    private void RefreshInstalled()
    {
        _installed.Children.Clear();
        var skills = Workspace.Core.Skills.Installed();
        // The tab says how many are installed, so a person can see they have none without opening it and guessing from an empty list.
        if (_installedTab is not null) _installedTab.Header = $"Installed ({skills.Count})";
        if (skills.Count == 0)
        {
            var total = Workspace.Core.Skills.Catalog().Skills.Count;
            _installed.Children.Add(Kit.EmptyState(Icons.Skills, "No installed skills",
                "Nothing is installed in this profile yet. Global enablement, team attachment and request selection are separate choices you make after installing.",
                Kit.Button($"Browse the {total} skills", () => { if (_tabs is not null) _tabs.SelectedIndex = 1; }, "primary", Icons.Download)));
            return;
        }
        foreach (var skill in skills)
        {
            try { _installed.Children.Add(InstalledCard(skill)); }
            catch (Exception ex) { Workspace.Core.Log.Error("skill_card_failed", ex, new { id = skill.Id }); }
        }
    }

    private Control InstalledCard(InstalledSkill skill)
    {
        var id = skill.Id;
        var state = Workspace.Core.Skills.State(skill.Manifest, skill, Workspace.Settings.EnabledAgents);
        var (stateText, stateTone) = StateLook(state, skill);
        var toggle = new ToggleSwitch { IsChecked = skill.Enabled, OnContent = "", OffContent = "" };
        AutomationProperties.SetName(toggle, $"Enable {skill.Manifest.Name}");
        toggle.IsCheckedChanged += (_, _) => { Workspace.Core.Skills.SetEnabled(id, toggle.IsChecked == true); Refresh(); };
        var header = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto") };
        header.Children.Add(Kit.Column(2,
            Kit.Row(8, Kit.Text(skill.Manifest.Name, "subtitle"), Kit.Badge(SkillText.Trust(skill.Manifest.Trust), TrustTone(skill.Manifest.Trust), Icons.Shield), Kit.Badge(stateText, stateTone)),
            Kit.Text($"{skill.Manifest.Author} · v{skill.Manifest.Version} · installed {Kit.Ago(skill.InstalledAt)}", "caption")));
        Grid.SetColumn(toggle, 1);
        header.Children.Add(toggle);
        var permissions = Kit.Column(4);
        foreach (var (permission, choice) in skill.PermissionChoices)
        {
            var captured = permission;
            permissions.Children.Add(Kit.SettingRow(SkillText.Permission(permission), null,
                Kit.Combo([(PermissionChoice.AlwaysAllow, "Always allow"), (PermissionChoice.AskEachTime, "Ask each time"), (PermissionChoice.Deny, "Don't allow")], choice, value => { Workspace.Core.Skills.SetPermission(id, captured, value); Refresh(); }, 170)));
        }
        var actions = new WrapPanel();
        void Add(Control? control) { if (control is null) return; control.Margin = new Thickness(0, 0, 8, 6); actions.Children.Add(control); }
        Add(Kit.Button("Stop using", () => { Workspace.SetSkillOverride(id, false); Refresh(); }, "subtle", Icons.Close));
        if (skill.Manifest.Auth?.Type == SkillAuthType.ApiKey)
        {
            var connected = Workspace.Core.Skills.HasAccountKey(id, skill.Manifest);
            Add(Kit.Button(connected ? "Change key" : "Add key", () => _ = ConnectAsync(skill), connected ? "subtle" : "primary", Icons.Shield));
            if (connected && skill.Manifest.Auth.Test is not null) Add(Kit.Button("Test connection", () => _ = TestConnectionAsync(skill), "subtle", Icons.Check));
            if (connected) Add(Kit.Button("Disconnect", () => { Workspace.Core.Skills.Disconnect(id, skill.Manifest); Refresh(); }, "subtle"));
        }
        else if (skill.Manifest.Auth?.Type == SkillAuthType.CliLogin) Add(Kit.Button("Sign in", () => _ = CliSignInAsync(skill.Manifest), "subtle", Icons.Shield));
        foreach (var tool in state.MissingTools.Where(tool => tool.InstallUrl.Length > 0)) Add(Kit.Button($"Get {tool.Label}", () => Workspace.Core.Platform.OpenUrl(new Uri(tool.InstallUrl)), "subtle", Icons.External));
        if (skill.Folder.Length > 0) Add(Kit.Button($"Show in {Workspace.Core.Platform.FileManagerName}", () => Workspace.Core.Platform.RevealInFileManager(skill.Folder), "subtle", Icons.External));
        if (skill.Manifest.Homepage.StartsWith("https://", StringComparison.Ordinal)) Add(Kit.Button("Source", () => Workspace.Core.Platform.OpenUrl(new Uri(skill.Manifest.Homepage)), "subtle", Icons.External));
        Add(Kit.Button("Remove", () => _ = RemoveAsync(skill), "subtle danger", Icons.Trash));
        var body = Kit.Column(8, header,
            skill.DisabledReason.Length > 0 ? Kit.Badge(skill.DisabledReason, Tone.Danger, Icons.Alert) : null,
            state.Readiness is SkillReadiness.AccountRequired or SkillReadiness.DependencyMissing or SkillReadiness.AgentIncompatible ? Kit.Text(state.Detail, "small") : null,
            Kit.Text(skill.Manifest.Description, "small"),
            Kit.Text(RelationshipText(skill.Id), "caption"),
            new Expander { Header = "Permissions", Content = permissions, HorizontalAlignment = HorizontalAlignment.Stretch },
            actions);
        return Kit.Card(body);
    }

    private static readonly string[] ProviderKeywords = ["routing", "router", "routers", "provider", "providers", "gateway", "gateways"];

    /// <summary>
    /// Whether a search shows a router or provider card: the term is in its name or notes, or the
    /// whole term is one of the routing keywords. A fragment such as "out" no longer matches.
    /// </summary>
    internal static bool ProviderMatches(string query, string name, string notes) =>
        query.Length > 1 && (name.Contains(query, StringComparison.OrdinalIgnoreCase) || notes.Contains(query, StringComparison.OrdinalIgnoreCase)
            || ProviderKeywords.Contains(query.Trim(), StringComparer.OrdinalIgnoreCase));

    private void RefreshUpdates()
    {
        _updates.Children.Clear();
        var updates = Workspace.Core.Skills.AvailableUpdates();
        var auto = new ToggleSwitch { IsChecked = Workspace.Settings.AutoUpdateSkills, OnContent = "", OffContent = "" };
        auto.IsCheckedChanged += (_, _) => { Workspace.Settings.AutoUpdateSkills = auto.IsChecked == true; Workspace.SaveSettings(); };
        _updates.Children.Add(Kit.SettingRow("Update curated skills automatically", "Updates come with new T-Rex catalogs and are verified the same way as installs.", auto));
        if (updates.Count == 0) { _updates.Children.Add(Kit.Text("All installed skills are up to date.", "small")); return; }
        _updates.Children.Add(Kit.Button($"Review updates ({updates.Count})", async () =>
        {
            var chosen = await ReviewUpdatesAsync();
            if (chosen is null || chosen.Count == 0) return;
            try { var count = await Workspace.Core.Skills.UpdateAsync(chosen, null, CancellationToken.None, ReviewSkillSecurityAsync); Window.Toast("Skills updated", $"{count} updated.", ToastKind.Success); }
            catch (OperationCanceledException) { Window.Toast("Update cancelled", "", ToastKind.Info); }
            catch (Exception ex) when (ex is SkillException or IOException or UnauthorizedAccessException) { await ShowSetupFailureAsync(ex, "Update"); }
            Refresh();
        }, "primary", Icons.Download));
        foreach (var (installed, available) in updates)
            _updates.Children.Add(Kit.Card(Kit.Column(4, Kit.Text($"{available.Name}: {installed.Manifest.Version} -> {available.Version}", "body"), Kit.Text(available.ReleaseNotes, "small")), 12));
    }

    /// <summary>
    /// The update preview: every skill with an update, what it is now and what it becomes, with a check box each.
    /// Returns the ids to update, or null when the person cancels. Nothing is downloaded here.
    /// </summary>
    internal async Task<IReadOnlyList<string>?> ReviewUpdatesAsync()
    {
        var updates = Workspace.Core.Skills.AvailableUpdates();
        if (updates.Count == 0) { Window.Toast("Up to date", "No skill has an update.", ToastKind.Info); return null; }
        var boxes = new List<(string Id, CheckBox Box)>();
        var list = Kit.Column(8);
        foreach (var (installed, available) in updates)
        {
            var box = new CheckBox { IsChecked = true, Content = available.Name };
            AutomationProperties.SetName(box, "Update: " + available.Name);
            boxes.Add((installed.Id, box));
            var from = installed.Manifest.Version;
            var to = available.Version;
            var notes = Kit.Text(available.ReleaseNotes.Length > 0 ? available.ReleaseNotes : "No release notes were published.", "small", "Text2Brush");
            notes.TextWrapping = Avalonia.Media.TextWrapping.Wrap;
            list.Children.Add(Kit.Card(Kit.Column(4, box, Kit.Text($"Now {from}  ->  New {to}", "caption"), notes), 12));
        }
        var body = Kit.Column(10, Kit.Text("Choose the skills to update. Your enabled state and permissions are kept. Nothing is downloaded until you confirm.", "small"),
            new ScrollViewer { Content = list, MaxHeight = 420 });
        var choice = await Window.Dialogs.ShowAsync($"{updates.Count} skill update{(updates.Count == 1 ? "" : "s")} available", body, ["Update selected", "Update all", "Cancel"], defaultIndex: 2);
        return choice switch
        {
            0 => boxes.Where(item => item.Box.IsChecked == true).Select(item => item.Id).ToList(),
            1 => boxes.Select(item => item.Id).ToList(),
            _ => null,
        };
    }

    // ------------------------------------------------------------ your own

    internal Task<bool> ReviewSkillSecurityAsync(string folder, CancellationToken token) =>
        Avalonia.Threading.Dispatcher.UIThread.InvokeAsync(() => ReviewSkillSecurityOnUiAsync(folder, token));

    private async Task<bool> ReviewSkillSecurityOnUiAsync(string folder, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var scanner = Workspace.Core.SkillScanner;
        if (Workspace.Core.Skills.SafeMode || scanner.Installed is null)
        {
            // The first question is the useful one: fetch the scanner. Skipping the review is a separate second step that says what
            // skipping costs, so the obvious button cannot walk a person past an unreviewed install.
            var install = await Window.ConfirmAsync("Review this skill before it installs?",
                "Skills can contain unsafe instructions or scripts. The optional scanner, Cisco Skill Scanner 2.3.2, is 107 pinned packages from PyPI: choosing it downloads those packages (" + Trex.Core.Integrations.ToolFits.ForExtension("cisco-skill-scanner", Workspace.Core.Computer).SizeText + ") and installs them on this computer, and then this skill is checked. Nothing is downloaded unless you choose it, and you can install this skill without a scan.",
                "Install the scanner and scan", "Skip the scan");
            if (install)
            {
                try { await scanner.InstallAsync(token); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException or Trex.Core.Connections.InstallFailedException)
                {
                    return await Window.ConfirmAsync("The scanner could not be installed",
                        Trex.Core.Runtime.Redactor.Redact(ex.Message) + "\n\nThe skill has not been reviewed. Continue only if you trust its source.",
                        "Install without scanning", "Cancel");
                }
                if (scanner.Installed is null)
                    return await Window.ConfirmAsync("The scanner is not ready",
                        "Cisco Skill Scanner was not installed, so this skill has not been reviewed. Continue only if you trust its source.",
                        "Install without scanning", "Cancel");
            }
            else
                return await Window.ConfirmAsync("Install without a scan?",
                    "The skill has not been reviewed. It may contain unsafe instructions or scripts. Continue only if you trust its source.",
                    "Install without scanning", "Cancel");
        }
        if (!Workspace.Settings.AutoScanSkills && !await Window.ConfirmAsync("Scan this skill?",
                "Cisco Skill Scanner checks the staged files locally before installation.", "Scan", "Review skip option"))
            return await Window.ConfirmAsync("Skip security scan?",
                "The skill may contain unsafe instructions or scripts. Continue only if you trust its source.", "Install without scanning", "Cancel");
        SkillScanReport report;
        try { report = await scanner.ScanAsync(folder, token); }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException or InvalidOperationException or System.Text.Json.JsonException)
        {
            return await Window.ConfirmAsync("Security scan incomplete", Trex.Core.Runtime.Redactor.Redact(ex.Message) +
                "\n\nThe skill has not been reviewed. Continue only if you trust its source.", "Install without a complete scan", "Cancel");
        }
        token.ThrowIfCancellationRequested();
        var findings = report.Findings.Take(12).Select(finding =>
            $"{finding.Severity} · {finding.Title}\n{finding.File}\n{finding.Recommendation}");
        var summary = report.Findings.Count == 0 ? "No known risks detected. A clean scan does not guarantee safety."
            : $"{report.Findings.Count} findings. Review the source and resolve severe findings before installing.\n\n" + string.Join("\n\n", findings);
        if (report.Findings.Count > 12) summary += $"\n\nShowing 12 of {report.Findings.Count} findings.";
        return await Window.ConfirmAsync("Skill security review", summary, "Install skill", "Cancel");
    }

    internal Control AddOwnPanel(Action changed) => BuildAddOwn(changed);

    private Control BuildAddOwn(Action? changed = null)
    {
        var url = new TextBox { PlaceholderText = "https://github.com/owner/repo/tree/main/skills/my-skill", MinWidth = 240 };
        AutomationProperties.SetName(url, "GitHub folder link");
        var status = Kit.Text("", "small");
        var fromGitHub = Kit.Card(Kit.Column(8,
            Kit.Text("From a GitHub folder", "subtitle"),
            Kit.Text("Skills you add yourself are not reviewed by T-Rex. T-Rex pins the exact version you install and warns you if its files change later.", "small"),
            Kit.Row(8, url, Kit.Button("Add", async () =>
            {
                status.Text = "Downloading...";
                try
                {
                    // External source: the one install dialog shows the link, the exact commit and the content hash before anything is installed.
                    var link = (url.Text ?? "").Trim();
                    var request = new Trex.Core.Installs.InstallRequest(Trex.Core.Installs.InstallKind.GitHubSkill, "github:" + link, link.TrimEnd('/').Split('/').LastOrDefault() ?? "skill", link, "you");
                    var outcome = await Workspace.Core.Installs.RunAsync(request, Trex.Core.Installs.GitHubSkillInstall.Actions(Workspace.Core.Skills, ReviewSkillSecurityAsync), Workspace.Access, Workspace.Project?.Path ?? "", CancellationToken.None);
                    status.Text = outcome.Status == Trex.Core.Installs.InstallStatus.Installed ? $"Added {request.Name}. It is off-limits for commands until you allow them." : outcome.Message; Refresh(); changed?.Invoke(); }
                catch (OperationCanceledException) { status.Text = "Import cancelled."; }
                catch (SkillException ex) { status.Text = ex.Message; }
            }, "primary")), status));
        var fromFolder = Kit.Card(Kit.Column(8,
            Kit.Text("From a folder on this computer", "subtitle"),
            Kit.Text("The folder must contain a SKILL.md file. It is copied into T-Rex.", "small"),
            Kit.Button("Choose folder...", async () =>
            {
                var folders = await Window.StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions { Title = "Choose a skill folder" });
                if (folders.FirstOrDefault()?.TryGetLocalPath() is not { } path) return;
                try { var skill = await Workspace.Core.Skills.AddFromFolderAsync(path, CancellationToken.None, ReviewSkillSecurityAsync); Window.Toast("Skill added", skill.Manifest.Name, ToastKind.Success); Refresh(); changed?.Invoke(); }
                catch (SkillException ex) { await Window.Dialogs.MessageAsync("The skill was not added", "Nothing was added to your skills.\n\n" + ex.Message); }
            }, "", Icons.Folder)));
        var fromZip = Kit.Card(Kit.Column(8,
            Kit.Text("Import a skill package (.zip)", "subtitle"),
            Kit.Text("Packages are unpacked safely: no paths outside the skill, no links, 20 MB limit.", "small"),
            Kit.Button("Choose file...", async () =>
            {
                var files = await Window.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions { Title = "Choose a skill package", FileTypeFilter = [new FilePickerFileType("Skill package") { Patterns = ["*.zip"] }] });
                if (files.FirstOrDefault()?.TryGetLocalPath() is not { } path) return;
                try { var skill = await Workspace.Core.Skills.ImportPackageAsync(path, CancellationToken.None, ReviewSkillSecurityAsync); Window.Toast("Skill added", skill.Manifest.Name, ToastKind.Success); Refresh(); changed?.Invoke(); }
                catch (SkillException ex) { await Window.Dialogs.MessageAsync("The package was not imported", "Nothing was imported.\n\n" + ex.Message); }
            }, "", Icons.Download)));
        var name = new TextBox { PlaceholderText = "Name" };
        var command = new TextBox { PlaceholderText = "Command, e.g. npx" };
        var args = new TextBox { PlaceholderText = "Arguments, e.g. -y some-mcp-server@1.2.3" };
        var secretName = new TextBox { PlaceholderText = "Secret variable name (optional), e.g. API_KEY" };
        var secretValue = new TextBox { PlaceholderText = "Secret value (stored in the system keychain)", PasswordChar = '•' };
        foreach (var (box, label) in new[] { (name, "Tool name"), (command, "Command"), (args, "Arguments"), (secretName, "Secret variable name"), (secretValue, "Secret value") }) AutomationProperties.SetName(box, label);
        var mcp = Kit.Card(Kit.Column(8,
            Kit.Text("Add a connected tool", "subtitle"),
            Kit.Text("For advanced users. The server runs with your account when an authorized agent uses it through a connected tool or the T-Rex gateway. Pin a version in the arguments.", "small"),
            name, command, args, secretName, secretValue,
            Kit.Button("Add server", async () =>
            {
                try
                {
                    var secrets = new Dictionary<string, string>();
                    if (!string.IsNullOrWhiteSpace(secretName.Text) && !string.IsNullOrWhiteSpace(secretValue.Text)) secrets[secretName.Text.Trim()] = secretValue.Text.Trim();
                    var skill = Workspace.Core.Skills.AddMcpServer((name.Text ?? "").Trim(), (command.Text ?? "").Trim(), (args.Text ?? "").Split(' ', StringSplitOptions.RemoveEmptyEntries), secrets);
                    secretValue.Text = "";
                    Window.Toast("MCP server added", skill.Manifest.Name + " (asks before each use)", ToastKind.Success);
                    Refresh(); changed?.Invoke();
                }
                catch (SkillException ex) { await Window.Dialogs.MessageAsync("The tool was not added", "Nothing was added to your tools.\n\n" + ex.Message); }
            }, "primary", Icons.Plus)));
        var sources = Kit.Column(6, Kit.Text("Reviewed source references", "subtitle"),
            Kit.Text("These links identify legitimate publishers and a format specification. They do not authorize installation, execution or account access. Review the selected folder before importing.", "small"));
        foreach (var source in SkillSources.Reviewed)
        {
            sources.Children.Add(Kit.Button(source.Publisher + " · checked " + source.CheckedOn, () => Workspace.Core.Platform.OpenUrl(new Uri(source.Url)), "link", Icons.External));
            sources.Children.Add(Kit.Text(source.Format + ". " + source.Limitation, "caption"));
        }
        // The decision to scan is made here, beside the ways a skill gets added, so it is visible where it applies.
        var automatic = new CheckBox { Content = "Scan skills automatically before installation", IsChecked = Workspace.Settings.AutoScanSkills };
        AutomationProperties.SetName(automatic, "Scan skills automatically before installation");
        automatic.IsCheckedChanged += (_, _) => { Workspace.Settings.AutoScanSkills = automatic.IsChecked == true; Workspace.SaveSettings(); };
        var scanCard = Kit.Card(Kit.Column(8,
            Kit.Text("Before a skill installs", "subtitle"),
            Kit.Text("Cisco Skill Scanner checks the staged files on this computer before anything is installed. With this on, every install is checked without asking; with it off, each install asks first.", "small"),
            automatic));
        var hostedName = new TextBox { PlaceholderText = "Name, e.g. Notion" };
        var hostedUrl = new TextBox { PlaceholderText = "Address, e.g. https://mcp.example.com/mcp" };
        var hostedScopes = new TextBox { PlaceholderText = "Scopes from its documentation, space separated (optional)" };
        foreach (var (box, label) in new[] { (hostedName, "Name"), (hostedUrl, "Server address"), (hostedScopes, "Scopes") }) AutomationProperties.SetName(box, label);
        var hosted = Kit.Card(Kit.Column(8,
            Kit.Text("Connect a hosted tool by signing in", "subtitle"),
            Kit.Text("For a hosted server that signs you in through the provider instead of taking a pasted key. T-Rex opens the provider's page in your browser and your password stays there. You need a client id from the provider, and the secret when it issues one.", "small"),
            hostedName, hostedUrl, hostedScopes,
            Kit.Button("Sign in and connect", async () =>
            {
                var seed = new McpOAuthPanel.Seed((hostedName.Text ?? "").Trim(), (hostedUrl.Text ?? "").Trim(),
                    "Connected by signing in to the provider.", (hostedScopes.Text ?? "").Split(' ', StringSplitOptions.RemoveEmptyEntries));
                if (await new McpOAuthPanel(Window).AddAsync(seed) is null) return;
                Refresh(); changed?.Invoke();
            }, "primary", Icons.External)));
        return Kit.Column(12, scanCard, sources, fromGitHub, fromFolder, fromZip, hosted, mcp);
    }
}
