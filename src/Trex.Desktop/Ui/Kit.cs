using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.VisualTree;

namespace Trex.Desktop.Ui;

public enum Tone { Neutral, Accent, Success, Warning, Danger, Info }

/// <summary>
/// Small builders for the T-Rex design system. Views are composed from these so
/// spacing, colors and states stay consistent. Colors are always theme
/// resources, so switching Light/Dark updates everything live.
/// </summary>
public static class Kit
{
    public static readonly Thickness Gap4 = new(4);
    public const double Space1 = 4, Space2 = 8, Space3 = 12, Space4 = 16, Space5 = 24, Space6 = 32;

    public static T Res<T>(this T control, AvaloniaProperty property, string key) where T : Control
    {
        control.Bind(property, control.GetResourceObservable(key));
        return control;
    }

    /// <summary>
    /// The one place a path is written for a person to read. Every readable string built through Kit passes through this, so a raw absolute
    /// home path cannot reach a surface because someone forgot to shorten it there: the fix is a choke point, not one per screen.
    /// </summary>
    internal static string Readable(string text) => Trex.Core.Runtime.Redactor.ForReading(text);

    public static TextBlock Text(string text, string classes = "body", string? foregroundKey = null)
    {
        var block = RtlText.Attach(TextSelection.Enable(new SelectableTextBlock { Text = Readable(text), TextWrapping = TextWrapping.Wrap }));
        // Static information supports normal selection. Labels inside actionable
        // controls leave pointer and keyboard handling with their owner.
        block.AttachedToVisualTree += (_, _) =>
        {
            var interactive = block.GetVisualAncestors().Any(parent => parent is Avalonia.Controls.Button or ListBoxItem or MenuItem or ComboBoxItem);
            block.IsHitTestVisible = !interactive;
            block.Focusable = !interactive;
        };
        foreach (var name in classes.Split(' ', StringSplitOptions.RemoveEmptyEntries)) block.Classes.Add(name);
        if (foregroundKey is not null) block.Res(TextBlock.ForegroundProperty, foregroundKey);
        return block;
    }

    /// <summary>
    /// A project's name as a person reads it. The folder T-Rex makes for a chat's own files is named with 32 random characters; that is not a name.
    /// </summary>
    public static string ProjectName(string name) => name.Length == 32 && name.All(char.IsAsciiHexDigit) ? "Chat files" : name;

    public static SelectableTextBlock Selectable(string text, string classes = "", string? foregroundKey = null)
    {
        // Hit testing must include blank lines and the space after a line's last
        // glyph, so readers can start a backward selection from the line end.
        var block = RtlText.Attach(TextSelection.Enable(new SelectableTextBlock { Text = Readable(text), TextWrapping = TextWrapping.Wrap, Background = Brushes.Transparent }));
        foreach (var name in classes.Split(' ', StringSplitOptions.RemoveEmptyEntries)) block.Classes.Add(name);
        if (foregroundKey is not null) block.Res(TextBlock.ForegroundProperty, foregroundKey);
        return block;
    }

    public static StackPanel Column(double spacing, params Control?[] children)
    {
        var panel = new StackPanel { Orientation = Orientation.Vertical, Spacing = spacing };
        foreach (var child in children) if (child is not null) panel.Children.Add(child);
        return panel;
    }

    public static StackPanel Row(double spacing, params Control?[] children)
    {
        var panel = new StackPanel { Orientation = Orientation.Horizontal, Spacing = spacing };
        foreach (var child in children) if (child is not null) panel.Children.Add(child);
        return panel;
    }

    /// <summary>
    /// Adds the first <paramref name="limit"/> items, then a button that says how many are hidden and adds the
    /// rest, so a long list is never cut off without a word.
    /// </summary>
    public static void AddCapped<T>(Panel panel, IReadOnlyList<T> items, int limit, Func<T, Control> build)
    {
        foreach (var item in items.Take(limit)) panel.Children.Add(build(item));
        if (items.Count <= limit) return;
        Button? more = null;
        more = Button($"Show {items.Count - limit} more", () =>
        {
            panel.Children.Remove(more!);
            foreach (var item in items.Skip(limit)) panel.Children.Add(build(item));
        }, "subtle");
        panel.Children.Add(more);
    }

    public static WrapPanel Wrap(params Control?[] children)
    {
        var panel = new WrapPanel { Orientation = Orientation.Horizontal };
        foreach (var child in children) if (child is not null) { child.Margin = new Thickness(0, 0, Space2, Space2); panel.Children.Add(child); }
        return panel;
    }

