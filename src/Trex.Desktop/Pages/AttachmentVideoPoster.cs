using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using Trex.Core;
using Trex.Core.Memory;
using Trex.Core.Runtime;

namespace Trex.Desktop.Pages;

public sealed record AttachmentVideoPreview(string? PosterPath, TimeSpan? Duration, string Detail);

/// <summary>Creates small, local-only video previews with installed FFmpeg tools.</summary>
public static class AttachmentVideoPoster
{
    private const int MaxPosterBytes = 256 * 1024;
    private const int MaxCachedPosters = 128;
    private const long MaxCacheBytes = (long)MaxPosterBytes * MaxCachedPosters;
    private static readonly SemaphoreSlim Jobs = new(2, 2);
    private static readonly object CacheGate = new();

    public static Task<AttachmentVideoPreview> LoadAsync(TrexCore core, string path, CancellationToken token)
        => Task.Run(() => LoadCoreAsync(core, path, token));

    private static async Task<AttachmentVideoPreview> LoadCoreAsync(TrexCore core, string path, CancellationToken token)
    {
        if (token.IsCancellationRequested) return new(null, null, "Video preview cancelled.");
        if (!core.Settings.Permissions.ReadFiles || !core.Settings.Permissions.RunCommands)
            return new(null, null, "Video previews require Read files and Run commands permissions.");

        string source;
        try { source = Path.GetFullPath(path); }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        { return new(null, null, "Video path is invalid."); }
        if (!File.Exists(source)) return new(null, null, "Video file is missing.");
        try { MemorySelectedFiles.DemandRegular(source); }
        catch (ArgumentException) { return new(null, null, "Linked video paths are not supported."); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        { return new(null, null, "Video file is unavailable."); }

        var ffprobe = core.Platform.FindExecutable("ffprobe");
        var ffmpeg = core.Platform.FindExecutable("ffmpeg");
        if (ffprobe is null || ffmpeg is null) return new(null, null, "Install FFmpeg locally to show video previews.");

        var info = new FileInfo(source);
        var key = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(
            source + "\0" + info.Length.ToString(CultureInfo.InvariantCulture) + "\0" + info.LastWriteTimeUtc.Ticks.ToString(CultureInfo.InvariantCulture))));
        var cache = Path.Combine(core.Platform.Paths.CacheRoot, "attachment-video-previews");
        var poster = Path.Combine(cache, key + ".jpg");
        try
        {
            var ancestor = new DirectoryInfo(cache);
            while (!ancestor.Exists && ancestor.Parent is { } parent) ancestor = parent;
            MemorySelectedFiles.DemandRegular(ancestor.FullName);
            Directory.CreateDirectory(cache);
            MemorySelectedFiles.DemandRegular(cache);
        }
        catch (ArgumentException) { return new(null, null, "Video preview cache path is unavailable."); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        { return new(null, null, "Video preview cache path is unavailable."); }
        if (IsValidPoster(poster))
        {
            using var cachedTimeout = CancellationTokenSource.CreateLinkedTokenSource(token);
            cachedTimeout.CancelAfter(TimeSpan.FromSeconds(3));
            var cachedDuration = await ProbeDurationAsync(core.Runner, ffprobe, source, cachedTimeout.Token).ConfigureAwait(false);
            return new(poster, cachedDuration, "Video preview ready.");
        }

        using var total = CancellationTokenSource.CreateLinkedTokenSource(token);
        total.CancelAfter(TimeSpan.FromSeconds(8));
        try { await Jobs.WaitAsync(total.Token).ConfigureAwait(false); }
        catch (OperationCanceledException)
        { return new(null, null, token.IsCancellationRequested ? "Video preview cancelled." : "Video preview timed out."); }
        try
        {
            if (IsValidPoster(poster))
            {
                using var cachedTimeout = CancellationTokenSource.CreateLinkedTokenSource(token);
                cachedTimeout.CancelAfter(TimeSpan.FromSeconds(3));
                var cachedDuration = await ProbeDurationAsync(core.Runner, ffprobe, source, cachedTimeout.Token).ConfigureAwait(false);
                return new(poster, cachedDuration, "Video preview ready.");
            }

            Directory.CreateDirectory(cache);
            MemorySelectedFiles.DemandRegular(cache);
            using var probeBudget = CancellationTokenSource.CreateLinkedTokenSource(total.Token);
            probeBudget.CancelAfter(TimeSpan.FromSeconds(3));
            var duration = await ProbeDurationAsync(core.Runner, ffprobe, source, probeBudget.Token).ConfigureAwait(false);
            if (token.IsCancellationRequested) return new(null, null, "Video preview cancelled.");

            var temporary = Path.Combine(cache, key + "." + Guid.NewGuid().ToString("N") + ".tmp");
            try
            {
                var remaining = total.Token;
                var request = new ProcessRequest
                {
                    FileName = ffmpeg,
                    Arguments = ["-hide_banner", "-loglevel", "error", "-nostdin", "-y", "-protocol_whitelist", "file,pipe",
                        "-ss", "0.5", "-i", source, "-frames:v", "1", "-an", "-sn", "-dn", "-vf",
                        "scale=192:192:force_original_aspect_ratio=decrease", "-threads", "1", "-c:v", "mjpeg", "-fs", MaxPosterBytes.ToString(CultureInfo.InvariantCulture),
                        "-f", "image2", temporary],
                    WorkingDirectory = Path.GetDirectoryName(source)!,
                    Timeout = TimeSpan.FromSeconds(8),
                    MaxCaptureChars = 2048,
                    HideCommandArguments = true,
                    Label = "attachment_video_poster",
                };
                var result = await core.Runner.RunAsync(request, remaining).ConfigureAwait(false);
                if (token.IsCancellationRequested || total.IsCancellationRequested)
                    return new(null, duration, token.IsCancellationRequested ? "Video preview cancelled." : "Video preview timed out.");
                if (!result.Succeeded || !IsValidPoster(temporary))
                    return new(null, duration, "Could not create a poster for this video.");

                if (File.Exists(poster)) MemorySelectedFiles.DemandRegular(poster);
                File.Move(temporary, poster, overwrite: true);
                TrimCache(cache);
                return new(poster, duration, "Video preview ready.");
            }
            catch (OperationCanceledException)
            { return new(null, duration, token.IsCancellationRequested ? "Video preview cancelled." : "Video preview timed out."); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException or ArgumentException)
            { return new(null, duration, "Could not create a poster for this video."); }
            finally { try { if (File.Exists(temporary)) File.Delete(temporary); } catch (IOException) { } }
        }
        catch (OperationCanceledException)
        { return new(null, null, token.IsCancellationRequested ? "Video preview cancelled." : "Video preview timed out."); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException or ArgumentException)
        { return new(null, null, "Video preview is unavailable."); }
        finally { Jobs.Release(); }
    }

