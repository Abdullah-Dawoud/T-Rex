using Trex.Core;
using Trex.Core.Orchestration;
using Trex.Core.Platform;
using Trex.Core.Sessions;
using Trex.Core.Settings;
using Avalonia.Headless.XUnit;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Xunit;

namespace Trex.Desktop.Tests;

// Local approval fixtures only. No provider, desktop automation or network calls.
public sealed class TrexApprovalScopeTests
{
    private static ApprovalRequest Request(string provider = "fixture-provider", string task = "task-a") =>
        new("Allow fixture command?", "Run a local fixture command.", ["Fixture"])
        { Risk = ApprovalRisk.WorkspaceWrite, Capability = "task-access:commands;", Provider = provider, TaskId = task };

    [AvaloniaFact]
    public async Task Provider_grant_replays_with_status_evidence_and_revocation_asks_again()
    {
        using var fixture = new Fixture();
        var first = fixture.Ask(Request());
        fixture.Workspace.ResolveApproval(Assert.Single(fixture.Workspace.PendingApprovals).Id, ApprovalScope.ProviderInProject);
        Assert.Equal(ApprovalDecision.Allow, await first);
        var grant = Assert.Single(fixture.Workspace.ScopedApprovals);
        Assert.Equal("fixture-provider", grant.Provider);
        Assert.Equal(fixture.Project, grant.Project);
        var replay = fixture.Ask(Request());
        Assert.Equal(ApprovalDecision.Allow, await replay);
        Assert.Empty(fixture.Workspace.PendingApprovals);
        Assert.Contains(RuntimeEvents.Snapshot(fixture.Workspace.Session!), item => item.Title == "Allowed by a saved approval" && item.State == "Allowed");
        var differentProvider = fixture.Ask(Request("other-provider"));
        Assert.False(differentProvider.IsCompleted);
        fixture.Workspace.ResolveApproval(Assert.Single(fixture.Workspace.PendingApprovals).Id, ApprovalScope.Deny);
        Assert.Equal(ApprovalDecision.Deny, await differentProvider);
        fixture.Workspace.RevokeApproval(grant.Id);
        Assert.Empty(fixture.Workspace.ScopedApprovals);
        Assert.Empty(fixture.Core.SettingsStore.Load().Approvals.Saved);
        var afterRevoke = fixture.Ask(Request());
        fixture.Workspace.ResolveApproval(Assert.Single(fixture.Workspace.PendingApprovals).Id, ApprovalScope.Deny);
        Assert.Equal(ApprovalDecision.Deny, await afterRevoke);
    }

    [AvaloniaFact]
    public async Task Task_grant_requires_matching_task_and_session_and_is_not_persisted()
    {
        using var fixture = new Fixture();
        var first = fixture.Ask(Request());
        fixture.Workspace.ResolveApproval(Assert.Single(fixture.Workspace.PendingApprovals).Id, ApprovalScope.Task);
        Assert.Equal(ApprovalDecision.Allow, await first);
        Assert.Empty(fixture.Core.SettingsStore.Load().Approvals.Saved);
        Assert.Equal(ApprovalDecision.Allow, await fixture.Ask(Request()));
        var otherTask = fixture.Ask(Request(task: "task-b"));
        fixture.Workspace.ResolveApproval(Assert.Single(fixture.Workspace.PendingApprovals).Id, ApprovalScope.Deny);
        Assert.Equal(ApprovalDecision.Deny, await otherTask);
        fixture.Workspace.ShowSession(new Session { Id = "other-session", Project = fixture.Project });
        var otherSession = fixture.Ask(Request());
        fixture.Workspace.ResolveApproval(Assert.Single(fixture.Workspace.PendingApprovals).Id, ApprovalScope.Deny);
        Assert.Equal(ApprovalDecision.Deny, await otherSession);
    }