    public static Border Card(Control child, double padding = Space4)
    {
        var border = new Border { Child = child, Padding = new Thickness(padding) };
        border.Classes.Add("card");
        return border;
    }

    public static Border Panel(Control child)
    {
        var border = new Border { Child = child };
        border.Classes.Add("panel");
        return border;
    }

    public static Control Icon(string data, double size = 18, string brushKey = "Text2Brush")
    {
        var icon = Icons.Icon(data, size, Brushes.Transparent);
        if (icon is Viewbox { Child: Avalonia.Controls.Shapes.Path path }) path.Res(Avalonia.Controls.Shapes.Shape.StrokeProperty, brushKey);
        return icon;
    }

    /// <summary>Button with optional icon, tooltip (which also shows the shortcut) and accessible name.</summary>
    public static Button Button(string label, Action onClick, string classes = "", string? icon = null, string? tooltip = null, string? shortcut = null)
    {
        var text = new TextBlock { Text = label, TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center };
        var content = icon is null ? (Control)text
            : IconLabel(Icon(icon, 16, classes.Contains("primary") ? "AccentTextBrush" : classes.Contains("danger") ? "DangerBrush" : "Text2Brush"), text, Space2);
        var button = new Button { Content = content, VerticalAlignment = VerticalAlignment.Center };
        foreach (var name in classes.Split(' ', StringSplitOptions.RemoveEmptyEntries)) button.Classes.Add(name);
        button.Click += (_, _) => onClick();
        var tip = tooltip;
        if (shortcut is not null) tip = (tip ?? label) + $"  ({shortcut})";
        if (tip is not null) ToolTip.SetTip(button, tip);
        AutomationProperties.SetName(button, label.Length > 0 ? label : tooltip ?? "Button");
        return button;
    }

    /// <summary>Icon-only button; always has an accessible name and a tooltip.</summary>
    public static Button IconButton(string icon, string name, Action onClick, string? shortcut = null)
    {
        var button = new Button { Content = Icon(icon, 16), Padding = new Thickness(7), MinHeight = 32, MinWidth = 32 };
        button.Classes.Add("subtle");
        button.Click += (_, _) => onClick();
        ToolTip.SetTip(button, shortcut is null ? name : $"{name}  ({shortcut})");
        AutomationProperties.SetName(button, name);
        return button;
    }

    public static (string Background, string Foreground, string Icon) ToneKeys(Tone tone) => tone switch
    {
        Tone.Accent => ("AccentSoftBrush", "AccentBrush", Icons.Dot),
        Tone.Success => ("SuccessSoftBrush", "SuccessBrush", Icons.Check),
        Tone.Warning => ("WarningSoftBrush", "WarningBrush", Icons.Alert),
        Tone.Danger => ("DangerSoftBrush", "DangerBrush", Icons.Close),
        Tone.Info => ("InfoSoftBrush", "InfoBrush", Icons.Info),
        _ => ("Surface2Brush", "Text2Brush", Icons.Dot),
    };

    /// <summary>Status badge: icon + text + color, so meaning never depends on color alone.</summary>
    /// <summary>The glyph a badge draws: the one it is given, else the tone's default. Empty means no glyph at all, which is how a state that is still
    /// changing avoids the tick that means finished.</summary>
    public static string BadgeGlyph(Tone tone, string? icon) => icon ?? ToneKeys(tone).Icon;

    public static Border Badge(string text, Tone tone, string? icon = null, bool selectable = false)
    {
        var (background, foreground, defaultIcon) = ToneKeys(tone);
        TextBlock label = selectable ? Selectable(text, "caption", foreground) : Text(text, "caption", foreground);
        label.FontWeight = FontWeight.SemiBold;
        // An empty icon means no glyph at all: a tick means finished, so a state that is still changing must not borrow it.
        var glyph = BadgeGlyph(tone, icon);
        var border = new Border { Child = glyph.Length == 0 ? (Control)label : IconLabel(Icon(glyph, 12, foreground), label, Space1), VerticalAlignment = VerticalAlignment.Center };
        border.Classes.Add("pill");
        border.Res(Border.BackgroundProperty, background);
        AutomationProperties.SetName(border, text);
        return border;
    }

