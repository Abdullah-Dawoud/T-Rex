using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;

namespace Trex.Desktop.Ui;

/// <summary>
/// In-window modal dialogs (same look on every platform, keyboard friendly:
/// Enter = default button, Esc = cancel, focus trapped in the dialog).
/// </summary>
public sealed class DialogHost : Grid
{
    private readonly Border _scrim;
    private readonly Border _frame;
    private TaskCompletionSource<int>? _pending;
    private int _cancelIndex;
    private Button? _defaultButton;
    private IInputElement? _previousFocus;

    public DialogHost()
    {
        IsVisible = false;
        KeyboardNavigation.SetTabNavigation(this, KeyboardNavigationMode.Cycle);
        _scrim = new Border();
        _scrim.Res(Border.BackgroundProperty, "OverlayBrush");
        _frame = new Border { MaxWidth = 560, Margin = new Thickness(24), HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, Padding = new Thickness(24) };
        _frame.Classes.Add("card");
        _frame.BoxShadow = BoxShadows.Parse("0 12 32 0 #33000000");
        Children.Add(_scrim);
        Children.Add(_frame);
        KeyDown += OnKeyDown;
    }

    public bool IsOpen => IsVisible;

    /// <summary>Shows a dialog and returns the index of the pressed button (or the cancel index on Esc).</summary>
    /// <summary>The buttons of the dialog now showing, in the order they were given, so a caller can keep one in step with its form.</summary>
    public IReadOnlyList<Button> ActionButtons { get; private set; } = [];

    public Task<int> ShowAsync(string title, Control body, string[] buttons, int defaultIndex = 0, int cancelIndex = -1, double maxWidth = 560)
    {
        _pending?.TrySetResult(_cancelIndex);
        _pending = new TaskCompletionSource<int>();
        _defaultButton = null;
        _cancelIndex = cancelIndex < 0 ? buttons.Length - 1 : cancelIndex;
        _frame.MaxWidth = maxWidth;
        var actions = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 8, 0, 0) };
        for (var index = 0; index < buttons.Length; index++)
        {
            var captured = index;
            var button = Kit.Button(buttons[index], () => Close(captured), index == defaultIndex ? "primary" : "");
            if (index == defaultIndex) _defaultButton = button;
            actions.Children.Add(button);
        }
        ActionButtons = [.. actions.Children.OfType<Button>()];
        var heading = Kit.Text(title, "subtitle");
        AutomationProperties.SetName(_frame, title);
        // The body scrolls and the buttons stay visible on short screens. A Grid with a * row gives the body what is left
        // of the window, so the frame can no longer clip the last line of a sentence a person is being asked to agree to,
        // and the scrollbar says there is more to read.
        var bodyScroll = new ScrollViewer { Content = body, VerticalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled };
        var layout = new Grid { RowDefinitions = new RowDefinitions("Auto,*,Auto"), RowSpacing = 12 };
        layout.Children.Add(heading);
        Grid.SetRow(bodyScroll, 1);
        layout.Children.Add(bodyScroll);
        Grid.SetRow(actions, 2);
        layout.Children.Add(actions);
        _frame.Child = layout;
        if (Bounds.Height > 0) _frame.MaxHeight = Bounds.Height - 48;
        _previousFocus = TopLevel.GetTopLevel(this)?.FocusManager?.GetFocusedElement();
        IsVisible = true;
        Avalonia.Threading.Dispatcher.UIThread.Post(() => (FirstFocusable(body) ?? _defaultButton)?.Focus());
        return _pending.Task;
    }

    public Task<int> MessageAsync(string title, string message, params string[] buttons) =>
        ShowAsync(title, Kit.Text(message, "body"), buttons.Length == 0 ? ["OK"] : buttons);

    public void Close(int result)
    {
        // Completing the task can run the caller's continuation right here, and it may open the
        // next dialog: finish closing this one first so the next one keeps its own result.
        var pending = _pending;
        _pending = null;
        IsVisible = false;
        _frame.Child = null;
        _previousFocus?.Focus();
        pending?.TrySetResult(result);
    }

    private void OnKeyDown(object? sender, KeyEventArgs e)
    {
        if (!IsVisible) return;
        if (e.Key == Key.Escape) { Close(_cancelIndex); e.Handled = true; }
        else if (e.Key == Key.Enter && e.Source is not TextBox { AcceptsReturn: true } && _defaultButton is not null)
        {
            _defaultButton.Focus();
        }
    }

    private static InputElement? FirstFocusable(Control root)
    {
        if (root is TextBox or ComboBox or CheckBox) return (InputElement)root;
        if (root is Panel panel) foreach (var child in panel.Children) if (child is Control control && FirstFocusable(control) is { } found) return found;
        if (root is Decorator { Child: Control decorated }) return FirstFocusable(decorated);
        if (root is ContentControl { Content: Control content }) return FirstFocusable(content);
        return null;
    }
}