    [AvaloniaFact]
    public async Task Pending_approval_cannot_be_allowed_after_session_or_project_changes()
    {
        using var fixture = new Fixture();
        var changedSession = fixture.Ask(Request());
        var id = Assert.Single(fixture.Workspace.PendingApprovals).Id;
        fixture.Workspace.ShowSession(new Session { Id = "different", Project = fixture.Project });
        fixture.Workspace.ResolveApproval(id, ApprovalScope.Project);
        Assert.Equal(ApprovalDecision.Deny, await changedSession);
        var changedProject = fixture.Ask(Request());
        id = Assert.Single(fixture.Workspace.PendingApprovals).Id;
        fixture.Workspace.ClearProject();
        fixture.Workspace.ResolveApproval(id, ApprovalScope.Once);
        Assert.Equal(ApprovalDecision.Deny, await changedProject);
        Assert.Empty(fixture.Workspace.ScopedApprovals);
    }

    [AvaloniaFact]
    public async Task Sensitive_unclassified_request_cannot_save_scope_and_cancellation_denies()
    {
        using var fixture = new Fixture();
        var sensitive = fixture.Ask(new("Send a fixture message", "Sensitive fixture; no message is sent.", ["Fixture"]));
        fixture.Workspace.ResolveApproval(Assert.Single(fixture.Workspace.PendingApprovals).Id, ApprovalScope.Project);
        Assert.Equal(ApprovalDecision.Deny, await sensitive);
        Assert.Empty(fixture.Workspace.ScopedApprovals);
        using var cancellation = new CancellationTokenSource();
        var canceled = fixture.Ask(Request(), cancellation.Token);
        cancellation.Cancel(); Dispatcher.UIThread.RunJobs();
        // A cancelled waiter is a stop, not a refusal. What this test protects is that no grant is saved; Stopped allows nothing either.
        Assert.Equal(ApprovalDecision.Stopped, await canceled);
        Assert.Empty(fixture.Workspace.PendingApprovals);
        Assert.Empty(fixture.Workspace.ScopedApprovals);
    }

    [AvaloniaFact]
    public async Task Editing_saved_scope_persists_ask_every_time_then_project_and_revoke()
    {
        using var fixture = new Fixture();
        var first = fixture.Ask(Request());
        fixture.Workspace.ResolveApproval(Assert.Single(fixture.Workspace.PendingApprovals).Id, ApprovalScope.ProviderInProject);
        Assert.Equal(ApprovalDecision.Allow, await first);
        var id = Assert.Single(fixture.Workspace.ScopedApprovals).Id;
        Assert.True(fixture.Workspace.ChangeApprovalScope(id, ApprovalScope.AskEveryTime));
        Assert.Equal(ApprovalScope.AskEveryTime, Assert.Single(fixture.Core.SettingsStore.Load().Approvals.Saved).Scope);
        var mustAsk = fixture.Ask(Request());
        Assert.False(mustAsk.IsCompleted);
        fixture.Workspace.ResolveApproval(Assert.Single(fixture.Workspace.PendingApprovals).Id, ApprovalScope.Once);
        Assert.Equal(ApprovalDecision.Allow, await mustAsk);
        Assert.True(fixture.Workspace.ChangeApprovalScope(id, ApprovalScope.Project));
        Assert.Equal(ApprovalScope.Project, Assert.Single(fixture.Core.SettingsStore.Load().Approvals.Saved).Scope);
        Assert.Equal(ApprovalDecision.Allow, await fixture.Ask(Request("different-provider")));
        Assert.True(fixture.Workspace.ChangeApprovalScope(id, ApprovalScope.ProviderInProject));
        var outsideProvider = fixture.Ask(Request("different-provider"));
        fixture.Workspace.ResolveApproval(Assert.Single(fixture.Workspace.PendingApprovals).Id, ApprovalScope.Deny);
        Assert.Equal(ApprovalDecision.Deny, await outsideProvider);
        fixture.Workspace.RevokeApproval(id);
        Assert.Empty(fixture.Core.SettingsStore.Load().Approvals.Saved);
        Assert.False(fixture.Workspace.ChangeApprovalScope(id, ApprovalScope.Project));
    }

