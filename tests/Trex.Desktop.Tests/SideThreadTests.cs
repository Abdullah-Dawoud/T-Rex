using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.VisualTree;
using Trex.Core;
using Trex.Core.Platform;
using Trex.Core.Sessions;
using Trex.Desktop.Pages;
using Xunit;

namespace Trex.Desktop.Tests;

/// <summary>Each chat can open threads of its own beside the browser, and the chat itself stays as it was.</summary>
public sealed class SideThreadTests
{
    private static (TrexCore Core, Workspace Workspace, MainWindow Main, string Project) Open()
    {
        var root = Path.Combine(Path.GetTempPath(), "trex-side-thread-" + Guid.NewGuid().ToString("N"));
        var project = Path.Combine(root, "project");
        Directory.CreateDirectory(project);
        var core = new TrexCore(PlatformFactory.Create(Path.Combine(root, "home")));
        core.Settings.FirstRunComplete = true; core.Settings.CheckForUpdates = false; core.Settings.WorkspacePanelOpen = true;
        var workspace = new Workspace(core, project);
        var main = new MainWindow(workspace);
        main.Show();
        main.UpdateLayout();
        return (core, workspace, main, project);
    }

    private static Session Saved(TrexCore core, string project, string request, string parent = "")
    {
        var session = new Session { Project = project, Request = request, Title = request, ParentSessionId = parent, Status = SessionStatus.Complete };
        Assert.True(core.Sessions.Save(session));
        return session;
    }

    private static int Composers(MainWindow main) =>
        main.GetVisualDescendants().OfType<TextBox>().Count(box => AutomationProperties.GetName(box) == "Request");

    [AvaloniaFact]
    public void Showing_the_browser_never_opens_or_creates_a_thread()
    {
        var (core, workspace, main, project) = Open();
        try
        {
            var chat = Saved(core, project, "Main chat");
            workspace.ShowSession(chat);
            Saved(core, project, "Thread", parent: chat.Id);
            main.UpdateLayout();
            main.WorkspacePanel.Select(Trex.Core.Sessions.WorkspaceSurface.Browser);
            main.UpdateLayout();

            Assert.Null(main.SideThreadWorkspace);
            Assert.Equal(1, Composers(main));
        }
        finally { main.Close(); workspace.Shutdown(); }
    }

    [AvaloniaFact]
    public void Clicking_a_thread_shows_its_chat_in_the_side_panel_instead_of_the_browser()
    {
        var (core, workspace, main, project) = Open();
        try
        {
            var chat = Saved(core, project, "Main chat");
            workspace.ShowSession(chat);
            var thread = Saved(core, project, "Thread", parent: chat.Id);
            main.OpenSideThread(thread.Id, force: true);
            main.UpdateLayout();

            Assert.NotNull(main.SideThreadWorkspace);
            Assert.Equal(2, Composers(main));
            Assert.Equal(chat.Id, workspace.Session!.Id);
        }
        finally { main.Close(); workspace.Shutdown(); }
    }

    [AvaloniaFact]
    public void A_chat_with_nothing_sent_has_nothing_to_hang_a_thread_on()
    {
        var (_, workspace, main, _) = Open();
        try
        {
            main.WorkspacePanel.Select(Trex.Core.Sessions.WorkspaceSurface.Browser);
            main.UpdateLayout();
            Assert.Null(main.SideThreadWorkspace);
        }
        finally { main.Close(); workspace.Shutdown(); }
    }

    [AvaloniaFact]
    public void Closing_the_thread_gives_the_browser_back()
    {
        var (core, workspace, main, project) = Open();
        try
        {
            workspace.ShowSession(Saved(core, project, "Main chat"));
            main.NewSideThread();
            Assert.NotNull(main.SideThreadWorkspace);

            main.CloseSideThread(dismiss: true);
            main.UpdateLayout();

            Assert.Null(main.SideThreadWorkspace);
            Assert.Equal(1, Composers(main));
        }
        finally { main.Close(); workspace.Shutdown(); }
    }

    [AvaloniaFact]
    public void A_thread_never_changes_which_chat_the_folder_reopens_on()
    {
        var (core, workspace, main, project) = Open();
        try
        {
            var chat = Saved(core, project, "Main chat");
            workspace.ShowSession(chat);
            var thread = Saved(core, project, "Thread", parent: chat.Id);

            main.OpenSideThread(thread.Id, force: true);

            Assert.Equal(thread.Id, main.SideThreadWorkspace!.Session!.Id);
            Assert.Equal(chat.Id, core.SettingsStore.LoadProject(project).LastSessionId);
            Assert.Equal(chat.Id, workspace.Session!.Id);
        }
        finally { main.Close(); workspace.Shutdown(); }
    }

    [AvaloniaFact]
    public void A_new_thread_is_one_empty_chat_and_asking_again_does_not_add_another()
    {
        var (core, workspace, main, project) = Open();
        try
        {
            workspace.ShowSession(Saved(core, project, "Main chat"));
            main.NewSideThread();
            var first = main.SideThreadWorkspace;
            main.NewSideThread();
            Assert.Same(first, main.SideThreadWorkspace);
            Assert.Null(first!.Session);
        }
        finally { main.Close(); workspace.Shutdown(); }
    }

    [AvaloniaFact]
    public void Changing_the_chat_closes_the_thread_of_the_one_before()
    {
        var (core, workspace, main, project) = Open();
        try
        {
            workspace.ShowSession(Saved(core, project, "First chat"));
            main.NewSideThread();
            Assert.NotNull(main.SideThreadWorkspace);
            workspace.ShowSession(Saved(core, project, "Second chat"));
            Assert.Null(main.SideThreadWorkspace);
        }
        finally { main.Close(); workspace.Shutdown(); }
    }

    [AvaloniaFact]
    public async Task Each_thread_of_the_open_chat_is_one_circle_and_another_chats_threads_are_not_shown()
    {
        var (core, workspace, main, project) = Open();
        try
        {
            var chat = Saved(core, project, "Main chat");
            var other = Saved(core, project, "Other chat");
            Saved(core, project, "Thread one", chat.Id);
            Saved(core, project, "Thread two", chat.Id);
            Saved(core, project, "Not ours", other.Id);
            workspace.ShowSession(chat);
            Avalonia.Threading.Dispatcher.UIThread.RunJobs();
            Assert.Equal(2, ((System.Collections.IEnumerable)main.OwnedThreads(chat.Id)).Cast<object>().Count());
            workspace.ShowSession(other);
            Avalonia.Threading.Dispatcher.UIThread.RunJobs();
            // A thread cannot open threads of its own.
            var thread = core.Sessions.List().First(item => item.Title == "Thread one");
            await Assert.ThrowsAsync<InvalidOperationException>(() => main.StartOwnedThreadAsync(thread.Id, "Do something", ""));
            // A chat cannot read a thread that belongs to another chat.
            Assert.Throws<KeyNotFoundException>(() => main.OwnedThread(chat.Id, core.Sessions.List().First(item => item.Title == "Not ours").Id));
        }
        finally { main.Close(); workspace.Shutdown(); }
    }
}
