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
        return new(true, "No specific output artifact was required by this request.");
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
