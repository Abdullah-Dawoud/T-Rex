using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;

namespace Trex.Desktop.Ui;

/// <summary>
/// One chat in a sidebar, for T-Rex and for Spino: the title on one line, how long ago at the right, and the actions in the same place while the
/// pointer or the keyboard is on the row. Every title starts at the same left edge, whatever its language; only its own words run right to left.
/// </summary>
internal static class ChatRow
{
    public const double RowHeight = 32;

    public static Button Create(string title, string meta, ContextMenu? menu, Control? marker = null, string? metaBrush = null)
    {
        var name = Kit.Text(title, "small");
        name.TextTrimming = TextTrimming.CharacterEllipsis;
        name.TextWrapping = TextWrapping.NoWrap;
        name.HorizontalAlignment = HorizontalAlignment.Left;
        name.VerticalAlignment = VerticalAlignment.Center;
        name.FlowDirection = RtlText.IsRtl(title) ? FlowDirection.RightToLeft : FlowDirection.LeftToRight;
        var time = Kit.Text(meta, "caption", metaBrush ?? "Text3Brush");
        time.HorizontalAlignment = HorizontalAlignment.Right;
        time.VerticalAlignment = VerticalAlignment.Center;
        time.Margin = new Thickness(0, 0, 6, 0);
        time.TextWrapping = TextWrapping.NoWrap;
        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto,Auto"), ColumnSpacing = 6 };
        grid.Children.Add(name);
        if (marker is not null) { Grid.SetColumn(marker, 1); grid.Children.Add(marker); }
        var end = new Panel { MinWidth = 28 };
        end.Children.Add(time);
        Grid.SetColumn(end, 2);
        grid.Children.Add(end);
        var row = new Button
        {
            Content = grid, HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Stretch,
            Padding = new Thickness(10, 2, 2, 2), MinHeight = RowHeight,
        };
        row.Classes.Add("chatrow");
        if (menu is null) return row;
        var more = new Button
        {
            Content = new TextBlock { Text = "•••", FontSize = 11, LetterSpacing = 1 }, Padding = new Thickness(6, 2), MinHeight = 24, MinWidth = 28,
            HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Center, Opacity = 0,
        };
        more.Classes.Add("subtle");
        AutomationProperties.SetName(more, "More actions for " + title);
        ToolTip.SetTip(more, "More actions");
        end.Children.Add(more);
        void Reveal()
        {
            var shown = row.IsPointerOver || more.IsKeyboardFocusWithin || more.IsPointerOver || menu.IsOpen;
            more.Opacity = shown ? 1 : 0;
            time.Opacity = shown ? 0 : 1;
        }
        row.PointerEntered += (_, _) => Reveal();
        row.PointerExited += (_, _) => Dispatcher.UIThread.Post(Reveal);
        more.GotFocus += (_, _) => Reveal();
        more.LostFocus += (_, _) => Reveal();
        row.ContextMenu = menu;
        // Avalonia only opens a ContextMenu on the control it is attached to (the row), never on a child.
        more.Click += (_, e) => { e.Handled = true; menu.Open(row); };
        menu.Closed += (_, _) => Reveal();
        return row;
    }

    /// <summary>The heading a chat sits under in a list ordered by time.</summary>
    public static string Period(DateTimeOffset when, DateTimeOffset now)
    {
        var days = (now.ToLocalTime().Date - when.ToLocalTime().Date).Days;
        return days switch { <= 0 => "Today", 1 => "Yesterday", <= 7 => "Previous 7 days", <= 30 => "Previous 30 days", _ => "Older" };
    }

    public static TextBlock PeriodTitle(string period, bool first)
    {
        var title = Kit.Text(period, "caption", "Text3Brush");
        title.Margin = new Thickness(10, first ? 6 : 12, 0, 2);
        return title;
    }

    /// <summary>How long ago, in the few characters a row has room for.</summary>
    public static string Ago(DateTimeOffset at)
    {
        var span = DateTimeOffset.UtcNow - at;
        if (span < TimeSpan.FromMinutes(1)) return "now";
        if (span < TimeSpan.FromHours(1)) return $"{(int)span.TotalMinutes}m";
        if (span < TimeSpan.FromDays(1)) return $"{(int)span.TotalHours}h";
        var days = (DateTimeOffset.Now.Date - at.ToLocalTime().Date).Days; // by the calendar, so it agrees with the heading above it
        if (days <= 7) return $"{Math.Max(1, days)}d";
        return at.ToLocalTime().ToString(at.ToLocalTime().Year == DateTime.Now.Year ? "d MMM" : "MMM yyyy");
    }
}