    [AvaloniaFact]
    public async Task Ask_every_time_overrides_replay_and_persistence_failure_completes_denied()
    {
        // The settings file is locked with FileShare.None. Only Windows enforces that against the atomic replace the save uses.
        if (!OperatingSystem.IsWindows()) return;
        using var fixture = new Fixture();
        var first = fixture.Ask(Request());
        fixture.Workspace.ResolveApproval(Assert.Single(fixture.Workspace.PendingApprovals).Id, ApprovalScope.AskEveryTime);
        Assert.Equal(ApprovalDecision.Allow, await first);
        var next = fixture.Ask(Request());
        Assert.False(next.IsCompleted);
        fixture.Core.SaveSettings(fixture.Core.Settings);
        using (var locked = new FileStream(fixture.Core.Platform.Paths.Settings, FileMode.Open, FileAccess.Read, FileShare.None))
        {
            fixture.Workspace.ResolveApproval(Assert.Single(fixture.Workspace.PendingApprovals).Id, ApprovalScope.Project);
            Assert.Equal(ApprovalDecision.Deny, await next.WaitAsync(TimeSpan.FromSeconds(3)));
            Assert.NotEmpty(fixture.Workspace.ApprovalPersistenceWarning);
        }
        Assert.Empty(fixture.Workspace.PendingApprovals);
        Assert.DoesNotContain(fixture.Workspace.ScopedApprovals, grant => grant.Scope == ApprovalScope.Project);
    }

    [AvaloniaFact]
    public async Task Cancellation_before_cleanup_cannot_create_a_saved_grant()
    {
        using var fixture = new Fixture(); using var cancellation = new CancellationTokenSource();
        var pending = fixture.Ask(Request(), cancellation.Token);
        var id = Assert.Single(fixture.Workspace.PendingApprovals).Id;
        cancellation.Cancel();
        fixture.Workspace.ResolveApproval(id, ApprovalScope.Project);
        Assert.Equal(ApprovalDecision.Stopped, await pending);
        Assert.Empty(fixture.Workspace.ScopedApprovals);
    }

    [AvaloniaFact]
    public async Task Saved_grant_is_not_replayed_after_context_changes_before_UI_dispatch()
    {
        using var fixture = new Fixture();
        fixture.Core.Settings.Approvals.Saved.Add(new() { Project = fixture.Project, Capability = Request().Capability, Scope = ApprovalScope.Project });
        var pending = fixture.Workspace.RequestApprovalAsync(Request(), default);
        fixture.Workspace.ShowSession(new Session { Id = "different-before-dispatch", Project = fixture.Project });
        Dispatcher.UIThread.RunJobs();
        Assert.Equal(ApprovalDecision.Deny, await pending);
        Assert.Empty(fixture.Workspace.PendingApprovals);
        Assert.DoesNotContain(RuntimeEvents.Snapshot(fixture.Workspace.Session!), item => item.Kind == RuntimeEventKind.ApprovalUsed);
    }

    [AvaloniaFact]
    public async Task Full_access_requires_consent_and_only_allows_routine_approvals_in_the_current_project_window()
    {
        using var fixture = new Fixture();
        var ui = new ConfirmUi();
        fixture.Workspace.Ui = ui;
        await fixture.Workspace.SetFullAccessAsync(true);
        Assert.False(fixture.Workspace.FullAccessActive);
        ui.Consent = true;
        await fixture.Workspace.SetFullAccessAsync(true);
        Assert.True(fixture.Workspace.FullAccessActive);
        Assert.Equal(ApprovalDecision.Allow, await fixture.Ask(Request()));
        Assert.Empty(fixture.Workspace.PendingApprovals);
        Assert.Contains(RuntimeEvents.Snapshot(fixture.Workspace.Session!), item => item.Title == "Allowed by Full Access");
        Assert.Empty(fixture.Core.SettingsStore.Load().Approvals.Saved);
        var sensitive = fixture.Ask(new("Send a message", "Sensitive fixture", ["Fixture"]));
        fixture.Workspace.ResolveApproval(Assert.Single(fixture.Workspace.PendingApprovals).Id, ApprovalScope.Deny);
        Assert.Equal(ApprovalDecision.Deny, await sensitive);
        await fixture.Workspace.SetFullAccessAsync(false);
        var afterDisable = fixture.Ask(Request());
        fixture.Workspace.ResolveApproval(Assert.Single(fixture.Workspace.PendingApprovals).Id, ApprovalScope.Deny);
        Assert.Equal(ApprovalDecision.Deny, await afterDisable);
        await fixture.Workspace.SetFullAccessAsync(true);
        fixture.Core.Settings.Approvals.Saved.Add(new() { Project = fixture.Project, Capability = Request().Capability, Scope = ApprovalScope.AskEveryTime });
        var mustAsk = fixture.Ask(Request());
        fixture.Workspace.ResolveApproval(Assert.Single(fixture.Workspace.PendingApprovals).Id, ApprovalScope.Deny);
        Assert.Equal(ApprovalDecision.Deny, await mustAsk);
        fixture.Workspace.ClearProject();
        Assert.False(fixture.Workspace.FullAccessActive);
        fixture.Workspace.OpenProject(fixture.Project);
        Assert.False(fixture.Workspace.FullAccessActive);
    }

