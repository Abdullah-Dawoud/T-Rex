using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using Trex.Desktop.Ui;
using Xunit;

namespace Trex.Desktop.Tests;

/// <summary>
/// Where the reader is reading is theirs to set. The ScrollViewer also moves the offset on its own when rows are realised and
/// unrealised, and the app may not mistake that for the reader choosing a place.
/// </summary>
public sealed class FollowScrollViewInputTests
{
    private static void Pump(Window host, int passes = 4)
    {
        for (var pass = 0; pass < passes; pass++)
        {
            Dispatcher.UIThread.RunJobs();
            host.UpdateLayout();
            Thread.Sleep(10);
        }
    }

    [AvaloniaFact]
    public void A_wheel_scroll_is_the_reader_choosing_a_place_and_new_rows_do_not_move_it()
    {
        var rows = new StackPanel();
        for (var index = 0; index < 80; index++) rows.Children.Add(new TextBlock { Text = "Row " + index, Height = 24 });
        var scroll = new ScrollViewer { Content = rows };
        var follow = new FollowScrollView(scroll);
        var host = new Window { Content = follow, Width = 500, Height = 300 };
        host.Show();
        try
        {
            Pump(host);
            Assert.True(follow.IsFollowing);
            var over = scroll.TranslatePoint(new Point(scroll.Bounds.Width / 2, 20), host);
            Assert.NotNull(over);
            host.MouseMove(over!.Value);
            for (var notch = 0; notch < 5; notch++) host.MouseWheel(over.Value, new Vector(0, 1));
            Pump(host);
            var reading = scroll.Offset.Y;
            var bottom = scroll.Extent.Height - scroll.Viewport.Height;
            Assert.True(reading < bottom - 1, $"the wheel did not leave the end: offset {reading:F0}, bottom {bottom:F0}");
            Assert.False(follow.IsFollowing);
            Assert.True(follow.JumpToLatestButton.IsVisible);

            // Rows arrive while the reader sits above the end. Their place must not move, and the offset is what the app would
            // re-anchor to, so it is the number to hold.
            rows.Children.Add(new TextBlock { Text = "Row 80", Height = 24 });
            rows.Children.Add(new TextBlock { Text = "Row 81", Height = 24 });
            Pump(host);
            Assert.InRange(scroll.Offset.Y, reading - 1, reading + 1);
            Assert.False(follow.IsFollowing);

            // The ScrollViewer shifting the offset on its own - which is what it does when rows are realised and unrealised - is not
            // the reader moving. Nothing here produced input, so the place the app keeps must stay the wheeled one, and the next
            // arrival of content must put the view back there instead of adopting the shift.
            // Time passes with no input at all, so the app cannot mistake the shift below for the reader's own scroll.
            Thread.Sleep(600);
            scroll.Offset = new Vector(0, scroll.Offset.Y + 200);
            Pump(host);
            rows.Children.Add(new TextBlock { Text = "Row 82", Height = 24 });
            Pump(host);
            Assert.InRange(scroll.Offset.Y, reading - 1, reading + 1);
            Assert.False(follow.IsFollowing);
        }
        finally { host.Close(); }
    }
}