    private static async Task<TimeSpan?> ProbeDurationAsync(ProcessRunner runner, string executable, string source, CancellationToken token)
    {
        try
        {
            var request = new ProcessRequest
            {
                FileName = executable,
                Arguments = ["-v", "error", "-protocol_whitelist", "file,pipe", "-show_entries", "format=duration",
                    "-of", "default=noprint_wrappers=1:nokey=1", "-i", source],
                WorkingDirectory = Path.GetDirectoryName(source)!,
                Timeout = TimeSpan.FromSeconds(3),
                MaxCaptureChars = 2048,
                HideCommandArguments = true,
                Label = "attachment_video_probe",
            };
            var result = await runner.RunAsync(request, token).ConfigureAwait(false);
            if (!result.Succeeded || !double.TryParse(result.Stdout.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out var seconds)
                || !double.IsFinite(seconds) || seconds <= 0 || seconds > TimeSpan.MaxValue.TotalSeconds)
                return null;
            return TimeSpan.FromSeconds(seconds);
        }
        catch (OperationCanceledException) { return null; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException or ArgumentException)
        { return null; }
    }

    private static bool IsValidPoster(string path)
    {
        try
        {
            MemorySelectedFiles.DemandRegular(path);
            var info = new FileInfo(path);
            if (!info.Exists || info.Length is < 4 or > MaxPosterBytes) return false;
            using var stream = File.OpenRead(path);
            return stream.ReadByte() == 0xFF && stream.ReadByte() == 0xD8
                && stream.Seek(-2, SeekOrigin.End) >= 0 && stream.ReadByte() == 0xFF && stream.ReadByte() == 0xD9;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException) { return false; }
    }

    private static void TrimCache(string folder)
    {
        lock (CacheGate)
        {
            try
            {
                var files = new DirectoryInfo(folder).GetFiles("*.jpg").OrderByDescending(file => file.LastWriteTimeUtc).ToList();
                long size = 0;
                for (var index = 0; index < files.Count; index++)
                {
                    size += files[index].Length;
                    if (index < MaxCachedPosters && size <= MaxCacheBytes) continue;
                    try { files[index].Delete(); } catch (IOException) { }
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }
    }
}
