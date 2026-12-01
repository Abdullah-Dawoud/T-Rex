using Trex.Core.Memory;
using Trex.Core.Attachments;
using Trex.Core.Projects;
using Trex.Core.Sessions;

namespace Trex.Core.Orchestration;

public sealed partial class RequestEngine
{
    private readonly record struct OutputStamp(long Bytes, DateTime Modified);

    private static OutputStamp? ReadOutputStamp(string path)
    {
        try
        {
            var file = new FileInfo(path);
            if (!file.Exists || file.Length <= 0) return null;
            MemorySelectedFiles.DemandRegular(path);
            return new(file.Length, file.LastWriteTimeUtc);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        { return null; }
    }

    private Dictionary<string, OutputStamp?> SnapshotDeclaredOutputs(TaskItem task)
    {
        var comparer = OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;
        if (!_options.Permissions.ReadFiles) return new(comparer);
        return task.AffectedFiles.Where(path => path.IndexOfAny(['*', '?']) < 0 && ProjectScanner.IsInside(_options.Project, path))
            .Take(64).Select(path => Path.GetFullPath(Path.Combine(_options.Project, path)))
            .Distinct(comparer).ToDictionary(path => path, ReadOutputStamp, comparer);
    }

    private async Task ObserveDeclaredOutputsAsync(TaskItem task, IReadOnlyDictionary<string, OutputStamp?> baseline, CancellationToken token)
    {
        var paths = baseline.Keys.Where(path => ArtifactFormats.For(path).Viewer != ArtifactViewer.External).Take(16).ToArray();
        if (paths.Length == 0) return;
        var sampled = new Dictionary<string, OutputStamp>();
        var published = new Dictionary<string, OutputStamp>();
        using var poll = new PeriodicTimer(TimeSpan.FromMilliseconds(750));
        try
        {
            while (await poll.WaitForNextTickAsync(token).ConfigureAwait(false))
            {
                if (!_options.Permissions.ReadFiles) return;
                var changed = false;
                foreach (var path in paths)
                {
                    var stamp = ReadOutputStamp(path);
                    if (stamp is not { } current || baseline[path] == stamp) { sampled.Remove(path); continue; }
                    if (!sampled.TryGetValue(path, out var previous) || previous != current)
                    {
                        sampled[path] = current;
                        continue;
                    }
                    if (published.TryGetValue(path, out var last) && last == current) continue;
                    if (PublishObservedOutput(task, path, current))
                    {
                        published[path] = current;
                        changed = true;
                    }
                }
                if (changed) { Save(); SessionChanged?.Invoke(Session); }
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
    }

    /// <summary>True when there are declared outputs and each one is new or changed since <paramref name="baseline"/>, not empty, and not invalid.</summary>
    private bool DeclaredOutputsDelivered(IReadOnlyDictionary<string, OutputStamp?> baseline)
    {
        if (!_options.Permissions.ReadFiles || baseline.Count == 0) return false;
        foreach (var (path, previous) in baseline)
        {
            if (ReadOutputStamp(path) is not { } current || current == previous) return false;
            try
            {
                if (!File.Exists(path) || new FileInfo(path).Length == 0) return false;
                if (Trex.Core.Artifacts.ArtifactVerifier.Verify(path).Check == Trex.Core.Artifacts.ArtifactCheck.Invalid) return false;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return false; }
        }
        return true;
    }

    private void ReconcileDeclaredOutputs(TaskItem task, IReadOnlyDictionary<string, OutputStamp?> baseline)
    {
        if (!_options.Permissions.ReadFiles) return;
        foreach (var (path, previous) in baseline)
            if (ReadOutputStamp(path) is { } current && current != previous)
                ArtifactDelivery.Observe(Session, path, task, intermediate: task.State != TaskState.Done);
    }

    private bool PublishObservedOutput(TaskItem task, string path, OutputStamp stamp)
    {
        var relative = Path.GetRelativePath(_options.Project, path);
        if (ReadOutputStamp(path) != stamp || !ArtifactDelivery.Observe(Session, path, task, intermediate: true)) return false;
        Emit(new() { Kind = RuntimeEventKind.FileChanged, Source = RuntimeEventSource.FileWatcher, NativeType = "live_output",
            TaskId = task.Id, Path = path, Title = "Saved " + relative, Detail = "The declared file is available to preview." });
        return true;
    }
}
