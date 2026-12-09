using System.Reflection;
using Avalonia.Controls;
using Avalonia.Controls.Notifications;
using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Trex.Core;
using Trex.Core.Platform;
using Trex.Desktop.Pages;
using Xunit;

namespace Trex.Desktop.Tests;

/// <summary>
/// Item 170: New terminal returned silently at eight tabs, while the browser
/// and tool openers explained the limit. Agent commands take tabs too.
/// </summary>
public sealed class TerminalLimitTests
{
    [AvaloniaFact]
    public void New_terminal_at_the_limit_explains_why()
    {
        var root = Path.Combine(Path.GetTempPath(), "trex-terminal-limit-" + Guid.NewGuid().ToString("N"));
        var core = new TrexCore(PlatformFactory.Create(root));
        core.Settings.FirstRunComplete = true; core.Settings.CheckForUpdates = false;
        var workspace = new Workspace(core, null);
        var main = new MainWindow(workspace);
        try
        {
            main.Show();
            var panel = main.GetVisualDescendants().OfType<WorkspacePanel>().Single();
            var items = (List<TabItem>)typeof(WorkspacePanel).GetField("_terminalItems", BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(panel)!;
            while (items.Count < 8) items.Add(new TabItem { Header = "agent command" });

            Dispatcher.UIThread.RunJobs(); main.UpdateLayout();
            panel.OpenTerminal();
            Dispatcher.UIThread.RunJobs(); main.UpdateLayout(); Dispatcher.UIThread.RunJobs();

            Assert.Equal(8, items.Count);
            var cards = (Avalonia.Controls.Primitives.OverlayLayer.GetOverlayLayer(main)?.GetVisualDescendants() ?? []).Concat(main.GetVisualDescendants()).OfType<NotificationCard>().ToList();
            // The toast shows the message shortened at a word boundary (MainWindow.ToastText, because the notification control cuts long
            // messages mid-word) and the whole sentence goes to the log. The test used to compare against the full text, which the toast has
            // not shown since that change; what it guards is that the person is told why the tab did not open.
            Assert.Contains(cards, card => card.Content is INotification { Title: "Terminal tab limit" } n
                && n.Message == MainWindow.ToastText(WorkspacePanel.TerminalLimitText));
            Assert.Contains("Eight terminal tabs", MainWindow.ToastText(WorkspacePanel.TerminalLimitText));
        }
        finally { main.Close(); workspace.Shutdown(); }
    }
}