    [AvaloniaFact]
    public async Task A_new_folder_asks_once_and_trusting_it_gives_full_access_without_the_switch()
    {
        using var fixture = new Fixture();
        Assert.True(fixture.Workspace.NeedsTrustDecision);
        Assert.False(fixture.Workspace.FullAccessActive);
        fixture.Workspace.SetFolderTrust(true);
        Assert.False(fixture.Workspace.NeedsTrustDecision);
        Assert.True(fixture.Workspace.FolderTrusted);
        Assert.True(fixture.Workspace.FullAccessActive);
        // The choice is saved with the folder, so it survives a restart and no routine approval is asked again.
        Assert.True(fixture.Core.SettingsStore.LoadProject(fixture.Project).Trusted);
        Assert.Equal(ApprovalDecision.Allow, await fixture.Ask(Request()));
        Assert.Empty(fixture.Workspace.PendingApprovals);
        fixture.Workspace.SetFolderTrust(false);
        Assert.False(fixture.Workspace.FullAccessActive);
        Assert.False(fixture.Workspace.NeedsTrustDecision);
    }

    [AvaloniaFact]
    public async Task Full_Access_belongs_to_its_own_chat_and_survives_switching_chats()
    {
        using var fixture = new Fixture();
        fixture.Workspace.Ui = new ConfirmUi { Consent = true };
        // The grant is the switch turned on in this app run (work order item 18: a saved chat's flag no longer grants it).
        var first = new Session { Id = "chat-one", Project = fixture.Project };
        fixture.Workspace.ShowSession(first);
        await fixture.Workspace.SetFullAccessAsync(true);
        Assert.True(fixture.Workspace.FullAccessActive);
        // Another chat never inherits it, and looking at it does not change the first chat.
        fixture.Workspace.ShowSession(new Session { Id = "chat-two", Project = fixture.Project });
        Assert.False(fixture.Workspace.FullAccessActive);
        fixture.Workspace.ShowSession(first);
        Assert.True(fixture.Workspace.FullAccessActive);
        // A new chat starts with the switch off.
        fixture.Workspace.ClearSession();
        Assert.False(fixture.Workspace.FullAccessActive);
    }

    [AvaloniaFact]
    public async Task The_chat_row_actions_button_opens_its_menu_without_throwing()
    {
        using var fixture = new Fixture();
        fixture.Core.Sessions.Save(new Session { Id = "listed-chat", Project = fixture.Project, Title = "Listed chat", Messages = [new() { From = "User", Text = "hello" }] });
        var list = new Trex.Desktop.Pages.ConversationList(fixture.Main);
        fixture.Main.Content = list;
        Dispatcher.UIThread.RunJobs();
        await Task.Delay(300);
        Dispatcher.UIThread.RunJobs();
        fixture.Main.Show();
        list.Refresh();
        Dispatcher.UIThread.RunJobs();
        var more = list.GetVisualDescendants().OfType<Button>().FirstOrDefault(button => (AutomationProperties.GetName(button) ?? "").StartsWith("More actions"));
        Assert.True(more is not null, string.Join(" | ", list.GetVisualDescendants().OfType<Control>().Select(item => item.GetType().Name + ":" + AutomationProperties.GetName(item)).Take(40)));
        // Avalonia throws "Cannot show ContentMenu on a different control" when the menu is opened on the child instead of its owner.
        var owner = more!.GetVisualAncestors().OfType<Button>().First();
        more.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Dispatcher.UIThread.RunJobs();
        Assert.True(owner.ContextMenu!.IsOpen);
        Assert.Equal(3, owner.ContextMenu.Items.Count);
    }

