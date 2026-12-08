using System.Text.RegularExpressions;
using Trex.Core.Attachments;
using Trex.Core.Memory;
using Trex.Core.Projects;

namespace Trex.Core.Sessions;

public sealed record ArtifactRevision(DateTimeOffset At, DateTime? ModifiedUtc, long? Bytes, string Sha256, string TaskId);

/// <summary>Registers observed workspace files in the existing session artifact list.</summary>
public static class ArtifactDelivery
{
    internal static void FinishTask(Session session, TaskItem task)
    {
        lock (session)
            foreach (var item in session.Artifacts.Where(item => item.Kind == ArtifactKind.File && item.TaskId == task.Id))
            {
                item.Intermediate = task.State != TaskState.Done || IsScratch(item.Path, session.Project);
                item.ProducingAgent = task.Agent;
                item.Attempt = task.Attempts;
                item.Verification = task.Verification;
                if (!item.Intermediate && item.Sha256.Length == 0) item.Detail = "File saved in this workspace.";
            }
    }

    public static Artifact[] Files(Session session)
    {
        lock (session)
            return session.Artifacts.Where(item => item.Kind == ArtifactKind.File && Path.IsPathFullyQualified(item.Path)
                    && (session.Project.Length == 0 || ProjectScanner.IsInside(session.Project, item.Path)))
                .DistinctBy(item => item.Path, OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal)
                .OrderBy(item => File.Exists(item.Path) ? 0 : 1).ThenBy(item => IsScratch(item.Path, session.Project)).ThenBy(item => item.Intermediate)
                // A file that passed the final ffprobe check is the deliverable; among equals the newest file leads.
                .ThenBy(item => item.Verification.StartsWith("ffprobe verified", StringComparison.Ordinal) ? 0 : 1)
                .ThenBy(item => ArtifactFormats.For(item.Path).DeliveryOrder).ThenByDescending(item => item.ModifiedUtc ?? DateTime.MinValue)
                .ThenBy(item => item.Name, StringComparer.OrdinalIgnoreCase).ToArray();
    }

    private static readonly HashSet<string> NoiseExtensions = new(StringComparer.OrdinalIgnoreCase)
        { ".log", ".tmp", ".temp", ".bak", ".map", ".lock", ".cache", ".pyc", ".swp", ".pid" };
    private static readonly string[] NoiseFolders = ["node_modules", ".git", "__pycache__", "temp", "tmp", ".cache", "logs", "obj", "bin"];

