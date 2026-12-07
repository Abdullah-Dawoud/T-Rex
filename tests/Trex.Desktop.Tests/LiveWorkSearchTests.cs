using System.Collections.ObjectModel;
using System.Collections.Specialized;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.VisualTree;
using Trex.Core.Sessions;
using Trex.Desktop.Pages;
using Xunit;

namespace Trex.Desktop.Tests;

/// <summary>
/// Item 158: typing in the Live work search cleared the feed and re-added every
/// matching message on each keystroke, so every card was built again.
/// </summary>
public sealed class LiveWorkSearchTests
{
    [Fact]
    public void Narrowing_a_filter_only_removes_the_messages_that_stop_matching()
    {
        var all = Enumerable.Range(0, 300).Select(i => new AgentMessage { Seq = i, From = "Agent", Text = "message " + i }).ToList();
        var shown = new ObservableCollection<AgentMessage>(all);
        var events = new List<NotifyCollectionChangedAction>();
        shown.CollectionChanged += (_, e) => events.Add(e.Action);

        var narrowed = all.Where(m => m.Text.EndsWith('7')).ToList();
        RoomPage.SyncInOrder(shown, narrowed);

        Assert.Equal(narrowed, shown);
        Assert.DoesNotContain(NotifyCollectionChangedAction.Reset, events);
        Assert.DoesNotContain(NotifyCollectionChangedAction.Add, events);
        Assert.Equal(all.Count - narrowed.Count, events.Count);

        events.Clear();
        RoomPage.SyncInOrder(shown, narrowed);
        Assert.Empty(events);

        RoomPage.SyncInOrder(shown, all);
        Assert.Equal(all, shown);
        Assert.Equal(all.Count - narrowed.Count, events.Count(a => a == NotifyCollectionChangedAction.Add));
        Assert.DoesNotContain(NotifyCollectionChangedAction.Remove, events);
    }

    [Fact]
    public void Sync_matches_any_target_including_repeated_entries()
    {
        var a = new AgentMessage { Text = "a" }; var b = new AgentMessage { Text = "b" }; var c = new AgentMessage { Text = "c" };
        var shown = new ObservableCollection<AgentMessage>([b, a, a, c]);
        RoomPage.SyncInOrder(shown, [a, b, c]);
        Assert.Equal([a, b, c], shown);
        RoomPage.SyncInOrder(shown, []);
        Assert.Empty(shown);
    }

    [AvaloniaFact]
    public void Typing_waits_for_a_pause_and_keeps_the_cards_that_still_match()
    {
        var root = Path.Combine(Path.GetTempPath(), "trex-room-search-" + Guid.NewGuid().ToString("N"));
        var core = new Trex.Core.TrexCore(Trex.Core.Platform.PlatformFactory.Create(root));
        core.Settings.FirstRunComplete = true; core.Settings.CheckForUpdates = false;
        var workspace = new Workspace(core); var main = new MainWindow(workspace);
        try
        {
            main.Navigate("room"); main.Show();
            var page = main.Page<RoomPage>("room");
            for (var i = 0; i < 200; i++) workspace.Messages.Add(new AgentMessage { Seq = i, From = "Agent", Text = i % 2 == 0 ? "build step " + i : "review note " + i });
            Assert.Equal(200, page.VisibleMessages.Count);
            var kept = page.VisibleMessages.First(m => m.Text.StartsWith("build", StringComparison.Ordinal));

            var search = page.View.GetVisualDescendants().OfType<TextBox>().First(box => box.PlaceholderText == "Search messages");
            var passes = page.FilterPasses;
            foreach (var text in new[] { "b", "bu", "bui", "buil", "build" }) search.Text = text;
            Avalonia.Threading.Dispatcher.UIThread.RunJobs();
            page.FlushSearch();
            // Five keystrokes without a pause filter the feed once, not five times.
            Assert.Equal(passes + 1, page.FilterPasses);
            Assert.Equal(100, page.VisibleMessages.Count);
            Assert.All(page.VisibleMessages, m => Assert.StartsWith("build", m.Text));
            Assert.Same(kept, page.VisibleMessages.First());
            Assert.True(RoomPage.SearchDelay > TimeSpan.Zero);
        }
        finally { main.Close(); workspace.Shutdown(); }
    }
}
