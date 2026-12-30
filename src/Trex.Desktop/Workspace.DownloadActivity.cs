using Trex.Core.Downloads;
using Trex.Core.Sessions;

namespace Trex.Desktop;

public partial class Workspace
{
    private volatile Action? _downloadActivity;

    private void ObserveDownloadActivity(Session session, Action refresh)
    {
        StopDownloadActivity();
        var downloads = Core.Downloads;
        var observed = downloads.GetAll().ToDictionary(item => item.Id, item => (item.State, item.UpdatedAt), StringComparer.Ordinal);
        var gate = new object();
        var tracking = new HashSet<string>(StringComparer.Ordinal);
        _downloadActivity = Changed;
        downloads.Changed += Changed;

        void Changed()
        {
            var snapshots = downloads.GetAll();
            var owned = snapshots.Where(item => item.Group?.IsOwner == true).Select(item => item.Group!.Id).ToHashSet(StringComparer.Ordinal);
            var appended = false;
            lock (gate)
            {
                if (_downloadActivity != Changed) return;
                foreach (var item in snapshots.Reverse())
                {
                    var known = observed.TryGetValue(item.Id, out var previous);
                    if (known && item.UpdatedAt < previous.UpdatedAt) continue;
                    observed[item.Id] = (item.State, item.UpdatedAt);
                    if (known && previous.State == item.State) continue;
                    if (item.Group is { IsOwner: false } group && owned.Contains(group.Id)) continue;
                    if (!known || DownloadManager.IsActive(item.State)) tracking.Add(item.Id);
                    if (!tracking.Contains(item.Id)) continue;
                    lock (session)
                    {
                        if (!SessionStatusText.IsActive(session.Status)) break;
                        RuntimeEvents.Append(session, new()
                        {
                            At = item.UpdatedAt,
                            Kind = RuntimeEventKind.DownloadChanged,
                            NativeId = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(item.Id))),
                            Title = (AgentDownloads.Owns(item) ? "Download · " : "App download · ") + (item.Group is { IsOwner: true } owner ? owner.Title : item.Name),
                            Detail = item.Purpose,
                            State = item.State.ToString(),
                        });
                    }
                    appended = true;
                }
            }
            if (appended) refresh();
        }
    }

    private void StopDownloadActivity()
    {
        if (_downloadActivity is not { } changed) return;
        _downloadActivity = null;
        Core.Downloads.Changed -= changed;
    }
}