    [AvaloniaFact]
    public void Skills_belong_to_one_chat_and_a_new_chat_starts_clean()
    {
        using var fixture = new Fixture();
        var first = new Session { Id = "chat-one", Project = fixture.Project, SkillOverrides = new() { ["video-skill"] = true } };
        fixture.Workspace.ShowSession(first);
        Assert.True(fixture.Workspace.SkillOverrides["video-skill"]);
        fixture.Workspace.ClearSession();
        Assert.Empty(fixture.Workspace.SkillOverrides);
        Assert.Equal(Trex.Core.Orchestration.ChatMode.Auto, fixture.Workspace.Mode);
        fixture.Workspace.ShowSession(new Session { Id = "chat-two", Project = fixture.Project });
        Assert.Empty(fixture.Workspace.SkillOverrides);
        fixture.Workspace.ShowSession(first);
        Assert.True(fixture.Workspace.SkillOverrides["video-skill"]);
    }

    [AvaloniaFact]
    public async Task The_full_access_switch_explains_why_it_cannot_turn_on_instead_of_doing_nothing()
    {
        using var fixture = new Fixture();
        var ui = new ConfirmUi { Consent = true };
        fixture.Workspace.Ui = ui;
        fixture.Core.Settings.Permissions.WriteProject = false;
        Assert.Contains("Write project files", fixture.Workspace.FullAccessBlockedReason);
        await fixture.Workspace.SetFullAccessAsync(true);
        Assert.False(fixture.Workspace.FullAccessActive);
        Assert.Contains(ui.Toasts, toast => toast.Contains("Full Access is not available"));
    }

    [AvaloniaFact]
    public async Task Full_access_never_auto_allows_sensitive_work_even_when_it_declares_a_capability()
    {
        using var fixture = new Fixture();
        fixture.Workspace.Ui = new ConfirmUi { Consent = true };
        await fixture.Workspace.SetFullAccessAsync(true);
        Assert.True(fixture.Workspace.FullAccessActive);
        // The Full Access dialog promises that sensitive actions still ask. Classified risk must not slip past that.
        var sensitive = new[]
        {
            new ApprovalRequest("Run a script", "Sensitive fixture script", ["Fixture"]) { Risk = ApprovalRisk.Sensitive, Target = "script" },
            new ApprovalRequest("Control the computer", "Sensitive fixture computer control", ["Fixture"]) { Risk = ApprovalRisk.Sensitive, Capability = "task-access:computer;" },
        };
        foreach (var request in sensitive)
        {
            var pending = fixture.Ask(request);
            fixture.Workspace.ResolveApproval(Assert.Single(fixture.Workspace.PendingApprovals).Id, ApprovalScope.Deny);
            Assert.Equal(ApprovalDecision.Deny, await pending);
        }
        Assert.DoesNotContain(RuntimeEvents.Snapshot(fixture.Workspace.Session!), item => item.Title == "Allowed by Full Access" && item.Detail.Contains("Sensitive fixture"));
        // Routine, classified work is still covered.
        Assert.Equal(ApprovalDecision.Allow, await fixture.Ask(Request()));
    }

    [AvaloniaFact]
    public async Task Read_only_profile_revokes_full_access_without_changing_global_permissions()
    {
        using var fixture = new Fixture();
        var workspace = fixture.Workspace;
        workspace.Ui = new ConfirmUi { Consent = true };
        await workspace.SetFullAccessAsync(true);
        Assert.True(workspace.FullAccessActive);

        workspace.SetProjectWriteAccess(false);
        Assert.False(workspace.FullAccessActive);
        Assert.False(fixture.Core.SettingsStore.LoadProject(fixture.Project).AllowWrites);
        Assert.True(fixture.Core.Settings.Permissions.WriteProject);
        await workspace.SetFullAccessAsync(true);
        Assert.False(workspace.FullAccessActive);

        workspace.SetProjectWriteAccess(true);
        Assert.True(fixture.Core.SettingsStore.LoadProject(fixture.Project).AllowWrites);
        Assert.False(workspace.FullAccessActive);
    }

