using System.Reflection;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using Xunit;
using Trex.Core;
using Trex.Core.Memory;
using Trex.Core.Platform;
using Trex.Desktop.Pages;

namespace Trex.Desktop.Tests;

/// <summary>While an agent works, session events do not blank the Memory list or close the open record.</summary>
public sealed class MemoryPageSessionEventTests
{
    private static T Field<T>(object owner, string name) =>
        (T)owner.GetType().GetField(name, BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(owner)!;

    [AvaloniaFact]
    public async Task Session_events_keep_the_list_and_the_open_record()
    {
        var root = Path.Combine(Path.GetTempPath(), "trex-memory-events-" + Guid.NewGuid().ToString("N"));
        var project = Path.Combine(root, "project"); Directory.CreateDirectory(project);
        var core = new TrexCore(PlatformFactory.Create(Path.Combine(root, "home")));
        core.Settings.FirstRunComplete = true; core.Settings.CheckForUpdates = false;
        var grant = MemoryGrant.User(core.Memory.Project(project).Id);
        core.Memory.Record(grant, new() { Kind = MemoryKind.Decision, Content = "Placeholder decision for the list.", Source = new("user", "placeholder", "Placeholder source") });
        var workspace = new Workspace(core, project);
        var main = new MainWindow(workspace);
        var page = main.Page<MemoryPage>("memory");
        var host = new Window { Content = page.View, Width = 1200, Height = 800 };
        host.Show();
        try
        {
            await Task.Delay(600);
            Dispatcher.UIThread.RunJobs();
            var list = Field<StackPanel>(page, "_list");
            var detail = Field<ContentControl>(page, "_detail");
            Assert.NotEmpty(list.Children);
            var open = new TextBlock { Text = "Open record placeholder" };
            detail.Content = open;

            var raise = (Action?)typeof(Workspace).GetField("SessionChanged", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(workspace);
            for (var i = 0; i < 5; i++) raise?.Invoke();
            Assert.NotEmpty(list.Children);
            Assert.Same(open, detail.Content);

            await Task.Delay(1300);
            Dispatcher.UIThread.RunJobs();
            Assert.NotEmpty(list.Children);
            Assert.Same(open, detail.Content);
        }
        finally { host.Close(); main.Close(); workspace.Shutdown(); }
    }
}
