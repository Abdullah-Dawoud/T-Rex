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
        if (!fact.Supported || !fact.ValidReference) blockers.Add((CapabilityReadiness.Unavailable, "Cannot run on this computer. Choose something else for this step.", "Choose a supported provider"));
        if (!fact.Installed) blockers.Add((CapabilityReadiness.NeedsInstall, "Not installed yet. Use Install to add it.", "Review installation"));
        if (!fact.Enabled || !fact.Attached) blockers.Add((CapabilityReadiness.Disabled, fact.Enabled ? "Installed, but not attached to this team yet. Attach it from the team's page." : "Installed, but turned off. Turn it on in Agents.", fact.Enabled ? "Attach to department" : "Enable provider"));
        if (!fact.Compatible || !fact.PrerequisitesPresent) blockers.Add((CapabilityReadiness.NeedsPrerequisite, "An agent or runtime it needs is not set up. Check agents and prerequisites.", "Review agents and prerequisites"));
        if (!fact.Configured) blockers.Add((CapabilityReadiness.NeedsConfiguration, "Its settings are missing or incomplete. Open its settings to finish them.", "Configure provider"));
        if (!fact.Authenticated) blockers.Add((CapabilityReadiness.NeedsLogin, "Needs you to sign in. Use Sign in on its card.", "Open existing login flow"));
        if (!fact.PermissionGranted) blockers.Add((CapabilityReadiness.NeedsPermission, "Not allowed yet. Allow this action in Permissions.", "Review operation and permission scope"));
        var observedNow = now ?? DateTimeOffset.UtcNow;
        if (fact.RequiresProbe && (fact.ProbeSucceeded != true || fact.ObservedAt is null || fact.ObservedAt > observedNow || observedNow - fact.ObservedAt > fact.ProbeMaximumAge))
            blockers.Add((CapabilityReadiness.NeedsCheck, fact.ProbeSucceeded == false ? "The last check failed. Run the check again." : "Not checked yet, or the last check is out of date. Run the check again.", "Run bounded safe check"));
        return blockers.Count == 0
            ? new(CapabilityReadiness.Ready, fact.RequiresProbe ? "A check ran and it worked." : "Installed and set up. Not checked against the live service.", [], "", fact.Source, fact.ObservedAt)
            : new(blockers[0].State, blockers[0].Reason, blockers.Select(item => item.Reason).ToArray(), blockers[0].Repair, fact.Source, fact.ObservedAt);
    }

    public static TeamReadiness Aggregate(IReadOnlyList<RequirementStatus> statuses) => statuses.Any(item => item.Requirement.Level == RequirementLevel.Required && item.State != RequirementState.Ready)
        ? TeamReadiness.NeedsSetup : statuses.Any(item => item.Requirement.Level == RequirementLevel.Recommended && item.State != RequirementState.Ready) ? TeamReadiness.PartiallyReady : TeamReadiness.Ready;
    public static string Label(TeamReadiness state) => state switch { TeamReadiness.NeedsSetup => "Needs setup", TeamReadiness.PartiallyReady => "Partly ready", _ => "Ready" };
}
