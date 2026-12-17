using System.Reflection;
using Avalonia.Headless.XUnit;
using Trex.Core;
using Trex.Core.Orchestration;
using Trex.Core.Platform;
using Trex.Core.Sessions;
using Trex.Core.Settings;
using Xunit;

namespace Trex.Desktop.Tests;

/// <summary>
/// Work order item 18: turning Full Access off ends it for the project the switch names, for every chat in it and for a request
/// running in the background. A trusted folder no longer keeps it on, and a saved chat's flag does not bring it back.
/// </summary>
public sealed class FullAccessRevocationTests
{
    private sealed class ConsentUi : IWorkspaceUi
    {
        public Task<bool> ConfirmAsync(string title, string message, string confirm, string cancel) => Task.FromResult(true);
        public void Toast(string title, string message, ToastKind kind) { }
        public void Notify(string title, string message, ToastKind kind, bool onlyWhenInactive = false) { }
        public Task<ApprovalDecision> ApprovalAsync(ApprovalRequest request) => Task.FromResult(ApprovalDecision.Deny);
        public Task<MissingChoice> ResolveMissingAsync(MissingCapability missing, IReadOnlyList<MissingCapability> all) => Task.FromResult(MissingChoice.Cancel);
        public Task<bool> ConnectToolAsync(string skillId) => Task.FromResult(false);
    }

    private sealed class Fixture : IDisposable
    {
        public TrexCore Core { get; }
        public Workspace Workspace { get; }
        public string Project { get; }
        private readonly string _root;
        public Fixture()
        {
            _root = Path.Combine(Path.GetTempPath(), "trex-full-access-" + Guid.NewGuid().ToString("N"));
            Project = Path.Combine(_root, "project"); Directory.CreateDirectory(Project);
            Core = new TrexCore(PlatformFactory.Create(Path.Combine(_root, "home")));
            Core.Settings.FirstRunComplete = true; Core.Settings.CheckForUpdates = false; Core.Settings.Notifications.Enabled = false;
            Core.SaveSettings(Core.Settings);
            Workspace = new Workspace(Core, Project) { Ui = new ConsentUi() };
        }
        public void Dispose()
        {
            Workspace.Shutdown();
            try { Directory.Delete(_root, recursive: true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        }
    }

    /// <summary>The live grant a run captures when it starts (Workspace.CaptureNativeWorkspaceGrant), owned by <paramref name="session"/>.</summary>
    private static Func<bool>? RunGrant(Workspace workspace, Session session)
    {
        var ownerType = typeof(Workspace).GetNestedType("GrantOwner", BindingFlags.NonPublic)!;
        var owner = Activator.CreateInstance(ownerType, nonPublic: true)!;
        ownerType.GetField("Session")!.SetValue(owner, session);
        var capture = typeof(Workspace).GetMethod("CaptureNativeWorkspaceGrant", BindingFlags.NonPublic | BindingFlags.Instance)!;
        return (Func<bool>?)capture.Invoke(workspace, [workspace.Project, owner]);
    }

    [AvaloniaFact]
    public async Task Turning_it_off_ends_it_for_every_chat_in_the_project_and_for_a_run_in_the_background()
    {
        using var fixture = new Fixture();
        var workspace = fixture.Workspace;
        var first = new Session { Id = "chat-one", Project = fixture.Project };
        workspace.ShowSession(first);
        await workspace.SetFullAccessAsync(true);
        Assert.True(workspace.FullAccessActive);
        // A request of the first chat keeps running while the user moves to another chat of the same project.
        var running = RunGrant(workspace, first);
        Assert.NotNull(running);

        var second = new Session { Id = "chat-two", Project = fixture.Project };
        workspace.ShowSession(second);
        await workspace.SetFullAccessAsync(true);
        Assert.True(workspace.FullAccessActive);
        Assert.True(running!());

        await workspace.SetFullAccessAsync(false);
        Assert.False(workspace.FullAccessActive);
        Assert.False(running());
        workspace.ShowSession(first);
        Assert.False(workspace.FullAccessActive);
    }

    [AvaloniaFact]
    public async Task A_saved_full_access_chat_reopened_later_does_not_regain_it()
    {
        using var fixture = new Fixture();
        var workspace = fixture.Workspace;
        // A chat saved while Full Access was on, opened again in a later app run.
        workspace.ShowSession(new Session { Id = "saved-chat", Project = fixture.Project, FullAccess = true });
        Assert.False(workspace.FullAccessActive);
        Assert.False(RunGrant(workspace, workspace.Session!)?.Invoke() == true);

        await workspace.SetFullAccessAsync(true);
        Assert.True(workspace.FullAccessActive);
        await workspace.SetFullAccessAsync(false);
        workspace.ShowSession(new Session { Id = "other-saved-chat", Project = fixture.Project, FullAccess = true });
        Assert.False(workspace.FullAccessActive);
    }

    [AvaloniaFact]
    public async Task Turning_it_off_in_a_trusted_folder_turns_it_off()
    {
        using var fixture = new Fixture();
        var workspace = fixture.Workspace;
        var chat = new Session { Id = "trusted-chat", Project = fixture.Project };
        workspace.ShowSession(chat);
        workspace.SetFolderTrust(true);
        Assert.False(workspace.FullAccessActive);
        await workspace.SetFullAccessAsync(true);
        Assert.True(workspace.FullAccessActive);
        var running = RunGrant(workspace, chat);
        Assert.True(running!());

        await workspace.SetFullAccessAsync(false);
        Assert.False(workspace.FullAccessActive);
        Assert.False(running());
        Assert.False(workspace.FolderTrusted);
        Assert.False(fixture.Core.SettingsStore.LoadProject(fixture.Project).Trusted);
    }

    [AvaloniaFact]
    public async Task Ask_every_time_and_write_project_files_off_end_every_grant()
    {
        using var fixture = new Fixture();
        var workspace = fixture.Workspace;
        var chat = new Session { Id = "chat", Project = fixture.Project };
        workspace.ShowSession(chat);
        await workspace.SetFullAccessAsync(true);
        var running = RunGrant(workspace, chat);

        workspace.SetApprovalMode(ApprovalMode.AskEveryTime);
        Assert.False(running!());
        workspace.SetApprovalMode(ApprovalMode.Smart);
        Assert.False(workspace.FullAccessActive);
        Assert.False(running());

        await workspace.SetFullAccessAsync(true);
        running = RunGrant(workspace, chat);
        Assert.True(running!());
        workspace.RevokeFullAccessEverywhere();
        Assert.False(running());
        Assert.False(workspace.FullAccessActive);
    }
}
