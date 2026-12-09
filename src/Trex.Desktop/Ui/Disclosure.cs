using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.VisualTree;

namespace Trex.Desktop.Ui;

/// <summary>
/// One collapsible section used everywhere on Home: the title (or any header row) on the left and a
/// small arrow at the far right. The arrow points right when closed and down when open. Only the arrow
/// is a button, so clicking never highlights the whole row or card.
/// </summary>
public static class Disclosure
{
    public const string ArrowName = "DisclosureArrow";

    // Opens or closes a section made by Create, so callers never depend on its visual tree.
    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<Control, Action<bool>> Setters = new();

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
        void Set(bool isOpen) { if (host.IsVisible == isOpen) return; Show(isOpen); toggled?.Invoke(isOpen); }
        arrow.Click += (_, _) => Set(!host.IsVisible);
        var row = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto"), VerticalAlignment = VerticalAlignment.Center };
        // The whole row is the hit target. The tester pressed the words "Verification and changes" three times and nothing happened, because
        // only the chevron at the far right was a control; a row that looks like a row and answers only at one end is a defect wherever it
        // appears, so this is fixed once, here, for every disclosure in the app. The chevron stays as the indicator and the accessible control,
        // and a header that carries its own button (a link, a copy control) keeps it: a press on one does not toggle the section.
        row.Cursor = new Avalonia.Input.Cursor(Avalonia.Input.StandardCursorType.Hand);
        // A panel with no background is not hit-testable: the row has to be able to receive the press that the chevron used to be the only
        // control for. Transparent, so nothing about the row looks different.
        row.Background = Avalonia.Media.Brushes.Transparent;
        // A plain text title must not swallow the press: a selectable label takes the pointer for its own selection, which is why pressing the
        // words did nothing at all. A title that is only text is not a target; the row is.
        if (header is TextBlock) header.IsHitTestVisible = false;
        // handledEventsToo: a selectable title marks the pointer event handled for its own selection, and a row that answers only when nobody
        // else wanted the press is the same one-ended row in another costume.
        row.AddHandler(Avalonia.Input.InputElement.PointerReleasedEvent, (_, e) =>
        {
            if (e.Source is Avalonia.Visual source && source.FindAncestorOfType<Button>(includeSelf: true) is not null) return;
            Set(!host.IsVisible);
        }, Avalonia.Interactivity.RoutingStrategies.Bubble, handledEventsToo: true);
        header.VerticalAlignment = VerticalAlignment.Center;
        row.Children.Add(header);
        Grid.SetColumn(arrow, 1);
        row.Children.Add(arrow);
        var section = new StackPanel { Spacing = 0, Children = { row, host } };
        Setters.Add(section, Set);
        return section;
    }

    /// <summary>
    /// Opens or closes a section made by <see cref="Create(Control, Control, string, bool, Action{bool}?)"/>, exactly as
    /// clicking its arrow would, including the toggled callback. Nothing happens when it is already in that state.
    /// </summary>
    /// <exception cref="ArgumentException">The control was not made by <see cref="Disclosure"/>.</exception>
    public static void SetOpen(Control section, bool open)
    {
        if (!Setters.TryGetValue(section, out var set)) throw new ArgumentException("The control is not a disclosure section.", nameof(section));
        set(open);
    }

    /// <summary>True when the section's arrow reports it open (used by tests and accessibility checks).</summary>
    public static bool IsOpen(Control section) => section is StackPanel { Children: [Grid row, Border host, ..] }
        && row.Children.OfType<Button>().FirstOrDefault(button => button.Name == ArrowName)?.Tag as string == "open" && host.IsVisible;
}
