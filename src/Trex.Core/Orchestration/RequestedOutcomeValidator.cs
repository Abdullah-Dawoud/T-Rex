using Trex.Core.Memory;
using Trex.Core.Sessions;

namespace Trex.Core.Orchestration;

public sealed record RequestedOutcomeValidation(bool Success, string Reason);

/// <summary>Checks that artifact-producing requests have project-scoped output evidence.</summary>
public static class RequestedOutcomeValidator
{
    public static RequestedOutcomeValidation Validate(Session session, RequestKind kind, string request)
    {
        if (kind == RequestKind.Build && System.Text.RegularExpressions.Regex.IsMatch(request,
            @"\b(?:create|make|build|generate|model)\b[^.\r\n]{0,90}\b3d\s+(?:home|house|scene|model)\b(?!\s+(?:viewer|editor|app|software|tool))",
            System.Text.RegularExpressions.RegexOptions.IgnoreCase, TimeSpan.FromMilliseconds(100)))
            return ValidateScene(session);
        if (kind == RequestKind.Build && MissingDeclaredOutputs(session) is { Count: > 0 } missing)
            return Missing($"The plan declared {string.Join(", ", missing.Take(5))}{(missing.Count > 5 ? $" and {missing.Count - 5} more" : "")}, but no task delivered it. A completion claim does not count as output.");
        return new(true, "No specific output artifact was required by this request.");
    }

    /// <summary>
    /// Files the plan's tasks declared as their outputs that are absent or empty and whose task did not finish. A finished task's
    /// outputs were already checked when it finished (a file it says it deleted is allowed to be gone).
    /// </summary>
    internal static List<string> MissingDeclaredOutputs(Session session)
    {
        var missing = new List<string>();
        List<TaskItem> tasks;
        lock (session) tasks = session.Tasks.ToList();
        foreach (var task in tasks.Where(task => task.State != TaskState.Done))
            foreach (var file in task.AffectedFiles.Where(file => !file.Contains('*') && file.Trim().Length > 0))
            {
                if (!Projects.ProjectScanner.IsInside(session.Project, file)) continue;
                var path = Path.GetFullPath(Path.Combine(session.Project, file));
                try
                {
                    if (Directory.Exists(path) || File.Exists(path) && new FileInfo(path).Length > 0) continue;
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException) { }
                if (!missing.Contains(file, StringComparer.OrdinalIgnoreCase)) missing.Add(file);
            }
        return missing;
    }

    private static RequestedOutcomeValidation ValidateScene(Session session)
    {
        foreach (var artifact in session.Artifacts.Where(item => item.Kind == ArtifactKind.File))
        {
            try
            {
                if (Path.GetExtension(artifact.Path).ToLowerInvariant() is not (".blend" or ".glb" or ".gltf" or ".obj" or ".stl" or ".fcstd" or ".step" or ".stp" or ".scad" or ".fbx" or ".usdz")) continue;
                if (!Path.IsPathFullyQualified(artifact.Path) || !Projects.ProjectScanner.IsInside(session.Project, artifact.Path)) continue;
                MemorySelectedFiles.DemandRegular(artifact.Path);
                if (Path.GetExtension(artifact.Path).Equals(".blend", StringComparison.OrdinalIgnoreCase)
                    && !Connections.ProductionTools.HasBlenderHeader(artifact.Path)) continue;
                if (new FileInfo(artifact.Path).Length > 0)
                    return new(true, "A saved 3D file passed the available file checks. Scene content has not been independently reviewed.");
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException) { }
        }
        return Missing("No nonempty 3D deliverable was produced in the project. A plan or completion claim does not count as output.");
    }

    private static RequestedOutcomeValidation Missing(string reason) => new(false, reason);
}
