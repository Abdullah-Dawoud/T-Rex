using System.Collections;
using System.Reflection;
using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using Trex.Core;
using Trex.Core.Agents;
using Trex.Core.Orchestration;
using Trex.Core.Platform;
using Trex.Core.Sessions;
using Trex.Core.Settings;
using Xunit;

namespace Trex.Desktop.Tests;

/// <summary>
/// Work order item 19: an approval raised by a request running in the background belongs to that request's own chat and project.
/// It is decided under that project's saved grants, recorded in that chat, and a saved choice is written for that project, while
/// another project is on screen.
/// </summary>
public sealed class BackgroundApprovalOriginTests
{
    private static ApprovalRequest Request() =>
        new("Allow fixture command?", "Run a local fixture command.", ["Fixture"])
        { Risk = ApprovalRisk.WorkspaceWrite, Capability = "task-access:commands;", Provider = "fixture-provider", TaskId = "task-a" };

    private sealed class Fixture : IDisposable
    {
        public TrexCore Core { get; }
        public Workspace Workspace { get; }
        public string ProjectA { get; }
        public string ProjectB { get; }
        public Session ChatA { get; private set; } = null!;
        public Session ChatB { get; }
        private IEngineHost _host = null!;
        private readonly string _root;

        public Fixture()
        {
            _root = Path.Combine(Path.GetTempPath(), "trex-background-approval-" + Guid.NewGuid().ToString("N"));
            ProjectA = Path.Combine(_root, "project-a"); Directory.CreateDirectory(ProjectA);
            ProjectB = Path.Combine(_root, "project-b"); Directory.CreateDirectory(ProjectB);
            Core = new TrexCore(PlatformFactory.Create(Path.Combine(_root, "home")));
            Core.Settings.FirstRunComplete = true; Core.Settings.CheckForUpdates = false; Core.Settings.Notifications.Enabled = false;
            Core.SaveSettings(Core.Settings);
            Workspace = new Workspace(Core, ProjectA) { Ui = new Consent() };
            ParkRequestInA();
            Workspace.OpenProject(ProjectB);
            ChatB = new Session { Id = "chat-b", Project = ProjectB };
            Workspace.ShowSession(ChatB);
        }

        /// <summary>A request of project A, parked as Workspace.ParkRunning does, with the engine host the workspace gives each request.</summary>
        private void ParkRequestInA()
        {
            var adapter = new OllamaAdapter(() => "fixture");
            var member = new TeamMember(adapter, "fixture", null, true, PrivacyKind.Local);
            var engine = new RequestEngine(new RequestOptions { Project = ProjectA, Request = "Run the fixture command", Members = [member], Leader = member },
                new AgentRegistry(Core.Platform, [adapter]), Workspace);
            ChatA = engine.Session;
            var type = typeof(Workspace);
            var ownerType = type.GetNestedType("GrantOwner", BindingFlags.NonPublic)!;
            var owner = Activator.CreateInstance(ownerType, nonPublic: true)!;
            ownerType.GetField("Session")!.SetValue(owner, engine.Session);
            var originType = type.GetNestedType("ApprovalOrigin", BindingFlags.NonPublic)!;
            var origin = Activator.CreateInstance(originType, [Core.SettingsStore.LoadProject(ProjectA), ProjectA, owner])!;
            var hostType = type.GetNestedType("RequestHost", BindingFlags.NonPublic)!;
            _host = (IEngineHost)Activator.CreateInstance(hostType, [Workspace, origin])!;
            var parkedType = type.GetNestedType("ParkedRun", BindingFlags.NonPublic)!;
            var parked = (IDictionary)type.GetField("_parked", BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(Workspace)!;
            parked[engine.Session.Id] = Activator.CreateInstance(parkedType, [engine, new CancellationTokenSource()]);
        }

        public Task<ApprovalDecision> AskFromA()
        {
            var pending = _host.RequestApprovalAsync(Request(), default);
            Dispatcher.UIThread.RunJobs();
            return pending;
        }

        public void Dispose()
        {
            Workspace.Shutdown();
            try { Directory.Delete(_root, recursive: true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        }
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

    [AvaloniaFact]
    public async Task The_approval_is_recorded_in_A_and_a_saved_choice_is_written_for_A()
    {
        using var fixture = new Fixture();
        var asked = fixture.AskFromA();
        var pending = Assert.Single(fixture.Workspace.PendingApprovals);
        Assert.True(SessionStore.SamePath(fixture.ProjectA, pending.Project));
        Assert.Equal(fixture.ChatA.Id, pending.SessionId);
        Assert.Contains(RuntimeEvents.Snapshot(fixture.ChatA), item => item.Kind == RuntimeEventKind.ApprovalRequired);
        Assert.DoesNotContain(RuntimeEvents.Snapshot(fixture.ChatB), item => item.Kind == RuntimeEventKind.ApprovalRequired);

        fixture.Workspace.ResolveApproval(pending.Id, ApprovalScope.Project);
        Assert.Equal(ApprovalDecision.Allow, await asked);
        var saved = Assert.Single(fixture.Core.Settings.Approvals.Saved);
        Assert.True(SessionStore.SamePath(fixture.ProjectA, saved.Project));

        // The next routine call of the same kind from A uses A's saved choice, while B is still on screen.
        Assert.Equal(ApprovalDecision.Allow, await fixture.AskFromA());
        Assert.Empty(fixture.Workspace.PendingApprovals);
        Assert.Contains(RuntimeEvents.Snapshot(fixture.ChatA), item => item.Title == "Allowed by a saved approval");
    }

    [AvaloniaFact]
    public async Task The_on_screen_project_s_grant_and_Full_Access_do_not_decide_for_A()
    {
        using var fixture = new Fixture();
        fixture.Core.Settings.Approvals.Saved.Add(new()
        {
            Project = fixture.ProjectB, Capability = Request().Capability, Risk = ApprovalRisk.WorkspaceWrite, Scope = ApprovalScope.Project,
        });
        await fixture.Workspace.SetFullAccessAsync(true);
        Assert.True(fixture.Workspace.FullAccessActive);

        var asked = fixture.AskFromA();
        var pending = Assert.Single(fixture.Workspace.PendingApprovals);
        fixture.Workspace.ResolveApproval(pending.Id, ApprovalScope.Deny);
        Assert.Equal(ApprovalDecision.Deny, await asked);
        Assert.DoesNotContain(RuntimeEvents.Snapshot(fixture.ChatB), item => item.Kind == RuntimeEventKind.ApprovalUsed);
    }
}
