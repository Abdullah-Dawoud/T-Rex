namespace Trex.Core.Teams;

public enum CapabilityReadiness { Ready, NeedsInstall, Disabled, NeedsLogin, NeedsPermission, NeedsPrerequisite, NeedsConfiguration, NeedsCheck, Unavailable }
public enum TeamReadiness { Ready, PartiallyReady, NeedsSetup }

/// <summary>Facts supplied by existing owners. Null denotes unknown, never permission.</summary>
public sealed record CapabilityObservation
{
    public bool Supported { get; init; } = true;
    public bool ValidReference { get; init; } = true;
    public bool Installed { get; init; }
    public bool Enabled { get; init; }
    public bool Attached { get; init; } = true;
    public bool Compatible { get; init; }
    public bool PrerequisitesPresent { get; init; } = true;
    public bool Configured { get; init; } = true;
    public bool Authenticated { get; init; } = true;
    public bool PermissionGranted { get; init; }
    public bool RequiresProbe { get; init; } = true;
    public bool? ProbeSucceeded { get; init; }
    public DateTimeOffset? ObservedAt { get; init; }
    public TimeSpan ProbeMaximumAge { get; init; } = TimeSpan.FromMinutes(15);
    public string Source { get; init; } = "Existing settings and provider state";
}
public sealed record CapabilityAvailability(CapabilityReadiness State, string Reason, IReadOnlyList<string> Blockers, string RepairAction, string Source, DateTimeOffset? ObservedAt);

public static class CapabilityReadinessService
{
    public static CapabilityAvailability Evaluate(CapabilityObservation fact, DateTimeOffset? now = null)
    {
        var blockers = new List<(CapabilityReadiness State, string Reason, string Repair)>();
        if (!fact.Supported || !fact.ValidReference) blockers.Add((CapabilityReadiness.Unavailable, "Unsupported platform/version or unavailable reference", "Choose a supported provider"));
        if (!fact.Installed) blockers.Add((CapabilityReadiness.NeedsInstall, "Provider is not installed", "Review installation"));
        if (!fact.Enabled || !fact.Attached) blockers.Add((CapabilityReadiness.Disabled, fact.Enabled ? "Not attached to this department" : "Provider is disabled", fact.Enabled ? "Attach to department" : "Enable provider"));
        if (!fact.Compatible || !fact.PrerequisitesPresent) blockers.Add((CapabilityReadiness.NeedsPrerequisite, "Compatible agent or runtime prerequisite is missing", "Review agents and prerequisites"));
        if (!fact.Configured) blockers.Add((CapabilityReadiness.NeedsConfiguration, "Required configuration is missing or invalid", "Configure provider"));
        if (!fact.Authenticated) blockers.Add((CapabilityReadiness.NeedsLogin, "Supported account check requires login", "Open existing login flow"));
        if (!fact.PermissionGranted) blockers.Add((CapabilityReadiness.NeedsPermission, "Required operation has no effective grant", "Review operation and permission scope"));
        var observedNow = now ?? DateTimeOffset.UtcNow;
        if (fact.RequiresProbe && (fact.ProbeSucceeded != true || fact.ObservedAt is null || fact.ObservedAt > observedNow || observedNow - fact.ObservedAt > fact.ProbeMaximumAge))
            blockers.Add((CapabilityReadiness.NeedsCheck, fact.ProbeSucceeded == false ? "Required safe probe failed" : "Required safe probe is unknown or stale", "Run bounded safe check"));
        return blockers.Count == 0
            ? new(CapabilityReadiness.Ready, fact.RequiresProbe ? "Safe probe verified the required operation" : "Presence or instruction validation; no live connection claim", [], "", fact.Source, fact.ObservedAt)
            : new(blockers[0].State, blockers[0].Reason, blockers.Select(item => item.Reason).ToArray(), blockers[0].Repair, fact.Source, fact.ObservedAt);
    }

    public static TeamReadiness Aggregate(IReadOnlyList<RequirementStatus> statuses) => statuses.Any(item => item.Requirement.Level == RequirementLevel.Required && item.State != RequirementState.Ready)
        ? TeamReadiness.NeedsSetup : statuses.Any(item => item.Requirement.Level == RequirementLevel.Recommended && item.State != RequirementState.Ready) ? TeamReadiness.PartiallyReady : TeamReadiness.Ready;
    public static string Label(TeamReadiness state) => state switch { TeamReadiness.NeedsSetup => "Needs setup", TeamReadiness.PartiallyReady => "Partially ready", _ => "Ready" };
}
