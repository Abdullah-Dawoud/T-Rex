using System.Text.Json;
using Avalonia.Headless.XUnit;
using Trex.Core;
using Trex.Core.Connections;
using Trex.Core.Orchestration;
using Trex.Core.Platform;
using Trex.Core.Sessions;
using Trex.Desktop.Pages;
using Xunit;

namespace Trex.Desktop.Tests;

/// <summary>
/// Work order item 20: a Full Access request parked in project A while project B is on screen. Its control calls resolve against A or are
/// refused; they never act in B.
/// </summary>
public sealed class ControlBridgeRequestProjectTests
{
    private sealed class Fixture : IDisposable
    {
        public string Root { get; } = Path.Combine(Path.GetTempPath(), "trex-bridge-projects-" + Guid.NewGuid().ToString("N"));
        public string ProjectA => Path.Combine(Root, "project-a");
        public string ProjectB => Path.Combine(Root, "project-b");
        public TrexCore Core { get; }
        public Workspace Workspace { get; }
        public MainWindow Main { get; }
        public Fixture()
        {
            Directory.CreateDirectory(ProjectA); Directory.CreateDirectory(ProjectB);
            File.WriteAllText(Path.Combine(ProjectA, "only-in-a.txt"), "a");
            File.WriteAllText(Path.Combine(ProjectB, "only-in-b.txt"), "b");
            Core = new TrexCore(PlatformFactory.Create(Path.Combine(Root, "home")));
            Core.Settings.FirstRunComplete = true; Core.Settings.CheckForUpdates = false; Core.Settings.Notifications.Enabled = false;
            Core.SaveSettings(Core.Settings);
            // Project B is on screen.
            Workspace = new Workspace(Core, ProjectB);
            Main = new MainWindow(Workspace);
            Workspace.Ui = new Consent(); // after the window, which installs its own dialogs
            Workspace.ShowSession(new Session { Id = "session-b", Project = ProjectB });
        }
        public void Dispose() { Main.Close(); Workspace.Shutdown(); }
    }

    private sealed class Consent : IWorkspaceUi
    {
        public Task<bool> ConfirmAsync(string title, string message, string confirm, string cancel) => Task.FromResult(true);
        public void Toast(string title, string message, ToastKind kind) { }
        public void Notify(string title, string message, ToastKind kind, bool onlyWhenInactive = false) { }
        public Task<ApprovalDecision> ApprovalAsync(ApprovalRequest request) => Task.FromResult(ApprovalDecision.Deny);
        public Task<MissingChoice> ResolveMissingAsync(MissingCapability missing, IReadOnlyList<MissingCapability> all) => Task.FromResult(MissingChoice.Cancel);
        public Task<bool> ConnectToolAsync(string skillId) => Task.FromResult(false);
    }

    private static ControlContext ParkedIn(string project) => new(project, () => new ControlPermissions(true, true, true), () => true);

    private static Task<object?> Call(Fixture fixture, string tool, object arguments, ControlContext? context) =>
        fixture.Main.ControlBridge.CallAsync(tool, JsonSerializer.SerializeToElement(arguments), context, default);

    [AvaloniaFact]
    public async Task A_relative_file_from_a_request_in_A_resolves_in_A_while_B_is_on_screen()
    {
        using var fixture = new Fixture();
        var parked = ParkedIn(fixture.ProjectA);
        Assert.NotNull(await Call(fixture, "file_open", new { path = "only-in-a.txt" }, parked));
        // Never resolved against B: B's file is not found for the request in A.
        await Assert.ThrowsAsync<FileNotFoundException>(() => Call(fixture, "file_open", new { path = "only-in-b.txt" }, parked));
        // The window's own calls still resolve against the project on screen.
        Assert.NotNull(await Call(fixture, "file_open", new { path = "only-in-b.txt" }, null));
        await Assert.ThrowsAsync<FileNotFoundException>(() => Call(fixture, "file_open", new { path = "only-in-a.txt" }, null));
    }

    [AvaloniaFact]
    public async Task An_asynchronous_tool_still_reports_its_own_result_for_a_request()
    {
        using var fixture = new Fixture();
        // browser_read runs asynchronously on the UI thread; its own error reaches the caller instead of a pending task.
        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => Call(fixture, "browser_read", new { }, ParkedIn(fixture.ProjectA)));
        Assert.Contains("No browser tab is open", error.Message);
    }

    [AvaloniaFact]
    public async Task A_terminal_command_from_a_request_in_A_is_refused_while_B_is_on_screen()
    {
        using var fixture = new Fixture();
        var refused = await Assert.ThrowsAsync<InvalidOperationException>(() => Call(fixture, "terminal_run", new { command = "echo fixture" }, ParkedIn(fixture.ProjectA)));
        Assert.Equal(TrexControlHost.OtherProjectTerminal, refused.Message);
    }

    [AvaloniaFact]
    public async Task A_request_uses_its_own_grant_not_the_Full_Access_of_the_project_on_screen()
    {
        using var fixture = new Fixture();
        fixture.Core.Settings.Permissions.RunCommands = false;
        fixture.Core.Settings.Approvals.AllowCommands = false;
        await fixture.Workspace.SetFullAccessAsync(true);
        Assert.True(fixture.Main.ControlBridge.CurrentPermissions().RunCommands);
        // The request in B on screen lost its grant; B's window-wide Full Access does not lend it one.
        var withoutGrant = new ControlContext(fixture.ProjectB, () => ControlPermissions.For(fixture.Core.Settings, false, FullAccessPolicy.For(false)), () => false);
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => Call(fixture, "terminal_run", new { command = "echo fixture" }, withoutGrant));
    }
}
