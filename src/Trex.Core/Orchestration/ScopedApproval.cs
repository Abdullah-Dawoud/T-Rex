using Trex.Core.Sessions;

namespace Trex.Core.Orchestration;

public enum ApprovalScope { Once, Task, Session, Project, ProviderInProject, AskEveryTime, Deny }

/// <summary>An exact capability gate in one project. Never elevates permissions or project trust.</summary>
public sealed record ScopedApproval
{
    public string Id { get; init; } = Guid.NewGuid().ToString("N");
    public string Project { get; init; } = "";
    public string Capability { get; init; } = "";
    public string Label { get; init; } = "";
    public string ProviderLabel { get; init; } = "";
    public string Provider { get; init; } = "";
    public string SessionId { get; init; } = "";
    public string TaskId { get; init; } = "";
    public ApprovalScope Scope { get; init; }
    public ApprovalRisk? Risk { get; init; }
    public DateTimeOffset CreatedAt { get; init; } = DateTimeOffset.UtcNow;
    public bool Matches(ApprovalRequest request, string project, string sessionId) =>
        request.CanRemember && !string.IsNullOrWhiteSpace(Capability) && Provider is not null && SessionId is not null && TaskId is not null && !string.IsNullOrWhiteSpace(Project) && !string.IsNullOrWhiteSpace(project)
        && SessionStore.SamePath(Project, project) && Capability == request.Capability
        && (Risk is null || Risk == request.Risk)
        && (!request.SessionOnly || Scope is ApprovalScope.Task or ApprovalScope.Session)
        && (Scope != ApprovalScope.ProviderInProject || Provider.Length > 0 && Provider == request.Provider)
        && (Scope is not (ApprovalScope.Task or ApprovalScope.Session) || SessionId.Length > 0 && SessionId == sessionId)
        && (Scope != ApprovalScope.Task || TaskId.Length > 0 && TaskId == request.TaskId)
        && Scope is ApprovalScope.Task or ApprovalScope.Session or ApprovalScope.Project or ApprovalScope.ProviderInProject or ApprovalScope.AskEveryTime;
}
