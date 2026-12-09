using Trex.Core.Orchestration;
using Trex.Core.Settings;
using Trex.Desktop.Ui;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia;
using Avalonia.Markup.Xaml.MarkupExtensions;
using Avalonia.Media;

namespace Trex.Desktop.Pages;

/// <summary>Approval mode and what agents may do, in plain words. Used in Home (composer) and Settings.</summary>
public static class PermissionsView
{
    /// <summary>
    /// The rows that switch the given setting, found by what each row changes rather than by its label,
    /// so renaming a label never changes which rows a dialog offers.
    /// </summary>
    internal static IEnumerable<(string Label, string Help, Func<PermissionSettings, bool> Get, Action<PermissionSettings, bool> Set)> ItemsFor(
        params Func<PermissionSettings, bool>[] settings) =>
        settings.SelectMany(setting => Items.Where(item => Switches(item.Set, setting)).Take(1));

    private static bool Switches(Action<PermissionSettings, bool> set, Func<PermissionSettings, bool> setting)
    {
        var probe = new PermissionSettings();
        set(probe, false);
        var off = setting(probe);
        set(probe, true);
        return !off && setting(probe);
    }

    public static (string Label, string Help, Func<PermissionSettings, bool> Get, Action<PermissionSettings, bool> Set)[] Items { get; } =
    [
        ("Read files", "Agents may open and read files in the project.", p => p.ReadFiles, (p, v) => p.ReadFiles = v),
        ("Read files outside the project", "Agents may read files in the folders you list below. For any other folder, T-Rex asks you first.", p => p.ReadOutsideProject, (p, v) => p.ReadOutsideProject = v),
        ("Read the whole computer", "Agents may read any folder outside the project without asking first. Keys, cloud credentials, the agents' own sign-in files, browser profiles, password stores and T-Rex's own secret store are never read by T-Rex. An agent's own shell is not intercepted: with Full Access, or a Full level for that agent, it can read any file your account can.", p => p.ReadWholeComputer, (p, v) => p.ReadWholeComputer = v),
        ("Write project files", "Agents may create and change files inside the project. T-Rex saves a snapshot first when the project uses Git.", p => p.WriteProject, (p, v) => p.WriteProject = v),
        ("Run commands", "Agents may run programs such as tests, builds and local servers. Off: agents cannot run commands.", p => p.RunCommands, (p, v) => p.RunCommands = v),
        ("Browser", "Agents may open pages in a real browser, click and type there (your own local pages included).", p => p.Browser, (p, v) => p.Browser = v),
        ("Computer control", "An agent may see the screen and use the mouse and keyboard. You can take over or stop at any time.", p => p.ComputerControl, (p, v) => p.ComputerControl = v),
        ("Network", "Agents may use the internet and servers on this computer.", p => p.Network, (p, v) => p.Network = v),
        ("Use connected tools", "Agents may use the tools you connected. Off: no connected tools for any agent.", p => p.McpTools, (p, v) => p.McpTools = v),
        ("External communication", "Agents may send emails or messages. Even when on, T-Rex asks before each send that goes through its own tools; a command an agent runs in its own shell does not pass through them.", p => p.ExternalCommunication, (p, v) => p.ExternalCommunication = v),
        ("Destructive actions", "Agents may delete significant data. Even when on, T-Rex asks before each deletion that goes through its own tools; a command an agent runs in its own shell does not pass through them.", p => p.DestructiveActions, (p, v) => p.DestructiveActions = v),
    ];

    /// <summary>The plain sentence that says how the AI may work in this project right now.</summary>
    internal static string ProfileState(bool hasProject, bool safeMode, bool fullAccess, bool canWrite, bool writePermission, bool savedWriteApproval = false) =>
        !hasProject ? "Open a project to choose how the AI works in it."
        : safeMode ? "Project profiles are unavailable in Safe Mode."
        : fullAccess ? "The AI can change files in this project without asking each time."
        // A saved project approval means it does not ask, so the sentence says so: the summary is read off the saved state, never written as a constant
        // that the saved approvals two sections down then contradict.
        : savedWriteApproval && canWrite ? "The AI can change files in this project without asking each time: you saved that approval for this project."
        : canWrite ? "The AI can change files in this project, and asks before anything risky."
        : "This project is read-only: the AI cannot change its files.";

    /// <summary>The reason a profile button cannot be pressed, shown directly under the buttons.</summary>
    internal static string ProfileReason(bool hasProject, bool safeMode, bool writePermission) =>
        !hasProject ? "Open a project first."
        : safeMode ? "Restart without Safe Mode to change this."
        : !writePermission ? "Turn on \"Write project files\" below first."
        : "";

