using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;

namespace Trex.Desktop.Ui;

/// <summary>
/// One collapsible section used everywhere on Home: the title (or any header row) on the left and a
/// small arrow at the far right. The arrow points right when closed and down when open. Only the arrow
/// is a button, so clicking never highlights the whole row or card.
/// </summary>
public static class Disclosure
{
    public const string ArrowName = "DisclosureArrow";

    public static Control Create(string title, Control body, bool open = false, Action<bool>? toggled = null) =>
        Create(Kit.Text(title, "small", "Text2Brush"), body, title, open, toggled);

    public static Control Create(Control header, Control body, string name, bool open = false, Action<bool>? toggled = null)
    {
        var arrow = new Button { Name = ArrowName };
        arrow.Classes.Add("disclosure");
        var host = new Border { Child = body, Padding = new Thickness(0, 4, 0, 2), IsVisible = open };
        void Show(bool isOpen)
        {
            host.IsVisible = isOpen;
            arrow.Content = Kit.Icon(isOpen ? Icons.ChevronDown : Icons.Chevron, 12, "Text3Brush");
            arrow.Tag = isOpen ? "open" : "closed";
            AutomationProperties.SetName(arrow, (isOpen ? "Hide " : "Show ") + name);
            AutomationProperties.SetHelpText(arrow, isOpen ? "expanded" : "collapsed");
            ToolTip.SetTip(arrow, isOpen ? "Hide details" : "Show details");
        }
        Show(open);
        arrow.Click += (_, _) => { Show(!host.IsVisible); toggled?.Invoke(host.IsVisible); };
        var row = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto"), VerticalAlignment = VerticalAlignment.Center };
        header.VerticalAlignment = VerticalAlignment.Center;
        row.Children.Add(header);
        Grid.SetColumn(arrow, 1);
        row.Children.Add(arrow);
        return new StackPanel { Spacing = 0, Children = { row, host } };
    }

    /// <summary>True when the section's arrow reports it open (used by tests and accessibility checks).</summary>
    public static bool IsOpen(Control section) => section is StackPanel { Children: [Grid row, Border host, ..] }
        && row.Children.OfType<Button>().FirstOrDefault(button => button.Name == ArrowName)?.Tag as string == "open" && host.IsVisible;
}
