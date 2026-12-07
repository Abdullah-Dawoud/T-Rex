using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Interactivity;
using Avalonia.LogicalTree;
using Avalonia.Threading;
using Trex.Core;
using Trex.Core.Platform;
using Trex.Desktop.Pages;
using Xunit;

namespace Trex.Desktop.Tests;

/// <summary>Item 190: the reload after a restore overwrote the safety backup path.</summary>
public sealed class RestoreNoticeTests
{
    [AvaloniaFact]
    public void The_backup_path_stays_until_dismissed()
    {
        var root = Path.Combine(Path.GetTempPath(), "trex-restore-note-" + Guid.NewGuid().ToString("N"));
        var core = new TrexCore(PlatformFactory.Create(root));
        core.Settings.FirstRunComplete = true; core.Settings.CheckForUpdates = false;
        var workspace = new Workspace(core, null);
        var main = new MainWindow(workspace);
        try
        {
            main.Show();
            var page = main.Page<MemoryPage>("memory"); _ = page.View;
            page.ShowRestoreNotice("safety-backup.db");
            page.OnShown();
            Dispatcher.UIThread.RunJobs();

            Assert.True(page.RestoreNotice.IsVisible);
            Assert.Contains(page.RestoreNotice.GetLogicalDescendants().OfType<SelectableTextBlock>(), block => block.Text!.EndsWith("safety-backup.db"));

            page.RestoreNotice.GetLogicalDescendants().OfType<Button>().Single().RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.False(page.RestoreNotice.IsVisible);
        }
        finally { main.Close(); workspace.Shutdown(); }
    }
}