    /// <summary>
    /// Why the Full Access switch cannot be pressed, in plain words, with the way to clear it. Empty when it can be pressed. The switch's
    /// enabled state reads this and nothing else, so the sentence and the button cannot disagree; the shared blockers come from
    /// <see cref="FullAccessPolicy.BlockedReason"/>, which the terminal and the toast read too, so the page cannot refuse what they allow.
    /// </summary>
    internal static string FullAccessReason(ProjectProfile? project, TrexSettings settings, bool safeMode) =>
        project is null ? "Open a project first."
        : FullAccessPolicy.BlockedReason(settings, safeMode, project);

    /// <summary>
    /// What the Full Access switch promises, then what it costs, in the words of the grant itself. The promise used to be the whole sentence:
    /// "without asking each time" says nothing about any command or script, the network, or the native agents running at their Full level with
    /// their checks off, so a person read the soft half and met the rest in a dialog.
    /// </summary>
    internal const string FullAccessRowHelp =
        "Let the AI work here without asking each time. Payments, passwords and publishing still ask when they go through T-Rex's own tools. "
        + FullAccessPolicy.GrantConsequences + " T-Rex's own tools still never read its keys or secret store.";

    /// <summary>
    /// Whether this project holds a saved approval that lets file changes through without asking: a project or provider scope for the write capability,
    /// in this project. The profile sentence and the saved approvals list read the same records, so they cannot say different things.
    /// </summary>
    internal static bool SavedWriteApproval(Workspace workspace) =>
        workspace.Project is not null && workspace.ScopedApprovals.Any(grant =>
            grant.Capability == "write-project"
            && grant.Scope is ApprovalScope.Project or ApprovalScope.ProviderInProject
            && Trex.Core.Sessions.SessionStore.SamePath(grant.Project, workspace.Project.Path));

    /// <summary>
    /// The mode in force, drawn as a filled chip rather than a button: the strongest thing on the line, full opacity, and nothing to press.
    /// </summary>
    private static Control ModeChip(string label)
    {
        var text = new TextBlock { Text = label, FontWeight = FontWeight.SemiBold, VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center };
        text.Classes.Add("body");
        text.Bind(TextBlock.ForegroundProperty, new DynamicResourceExtension("AccentTextBrush"));
        var chip = new Border
        {
            CornerRadius = new CornerRadius(6), Padding = new Thickness(12, 6), MinHeight = 32, Child = text,
            VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center,
        };
        chip.Bind(Border.BackgroundProperty, new DynamicResourceExtension("AccentBrush"));
        AutomationProperties.SetName(chip, label);
        return chip;
    }