    private sealed class ConfirmUi : IWorkspaceUi
    {
        public bool Consent { get; set; }
        public List<string> Toasts { get; } = [];
        public Task<bool> ConfirmAsync(string title, string message, string confirm, string cancel) => Task.FromResult(Consent);
        public void Toast(string title, string message, ToastKind kind) => Toasts.Add(title);
        public void Notify(string title, string message, ToastKind kind, bool onlyWhenInactive = false) { }
        public Task<ApprovalDecision> ApprovalAsync(ApprovalRequest request) => Task.FromResult(ApprovalDecision.Deny);
        public Task<MissingChoice> ResolveMissingAsync(MissingCapability missing, IReadOnlyList<MissingCapability> all) => Task.FromResult(MissingChoice.Cancel);
        public Task<bool> ConnectToolAsync(string skillId) => Task.FromResult(false);
    }

    [AvaloniaFact]
    public async Task Workspace_policy_persists_and_only_covers_authorized_workspace_writes()
    {
        using var fixture = new Fixture();
        fixture.Workspace.SetApprovalMode(ApprovalMode.AlwaysApproveSafeWorkspace);
        var project = fixture.Workspace.Project!;
        project.AlwaysApproveSafeWorkspace = true;
        fixture.Workspace.SaveProject(project);
        Assert.Equal(ApprovalMode.AlwaysApproveSafeWorkspace, fixture.Core.SettingsStore.Load().Approvals.Mode);
        Assert.True(fixture.Core.SettingsStore.LoadProject(fixture.Project).AlwaysApproveSafeWorkspace);
        var write = Request() with { Capability = "write-project", Risk = ApprovalRisk.WorkspaceWrite, Target = fixture.Project };
        Assert.Equal(ApprovalDecision.Allow, await fixture.Ask(write));
        Assert.Equal(ApprovalDecision.Allow, await fixture.Ask(Request() with { Capability = "write-project", Risk = ApprovalRisk.WorkspaceWrite, Target = fixture.Project }));
        Assert.Empty(fixture.Workspace.PendingApprovals);
        var command = fixture.Ask(Request() with { Risk = ApprovalRisk.LocalExecution, Target = fixture.Project });
        var commandPrompt = Assert.Single(fixture.Workspace.PendingApprovals);
        fixture.Workspace.ResolveApproval(commandPrompt.Id, ApprovalScope.Deny);
        Assert.Equal(ApprovalDecision.Deny, await command);
        Assert.Contains(RuntimeEvents.Snapshot(fixture.Workspace.Session!), item => item.NativeType == "host_approval" && item.NativeId == commandPrompt.Id && item.State == "Denied");
        var payment = fixture.Ask(write with { Risk = ApprovalRisk.Financial });
        var prompt = Assert.Single(fixture.Workspace.PendingApprovals);
        Assert.False(prompt.Request.CanRemember);
        fixture.Workspace.ResolveApproval(prompt.Id, ApprovalScope.Deny);
        Assert.Equal(ApprovalDecision.Deny, await payment);
        Assert.True(new NotificationSettings().SoundOnApproval);
    }

