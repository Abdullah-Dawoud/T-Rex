using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;
using Trex.Core.Attachments;
using Trex.Core.Platform;
using Trex.Core.Runtime;
using Trex.Core.Sessions;

namespace Trex.Core.Orchestration;

/// <summary>What ffprobe found in one media file.</summary>
public sealed record MediaProbe(bool Readable, double Seconds, bool HasVideo, bool HasAudio, string Problem = "")
{
    public string Describe() => Readable
        ? $"{Seconds:0.#} s, " + (HasVideo, HasAudio) switch { (true, true) => "video with sound", (true, false) => "video without sound", (false, true) => "sound", _ => "no picture and no sound" }
        : Problem;
}

/// <summary>
/// Final output verification. A media task is not finished until the newest production file passes an ffprobe check
/// (readable, non-zero length, the expected streams, near the length the user asked for). That file, not an earlier test
/// render, is bound as the primary deliverable. Test and scratch renders are never candidates.
/// </summary>
public static class MediaQa
{
    private static readonly Regex Target = new(@"(?<n>\d+(?:[.,]\d+)?)\s*[- ]?\s*(?:s|sec|secs|second|seconds)\b", RegexOptions.IgnoreCase | RegexOptions.Compiled);
    public const string VerifiedPrefix = "ffprobe verified";

    /// <summary>The length in seconds the request names ("a 35 second video"), or null when it names none.</summary>
    public static double? RequestedSeconds(string request)
    {
        if (Target.Match(request ?? "") is not { Success: true } match) return null;
        return double.TryParse(match.Groups["n"].Value.Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture, out var value) && value is > 0 and < 7200 ? value : null;
    }

    /// <summary>Judges a probe against the request. A mismatch of more than 15 percent (at least 3 s) is not "the video that was asked for".</summary>
    public static (bool Pass, string Detail) Judge(MediaProbe probe, bool expectVideo, double? requestedSeconds)
    {
        if (!probe.Readable) return (false, probe.Problem);
        if (probe.Seconds < 0.5) return (false, "duration is zero");
        if (expectVideo && !probe.HasVideo) return (false, "no video stream");
        if (requestedSeconds is { } want && Math.Abs(probe.Seconds - want) > Math.Max(3, want * 0.15))
            return (false, $"length {probe.Seconds:0.#} s does not match the requested {want:0.#} s");
        return (true, probe.Describe());
    }

    public static async Task<MediaProbe> ProbeAsync(ProcessRunner runner, IPlatformService platform, string path, CancellationToken token)
    {
        var ffprobe = platform.FindExecutable("ffprobe");
        if (ffprobe is null) return new(false, 0, false, false, "ffprobe is not installed");
        var result = await runner.RunAsync(new ProcessRequest
        {
            FileName = ffprobe, Label = "media-qa", WorkingDirectory = Path.GetDirectoryName(path) ?? Environment.CurrentDirectory,
            Arguments = ["-v", "error", "-show_entries", "format=duration:stream=codec_type", "-of", "json", path],
            Timeout = TimeSpan.FromSeconds(20),
        }, token).ConfigureAwait(false);
        if (!result.Succeeded) return new(false, 0, false, false, "ffprobe could not read the file");
        try
        {
            using var document = JsonDocument.Parse(result.Stdout);
            var seconds = 0.0;
            if (document.RootElement.TryGetProperty("format", out var format) && format.TryGetProperty("duration", out var duration))
                double.TryParse(duration.GetString(), NumberStyles.Float, CultureInfo.InvariantCulture, out seconds);
            var kinds = document.RootElement.TryGetProperty("streams", out var streams)
                ? streams.EnumerateArray().Select(item => item.TryGetProperty("codec_type", out var kind) ? kind.GetString() : "").ToArray() : [];
            return new(true, seconds, kinds.Contains("video"), kinds.Contains("audio"));
        }
        catch (JsonException) { return new(false, 0, false, false, "ffprobe output was not readable"); }
    }

    /// <summary>Most media files one request's final check probes (newest first); any beyond this are named as unchecked in the note.</summary>
    internal const int MaxChecked = 32;

    /// <summary>
    /// Verifies every production media file of a session (newest first, up to <see cref="MaxChecked"/>), binds the newest passing file
    /// of each kind as the deliverable and demotes the ones that fail. Every checked file records its result. Returns a one-line note for
    /// the outcome that counts what passed and failed and says when files were left unchecked, or null when there was nothing to check.
    /// </summary>
    public static Task<string?> VerifyAsync(Session session, string request, ProcessRunner runner, IPlatformService platform, CancellationToken token) =>
        VerifyAsync(session, request, runner, platform, token, () => platform.FindExecutable("ffprobe"));