    /// <summary>The approval mode choice and the permission switches, saved as they change.</summary>
    public static Control Build(Workspace workspace, Action? changed = null, bool commitOnDone = false,
        IDictionary<string, (ApprovalScope From, ApprovalScope To, string Project)>? pending = null)
    {
        var group = Guid.NewGuid().ToString("N");
        var modes = Kit.Column(6);
        var fullAccess = new Button();
        var fullAccessWhy = Kit.Text("", "small", "Text3Brush");
        fullAccessWhy.TextWrapping = TextWrapping.Wrap;
        fullAccessWhy.IsVisible = false;
        AutomationProperties.SetName(fullAccess, "Full Access for this folder");
        var projectProfile = Kit.Text("", "body");
        var profileReason = Kit.Text("", "small", "Text2Brush");
        var readOnly = new Button { Content = "Read Only", Classes = { "modeQuiet" } };
        var projectWrite = new Button { Content = "Project Write", Classes = { "modeQuiet" } };
        // The mode in force is not a button at all: it is a chip that says what is on, so it cannot look pressable, answer the pointer, or pick up the
        // disabled look that made the real state the faintest thing on the line.
        var modeLine = new StackPanel { Orientation = Avalonia.Layout.Orientation.Horizontal, Spacing = 8 };
        AutomationProperties.SetName(readOnly, "Read Only");
        AutomationProperties.SetName(projectWrite, "Project Write");
        void SetProjectMode(bool allow)
        {
            workspace.SetProjectWriteAccess(allow);
            RefreshProfiles();
            changed?.Invoke();
        }
        void RefreshProfiles()
        {
            var canChoose = workspace.Project is not null && !workspace.Core.SafeMode;
            var canWrite = canChoose && workspace.Project!.AllowWrites != false && workspace.Settings.Permissions.WriteProject;
            readOnly.IsEnabled = canChoose && workspace.Project!.AllowWrites != false;
            projectWrite.IsEnabled = canChoose && workspace.Project!.AllowWrites == false && workspace.Settings.Permissions.WriteProject;
            // The mode the person is in is the strongest thing on the line; the mode they are not in is a muted button that answers the pointer. Before
            // this the active mode was a disabled grey capsule at 45% opacity while the inactive one was the legible, hoverable one.
            var writing = canChoose && workspace.Project!.AllowWrites != false;
            modeLine.Children.Clear();
            modeLine.Children.Add(writing ? readOnly : ModeChip("Read Only"));
            modeLine.Children.Add(writing ? ModeChip("Project Write") : projectWrite);
            // One plain sentence of the current state, then the reason a button cannot be pressed, right under it.
            projectProfile.Text = ProfileState(workspace.Project is not null, workspace.Core.SafeMode, workspace.FullAccessActive, canWrite,
                workspace.Settings.Permissions.WriteProject, SavedWriteApproval(workspace));
            var reason = ProfileReason(workspace.Project is not null, workspace.Core.SafeMode, workspace.Settings.Permissions.WriteProject);
            profileReason.Text = reason;
            profileReason.IsVisible = reason.Length > 0;
            fullAccess.Content = workspace.FullAccessActive ? "Turn off Full Access" : "Turn on Full Access";
            // One reason, read by the button and shown under it: the state and the sentence cannot drift apart.
            var fullAccessReason = FullAccessReason(workspace.Project, workspace.Settings, workspace.Core.SafeMode);
            fullAccess.IsEnabled = fullAccessReason.Length == 0;
            fullAccessWhy.Text = fullAccessReason;
            fullAccessWhy.IsVisible = fullAccessReason.Length > 0;
        }
        readOnly.Click += (_, _) => SetProjectMode(false);
        projectWrite.Click += (_, _) => SetProjectMode(true);
        RefreshProfiles();
        fullAccess.Click += async (_, _) =>
        {
            await workspace.SetFullAccessAsync(!workspace.FullAccessActive);
            RefreshProfiles();
            changed?.Invoke();
        };
        foreach (var mode in new[] { ApprovalMode.AskEveryTime, ApprovalMode.AlwaysApproveSafeWorkspace, ApprovalMode.Smart })
        {
            var description = Kit.Text(ApprovalRules.ModeDescription(mode), "caption");
            description.TextWrapping = TextWrapping.Wrap;
            var radio = new RadioButton { GroupName = group, IsChecked = workspace.Settings.Approvals.Mode == mode, Content = Kit.Column(0, Kit.Text(ApprovalRules.ModeLabel(mode), "body"), description) };
            var value = mode;
            radio.IsCheckedChanged += (_, _) => { if (radio.IsChecked == true) { workspace.SetApprovalMode(value); RefreshProfiles(); changed?.Invoke(); } };
            AutomationProperties.SetName(radio, ApprovalRules.ModeLabel(mode));
            modes.Children.Add(radio);
        }
        var switches = Kit.Column(4);
        foreach (var (label, help, get, set) in Items)
        {
            var toggle = new ToggleSwitch { IsChecked = get(workspace.Settings.Permissions), OnContent = "On", OffContent = "Off" };
            AutomationProperties.SetName(toggle, label);
            toggle.IsCheckedChanged += async (_, _) =>
            {
                var enabled = toggle.IsChecked == true;
                set(workspace.Settings.Permissions, enabled);
                if (label == "Write project files" && !enabled) workspace.RevokeFullAccessEverywhere();
                workspace.SaveSettings();
                RefreshProfiles();
                changed?.Invoke();
            };
            switches.Children.Add(Kit.SettingRow(label, help, toggle));
        }
        var folders = new TextBox { AcceptsReturn = true, TextWrapping = TextWrapping.NoWrap, MinHeight = 60, Text = string.Join(Environment.NewLine, workspace.Settings.Permissions.OutsideFolders),
            PlaceholderText = "One folder per line, for example C:\\Logs or ~/Documents/reports" };
        AutomationProperties.SetName(folders, "Folders outside the project agents may read");
        folders.LostFocus += (_, _) =>
        {
            workspace.Settings.Permissions.OutsideFolders = OutsideFolderList(folders.Text);
            workspace.SaveSettings();
            changed?.Invoke();
        };
        var enforced = Kit.Text(OutsideReadNote, "caption");
        enforced.TextWrapping = TextWrapping.Wrap;
        switches.Children.Add(Kit.SettingRow("Folders outside the project agents may read", "Read only. T-Rex gives agents read-only copies of these files.", folders));
        switches.Children.Add(enforced);
        // The exception to the promise is read first, on its own line; the longer explanation of the promise follows it.
        var exception = Kit.Text(Trex.Core.Orchestration.ApprovalPromises.Exception, "small", "TextBrush");
        exception.FontWeight = FontWeight.SemiBold;
        var always = Kit.Column(4, Kit.Text(Trex.Core.Orchestration.ApprovalPromises.Headline, "small"), exception,
            Kit.Text(Trex.Core.Orchestration.ApprovalPromises.Detail, "caption"));
        return Kit.Column(10, Kit.Text("How the AI may work in this project", "subtitle"), projectProfile, modeLine, profileReason,
            Kit.Text("Approval mode", "subtitle"), modes,
            // The promise text describes what the switch does, and read on its own it sounds like what is already happening. A row
            // that says "Off." first cannot be mistaken for the current state (trial: a new install read it as already on).
            Kit.SettingRow("Full Access for this folder", workspace.FullAccessActive ? FullAccessRowHelp : "Off. " + FullAccessRowHelp, Kit.Column(4, fullAccess, fullAccessWhy)),
            always, Saved(workspace, commitOnDone, pending), Kit.Divider(), Kit.Text("What agents may do", "subtitle"), switches);
    }

