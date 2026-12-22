using Avalonia.Threading;
using Trex.Core.Spino;
using Trex.Desktop.Pages;

namespace Trex.Desktop.Spino;

/// <summary>T-Rex's window as Spino's tools use it: a job goes into a new chat's message box, and is sent once the person has agreed.</summary>
internal sealed class SpinoTrex(Func<MainWindow?> window) : ISpinoTrex
{
    public async Task<bool> OfferAsync(string request, CancellationToken cancellationToken) => await Dispatcher.UIThread.InvokeAsync(() =>
    {
        if (window() is not { } main) return false;
        main.NewRequest();
        main.Page<HomePage>("home").Prefill(request);
        return true;
    });

    public async Task<string?> StartAsync(CancellationToken cancellationToken) => await Dispatcher.UIThread.InvokeAsync(() =>
    {
        if (window() is not { } main) return "T-Rex's window isn't open.";
        if (main.Workspace.IsRunning) return "T-Rex is busy with another chat. Its work can be stopped or waited for.";
        return main.Page<HomePage>("home").SendPrefilled() ? null : "The job is no longer in T-Rex's message box. Offer it again.";
    });

    public async Task<SpinoTrexStatus> StatusAsync(CancellationToken cancellationToken) => await Dispatcher.UIThread.InvokeAsync(() =>
    {
        if (window() is not { } main) return new SpinoTrexStatus(false, "", "T-Rex's window isn't open.");
        var session = main.Workspace.Session;
        if (session is null) return new SpinoTrexStatus(main.Workspace.IsRunning, "", "No work in this chat yet.");
        var result = session.Outcome is { } outcome ? (outcome.Headline + " " + outcome.Reason).Trim() : session.Status.ToString();
        return new SpinoTrexStatus(main.Workspace.IsRunning, session.Title, result.Length > 1500 ? result[..1500] : result);
    });
}