    private static readonly string[] ScratchFolders = ["_tmp", "_test", "_tests", "_scratch", "_probe", "tmp", "temp"];
    private static readonly Regex ScratchName = new(
        @"^(test|tmp|temp|scratch|probe|sample)(?:[-_ .]?\d+)?$|^(test|tmp|temp|scratch|probe)[-_ ]|[-_ .](test|tmp|temp|scratch|probe)(?:[-_ .]?\d+)?$",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    /// <summary>
    /// True for a test or temporary render: it lives under _tmp/_test (or test, tests) or is named test, tmp, scratch or probe.
    /// Such a file is tagged intermediate and is never eligible as the final deliverable.
    /// </summary>
    public static bool IsScratch(string path, string? projectRoot = null)
    {
        if (projectRoot is { Length: > 0 } && Path.IsPathFullyQualified(path) && ProjectScanner.IsInside(projectRoot, path))
            path = Path.GetRelativePath(projectRoot, path);
        var parts = path.Replace('\\', '/').Split('/', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length == 0) return false;
        if (parts[..^1].Any(part => ScratchFolders.Contains(part, StringComparer.OrdinalIgnoreCase) || part.Equals("test", StringComparison.OrdinalIgnoreCase)
                || part.Equals("tests", StringComparison.OrdinalIgnoreCase))) return true;
        return ScratchName.IsMatch(Path.GetFileNameWithoutExtension(parts[^1]));
    }

    /// <summary>True for logs, caches and scratch files that are never the thing the user asked for.</summary>
    public static bool IsNoise(string path, string? projectRoot = null)
    {
        if (NoiseExtensions.Contains(Path.GetExtension(path)) || IsScratch(path, projectRoot)) return true;
        // Only folders inside the project count: the project itself may live under a folder named temp.
        if (projectRoot is { Length: > 0 } && Path.IsPathFullyQualified(path) && ProjectScanner.IsInside(projectRoot, path))
            path = Path.GetRelativePath(projectRoot, path);
        var parts = path.Replace('\\', '/').Split('/', StringSplitOptions.RemoveEmptyEntries);
        // T-Rex's own agent wiring (the trex_control entry) is never a deliverable.
        if (IsTrexWiring(path)) return true;
        return parts.Length > 1 && parts[..^1].Any(part => NoiseFolders.Contains(part, StringComparer.OrdinalIgnoreCase) || part.Equals(".agents", StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>
    /// True for a file T-Rex writes for its own agent wiring rather than one the person or their agent produced: the control entry in a
    /// project's opencode.json, or in .agents/mcp_config.json.
    /// </summary>
    public static bool IsTrexWiring(string path)
    {
        var parts = path.Replace('\\', '/').Split('/', StringSplitOptions.RemoveEmptyEntries);
        return parts is [var name] && name.Equals("opencode.json", StringComparison.OrdinalIgnoreCase)
            || parts is [var folder, var file] && folder.Equals(".agents", StringComparison.OrdinalIgnoreCase) && file.Equals("mcp_config.json", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// The one file to open for the user when a task finishes: an existing, final, non-noise deliverable
    /// in the best delivery order. Null when every candidate is intermediate, missing or scratch.
    /// </summary>
    public static Artifact? Primary(Session session) =>
        Files(session).FirstOrDefault(item => !item.Intermediate && File.Exists(item.Path) && !IsNoise(item.Path, session.Project));

    public static (string Path, string Sha256) Thumbnail(Artifact item) =>
        item.PreviewSha256.Length == 64 && Path.IsPathFullyQualified(item.PreviewPath)
            ? (item.PreviewPath, item.PreviewSha256)
            : ArtifactFormats.For(item.Path).Viewer is ArtifactViewer.Image or ArtifactViewer.Vector ? (item.Path, item.Sha256) : ("", "");

    internal static bool Observe(Session session, string path, TaskItem? task, bool intermediate)
    {
        if (!ProjectScanner.IsInside(session.Project, path)) return false;
        intermediate |= IsScratch(path, session.Project);
        try
        {
            path = Path.GetFullPath(Path.Combine(session.Project, path));
            MemorySelectedFiles.DemandRegular(path);
            var file = new FileInfo(path);
            if (!file.Exists) return false;
            var bytes = file.Length;
            var modified = file.LastWriteTimeUtc;
            lock (session)
            {
                var item = session.Artifacts.FirstOrDefault(candidate => candidate.Kind == ArtifactKind.File && SessionStore.SamePath(candidate.Path, path));
                var sameRevision = item?.ModifiedUtc == modified && item.Bytes == bytes;
                if (sameRevision && item!.Intermediate == intermediate && (task is null || item.TaskId == task.Id)) return false;
                // Media producers with a stored hash already own the validation and preview evidence.
                if (item is { ModifiedUtc: null, Sha256.Length: 64 } && item.Bytes == bytes)
                {
                    item.ModifiedUtc = modified;
                    return false;
                }
                if (item is null)
                {
                    item = new() { Kind = ArtifactKind.File, Name = Path.GetRelativePath(session.Project, path), Path = path };
                    session.Artifacts.Add(item);
                }
                else if (!sameRevision && item.ModifiedUtc is not null)
                {
                    item.Revisions.Add(new(item.At, item.ModifiedUtc, item.Bytes, item.Sha256, item.TaskId));
                    if (item.Revisions.Count > 16) item.Revisions.RemoveAt(0);
                    item.Sha256 = item.PreviewSha256 = item.PreviewPath = item.MediaType = "";
                    item.Width = item.Height = null;
                    item.DurationSeconds = null;
                }
                item.ModifiedUtc = modified;
                item.Bytes = bytes;
                if (!sameRevision) item.At = DateTimeOffset.UtcNow;
                item.Intermediate = intermediate;
                if (task is not null)
                {
                    item.TaskId = task.Id;
                    item.ProducingAgent = task.Agent;
                    item.Attempt = task.Attempts;
                    if (task.Contract is { } contract && !contract.OutputArtifacts.Contains(path)) contract.OutputArtifacts.Add(path);
                }
                if (item.Sha256.Length == 0)
                    item.Detail = intermediate ? "Observed during production. Final validation is pending." : "File saved in this workspace.";
                return true;
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException) { return false; }
    }
}
