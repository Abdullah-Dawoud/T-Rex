using System.Reflection;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.LogicalTree;
using Avalonia.Threading;
using Trex.Core;
using Trex.Core.Platform;
using Trex.Core.Sessions;
using Trex.Desktop.Pages;
using Xunit;

namespace Trex.Desktop.Tests;

/// <summary>
/// Work order item 73: the History search read every session file on the UI thread for each keystroke. It now runs in the background:
/// typing shows "Searching" at once and the hits replace it when the scan finishes.
/// </summary>
public sealed class SessionSearchOffUiTests
{
    [AvaloniaFact]
    public async Task Typing_a_query_returns_at_once_and_shows_the_hits_when_the_scan_finishes()
    {
        var core = new TrexCore(PlatformFactory.Create(Path.Combine(Path.GetTempPath(), "trex-session-search-" + Guid.NewGuid().ToString("N"))));
        core.Settings.FirstRunComplete = true; core.Settings.CheckForUpdates = false;
        for (var index = 0; index < 1000; index++)
            core.Sessions.Save(new Session { Request = index == 777 ? "find the needle here" : "ordinary request " + index, Status = SessionStatus.Complete });
        var workspace = new Workspace(core, null);
        var main = new MainWindow(workspace);
        var page = main.Page<SessionsPage>("sessions");
        var search = (TextBox)typeof(SessionsPage).GetField("_search", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(page)!;
        var list = (StackPanel)typeof(SessionsPage).GetField("_list", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(page)!;
        var host = new Window { Width = 1200, Height = 800 };
        try
        {
            host.Content = page.View;
            host.Show();
            search.Text = "needle";
            // TextBox raises TextChanged through the dispatcher; call the handler's target directly so the synchronous part is observable.
            typeof(SessionsPage).GetMethod("RefreshList", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(page, null);
            // The UI thread got the "Searching" line back without scanning 1000 files.
            Assert.Contains(list.GetLogicalDescendants().OfType<TextBlock>(), text => text.Text == "Searching sessions...");

            // The deferred TextChanged handler may start a newer search while this one runs; wait for whichever search is the latest.
            var deadline = DateTime.UtcNow.AddSeconds(30);
            while (!page.SearchCompletion.IsCompleted && DateTime.UtcNow < deadline) { Dispatcher.UIThread.RunJobs(); await Task.Delay(20); }
            Dispatcher.UIThread.RunJobs();
            while (!page.SearchCompletion.IsCompleted && DateTime.UtcNow < deadline) { Dispatcher.UIThread.RunJobs(); await Task.Delay(20); }
            Dispatcher.UIThread.RunJobs();
            Assert.True(page.SearchCompletion.IsCompleted);
            Assert.Single(list.Children.OfType<Button>());
            Assert.Contains(list.GetLogicalDescendants().OfType<TextBlock>(), text => text.Text?.Contains("needle", StringComparison.Ordinal) == true);
        }
        finally { host.Close(); main.Close(); workspace.Shutdown(); }
    }
}
