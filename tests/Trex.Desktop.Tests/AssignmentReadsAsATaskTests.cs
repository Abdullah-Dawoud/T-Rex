using System.Text.Json;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Trex.Core;
using Trex.Core.Platform;
using Trex.Core.Sessions;
using Trex.Desktop.Pages;
using Xunit;

namespace Trex.Desktop.Tests;

/// <summary>
/// "Show in Live work" opened an internal executor log: the tester read the raw executor brief and an absolute workspace path where a
/// conversation should be. The messages here are the ones that chat really recorded, kept in fixtures/session-065108.json (session
/// 20261209-065108-2f2ee7), so the card is judged on the text that produced the defect.
/// </summary>
public sealed class AssignmentReadsAsATaskTests
{
    private static (string Request, string Brief) Recorded()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "Trex.slnx"))) directory = directory.Parent;
        Assert.NotNull(directory);
        using var document = JsonDocument.Parse(File.ReadAllText(Path.Combine(directory!.FullName, "tests", "Trex.Desktop.Tests", "fixtures", "session-065108.json")));
        var assignments = document.RootElement.GetProperty("messages").EnumerateArray()
            .Where(item => item.GetProperty("type").GetString() == "assignment")
            .Select(item => item.GetProperty("text").GetString() ?? "").ToList();
        Assert.Equal(2, assignments.Count);
        return (assignments[0], assignments[1]);
    }

    [Fact]
    public void The_task_line_is_what_the_conversation_shows_and_the_brief_is_the_detail()
    {
        var (request, brief) = Recorded();
        // The person's own assignment is one line: nothing to hide, shown as it is.
        Assert.Equal((request, ""), RoomPage.Brief(request));
        // A revision request is shown by the person's words, not by the instruction T-Rex put in front of them.
        var revision = RoomPage.Brief(Trex.Core.Sessions.RevisionRequest.Prefix + "add a second line saying goodbye r24\nPerform applicable self-checks. Report remaining limitations.");
        Assert.Equal("add a second line saying goodbye r24", revision.Task);
        Assert.DoesNotContain("Revise the existing", revision.Task + revision.Details);

        var (task, details) = RoomPage.Brief(brief);
        Assert.Equal("Create z9.txt", task);
        // The brief still starts with the role the executor was given; Details shows the instruction, not the system prompt.
        Assert.Contains("ROLE: executor", brief);
        Assert.DoesNotContain("ROLE: executor", details);
        Assert.StartsWith("In ", details);
        // The brief is kept, and its folder is written the way a person reads it. This recorded chat has no project, so the folder is T-Rex's own
        // 32-character workspace and Details calls it "the temporary workspace folder" (it used to print "~/.local/share/trex/workspaces/<id>").
        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        Assert.DoesNotContain(home, details);
        Assert.Contains("the temporary workspace folder", details);
        Assert.DoesNotMatch("[0-9a-f]{32}", details);
    }

    [AvaloniaFact]
    public void The_card_shows_the_task_and_offers_the_brief_behind_details()
    {
        var (_, brief) = Recorded();
        var root = Path.Combine(Path.GetTempPath(), "trex-assignment-" + Guid.NewGuid().ToString("N"));
        var core = new TrexCore(PlatformFactory.Create(root));
        core.Settings.FirstRunComplete = true; core.Settings.CheckForUpdates = false;
        var workspace = new Workspace(core); var main = new MainWindow(workspace);
        try
        {
            main.Navigate("room"); main.Show();
            workspace.Messages.Add(new AgentMessage
            {
                Seq = 1, From = "OpenCode", To = "OpenCode", Type = MessageType.Assignment, Text = brief,
                At = new DateTimeOffset(2026, 12, 9, 6, 51, 8, TimeSpan.FromHours(2)),
            });
            main.UpdateLayout(); Dispatcher.UIThread.RunJobs(); main.UpdateLayout();

            List<string> Texts() => main.GetVisualDescendants().OfType<TextBlock>().Select(block => block.Text ?? "").ToList();
            // What the tester saw is gone from the conversation: no brief, no absolute path.
            Assert.Contains("Create z9.txt", Texts());
            Assert.DoesNotContain(Texts(), text => text.Contains("ROLE: executor"));
            var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            Assert.DoesNotContain(Texts(), text => text.Contains(home));

            var details = Assert.Single(main.GetVisualDescendants().OfType<Button>(),
                button => button.GetVisualDescendants().OfType<TextBlock>().Any(block => block.Text == "Details"));
            details.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Dispatcher.UIThread.RunJobs(); main.UpdateLayout(); Dispatcher.UIThread.RunJobs();

            // Asked for, the instruction is there without the role sentence, with the path still written the shortened way.
            Assert.Contains(Texts(), text => text.Contains("create a file named z9.txt"));
            Assert.DoesNotContain(Texts(), text => text.Contains("ROLE: executor"));
            Assert.DoesNotContain(Texts(), text => text.Contains(home));
        }
        finally { main.Close(); workspace.Shutdown(); }
    }
}