    public static readonly Dictionary<string, Color> AgentColors = new(StringComparer.OrdinalIgnoreCase)
    {
        ["Codex"] = Color.Parse("#0E8C7B"),
        ["Antigravity"] = Color.Parse("#7457E8"),
        ["Claude Code"] = Color.Parse("#C4702A"),
        ["Gemini CLI"] = Color.Parse("#2F74D0"),
        ["Ollama"] = Color.Parse("#5D6B7E"),
        ["T-Rex"] = Color.Parse("#3558D6"),
        ["User"] = Color.Parse("#6B6B63"),
    };

    /// <summary>Round avatar with initials in the agent's color.</summary>
    public static Border Avatar(string name, double size = 30)
    {
        var color = AgentColors.TryGetValue(name, out var known) ? known : Color.Parse("#6B6B63");
        var initials = name == "User" ? "You" : string.Concat(name.Split(' ', StringSplitOptions.RemoveEmptyEntries).Take(2).Select(part => char.ToUpperInvariant(part[0])));
        return new Border
        {
            Width = size, Height = size, CornerRadius = new CornerRadius(size / 2), Background = new SolidColorBrush(color),
            Child = new TextBlock { Text = initials, Foreground = Brushes.White, FontSize = size * (initials.Length > 2 ? 0.3 : 0.4), FontWeight = FontWeight.SemiBold, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, TextWrapping = TextWrapping.NoWrap },
            [AutomationProperties.NameProperty] = name,
        };
    }

    public static Control SectionHeader(string title, string? description = null, Control? action = null)
    {
        var header = new AdaptivePair(Column(2, Text(title, "subtitle"), description is null ? null : Text(description, "small")), action)
        { Margin = new Thickness(0, 0, 0, Space3) };
        header.Classes.Add("section-header");
        return header;
    }

    /// <summary>
    /// Lays a flat list of section headers and rows out as settings are read: each header stands above its own card, and thin lines separate
    /// the rows inside it. The page keeps adding headers and rows in order and never thinks about cards.
    /// </summary>
    public static StackPanel Grouped(IEnumerable<Control> items)
    {
        var page = Column(Space2);
        StackPanel? rows = null;
        foreach (var item in items.ToArray())
        {
            (item.Parent as Avalonia.Controls.Panel)?.Children.Remove(item);
            if (item.Classes.Contains("section-header"))
            {
                item.Margin = new Thickness(2, page.Children.Count == 0 ? 0 : Space5, 0, Space1);
                page.Children.Add(item);
                rows = null;
                continue;
            }
            if (item is Separator) continue;
            if (rows is null)
            {
                rows = Column(0);
                var card = Card(rows, 0);
                card.Padding = new Thickness(Space4, Space1);
                page.Children.Add(card);
            }
            else
            {
                // The line belongs to the row under it and comes and goes with it.
                var line = new Border { Height = 1 };
                line.Res(Border.BackgroundProperty, "BorderBrush");
                line.Bind(Visual.IsVisibleProperty, new Avalonia.Data.Binding(nameof(Control.IsVisible)) { Source = item });
                rows.Children.Add(line);
            }
            if (item.Margin == default) item.Margin = new Thickness(0, Space3);
            rows.Children.Add(item);
        }
        return page;
    }

    public static Control PageHeader(string title, string? subtitle = null, Control? actions = null)
    {
        return new AdaptivePair(Column(4, Text(title, "title"), subtitle is null ? null : Text(subtitle, "small")), actions)
        { Margin = new Thickness(0, 0, 0, Space5) };
    }

    /// <summary>Scrollable page body with a comfortable reading width.</summary>
    public static ScrollViewer Page(Control content, double maxWidth = 1100) => new()
    {
        HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
        Content = new Border { Padding = new Thickness(Space6, Space5, Space6, Space6), MaxWidth = maxWidth, HorizontalAlignment = HorizontalAlignment.Stretch, Child = content },
    };

    public static Control EmptyState(string icon, string title, string text, Control? action = null) =>
        new Border
        {
            Padding = new Thickness(Space5),
            Child = Column(Space2, Center(Icon(icon, 32, "Text3Brush")), Center(Text(title, "subtitle")), Center(Text(text, "small", null).WithAlignment(TextAlignment.Center)), action is null ? null : Center(action)),
        };

    private static Control Center(Control control) { control.HorizontalAlignment = HorizontalAlignment.Center; return control; }

    public static TextBlock WithAlignment(this TextBlock block, TextAlignment alignment) { block.TextAlignment = alignment; return block; }

    public static T Left<T>(this T control) where T : Control { control.HorizontalAlignment = HorizontalAlignment.Left; return control; }