    /// <summary>
    /// What is always confirmed, written as what the code enforces rather than as a list of actions nobody classifies. T-Rex recognises an effect
    /// from the tool it is asked to call (the effect switches in McpCallPolicy) or from the action it is asked to take (the approval risk), so a tool
    /// it cannot classify is approved one call at a time instead of being assumed safe. The sentence this replaced promised that account, security,
    /// password and key changes were "always confirmed, in every mode", which no code path enforced.
    /// </summary>
    public const string AlwaysConfirmedNote = Trex.Core.Orchestration.ApprovalPromises.Full;

    /// <summary>Who enforces the outside-read lists. Codex and Claude Code can read any file on disk in their own modes, so T-Rex does it.</summary>
    public const string OutsideReadNote = "T-Rex controls which outside files agents can see. "
        + "Every outside read is recorded in the task history.";

    /// <summary>The allowed outside folders from the editor: one per line, trimmed, without duplicates.</summary>
    public static List<string> OutsideFolderList(string? text) =>
        [.. (text ?? "").Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Distinct(StringComparer.OrdinalIgnoreCase)];

    /// <summary>
    /// The last two segments of a project path, so the card names the project instead of printing a machine path. The
    /// full path stays on the tooltip for anyone who needs it.
    /// </summary>
    /// <summary>The one reading of "this approval has no project": an empty project or a T-Rex-owned conversation folder. The Target line, the
    /// "Project ·" line and the tooltip all derive from it.</summary>
    internal static bool IsProjectless(string path, string dataRoot) =>
        path.Length == 0 || (dataRoot.Length > 0 && Trex.Core.Sessions.ConversationWorkspace.IsOwned(dataRoot, path));

