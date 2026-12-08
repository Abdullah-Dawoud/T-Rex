using Trex.Core.Orchestration;
using Trex.Core.Settings;
using Trex.Desktop.Ui;
using Avalonia.Automation;
using Avalonia.Controls;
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
        ("Read files outside the project", "Agents may read files in folders you allow below. T-Rex asks once for any other folder. Full Access also turns this on. Reads only: writing outside the project always needs its own approval.", p => p.ReadOutsideProject, (p, v) => p.ReadOutsideProject = v),
        ("Read the whole computer", "Agents may read any folder outside the project without asking first. Keys, cloud credentials, the agents' own sign-in files, browser profiles, password stores and T-Rex's own secret store are never read by T-Rex. An agent's own shell is not intercepted: with Full Access, or a Full level for that agent, it can read any file your account can.", p => p.ReadWholeComputer, (p, v) => p.ReadWholeComputer = v),
        ("Write project files", "Agents may create and change files inside the project. T-Rex saves a snapshot first when the project uses Git.", p => p.WriteProject, (p, v) => p.WriteProject = v),
        ("Run commands", "Agents may run programs such as tests, builds and local servers. Off: Codex, Claude Code, Gemini CLI, Antigravity and OpenCode are started so that they refuse commands.", p => p.RunCommands, (p, v) => p.RunCommands = v),
        ("Browser", "Agents may open pages in a real browser, click and type there (your own local pages included).", p => p.Browser, (p, v) => p.Browser = v),
        ("Computer control", "An agent may see the screen and use the mouse and keyboard. You can take over or stop at any time.", p => p.ComputerControl, (p, v) => p.ComputerControl = v),
        ("Network", "Agents may use the internet and servers on this computer.", p => p.Network, (p, v) => p.Network = v),
        ("MCP tools", "Agents may use connected tools (browser, GitHub, documentation and others you connected). T-Rex asks about each call to a tool you connected in T-Rex. Servers set up in an agent's own settings follow that agent's own permissions. Off: Claude Code is started without the servers set up in its own settings too.", p => p.McpTools, (p, v) => p.McpTools = v),
        ("External communication", "Agents may send emails or messages. Even when on, T-Rex asks before each send that goes through its own tools; a command an agent runs in its own shell does not pass through them.", p => p.ExternalCommunication, (p, v) => p.ExternalCommunication = v),
        ("Destructive actions", "Agents may delete significant data. Even when on, T-Rex asks before each deletion that goes through its own tools; a command an agent runs in its own shell does not pass through them.", p => p.DestructiveActions, (p, v) => p.DestructiveActions = v),
    ];

    /// <summary>The approval mode choice and the permission switches, saved as they change.</summary>
    public static Control Build(Workspace workspace, Action? changed = null)
    {
        var group = Guid.NewGuid().ToString("N");
        var modes = Kit.Column(6);
        var fullAccess = new Button();
        var projectProfile = Kit.Text("", "caption");
        var readOnly = new Button { Content = "Read Only", Classes = { "subtle" } };
        var projectWrite = new Button { Content = "Project Write", Classes = { "subtle" } };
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
            projectProfile.Text = workspace.Project is null ? "Open a project to choose an execution profile."
                : workspace.Core.SafeMode ? "Project profiles are unavailable in Safe Mode."
                : workspace.FullAccessActive ? "Active · Project Full Access"
                : canWrite ? "Active · Project Write"
                : workspace.Settings.Permissions.WriteProject ? "Active · Read Only"
                : "Active · Read Only. Profile-wide project writes are off.";
            fullAccess.Content = workspace.FullAccessActive ? "Turn off Full Access" : "Enable Full Access";
            fullAccess.IsEnabled = canWrite
                && workspace.Settings.Approvals.Mode != ApprovalMode.AskEveryTime;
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
        var always = Kit.Text(AlwaysConfirmedNote, "caption");
        always.TextWrapping = TextWrapping.Wrap;
        return Kit.Column(10, Kit.Text("Project execution profile", "subtitle"), projectProfile, Kit.Wrap(readOnly, projectWrite),
            Kit.Text("Approval mode", "subtitle"), modes,
            Kit.SettingRow("Project Full Access", "Reuse covered approvals in this project window. Provider rules still apply. Reviewed scripts and destructive operations require separate approval.", fullAccess),
            always, Saved(workspace), Kit.Divider(), Kit.Text("What agents may do", "subtitle"), switches);
    }

    /// <summary>
    /// What is always confirmed, written as what the code enforces rather than as a list of actions nobody classifies. T-Rex recognises an effect
    /// from the tool it is asked to call (the effect switches in McpCallPolicy) or from the action it is asked to take (the approval risk), so a tool
    /// it cannot classify is approved one call at a time instead of being assumed safe. The sentence this replaced promised that account, security,
    /// password and key changes were "always confirmed, in every mode", which no code path enforced.
    /// </summary>
    public const string AlwaysConfirmedNote =
        "Always confirmed, in every mode: payments, sending messages or emails, publishing or submitting, and deleting significant data. "
        + "T-Rex recognises these from the tool it is asked to call, so a tool it cannot classify is approved one call at a time instead of being "
        + "assumed safe; that is also how a change T-Rex has no name for, such as an account setting or a key, is treated. It cannot promise it "
        + "recognises every action a tool can take. A command an agent runs in its own shell is the exception: T-Rex does not intercept that shell.";

    /// <summary>Who enforces the outside-read lists. Codex and Claude Code can read any file on disk in their own modes, so T-Rex does it.</summary>
    public const string OutsideReadNote = "T-Rex enforces these lists, not the agents: Codex and Claude Code can read any file on this computer in their own modes. "
        + "T-Rex copies only allowed files for them, names the allowed folders in their instructions, refuses the protected locations and records every outside read in the request history.";

    /// <summary>The allowed outside folders from the editor: one per line, trimmed, without duplicates.</summary>
    public static List<string> OutsideFolderList(string? text) =>
        [.. (text ?? "").Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Distinct(StringComparer.OrdinalIgnoreCase)];

    /// <summary>The scope that allows this request once and asks again next time (ApprovalScope.AskEveryTime).</summary>
    internal const string AllowOnceAskAgainLabel = "Allow once and ask again next time";

    public static Control Prompt(Workspace workspace, PendingRuntimeApproval approval)
    {
        var choices = new List<(string Label, ApprovalScope Scope)> { ("Allow once", ApprovalScope.Once) };
        if (approval.Request.CanRemember && approval.Project.Length > 0)
        {
            if (approval.Request.TaskId.Length > 0) choices.Add(("Allow for this task", ApprovalScope.Task));
            choices.Add(("Allow for this session", ApprovalScope.Session));
            if (!approval.Request.SessionOnly)
            {
                choices.Add(("Allow for this project", ApprovalScope.Project));
                if (approval.Request.Provider.Length > 0) choices.Add(("Always allow this action for this provider", ApprovalScope.ProviderInProject));
                // Not "Ask every time": that reads like a refusal, and Continue with this choice allows the request. Deny is the refusal.
                choices.Add((AllowOnceAskAgainLabel, ApprovalScope.AskEveryTime));
            }
        }
        var picker = new ComboBox { ItemsSource = choices.Select(item => item.Label).ToArray(), SelectedIndex = 0, HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Stretch };
        AutomationProperties.SetName(picker, "Approval scope");
        var scopeHelp = Kit.Text("Only this approval. No saved rule.", "caption");
        picker.SelectionChanged += (_, _) => scopeHelp.Text = choices[Math.Max(0, picker.SelectedIndex)].Scope switch
        {
            ApprovalScope.Task => "Only this task and project, within the current session.",
            ApprovalScope.Session => "Only this session and project. Not saved across restarts.",
            ApprovalScope.Project => "Saves this capability for this project across restarts.",
            ApprovalScope.ProviderInProject => "Saves this capability for this provider and project across restarts.",
            ApprovalScope.AskEveryTime => "Allows this request once and saves a rule to ask again every time for this capability in this project. To refuse, choose Deny.",
            _ => "Only this approval. No saved rule."
        };
        var content = Kit.Column(6, Kit.Text(approval.Request.Title, "subtitle"), Kit.Text(approval.Request.Detail, "small"),
            // The exact action (command or tool call) in full: never cut, wrapped, selectable. Secret tokens are masked with a visible marker.
            approval.Request.Payload.Length > 0 ? Kit.Selectable(Trex.Core.Runtime.Redactor.ShowInvisible(approval.Request.Payload), "small") : null,
            Kit.Selectable("Risk · " + approval.Request.Risk, "caption"),
            approval.Request.Agents.Count > 0 ? Kit.Selectable("Requested by · " + string.Join(", ", approval.Request.Agents), "caption") : null,
            approval.Request.Target.Length > 0 ? Kit.Selectable("Target · " + approval.Request.Target, "caption") : null,
            Kit.Text("Project · " + (approval.Project.Length > 0 ? approval.Project : "No project; one-time approval only"), "caption"),
            approval.Request.Provider.Length > 0 ? Kit.Text("Provider · " + (approval.Request.ProviderLabel.Length > 0 ? approval.Request.ProviderLabel : approval.Request.Provider), "caption") : null,
            Kit.Text(approval.Request.CanRemember ? "This covers only: " + (approval.Request.CapabilityLabel.Length > 0 ? approval.Request.CapabilityLabel : "the task capabilities listed above") + ". Enabled capabilities still apply. Sensitive actions through T-Rex's own tools still ask." : "Auto cannot authorize this sensitive or unclassified action. Approve this specific operation to continue.", "caption"),
            picker, scopeHelp, Kit.Wrap(Kit.Button("Continue", () => workspace.ResolveApproval(approval.Id, choices[Math.Max(0, picker.SelectedIndex)].Scope), "primary"),
                Kit.Button("Deny", () => workspace.ResolveApproval(approval.Id, ApprovalScope.Deny), "subtle")));
        content.Classes.Add("inline-detail");
        return content;
    }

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
            rows.Children.Add(Kit.Row(8, Kit.Text("Risk · " + request.Risk, "caption", request.Routine ? "Text3Brush" : "WarningBrush"),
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

    private static string ScopeLabel(ApprovalScope scope) => scope switch
    {
        ApprovalScope.Task => "This task", ApprovalScope.Session => "This session", ApprovalScope.Project => "Always in this project",
        ApprovalScope.ProviderInProject => "This provider in this project", ApprovalScope.AskEveryTime => "Ask every time", _ => "Once"
    };

    public static Control Saved(Workspace workspace)
    {
        var rows = Kit.Column(6);
        void Refresh()
        {
            rows.Children.Clear(); rows.Children.Add(Kit.Text("Saved approvals", "subtitle"));
            if (workspace.ApprovalPersistenceWarning.Length > 0) rows.Children.Add(Kit.Text(workspace.ApprovalPersistenceWarning, "small", "DangerBrush"));
            rows.Children.Add(Kit.Text("Exact project scopes. Session and task choices expire with their session. Revoke to ask again; choose a new scope at the next prompt.", "caption"));
            foreach (var grant in workspace.ScopedApprovals)
            {
                Control? edit = null;
                if (grant.Scope is ApprovalScope.Project or ApprovalScope.ProviderInProject or ApprovalScope.AskEveryTime)
                {
                    var scopes = new List<ApprovalScope> { ApprovalScope.Project, ApprovalScope.AskEveryTime };
                    if (grant.Provider.Length > 0) scopes.Insert(1, ApprovalScope.ProviderInProject);
                    var picker = new ComboBox { ItemsSource = scopes.Select(ScopeLabel).ToArray(), SelectedIndex = scopes.IndexOf(grant.Scope), HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Stretch };
                    AutomationProperties.SetName(picker, "Edit saved approval scope");
                    picker.SelectionChanged += (_, _) => { if (picker.SelectedIndex >= 0 && scopes[picker.SelectedIndex] != grant.Scope) { workspace.ChangeApprovalScope(grant.Id, scopes[picker.SelectedIndex]); Refresh(); } };
                    edit = picker;
                }
                rows.Children.Add(Kit.Column(4, Kit.Text((grant.Label.Length > 0 ? grant.Label : "Task capabilities") + " \u00b7 " + ScopeLabel(grant.Scope), "small"),
                    Kit.Text(grant.Project + (grant.Provider.Length > 0 ? " \u00b7 " + (grant.ProviderLabel.Length > 0 ? grant.ProviderLabel : grant.Provider) : ""), "caption"), edit,
                    Kit.Button("Revoke approval", () => { workspace.RevokeApproval(grant.Id); Refresh(); }, "link")));
            }
            if (workspace.ScopedApprovals.Count == 0) rows.Children.Add(Kit.Text("No saved approvals", "caption"));
        }
        Refresh(); return rows;
    }

    public static async Task ShowAsync(MainWindow window, Action? changed = null) =>
        await window.Dialogs.ShowAsync("Approvals and permissions", new ScrollViewer { Content = Build(window.Workspace, changed), MaxHeight = 480 }, ["Done"], maxWidth: 640);
}
