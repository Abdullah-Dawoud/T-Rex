using System.Collections;
using System.Reflection;
using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using Trex.Core.Agents;
using Trex.Core.Orchestration;
using Trex.Core;
using Trex.Core.Platform;
using Trex.Core.Runtime;
using Trex.Core.Sessions;
using Trex.Desktop.Pages;
using Xunit;

namespace Trex.Desktop.Tests;

/// <summary>
/// Opening a chat from a list or from Activity is a read. The person pressed a control that says "Open", so nothing may be created and nothing
/// may run: a navigation that starts a run spends money nobody asked it to spend.
/// </summary>
public sealed class OpenFromActivityTests
{
    private sealed class Fixture : IDisposable
    {
        public Trex.Core.TrexCore Core { get; }
        public Workspace Workspace { get; }
        public MainWindow Main { get; }
        public string Project { get; }

        public Fixture()
        {
            var root = Path.Combine(Path.GetTempPath(), "trex-open-" + Guid.NewGuid().ToString("N"));
            Project = Path.Combine(root, "project");
            Directory.CreateDirectory(Project);
            Core = new Trex.Core.TrexCore(PlatformFactory.Create(Path.Combine(root, "home")));
            Core.Settings.FirstRunComplete = true;
            Core.Settings.CheckForUpdates = false;
            Core.Settings.Notifications.Enabled = false;
            Core.SaveSettings(Core.Settings);
            Workspace = new Workspace(Core, Project);
            Main = new MainWindow(Workspace);
        }

        public void Dispose() { Main.Close(); Workspace.Shutdown(); }
    }

    [AvaloniaTheory]
    [InlineData(SessionStatus.Running)]
    [InlineData(SessionStatus.WaitingForInput)]
    [InlineData(SessionStatus.WaitingForApproval)]
    [InlineData(SessionStatus.Interrupted)]
    public void Opening_a_chat_that_is_not_finished_does_not_resume_it(SessionStatus status)
    {
        using var fixture = new Fixture();
        var saved = new Session
        {
            Id = "20261209-063224-e14d6e", Project = fixture.Project, Status = status,
            Request = "Create z9.txt in this project with one line: hello z9",
        };
        // The recorded shape of a chat parked on the person: an approval with no state, and the wait that draws it.
        RuntimeEvents.Append(saved, new()
        {
            Kind = RuntimeEventKind.ApprovalRequired, Title = "Waiting for your approval to change files",
            Detail = "Create z9.txt", Agent = "You",
        });
        RuntimeEvents.Append(saved, new()
        {
            Kind = RuntimeEventKind.Status, NativeType = "scheduler_wait", State = "Waiting", Agent = "You",
            Title = "Waiting for workspace write approval", Detail = "Create z9.txt", TaskId = "task-0001",
        });
        Assert.True(fixture.Core.Sessions.Save(saved));
        string[] Ids() => fixture.Core.Sessions.List().Select(item => item.Id).OrderBy(id => id, StringComparer.Ordinal).ToArray();
        var before = Ids();

        // The Activity card's own path: show the chat, then land on Home.
        fixture.Workspace.ShowSession(fixture.Core.Sessions.Load(saved.Id)!);
        fixture.Main.Navigate("home");
        Dispatcher.UIThread.RunJobs();
        fixture.Main.UpdateLayout();
        Dispatcher.UIThread.RunJobs();

        Assert.Equal(before, Ids());
        Assert.Equal(saved.Id, fixture.Workspace.Session?.Id);
        Assert.False(fixture.Workspace.IsRunning);
    }

    [AvaloniaFact]
    public void Opening_a_chat_whose_run_is_parked_reattaches_it_and_starts_nothing()
    {
        using var fixture = new Fixture();
        // A run parked exactly as Workspace.ParkRunning parks it, the same way BackgroundApprovalOriginTests builds one: the engine is alive and
        // waiting, and the chat is in the background list.
        var adapter = new OllamaAdapter(() => "fixture");
        var member = new TeamMember(adapter, "fixture", null, true, PrivacyKind.Local);
        var engine = new RequestEngine(new RequestOptions { Project = fixture.Project, Request = "Run the fixture command", Members = [member], Leader = member },
            new AgentRegistry(fixture.Core.Platform, [adapter]), fixture.Workspace);
        var chat = engine.Session;
        var workspaceType = typeof(Workspace);
        var parkedType = workspaceType.GetNestedType("ParkedRun", BindingFlags.NonPublic)!;
        var parked = (IDictionary)workspaceType.GetField("_parked", BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(fixture.Workspace)!;
        parked[chat.Id] = Activator.CreateInstance(parkedType, [engine, new CancellationTokenSource()]);
        Assert.True(fixture.Core.Sessions.Save(chat));
        string[] Ids() => fixture.Core.Sessions.List().Select(item => item.Id).OrderBy(id => id, StringComparer.Ordinal).ToArray();
        var before = Ids();

        // The Activity card's own path into Home, with the run alive in this app.
        fixture.Workspace.ShowSession(chat);
        fixture.Main.Navigate("home");
        Dispatcher.UIThread.RunJobs();
        fixture.Main.UpdateLayout();
        Dispatcher.UIThread.RunJobs();

        // No second chat, and nothing new started from this one.
        Assert.Equal(before, Ids());
        Assert.DoesNotContain(fixture.Core.Sessions.List(), item => item.ContinuedFrom == chat.Id);
        // The live run came back to the front instead of being restarted.
        Assert.Equal(chat.Id, fixture.Workspace.Session?.Id);
        Assert.Contains(chat.Id, fixture.Workspace.RunningSessionIds);
        Assert.Equal(0, fixture.Workspace.BackgroundRuns);
    }

    [AvaloniaFact]
    public void Opening_a_saved_chat_writes_no_session_file_and_starts_nothing()
    {
        var root = Path.Combine(Path.GetTempPath(), "trex-open-" + Guid.NewGuid().ToString("N"));
        var project = Path.Combine(root, "project");
        Directory.CreateDirectory(project);
        var core = new TrexCore(PlatformFactory.Create(Path.Combine(root, "home")));
        core.Settings.FirstRunComplete = true;
        core.Settings.CheckForUpdates = false;
        core.Settings.Notifications.Enabled = false;
        core.SaveSettings(core.Settings);
        var workspace = new Workspace(core, project);
        var main = new MainWindow(workspace);
        try
        {
            var saved = new Session
            {
                Id = "20261209-063224-e14d6e", Project = project, Status = SessionStatus.Interrupted,
                Request = "Create z9.txt in this project with one line: hello z9",
            };
            Assert.True(core.Sessions.Save(saved));
            string[] Ids() => core.Sessions.List().Select(item => item.Id).OrderBy(id => id, StringComparer.Ordinal).ToArray();
            var before = Ids();

            workspace.ShowSession(core.Sessions.Load(saved.Id)!);

            // The same list of chats, not one more: opening created no session.
            Assert.Equal(before, Ids());
            // The chat that was asked for is the one on screen, and nothing is running.
            Assert.Equal(saved.Id, workspace.Session?.Id);
            Assert.False(workspace.IsRunning);
            Assert.Empty(workspace.PendingApprovals);
        }
        finally
        {
            main.Close();
            workspace.Shutdown();
        }
    }
}