    [AvaloniaFact]
    public async Task Duplicate_waiters_share_one_Home_approval_and_cancellation_is_independent()
    {
        using var fixture = new Fixture();
        fixture.Main.Navigate("home");
        fixture.Main.Show();
        using var cancelled = new CancellationTokenSource();
        var first = fixture.Ask(Request(), cancelled.Token);
        var second = fixture.Ask(Request());
        Assert.Single(fixture.Workspace.PendingApprovals);
        cancelled.Cancel();
        Dispatcher.UIThread.RunJobs();
        // A cancelled waiter is a stop, not a refusal: the approval enum carries Stopped now, so nothing downstream records a decision the person
        // never gave. The point of this test is that the second waiter is unaffected, and it still is.
        Assert.Equal(ApprovalDecision.Stopped, await first);
        fixture.Main.UpdateLayout();
        var home = fixture.Main.Page<Trex.Desktop.Pages.HomePage>("home");
        var allow = Assert.Single(home.View.GetVisualDescendants().OfType<Button>(), button => AutomationProperties.GetName(button) == "Allow once");
        allow.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Assert.Equal(ApprovalDecision.Allow, await second);
        Assert.Empty(fixture.Workspace.PendingApprovals);

        var activityRequest = fixture.Ask(Request());
        fixture.Main.ShowSurface(WorkspaceSurface.Activity);
        fixture.Main.UpdateLayout();
        var activityDeny = Assert.Single(fixture.Main.WorkspacePanel.GetVisualDescendants().OfType<Button>(),
            button => AutomationProperties.GetName(button) == "Deny");
        activityDeny.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Assert.Equal(ApprovalDecision.Deny, await activityRequest);
        Avalonia.Threading.Dispatcher.UIThread.RunJobs();
        Assert.Empty(fixture.Workspace.PendingApprovals);
        Assert.DoesNotContain(home.View.GetVisualDescendants().OfType<Button>(),
            button => AutomationProperties.GetName(button) == "Deny");
    }

    private sealed class Fixture : IDisposable
    {
        public TrexCore Core { get; }
        public Workspace Workspace { get; }
        public MainWindow Main { get; }
        public string Project { get; }
        public Fixture()
        {
            var root = Path.Combine(Path.GetTempPath(), "trex-approval-scope-" + Guid.NewGuid().ToString("N"));
            Project = Path.Combine(root, "project"); Directory.CreateDirectory(Project);
            Core = new TrexCore(PlatformFactory.Create(Path.Combine(root, "home")));
            Core.Settings.FirstRunComplete = true; Core.Settings.CheckForUpdates = false; Core.Settings.Notifications.Enabled = false;
            Core.SaveSettings(Core.Settings);
            Workspace = new Workspace(Core, Project); Main = new MainWindow(Workspace);
            Workspace.ShowSession(new Session { Id = "fixture-session", Project = Project });
        }
        public Task<ApprovalDecision> Ask(ApprovalRequest request, CancellationToken token = default)
        {
            var pending = Workspace.RequestApprovalAsync(request, token);
            Dispatcher.UIThread.RunJobs(); return pending;
        }
        public void Dispose() { Main.Close(); Workspace.Shutdown(); }
    }

    [AvaloniaFact]
    public async Task Approve_all_covers_routine_items_only_and_sensitive_items_stay_pending()
    {
        using var fixture = new Fixture();
        var routine = fixture.Ask(Request());
        var sensitive = fixture.Ask(new ApprovalRequest("Run a script", "Sensitive fixture", ["Fixture"]) { Risk = ApprovalRisk.Sensitive, Target = "script" });
        var ids = fixture.Workspace.PendingApprovals.Select(item => item.Id).ToArray();
        Assert.Equal(2, ids.Length);
        fixture.Workspace.ApproveRoutine(ids);
        Assert.Equal(ApprovalDecision.Allow, await routine);
        var left = Assert.Single(fixture.Workspace.PendingApprovals);
        Assert.Equal(ApprovalRisk.Sensitive, left.Request.Risk);
        fixture.Workspace.DenyAll([left.Id]);
        Assert.Equal(ApprovalDecision.Deny, await sensitive);
    }

    [AvaloniaFact]
    public async Task A_core_program_name_alone_is_never_allowed_without_asking()
    {
        using var fixture = new Fixture();
        var named = fixture.Ask(new ApprovalRequest("Run graphify", "Named only", ["Fixture"]) { ToolId = "graphify", Provider = "graphify", Capability = "graphify", Risk = ApprovalRisk.LocalExecution });
        fixture.Workspace.ResolveApproval(Assert.Single(fixture.Workspace.PendingApprovals).Id, ApprovalScope.Deny);
        Assert.Equal(ApprovalDecision.Deny, await named);
    }
}
