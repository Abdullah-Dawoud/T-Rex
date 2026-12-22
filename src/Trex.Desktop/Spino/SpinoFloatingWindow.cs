using Avalonia.Controls;

namespace Trex.Desktop.Spino;

/// <summary>
/// A window Spino shows and hides for as long as T-Rex runs (the orb, the pointer). A closed window can never be shown again, so when
/// something outside T-Rex closes it (Alt+F4, "close window" from another program or from Spino's own tools) it hides instead; only
/// Spino stopping, T-Rex exiting or the computer shutting down really closes it.
/// </summary>
public abstract class SpinoFloatingWindow : Window
{
    /// <summary>Raised when something outside asked this window to close and it was hidden instead.</summary>
    public event Action? PutAway;

    internal static bool HidesInsteadOfClosing(bool programmatic, WindowCloseReason reason) =>
        !programmatic && reason is (WindowCloseReason.WindowClosing or WindowCloseReason.Undefined);

    protected override void OnClosing(WindowClosingEventArgs e)
    {
        if (HidesInsteadOfClosing(e.IsProgrammatic, e.CloseReason))
        {
            e.Cancel = true;
            Hide();
            PutAway?.Invoke();
        }
        base.OnClosing(e);
    }
}
