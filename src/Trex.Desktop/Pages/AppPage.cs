using Avalonia.Controls;

namespace Trex.Desktop.Pages;

/// <summary>A top-level page. The view is built once and refreshed when shown.</summary>
public abstract class AppPage(MainWindow window, Workspace? workspace = null)
{
    private Control? _view;
    protected MainWindow Window { get; } = window;
    /// <summary>The window's workspace, or the one this page was given (a side thread has its own).</summary>
    protected Workspace Workspace => workspace ?? Window.Workspace;
    public abstract string Id { get; }
    public abstract string Title { get; }
    public abstract string Icon { get; }
    public Control View => _view ??= Build();
    protected abstract Control Build();
    public virtual void OnShown() { }

    /// <summary>
    /// Follows the background scan without letting it hold the window. A scan reports hundreds of tools one by one, and a page that rebuilt
    /// itself for each kept the window frozen for most of a minute. While a scan runs the page redraws at most every two seconds, the end of the
    /// scan always redraws it, and a page that is not on screen waits for <see cref="OnShown"/>.
    /// </summary>
    protected void FollowScan(Action refresh)
    {
        long last = 0;
        Workspace.ScanChanged += () =>
        {
            if (_view is null || TopLevel.GetTopLevel(_view) is null && Window.CurrentPageId != Id) return;
            if (Workspace.Scanning && Environment.TickCount64 - last < 2000) return;
            refresh();
            last = Environment.TickCount64;
        };
    }
}