    /// <summary>When the file was last written (UTC), or null when it no longer exists or cannot be read.</summary>
    internal static DateTime? SavedAt(string path)
    {
        try { return File.Exists(path) ? File.GetLastWriteTimeUtc(path) : null; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException) { return null; }
    }

    /// <summary>The outcome note when media was delivered but ffprobe is missing, so no file could be checked.</summary>
    internal static string NotVerifiedNote(int files) =>
        $"The final media check could not run because ffprobe is not installed, so {files} media file{(files == 1 ? " is" : "s are")} not verified. Install FFmpeg (which includes ffprobe) to have media checked before delivery.";

    internal static async Task<string?> VerifyAsync(Session session, string request, ProcessRunner runner, IPlatformService platform, CancellationToken token,
        Func<string?> locateProbe)
    {
        Artifact[] candidates;
        // Each file's time is read once and defensively: a file removed or locked while the list is built is skipped, never thrown out
        // of the final check of a finished request.
        lock (session)
            candidates = session.Artifacts.Where(item => item.Kind == ArtifactKind.File && item.Operation != "deleted"
                    && ArtifactFormats.For(item.Path).Viewer == ArtifactViewer.Media && !ArtifactDelivery.IsScratch(item.Path, session.Project))
                .Select(item => (Item: item, Saved: SavedAt(item.Path))).Where(entry => entry.Saved is not null)
                .OrderByDescending(entry => entry.Saved).Select(entry => entry.Item).ToArray();
        if (candidates.Length == 0) return null;
        // Missing ffprobe is not "nothing to check": the files stay as they are and the note says they were not verified.
        if (locateProbe() is null) return NotVerifiedNote(candidates.Length);
        var notChecked = candidates.Length - Math.Min(candidates.Length, MaxChecked);
        candidates = candidates.Take(MaxChecked).ToArray();
        int passed = 0, failed = 0;
        var want = RequestedSeconds(request);
        // The newest passing file of each kind (video, audio) is the verified deliverable. A file that fails is demoted to intermediate.
        // An older file that also passes is left as it is: it stays listed, behind the verified one.
        var verifiedByKind = new Dictionary<string, Artifact>();
        foreach (var item in candidates)
        {
            token.ThrowIfCancellationRequested();
            var kind = ArtifactFormats.For(item.Path).Label;
            var probe = await ProbeAsync(runner, platform, item.Path, token).ConfigureAwait(false);
            if (probe.Problem == "ffprobe is not installed") return NotVerifiedNote(candidates.Length);
            var (pass, detail) = Judge(probe, kind == "Video", want);
            if (pass) passed++; else failed++;
            lock (session)
            {
                if (pass && verifiedByKind.ContainsKey(kind))
                    // An older file that also passes stays listed behind the verified one, with its own result recorded.
                    item.Verification = "Passed the final check: " + detail;
                else if (pass)
                {
                    verifiedByKind[kind] = item;
                    item.Intermediate = false;
                    item.DurationSeconds = probe.Seconds;
                    item.Verification = $"{VerifiedPrefix}: {detail}" + (SavedAt(item.Path) is { } saved ? $"; saved {saved.ToLocalTime():g}" : "");
                    item.Detail = "Checked with ffprobe and bound as the deliverable.";
                }
                else if (!pass)
                {
                    item.Intermediate = true;
                    item.Verification = "Failed the final check: " + detail;
                    item.Detail = "Not delivered: " + detail + ".";
                }
            }
        }
        var counts = $" Checked {candidates.Length} media file{(candidates.Length == 1 ? "" : "s")}: {passed} passed, {failed} failed."
            + (notChecked > 0 ? $" {notChecked} older media file{(notChecked == 1 ? " was" : "s were")} not checked." : "");
        return (verifiedByKind.Count == 0
            ? "No media file passed the final ffprobe check, so none is delivered as final."
            : "Verified deliverable: " + string.Join("; ", verifiedByKind.Values.Select(item => $"{Path.GetFileName(item.Path)} ({item.Verification[(VerifiedPrefix.Length + 2)..].Split(';')[0]})")) + ".")
            + counts;
    }
}
