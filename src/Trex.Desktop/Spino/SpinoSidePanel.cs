using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Threading;
using Trex.Core.Spino;
using Trex.Desktop.Pages;

namespace Trex.Desktop.Spino;

/// <summary>
/// T-Rex's one side panel, as Spino's tools use it when the person asks for a page inside T-Rex: the page opens in the panel's Browser
/// tab beside the Spino chat. With no T-Rex window to show it in, pages open in the person's browser.
/// </summary>
public sealed class SpinoSidePanel(Func<MainWindow?>? window = null) : ISpinoPanel
{
    private readonly Func<MainWindow?> _window = window ?? Main;

    public bool Available => Dispatcher.UIThread.CheckAccess() ? _window() is not null : Dispatcher.UIThread.Invoke(() => _window() is not null);

    public async Task<string> OpenAsync(Uri address, CancellationToken cancellationToken)
    {
        var (page, refusal) = await Dispatcher.UIThread.InvokeAsync(() =>
        {
            if (_window() is not { } main) return ((WebPreview?)null, "T-Rex's window isn't open.");
            if (!main.IsVisible) main.Show();
            if (main.WindowState == WindowState.Minimized) main.WindowState = WindowState.Normal;
            if (!main.SpinoShown) main.Navigate("spino");
            var opened = main.OpenWeb(address);
            return (opened, opened is null ? "The side panel can't show this address." : opened.Refusal);
        });
        if (refusal is not null) return "Refused: " + refusal;
        // Wait for the page to load (a few seconds at most), so the next look sees it.
        for (var i = 0; i < 80 && !cancellationToken.IsCancellationRequested; i++)
        {
            if (!await Dispatcher.UIThread.InvokeAsync(() => page!.Loading)) break;
            await Task.Delay(100, cancellationToken).ConfigureAwait(false);
        }
        return "The page is open in T-Rex's side panel.";
    }

    public async Task<string> ActAsync(string action, string target, string text, bool submit, CancellationToken cancellationToken)
    {
        var said = await Dispatcher.UIThread.InvokeAsync(async () =>
        {
            if (_window()?.WorkspacePanel.ActiveBrowser() is not { Current: not null } page)
                return "The page is not ready. Open a page in the side panel first.";
            return action == "read" ? await page.ReadTextAsync() : await page.ActAsync(action, target, text, submit);
        }).WaitAsync(TimeSpan.FromSeconds(15), cancellationToken).ConfigureAwait(false);
        return said ?? "The page is not ready.";
    }

    private static MainWindow? Main() =>
        Application.Current?.ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop ? desktop.Windows.OfType<MainWindow>().FirstOrDefault() : null;
}
