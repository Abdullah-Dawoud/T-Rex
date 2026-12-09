using System.Text.Json;
using System.Text.Json.Serialization;
using Avalonia.Controls;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Trex.Core;
using Trex.Core.Platform;
using Trex.Core.Runtime;
using Trex.Core.Sessions;
using Trex.Desktop.Pages;
using Avalonia.Headless.XUnit;
using Xunit;

namespace Trex.Desktop.Tests;

/// <summary>
/// The header over a chat loaded from disk. The tester photographed a chat that read "Working" with a clock frozen at 01:33 and a Stop, nine
/// minutes after the app was restarted, over a card asking for a decision. The record still said Running; nothing in this app owned it.
/// </summary>
public sealed class SavedChatHeaderTests
{
    private static Session Recorded()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "Trex.slnx"))) directory = directory.Parent;
        Assert.NotNull(directory);
        var text = File.ReadAllText(Path.Combine(directory!.FullName, "tests", "Trex.Tests", "fixtures", "approve1-events.json"));
        var options = new JsonSerializerOptions
        {
            PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower,
            PropertyNameCaseInsensitive = true,
            Converters = { new JsonStringEnumConverter(JsonNamingPolicy.SnakeCaseLower) },
        };
        var events = JsonSerializer.Deserialize<List<RuntimeEvent>>(text, options);
        Assert.NotNull(events);
        var session = new Session { Id = "20261209-062456-05caa1", Status = SessionStatus.Running, Mode = "build", Request = "Create approve1.txt" };
        foreach (var item in events!) session.Events.Add(item);
        return session;
    }

    [AvaloniaFact]
    public void A_saved_chat_whose_owner_is_gone_draws_no_clock_and_no_stop()
    {
        var root = Path.Combine(Path.GetTempPath(), "trex-saved-header-" + Guid.NewGuid().ToString("N"));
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
            Assert.True(core.Sessions.Save(Recorded()));
            var saved = core.Sessions.Load("20261209-062456-05caa1");
            Assert.NotNull(saved);
            // The defect's precondition, measured on the file this app would open: the record still says it is working, and nothing here owns it.
            Assert.Equal(SessionStatus.Running, saved!.Status);
            Assert.DoesNotContain(saved.Id, workspace.RunningSessionIds);
            Assert.True(SessionStore.HasOpenApproval(saved));

            workspace.ShowSession(saved);
            main.Navigate("home");
            Dispatcher.UIThread.RunJobs();
            main.UpdateLayout();
            Dispatcher.UIThread.RunJobs();

            var header = main.Page<HomePage>("home").LiveHeaderForTest;
            Assert.NotNull(header);
            // No clock and no Stop: there is no run here to measure or to stop.
            Assert.Equal("", header!.ClockText);
            Assert.Empty(header.GetVisualDescendants().OfType<Button>());
            // And it says what the chat actually needs, not that it is working. The load path marks a record nothing owns as Interrupted and
            // closes the wait it saved, so the word here is Interrupted; a live chat parked on the same approval reads "Needs your approval".
            Assert.Equal("Interrupted", header.StateText);
            // And the chat is not offering itself as something the person can answer: the stop closed the ask it had saved.
            Assert.False(workspace.OpenChatAwaitsThePerson);
        }
        finally
        {
            main.Close();
            workspace.Shutdown();
        }
    }

    [Fact]
    public void A_saved_record_nothing_owns_is_never_drawn_as_working()
    {
        // The one rule behind the header: the status the header draws runs the ownership test the store runs. Not owned and still claiming
        // Running reads Interrupted; a chat waiting on the person reads as waiting; a finished chat keeps what it recorded.
        var root = Path.Combine(Path.GetTempPath(), "trex-drawn-status-" + Guid.NewGuid().ToString("N"));
        var core = new TrexCore(PlatformFactory.Create(root));
        var workspace = new Workspace(core, null);
        try
        {
            var session = Recorded();
            Assert.Equal(SessionStatus.Interrupted, workspace.DrawnStatus(session, awaiting: false));
            Assert.Equal(SessionStatus.Interrupted, workspace.DrawnStatus(session, awaiting: true));
            session.Status = SessionStatus.Complete;
            Assert.Equal(SessionStatus.Complete, workspace.DrawnStatus(session, awaiting: false));
            Assert.Null(workspace.DrawnStatus(null, awaiting: false));
        }
        finally
        {
            workspace.Shutdown();
        }
    }
}