    /// <summary>One line, cut with an ellipsis; the full text is in a tooltip, shown only when the text was actually cut.</summary>
    public static TextBlock Trimmed(this TextBlock block, double maxWidth)
    {
        block.TextWrapping = TextWrapping.NoWrap;
        block.TextTrimming = TextTrimming.CharacterEllipsis;
        block.MaxWidth = maxWidth;
        // A width limit would otherwise center the text in its cell.
        block.HorizontalAlignment = HorizontalAlignment.Left;
        ToolTip.SetTip(block, block.Text);
        // A label that fits shows no tooltip: repeating its own words would make the useful tooltips look like noise.
        ToolTip.AddToolTipOpeningHandler(block, (_, e) =>
        {
            if (IsTrimmed(block)) ToolTip.SetTip(block, block.Text);
            else e.Cancel = true;
        });
        return block;
    }

    /// <summary>True when the last layout cut the text with an ellipsis.</summary>
    internal static bool IsTrimmed(TextBlock block) => block.TextLayout.TextLines.Any(line => line.HasCollapsed);

    public static ToggleSwitch Toggle(string label, bool value, Action<bool> changed, string? description = null)
    {
        var toggle = new ToggleSwitch { IsChecked = value, OnContent = "", OffContent = "" };
        toggle.IsCheckedChanged += (_, _) => changed(toggle.IsChecked == true);
        AutomationProperties.SetName(toggle, label);
        return toggle;
    }

    /// <summary>A labelled settings row: label and help text on the left, the control on the right.</summary>
    public static Control SettingRow(string label, string? help, Control control)
    {
        AutomationProperties.SetName(control, label);
        return new AdaptivePair(Column(2, Text(label, "body"), help is null ? null : Text(help, "small")), control)
        { Margin = new Thickness(0, Space2) };
    }

    /// <summary>A settings row whose left side says more than one line of help.</summary>
    public static Control DetailRow(string label, Control detail, Control control) =>
        new AdaptivePair(Column(2, Text(label, "body"), detail), control) { Margin = new Thickness(0, Space2) };

    public static Grid IconLabel(Control icon, Control label, double gap)
    {
        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*") };
        icon.VerticalAlignment = VerticalAlignment.Center;
        grid.Children.Add(icon);
        if (label is not TextBlock text || !string.IsNullOrEmpty(text.Text))
        {
            label.Margin = new Thickness(gap, 0, 0, 0);
            Grid.SetColumn(label, 1);
            grid.Children.Add(label);
        }
        return grid;
    }

    /// <summary>Preserves label space and moves the action below it when the row becomes compact.</summary>
    private sealed class AdaptivePair : Panel
    {
        private bool _stacked;
        private readonly StackPanel? _actionRow;

        public AdaptivePair(Control label, Control? action)
        {
            Children.Add(label);
            if (action is not null) Children.Add(action);
            _actionRow = action is StackPanel { Orientation: Orientation.Horizontal } row ? row : null;
        }

        protected override Size MeasureOverride(Size availableSize)
        {
            var width = availableSize.Width;
            if (Children.Count == 1)
            {
                Children[0].Measure(availableSize);
                return Children[0].DesiredSize;
            }
            var action = Children[1];
            _stacked = width < 600;
            // A horizontal StackPanel measures each button at infinite width.
            // At compact widths its action group must also flow vertically.
            if (_actionRow is not null)
            {
                foreach (var child in _actionRow.Children) child.Measure(new Size(width, availableSize.Height));
                var rowWidth = _actionRow.Children.Sum(child => child.DesiredSize.Width)
                    + Math.Max(0, _actionRow.Children.Count - 1) * _actionRow.Spacing;
                _actionRow.Orientation = _stacked || rowWidth > width ? Orientation.Vertical : Orientation.Horizontal;
                _stacked |= rowWidth > width * .45;
            }
            action.Measure(new Size(_stacked ? width : width * .45, availableSize.Height));
            var labelWidth = _stacked ? width : Math.Max(0, width - action.DesiredSize.Width - Space4);
            Children[0].Measure(new Size(labelWidth, availableSize.Height));
            return _stacked
                ? new Size(Math.Max(Children[0].DesiredSize.Width, action.DesiredSize.Width), Children[0].DesiredSize.Height + Space2 + action.DesiredSize.Height)
                : new Size(Children[0].DesiredSize.Width + Space4 + action.DesiredSize.Width, Math.Max(Children[0].DesiredSize.Height, action.DesiredSize.Height));
        }

