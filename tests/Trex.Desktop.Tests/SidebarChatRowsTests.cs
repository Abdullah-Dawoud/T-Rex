using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.VisualTree;
using Trex.Core;
using Trex.Core.Platform;
using Trex.Core.Sessions;
using Trex.Desktop.Pages;
using Trex.Desktop.Ui;
using Xunit;

namespace Trex.Desktop.Tests;

/// <summary>The sidebar's pages stand two to a row, and each chat is one line with its time at the right.</summary>
public sealed class SidebarChatRowsTests
{
    [AvaloniaFact]
    public async Task Pages_stand_in_pairs_and_every_chat_title_starts_at_the_same_edge()
    {
        var core = new TrexCore(PlatformFactory.Create(Path.Combine(Path.GetTempPath(), "trex-chat-rows-" + Guid.NewGuid().ToString("N"))));
        core.Settings.FirstRunComplete = true; core.Settings.CheckForUpdates = false;
        core.Sessions.Save(new Session { Projectless = true, Title = "Hello there" });
        core.Sessions.Save(new Session { Projectless = true, Title = "أهلا، افتح لي الملف" });
        var workspace = new Workspace(core, null);
        var main = new MainWindow(workspace) { Width = 1280, Height = 850 };
        try
        {
            main.Show(); main.UpdateLayout();
            Rect Place(string name)
            {
                var button = main.GetVisualDescendants().OfType<Button>().First(item => AutomationProperties.GetName(item) == name && item.Classes.Contains("nav"));
                return new Rect(button.TranslatePoint(default, main)!.Value, button.Bounds.Size);
            }
            foreach (var (left, right) in new[] { ("Projects", "AI Team"), ("Skills", "Memory"), ("Tools", "Activity") })
            {
                Assert.Equal(Place(left).Y, Place(right).Y);
                Assert.True(Place(right).X >= Place(left).Right);
            }

            var list = main.GetVisualDescendants().OfType<ConversationList>().Single();
            await list.RefreshNowAsync(); main.UpdateLayout();
            var titles = list.GetVisualDescendants().OfType<TextBlock>().Where(text => text.Text is "Hello there" or "أهلا، افتح لي الملف").ToList();
            Assert.Equal(2, titles.Count);
            var edges = titles.Select(title => title.GetVisualAncestors().OfType<Grid>().First()).Select(grid => grid.TranslatePoint(default, main)!.Value.X).Distinct();
            Assert.Single(edges);
            Assert.All(titles, title => Assert.Equal(Avalonia.Layout.HorizontalAlignment.Left, title.HorizontalAlignment));
            Assert.Contains(list.GetVisualDescendants().OfType<TextBlock>(), text => text.Text == "Today");
        }
        finally { main.Close(); workspace.Shutdown(); }
    }

    [Theory]
    [InlineData(0, "Today")]
    [InlineData(1, "Yesterday")]
    [InlineData(7, "Previous 7 days")]
    [InlineData(20, "Previous 30 days")]
    [InlineData(90, "Older")]
    public void A_chat_is_listed_under_when_it_was(int daysAgo, string expected)
    {
        var now = new DateTimeOffset(DateTime.Today.AddHours(12));
        Assert.Equal(expected, ChatRow.Period(now.AddDays(-daysAgo), now));
    }
}
