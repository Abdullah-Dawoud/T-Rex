using System.Security.Cryptography;
using System.Text;
using Trex.Core.Runtime;

namespace Trex.Core.Downloads;

/// <summary>
/// Puts what agents download through their own commands beside T-Rex's downloads: the same list, the same size, speed and time left. T-Rex only
/// watches these files; the agent's program owns them.
/// </summary>
public sealed class AgentDownloads(DownloadManager downloads)
{
    private const string Prefix = "agent-";
    /// <summary>Stands where the address of a file goes when no one named it.</summary>
    private static readonly Uri Unnamed = new("https://not-named.invalid/");
    private sealed class Followed { public required DownloadManager.ExternalDownloadOperation Operation; public required RunningDownload Last; public CancellationTokenRegistration Stop; }
    private readonly Dictionary<string, Followed> _followed = new(StringComparer.Ordinal);

    public static bool Owns(DownloadSnapshot item) => item.Id.StartsWith(Prefix, StringComparison.Ordinal);
    public static bool HasAddress(DownloadSnapshot item) => !item.Source.Contains("not-named.invalid", StringComparison.Ordinal);

    /// <summary>Takes the commands one request has running now. Files it no longer lists have ended.</summary>
    public void Follow(string session, IReadOnlyList<RunningCommand> commands, Func<string, bool> stop)
    {
        lock (_followed)
        {
            var seen = new HashSet<string>(StringComparer.Ordinal);
            foreach (var command in commands)
                foreach (var file in command.Downloads)
                {
                    var id = Id(session, command.Started, file.Path);
                    seen.Add(id);
                    if (!_followed.TryGetValue(id, out var followed))
                    {
                        try
                        {
                            var source = Uri.TryCreate(file.Source, UriKind.Absolute, out var address) && address.Scheme == Uri.UriSchemeHttps ? address : Unnamed;
                            var operation = downloads.RegisterExternalOperation(id, file.Name, command.Title, command.Agent, source, null, file.Path);
                            _followed[id] = followed = new() { Operation = operation, Last = file };
                            var running = command.Id;
                            followed.Stop = operation.CancellationToken.Register(() => stop(running));
                        }
                        // The list is full or the disk refuses: the download itself goes on, and the chat still shows it.
                        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or IOException or UnauthorizedAccessException) { continue; }
                    }
                    followed.Last = file;
                    followed.Operation.ReportBytes(file.Bytes, file.Total, file.BytesPerSecond, file.Left);
                }
            foreach (var id in _followed.Keys.Where(id => id.StartsWith(Prefix + session + "-", StringComparison.Ordinal) && !seen.Contains(id)).ToArray())
            {
                _followed.Remove(id, out var ended);
                var last = ended!.Last;
                var stopped = ended.Operation.CancellationToken.IsCancellationRequested;
                ended.Stop.Dispose();
                // The last look can be two seconds old, so what those seconds could bring counts as arrived.
                var whole = last.Total is not { } total || last.Bytes + last.BytesPerSecond * 6 >= total * 0.98;
                if (stopped || !whole) ended.Operation.Finish(DownloadState.Cancelled, last.Bytes, stopped ? null : "The command ended before the whole file arrived.");
                else ended.Operation.Finish(DownloadState.Ready, last.Total ?? last.Bytes);
            }
        }
    }

    private static string Id(string session, DateTimeOffset started, string path) => Prefix + session + "-"
        + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(started.ToUnixTimeMilliseconds() + path)))[..16];

    /// <summary>Asks a file's server for its size without downloading it.</summary>
    internal static async Task<long?> SizeAsync(HttpClient http, Uri address, CancellationToken token)
    {
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(token);
        limit.CancelAfter(TimeSpan.FromSeconds(12));
        using var request = new HttpRequestMessage(HttpMethod.Head, address);
        using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, limit.Token).ConfigureAwait(false);
        return response.IsSuccessStatusCode && response.Content.Headers.ContentLength is > 0 and var size ? size : null;
    }
}
