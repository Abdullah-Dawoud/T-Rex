using System.Reflection;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Trex.Core;
using Trex.Core.Platform;
using Trex.Core.Sessions;
using Trex.Desktop.Pages;
using Xunit;

namespace Trex.Desktop.Tests;

/// <summary>
/// The conversation list is the main way back to a person's own work. Clicking a row has to open that conversation: the tester saw
/// rows that only highlighted, which reads as a broken list.
/// </summary>
public sealed class ConversationRowOpensTests
{
    private static IReadOnlyList<Button> Rows(ConversationList list)
    {
        var items = (StackPanel)typeof(ConversationList).GetField("_items", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(list)!;
        return Avalonia.LogicalTree.LogicalExtensions.GetLogicalDescendants(items).OfType<Button>().ToList();
    }

    /// <summary>
    /// Awaits real refreshes instead of sleeping: the list reads the chat index on a worker thread, which a busy CI runner can take
    /// well over a second to schedule. A refresh can also give way to a newer one, so this refreshes again until the row shows.
    /// </summary>
    private static async Task<Button?> RowNamed(ConversationList list, string name)
    {
        for (var attempt = 0; attempt < 20; attempt++)
        {
            await list.RefreshNowAsync();
            Dispatcher.UIThread.RunJobs();
            if (Rows(list).FirstOrDefault(button => AutomationProperties.GetName(button).StartsWith(name, StringComparison.Ordinal)) is { } row) return row;
        }
        return null;
    }

    [AvaloniaFact]
    public async Task Clicking_a_conversation_row_opens_that_conversation()
    {
        var root = Path.Combine(Path.GetTempPath(), "trex-row-" + Guid.NewGuid().ToString("N"));
        var project = Path.Combine(root, "proj");
        Directory.CreateDirectory(project);
        var core = new TrexCore(PlatformFactory.Create(Path.Combine(root, "profile")));
        core.Settings.FirstRunComplete = true;
        core.Settings.CheckForUpdates = false;
        var workspace = new Workspace(core, null);
        var main = new MainWindow(workspace) { Width = 1280, Height = 900 };
        try
        {
            workspace.OpenProject(project);
            var first = new Session { Project = project, Request = "First chat", Title = "First chat" };
            var second = new Session { Project = project, Request = "Second chat", Title = "Second chat" };
            Assert.True(core.Sessions.Save(first));
            Assert.True(core.Sessions.Save(second));
            workspace.ShowSession(first);
            main.Show();
            main.Navigate("home");
            var list = new ConversationList(main);
            var row = await RowNamed(list, "Second chat");
            Assert.True(row is not null, "no row for Second chat; buttons found: " + string.Join(" | ", Rows(list).Select(AutomationProperties.GetName)));
            row!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Dispatcher.UIThread.RunJobs();
            Assert.Equal(second.Id, workspace.Session?.Id);
        }
        finally { main.Close(); workspace.Shutdown(); }
    }

    [AvaloniaFact]
    public async Task A_folded_row_names_the_chat_it_shows_in_its_tooltip_not_the_chain_root()
    {
        var root = Path.Combine(Path.GetTempPath(), "trex-tip-" + Guid.NewGuid().ToString("N"));
        var project = Path.Combine(root, "proj");
        Directory.CreateDirectory(project);
        var core = new TrexCore(PlatformFactory.Create(Path.Combine(root, "profile")));
        core.Settings.FirstRunComplete = true;
        core.Settings.CheckForUpdates = false;
        var workspace = new Workspace(core, null);
        var main = new MainWindow(workspace) { Width = 1280, Height = 900 };
        try
        {
            workspace.OpenProject(project);
            var first = new Session { Project = project, Request = "create r24a", Title = "create r24a" };
            var second = new Session { Project = project, Request = "create r30", Title = "create r30", ContinuedFrom = first.Id };
            Assert.True(core.Sessions.Save(first));
            Assert.True(core.Sessions.Save(second));
            main.Show();
            main.Navigate("home");
            var list = new ConversationList(main);
            var row = await RowNamed(list, "create r30");
            Assert.True(row is not null, "no row: " + string.Join(" | ", Rows(list).Select(AutomationProperties.GetName)));
            var tips = Rows(list).Select(button => Avalonia.Controls.ToolTip.GetTip(button)?.ToString() ?? "").Where(text => text.Length > 0).ToList();
            Assert.Contains(tips, text => text.StartsWith("create r30", StringComparison.Ordinal));
            Assert.DoesNotContain(tips, text => text.Contains("r24a", StringComparison.Ordinal));
        }
        finally { main.Close(); workspace.Shutdown(); }
    }
}
