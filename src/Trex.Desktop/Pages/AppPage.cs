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
}
