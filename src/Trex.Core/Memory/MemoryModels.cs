namespace Trex.Core.Memory;

public enum MemoryScope { Project, Global }
public enum MemoryStatus { Current, NeedsVerification, Superseded, Historical, Temporary, Archived }
public enum MemoryKind { Architecture, Decision, BusinessRule, Integration, BugLesson, Terminology, DeveloperPreference, Workflow, TaskState, AgentActivity, ReusablePattern }

public sealed record MemorySource(string Type, string Reference, string Label, string? Hash = null, bool Available = true);

public sealed record MemoryRecord
{
    public string Id { get; init; } = Guid.NewGuid().ToString("N");
    public string ProjectId { get; init; } = "";
    public MemoryScope Scope { get; init; }
    public MemoryKind Kind { get; init; }
    public string Content { get; init; } = "";
    public required MemorySource Source { get; init; }
    public DateTimeOffset CreatedAt { get; init; } = DateTimeOffset.UtcNow;
    public DateTimeOffset UpdatedAt { get; init; } = DateTimeOffset.UtcNow;
    public DateTimeOffset? LastVerifiedAt { get; init; }
    public double Confidence { get; init; } = 0.5;
    public MemoryStatus Status { get; init; } = MemoryStatus.NeedsVerification;
    public string? Supersedes { get; init; }
    public string? SupersededBy { get; init; }
    public DateTimeOffset? ExpiresAt { get; init; }
    public string[] Tags { get; init; } = [];
    public string[] Entities { get; init; } = [];
    public bool RequiresGlobalContext { get; init; }
}

/// <summary>Immutable, server-bound grant. No access is implied by a caller-supplied record or project ID.</summary>
public sealed record MemoryGrant(string ProjectId, bool ReadProject = false, bool WriteProject = false,
    bool ReadGlobal = false, bool PromoteGlobal = false, bool ReadImports = false, bool ShareWithCloud = false, bool ReadCode = false)
{
    public static MemoryGrant User(string projectId) => new(projectId, true, true, true, true, true, true, true);
    public void DemandRead(MemoryScope scope)
    {
        if (!(scope == MemoryScope.Global ? ReadGlobal : ReadProject && ProjectId.Length > 0))
            throw new UnauthorizedAccessException("Memory read permission denied.");
    }
    public void DemandWrite(MemoryScope scope)
    {
        if (!(scope == MemoryScope.Global ? PromoteGlobal && ReadGlobal : WriteProject && ReadProject && ProjectId.Length > 0))
            throw new UnauthorizedAccessException("Memory write permission denied.");
    }
}

public sealed record MemoryProject(string Id, string Path, string Name);
public sealed record MemoryHit(MemoryRecord Record, double Score, string Reason);
public sealed record MemoryEdge(string From, string To, string Relation);
public sealed record MemoryConflict(MemoryRecord A, MemoryRecord B, string Reason);
public sealed record MemoryGraphNode(string Id, string Kind, string Label, string Reference, MemoryRecord? Record = null);
public sealed record MemoryGraph(IReadOnlyList<MemoryGraphNode> Nodes, IReadOnlyList<MemoryEdge> Edges);
public sealed record MemoryEvent(string Id, string Kind, string Text, DateTimeOffset At, string Source);
public sealed record ContextEvidence(string Category, string Id, string Source, string Reason, int Characters, string State);
public sealed record MemoryContext(IReadOnlyList<MemoryHit> Items, string Text, int EstimatedTokens, double Milliseconds, int StaleItems)
{
    public string Intent { get; init; } = "general";
    public bool Submitted { get; init; }
    public MemorySearchMode EffectiveMode { get; init; } = MemorySearchMode.Lexical;
    public string? FallbackReason { get; init; }
    public IReadOnlyList<ContextEvidence> Evidence { get; init; } = [];
    public int SourceVerificationReads { get; init; }
}

public sealed record AgentLedgerEntry
{
    public string Id { get; init; } = Guid.NewGuid().ToString("N");
    public string Agent { get; init; } = "";
    public string Model { get; init; } = "";
    public string Provider { get; init; } = "";
    public string SessionId { get; init; } = "";
    public string Task { get; init; } = "";
    public DateTimeOffset StartedAt { get; init; } = DateTimeOffset.UtcNow;
    public DateTimeOffset? EndedAt { get; init; }
    public string[] FilesInspected { get; init; } = [];
    public string[] FilesChanged { get; init; } = [];
    public string[] Tools { get; init; } = [];
    public string[] Commands { get; init; } = [];
    public string[] Tests { get; init; } = [];
    public string[] Decisions { get; init; } = [];
    public string Result { get; init; } = "";
    public string[] Failures { get; init; } = [];
    public string[] Remaining { get; init; } = [];
    public string[] Commits { get; init; } = [];
    public string[] MemoryIds { get; init; } = [];
    public bool Completed { get; init; }
    public bool UsesImportedHistory { get; init; }
    public bool UsesGlobalMemory { get; init; }
    public long? ReportedTokens { get; init; }
    public int? RetryCount { get; init; }
    public string? TaskCategory { get; init; }
    public string IdentityTrust { get; init; } = "unknown";
}

public sealed record WorkingMemory(string Goal, string[] Completed, string[] Remaining, string[] Questions);