        protected override Size ArrangeOverride(Size finalSize)
        {
            if (Children.Count == 1) Children[0].Arrange(new Rect(finalSize));
            else if (_stacked)
            {
                var labelHeight = Children[0].DesiredSize.Height;
                Children[0].Arrange(new Rect(0, 0, finalSize.Width, labelHeight));
                Children[1].Arrange(new Rect(0, labelHeight + Space2, finalSize.Width, Children[1].DesiredSize.Height));
            }
            else
            {
                var actionWidth = Children[1].DesiredSize.Width;
                Children[0].Arrange(new Rect(0, 0, Math.Max(0, finalSize.Width - actionWidth - Space4), finalSize.Height));
                Children[1].Arrange(new Rect(finalSize.Width - actionWidth, (finalSize.Height - Children[1].DesiredSize.Height) / 2, actionWidth, Children[1].DesiredSize.Height));
            }
            return finalSize;
        }
    }

    /// <summary>
    /// A choice list. A stored value that is no longer offered (a removed agent, a deleted team, a renamed mode) is shown as its own
    /// "no longer available" entry instead of as the first option, so the screen and the setting agree; choosing that entry changes nothing.
    /// </summary>
    public static ComboBox Combo<T>(IEnumerable<(T Value, string Label)> items, T selected, Action<T> changed, double width = 220)
    {
        var list = items.ToList();
        var labels = list.Select(item => item.Label).ToList();
        var index = list.FindIndex(item => Equals(item.Value, selected));
        var missing = index < 0 && selected is not null && !Equals(selected, default(T)) && selected is not string { Length: 0 };
        if (missing)
        {
            labels.Add(MissingChoiceLabel(selected!.ToString() ?? ""));
            index = labels.Count - 1;
        }
        var combo = new ComboBox { ItemsSource = labels, MinWidth = width, SelectedIndex = Math.Max(0, index) };
        combo.SelectionChanged += (_, _) => { if (combo.SelectedIndex >= 0 && combo.SelectedIndex < list.Count) changed(list[combo.SelectedIndex].Value); };
        return combo;
    }

    internal static string MissingChoiceLabel(string value) => $"{value} (no longer available)";

    public static Separator Divider() => new();

    /// <summary>Card grids fill the row: as many columns of at least <paramref name="minWidth"/> as fit, sharing the width.</summary>
    public static WrapPanel FillCards(this WrapPanel panel, double minWidth = 320)
    {
        void Fit()
        {
            var width = panel.Bounds.Width;
            if (width <= 0) return;
            var columns = Math.Max(1, (int)((width + 12) / (minWidth + 12)));
            var each = Math.Floor(width / columns) - 12;
            foreach (var child in panel.Children) child.Width = each;
        }
        panel.SizeChanged += (_, _) => Fit();
        panel.Children.CollectionChanged += (_, _) => Fit();
        return panel;
    }

    public static KeyGesture Gesture(Key key, bool shift = false)
    {
        var modifier = OperatingSystem.IsMacOS() ? KeyModifiers.Meta : KeyModifiers.Control;
        return new KeyGesture(key, shift ? modifier | KeyModifiers.Shift : modifier);
    }

    public static string ShortcutText(string key, bool shift = false) => (OperatingSystem.IsMacOS() ? "Cmd+" : "Ctrl+") + (shift ? "Shift+" : "") + key;

    /// <summary>
    /// The opening of a longer text, cut at a word and marked with an ellipsis, for a label that has room for only part of it.
    /// A label that stops mid-word reads as a complete statement, so the mark is part of the text, not the layout.
    /// </summary>
    public static string Excerpt(string text, int limit)
    {
        var flat = string.Join(' ', text.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries)).Trim();
        if (flat.Length <= limit) return flat;
        var cut = flat.LastIndexOf(' ', limit - 1);
        return (cut > limit / 2 ? flat[..cut] : flat[..limit]).TrimEnd(' ', ',', ';', ':', '.') + "\u2026";
    }

    public static string Ago(DateTimeOffset at)
    {
        var span = DateTimeOffset.UtcNow - at;
        if (span < TimeSpan.FromMinutes(1)) return "just now";
        if (span < TimeSpan.FromHours(1)) return $"{(int)span.TotalMinutes} min ago";
        if (span < TimeSpan.FromDays(1)) return $"{(int)span.TotalHours} h ago";
        if (span < TimeSpan.FromDays(7)) return $"{(int)span.TotalDays} d ago";
        return at.ToLocalTime().ToString("d MMM yyyy");
    }
}
