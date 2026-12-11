using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;

namespace Trex.Desktop.Ui;

/// <summary>
/// A disclosure with no box and no arrow: the header is a quiet word, a click on it shows what sits under it, a second
/// click hides it again. It replaces the Expander inside activity detail, where a chevron in a bordered box nested in
/// another box read as clutter.
/// </summary>
internal sealed class TextDisclosure : StackPanel
{
    private readonly TextBlock _header = Kit.Text("", "caption", "Text3Brush");
    private readonly ContentControl _body = new() { Margin = new Thickness(0, 4, 0, 0), IsVisible = false };
    private bool _expanded;

    public TextDisclosure()
    {
        Spacing = 0;
        _header.Cursor = new Cursor(StandardCursorType.Hand);
        _header.HorizontalAlignment = HorizontalAlignment.Left;
        _header.PointerPressed += (_, e) => { IsExpanded = !IsExpanded; e.Handled = true; };
        _header.PointerEntered += (_, _) => _header.TextDecorations = Avalonia.Media.TextDecorations.Underline;
        _header.PointerExited += (_, _) => _header.TextDecorations = null;
        Children.Add(_header);
        Children.Add(_body);
    }

    /// <summary>The word that opens it. A string or a TextBlock; a TextBlock gives its text.</summary>
    public object? Header
    {
        get => _header.Text;
        set
        {
            _header.Text = value switch { TextBlock block => block.Text, null => "", _ => value.ToString() };
            AutomationProperties.SetName(_header, _header.Text);
        }
    }

    /// <summary>What shows under the header when it is open.</summary>
    public object? Content
    {
        get => _body.Content;
        set => _body.Content = value;
    }

    public bool IsExpanded
    {
        get => _expanded;
        set
        {
            if (_expanded == value) return;
            _expanded = value;
            _body.IsVisible = value;
            Toggled?.Invoke(value);
        }
    }

    /// <summary>Raised after the person opens or closes it.</summary>
    public event Action<bool>? Toggled;
}