    internal static string ProjectLabel(string path, string dataRoot = "")
    {
        if (path.Length == 0) return "No project; one-time approval only";
        // A chat without a project works in a T-Rex-owned folder whose name is a 32-character id, and the card named that as the project: the
        // person was asked to approve a write into "workspaces/82494b11003e442eb2103e4680baf60d". It is not a project, so it says so.
        if (dataRoot.Length > 0 && Trex.Core.Sessions.ConversationWorkspace.IsOwned(dataRoot, path)) return "No project";
        var parts = path.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)
            .Split([Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar], StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length == 0) return path;
        return parts.Length <= 2 ? string.Join(Path.DirectorySeparatorChar, parts) : string.Join(Path.DirectorySeparatorChar, parts[^2..]);
    }

    private static readonly HashSet<string> Drawn = new(StringComparer.Ordinal);

    /// <summary>
    /// True the first time this approval's card is built in this app run. The card is rebuilt on every layout pass, so the "shown" line is
    /// written once per approval id rather than once per pass.
    /// </summary>
    internal static bool FirstDraw(string id) => Drawn.Add(id);

    /// <summary>Forgets which cards have been drawn. Only a test needs this.</summary>
    internal static void ForgetDrawn() => Drawn.Clear();

    /// <summary>
    /// The one true sentence for a scope: what the answer covers and how long it lasts. The card reads it in the facts column and under the scope
    /// menu, so one scope can never be described two ways on one card.
    /// </summary>
    internal static string ScopeSentence(ApprovalScope scope) => scope switch
    {
        ApprovalScope.Task => "Applies to this task only, in this project, within this chat.",
        ApprovalScope.Session => "Applies to this chat and project until the chat ends. Not saved across restarts.",
        ApprovalScope.Project => "Applies to this project until the project is cleared, and is kept after a restart.",
        ApprovalScope.ProviderInProject => "Applies to this provider in this project until the project is cleared, and is kept after a restart.",
        _ => "Applies to this action only.",
    };

    public static Control Prompt(Workspace workspace, PendingRuntimeApproval approval)
    {
        var choices = new List<(string Label, ApprovalScope Scope)> { ("Just this once", ApprovalScope.Once) };
        if (approval.Request.CanRemember && approval.Project.Length > 0)
        {
            if (approval.Request.TaskId.Length > 0) choices.Add(("For this task", ApprovalScope.Task));
            choices.Add(("For this chat", ApprovalScope.Session));
            if (!approval.Request.SessionOnly)
            {
                choices.Add(("For this project", ApprovalScope.Project));
                if (approval.Request.Provider.Length > 0) choices.Add(("For this provider, in this project", ApprovalScope.ProviderInProject));
            }
        }
        var picker = new ComboBox { ItemsSource = choices.Select(item => item.Label).ToArray(), SelectedIndex = 0, HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Stretch };
        AutomationProperties.SetName(picker, "Approval scope");
        // A card the person is deciding on must not change its answer because the wheel passed over it.
        Trex.Desktop.Ui.WheelScroll.NoWheel(picker);
        // One sentence per scope, carried in both places the card states it: the line beside the facts and the line under the menu. The card used to
        // say "Applies to this action only." beside a menu set to "For this project" while its own help line promised the opposite.
        var appliesLine = Kit.Text(ScopeSentence(ApprovalScope.Once), "caption");
        var scopeHelp = Kit.Text(ScopeSentence(ApprovalScope.Once), "caption");
        picker.SelectionChanged += (_, _) =>
        {
            var sentence = ScopeSentence(choices[Math.Max(0, picker.SelectedIndex)].Scope);
            scopeHelp.Text = sentence;
            appliesLine.Text = sentence;
        };
        // No hover tip on this one: a tip opens a popup over the card, and the popup's light-dismiss overlay then takes the first press meant for the
        // buttons. The label already says what it does, and the scopes it reveals explain the rest in place.
        var moreChoices = Kit.Button("More choices", () => { }, "link");
        AutomationProperties.SetName(moreChoices, "More choices");
        // The card answers one question, so it reads in the order the person decides: what is being asked, the exact
        // action, the two answers, and only then the facts that qualify the choice. The facts stay on the card, they
        // simply do not stand between the evidence and the decision.
        var dataRoot = workspace.Core.Platform.Paths.DataRoot;
        // A chat without a project runs in a T-Rex-owned folder whose name is a 32-character id. Naming that folder as the target told the person
        // nothing and read like a leak, so a projectless card carries no target line at all; a real project's target is written the short way.
        var projectless = IsProjectless(approval.Project, dataRoot);
        var project = Kit.Text("Project · " + ProjectLabel(approval.Project, dataRoot), "caption");
        if (approval.Project.Length > 0) ToolTip.SetTip(project, approval.Project);
        var facts = Kit.Column(2,
            approval.Request.Agents.Count > 0 ? Kit.Selectable("Requested by · " + string.Join(", ", approval.Request.Agents), "caption") : null,
            !projectless && approval.Request.Target.Length > 0
                ? Kit.Selectable("Target · " + Trex.Core.Runtime.Redactor.ForReading(approval.Request.Target), "caption") : null,
            project,
            Kit.Text(WaitCaption(approval), "caption"),
            approval.Request.Provider.Length > 0 ? Kit.Text("Provider · " + (approval.Request.ProviderLabel.Length > 0 ? approval.Request.ProviderLabel : approval.Request.Provider), "caption") : null,
            approval.Request.CanRemember ? appliesLine : Kit.Text("T-Rex cannot decide this one for you. Approve it yourself to continue.", "caption"));
        var content = Kit.Column(6, Kit.Text(approval.Request.Title, "subtitle"), Kit.Text(approval.Request.Detail, "small"),
            // The risk is part of the decision, not context for it: it is the reason someone might say no, so it sits
            // above the answers where it cannot be approved past.
            Kit.Selectable("Risk · " + RiskText(approval.Request), "caption"),
            // The exact action (command or tool call) in full: never cut, wrapped, selectable. Secret tokens are masked with a visible marker.
            approval.Request.Payload.Length > 0
                ? Kit.Selectable(Trex.Core.Runtime.Redactor.ForReading(Trex.Core.Runtime.Redactor.ShowInvisible(approval.Request.Payload)), "small") : null,
            // Two answers, then the longer list of scopes only if it is asked for. Deny is a real choice, so it carries
            // the weight of a button rather than the look of a footnote.
            Kit.Wrap(Kit.Button("Allow once", () => Decide(workspace, approval, ApprovalScope.Once), "primary"),
                Kit.Button("Deny", () => Decide(workspace, approval, ApprovalScope.Deny), "outline"),
                moreChoices),
            facts);
        var longer = Kit.Column(6, picker, scopeHelp, Kit.Wrap(Kit.Button("Apply this choice", () => workspace.ResolveApproval(approval.Id, choices[Math.Max(0, picker.SelectedIndex)].Scope), "primary")));
        longer.IsVisible = false;
        moreChoices.Click += (_, _) => { longer.IsVisible = true; moreChoices.IsVisible = false; };
        content.Children.Add(longer);
        content.Classes.Add("inline-detail");
        // A press that never arrives and a decision that never gets written look the same on screen. One line at each step turns a swallowed
        // press into a fact: shown, pressed, decided, in the log, in that order. The card is built on every layout pass, so this line is
        // written once per approval id: three passes wrote three "shown" lines for one card inside 7 ms, which made the counts meaningless.
        // The tool and the scopes the card offered are in the line, because those are the first questions asked when a press goes missing.
        if (FirstDraw(approval.Id))
            workspace.Core.Log.Write("approval_shown", new
            {
                id = approval.Id,
                session = approval.SessionId,
                tool = approval.Request.ToolId.Length > 0 ? approval.Request.ToolId : approval.Request.Capability,
                provider = approval.Request.Provider,
                category = approval.Request.Category.ToString(),
                title = approval.Request.Title,
                scopes = string.Join(",", choices.Select(item => item.Scope.ToString())) + ",Deny",
            });
        return content;
    }

    /// <summary>A press on the card, logged before the decision is taken, so a swallowed press is visible in the log rather than guessed at.</summary>
    private static void Decide(Workspace workspace, PendingRuntimeApproval approval, ApprovalScope scope)
    {
        workspace.Core.Log.Write("approval_press", new { id = approval.Id, session = approval.SessionId, scope = scope.ToString() });
        workspace.ResolveApproval(approval.Id, scope);
    }

    /// <summary>
    /// The wait as the person sees it: since when, in their own clock. Shown from the first minute, before any limit can fire, so an
    /// approval that is about to expire never surprises someone who was looking at the card the whole time.
    /// </summary>
    public static string WaitCaption(PendingRuntimeApproval approval) =>
        "Waiting for you since " + approval.Since.ToLocalTime().ToString("HH:mm");

    /// <summary>
    /// One checklist card for routine pending requests of the chat. Every row shows its risk. "Approve all" allows only routine
    /// items once; sensitive or unclassified items are never covered by it and keep their own card.
    /// </summary>
    public static Control Checklist(Workspace workspace, IReadOnlyList<PendingRuntimeApproval> approvals)
    {
        var rows = Kit.Column(4);
        foreach (var approval in approvals)
        {
            var request = approval.Request;
            var detail = string.Join(" · ", new[] { request.CapabilityLabel, request.Target }.Where(part => !string.IsNullOrWhiteSpace(part)));
            rows.Children.Add(Kit.Row(8, Kit.Text("Risk · " + RiskText(request), "caption", request.Routine ? "Text3Brush" : "WarningBrush"),
                Kit.Text(request.Title + (detail.Length > 0 ? " — " + detail : ""), "small")));
        }
        var routine = approvals.Where(item => item.Request.Routine).Select(item => item.Id).ToArray();
        var all = approvals.Select(item => item.Id).ToArray();
        // With no routine item "Approve all" would read "(0)" and do nothing, so it is left out and the card says why.
        var actions = routine.Length > 0
            ? Kit.Wrap(Kit.Button($"Approve all ({routine.Length})", () => workspace.ApproveRoutine(routine), "primary"),
                Kit.Button("Deny all", () => workspace.DenyAll(all), "subtle"))
            : Kit.Wrap(Kit.Button("Deny all", () => workspace.DenyAll(all), "subtle"));
        var note = routine.Length > 0
            ? "Approve all allows each routine item once. Sensitive items are approved one by one."
            : "Every item here is sensitive, so there is nothing to approve all at once. Approve each one on its own card.";
        var content = Kit.Column(8, Kit.Text($"Approval checklist · {approvals.Count} items", "subtitle"),
            Kit.Text(note, "caption"), rows, actions);
        content.Classes.Add("inline-detail");
        return content;
    }

    /// <summary>
    /// What this request can actually do. A read outside the project is stored as sensitive because of where the data comes from, but
    /// it copies files and changes nothing there; saying "touches private or account data" for an empty folder taught people to click
    /// through the line that is supposed to make them stop.
    /// </summary>
    public static string RiskText(ApprovalRequest request) =>
        request.ReadOnlyCopy ? "reads a folder outside this project, as read-only copies" : RiskText(request.Risk);

    /// <summary>The stored risk is a classification name. The card says what the action can do instead.</summary>
    public static string RiskText(ApprovalRisk risk) => risk switch
    {
        ApprovalRisk.ReadOnly => "reads only",
        ApprovalRisk.WorkspaceWrite => "changes files in this folder",
        ApprovalRisk.LocalExecution => "runs a program on this computer",
        ApprovalRisk.Network => "uses the internet",
        ApprovalRisk.ExternalWrite => "changes something outside this folder",
        ApprovalRisk.Sensitive => "touches private or account data",
        ApprovalRisk.Destructive => "deletes or overwrites data",
        ApprovalRisk.Financial => "spends money",
        _ => "not classified yet",
    };

    private static string ScopeLabel(ApprovalScope scope) => scope switch
    {
        ApprovalScope.Task => "This task", ApprovalScope.Session => "This chat", ApprovalScope.Project => "Always in this project",
        ApprovalScope.ProviderInProject => "This provider in this project", ApprovalScope.AskEveryTime => "Ask every time", _ => "Once"
    };

    public static Control Saved(Workspace workspace, bool commitOnDone = false, IDictionary<string, (ApprovalScope From, ApprovalScope To, string Project)>? pending = null)
    {
        var changes = pending ?? new Dictionary<string, (ApprovalScope, ApprovalScope, string)>(StringComparer.Ordinal);
        var rows = Kit.Column(6);
        void Refresh()
        {
            rows.Children.Clear(); rows.Children.Add(Kit.Text("Saved approvals", "subtitle"));
            if (workspace.ApprovalPersistenceWarning.Length > 0) rows.Children.Add(Kit.Text(workspace.ApprovalPersistenceWarning, "small", "DangerBrush"));
            rows.Children.Add(Kit.Text("Exact project scopes. Chat and task choices expire with their chat. Revoke to ask again; choose a new scope at the next prompt.", "caption"));
            foreach (var grant in workspace.ScopedApprovals)
            {
                Control? edit = null;
                if (grant.Scope is ApprovalScope.Project or ApprovalScope.ProviderInProject or ApprovalScope.AskEveryTime)
                {
                    var scopes = new List<ApprovalScope> { ApprovalScope.Project, ApprovalScope.AskEveryTime };
                    if (grant.Provider.Length > 0) scopes.Insert(1, ApprovalScope.ProviderInProject);
                    var picker = new ComboBox { ItemsSource = scopes.Select(ScopeLabel).ToArray(), SelectedIndex = scopes.IndexOf(grant.Scope), HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Stretch };
                    AutomationProperties.SetName(picker, "New scope for this saved approval");
                    // A wheel event over this picker is handled before the control sees it, so a scroll past a saved permission cannot move its value.
                    Trex.Desktop.Ui.WheelScroll.NoWheel(picker);
                    var heading = Kit.Text((grant.Label.Length > 0 ? grant.Label : "Task capabilities") + " \u00b7 " + ScopeLabel(grant.Scope), "small");
                    var warning = Kit.Text("", "caption", "DangerBrush");
                    var commit = Kit.Button("Done", () => { }, "primary");
                    commit.IsEnabled = false;
                    void Commit(ApprovalScope chosen)
                    {
                        if (chosen == grant.Scope) return;
                        // A saved permission changing is a permission event: it leaves a line, so a change nobody meant can be found afterwards.
                        workspace.Core.Log.Write("approval_scope_changed",
                            new { id = grant.Id, from = grant.Scope.ToString(), to = chosen.ToString(), project = grant.Project });
                        workspace.ChangeApprovalScope(grant.Id, chosen);
                    }
                    commit.Click += (_, _) =>
                    {
                        if (picker.SelectedIndex < 0) return;
                        Commit(scopes[picker.SelectedIndex]);
                        Refresh();
                    };
                    // Choosing a value is not the change: nothing is written until the one Done on this screen is pressed. A wheel notch, a stray arrow
                    // key or a click that lands on the list can no longer hand out or withdraw a permission, and a choice nobody confirmed says so.
                    picker.SelectionChanged += (_, _) =>
                    {
                        var chosen = picker.SelectedIndex >= 0 ? scopes[picker.SelectedIndex] : grant.Scope;
                        var differs = chosen != grant.Scope;
                        commit.IsEnabled = differs;
                        if (differs) changes[grant.Id] = (grant.Scope, chosen, grant.Project); else changes.Remove(grant.Id);
                        // The saved value is not stated as if it were current while a different one is chosen: the heading says which is which, here,
                        // where the person is looking, instead of only in a line below the fold.
                        heading.Text = differs
                            ? $"{grant.Label} \u00b7 saved: {ScopeLabel(grant.Scope)} \u00b7 not saved yet: {ScopeLabel(chosen)}"
                            : (grant.Label.Length > 0 ? grant.Label : "Task capabilities") + " \u00b7 " + ScopeLabel(grant.Scope);
                        warning.Text = differs && commitOnDone ? "Not saved yet. The Done at the bottom of this window applies it." : "";
                    };
                    // Leaving without saving is a real answer: Cancel puts the displayed value back to the saved one, so the only way out of a changed
                    // picker is never "commit it".
                    var cancel = Kit.Button("Cancel", () => { }, "link");
                    cancel.Click += (_, _) => picker.SelectedIndex = scopes.IndexOf(grant.Scope);
                    // One Done on the screen: inside the dialog the bottom button is the only one, so the row does not draw its own.
                    edit = commitOnDone
                        ? Kit.Column(4, picker, Kit.Wrap(cancel, warning))
                        : Kit.Column(4, picker, Kit.Wrap(commit, cancel, warning));
                    rows.Children.Add(Kit.Column(4, heading,
                        Kit.Text(grant.Project + (grant.Provider.Length > 0 ? " \u00b7 " + (grant.ProviderLabel.Length > 0 ? grant.ProviderLabel : grant.Provider) : ""), "caption"), edit,
                        Kit.Button("Revoke approval", () => { workspace.RevokeApproval(grant.Id); Refresh(); }, "link")));
                    continue;
                }
                rows.Children.Add(Kit.Column(4, Kit.Text((grant.Label.Length > 0 ? grant.Label : "Task capabilities") + " \u00b7 " + ScopeLabel(grant.Scope), "small"),
                    Kit.Text(grant.Project + (grant.Provider.Length > 0 ? " \u00b7 " + (grant.ProviderLabel.Length > 0 ? grant.ProviderLabel : grant.Provider) : ""), "caption"), edit,
                    Kit.Button("Revoke approval", () => { workspace.RevokeApproval(grant.Id); Refresh(); }, "link")));
                continue;
            }
            if (workspace.ScopedApprovals.Count == 0) rows.Children.Add(Kit.Text("No saved approvals", "caption"));
        }
        Refresh(); return rows;
    }

    public static async Task ShowAsync(MainWindow window, Action? changed = null)
    {
        // One Done on the screen: the bottom button is it. A changed picker records what it would change and the bottom Done applies it; Cancel
        // inside the row puts the displayed value back.
        var pending = new Dictionary<string, (ApprovalScope From, ApprovalScope To, string Project)>(StringComparer.Ordinal);
        var body = new ScrollViewer { Content = Build(window.Workspace, changed, commitOnDone: true, pending: pending), MaxHeight = 480 };
        var pressed = await window.Dialogs.ShowAsync("Permissions", body, ["Done"], maxWidth: 640);
        if (pressed != 0 || pending.Count == 0) return;
        foreach (var (id, change) in pending.ToArray())
        {
            window.Workspace.Core.Log.Write("approval_scope_changed", new { id, from = change.From.ToString(), to = change.To.ToString(), project = change.Project });
            window.Workspace.ChangeApprovalScope(id, change.To);
        }
        changed?.Invoke();
    }
}
