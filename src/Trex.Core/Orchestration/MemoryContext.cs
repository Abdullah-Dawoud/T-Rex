using Trex.Core.Agents;
using Trex.Core.Memory;
using Trex.Core.Sessions;

namespace Trex.Core.Orchestration;

/// <summary>Rules for project-memory context that do not depend on the running request.</summary>
internal static class MemoryContext
{
    /// <summary>The memory kind a role context priority line stands for.</summary>
    public static MemoryKind KindForPriority(string priority)
    {
        var text = priority.ToLowerInvariant();
        if (text.Contains("architect") || text.Contains("topology") || text.Contains("boundary")) return MemoryKind.Architecture;
        if (text.Contains("bug") || text.Contains("lesson") || text.Contains("incident") || text.Contains("finding")) return MemoryKind.BugLesson;
        if (text.Contains("decision") || text.Contains("design")) return MemoryKind.Decision;
        if (text.Contains("definition") || text.Contains("terminology") || text.Contains("unit")) return MemoryKind.Terminology;
        if (text.Contains("schema") || text.Contains("source") || text.Contains("evidence") || text.Contains("reference")) return MemoryKind.Integration;
        if (text.Contains("audience") || text.Contains("position") || text.Contains("constraint") || text.Contains("claim")) return MemoryKind.BusinessRule;
        if (text.Contains("preference") || text.Contains("feedback")) return MemoryKind.DeveloperPreference;
        if (text.Contains("task") || text.Contains("unresolved") || text.Contains("application state")) return MemoryKind.TaskState;
        return MemoryKind.Workflow;
    }
}
