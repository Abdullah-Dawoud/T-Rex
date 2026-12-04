using Trex.Core.Settings;

namespace Trex.Core.Teams;

/// <summary>
/// "Auto": T-Rex never picks a team by itself. Auto has no team of its own (the <see cref="Marker"/> is only what the picker hands back);
/// every available skill and tool stays open, and the planner chooses what each task needs, task by task, and says why in its plan.
/// No word list reads the user's message. A team the user picks by hand is used as picked.
/// </summary>
public static class AutoTeams
{
    public const string Id = "auto";
    public const string Name = "Auto";
    /// <summary>What Auto means, shown in the Teams screen and in Settings.</summary>
    public const string Explanation = "Auto keeps all skills available and lets the AI choose per task.";

    /// <summary>A stand-in the picker hands back when the user chooses Auto. It is never run as a team.</summary>
    public static JobTeam Marker { get; } = JobTeamCatalog.Get("software-builder")! with
    {
        Id = Id, Name = Name, OriginId = "", Summary = Explanation,
    };

    public static bool IsAuto(string? id) => string.Equals(id, Id, StringComparison.OrdinalIgnoreCase);

    /// <summary>True when Auto is the team mode of this project (or of the app when there is no project). See <see cref="TeamChoice"/>.</summary>
    public static bool IsActive(TrexSettings settings, ProjectProfile? project) => TeamChoice.For(settings, project).IsAuto;

    /// <summary>Told to the planner under Auto: no team was chosen in advance; it picks skills, tools and programs per task with a reason.</summary>
    public const string PlannerNote = "TEAM: Auto. No team was chosen in advance. All available skills and tools are open: choose what each task needs and give the reason in the task.";
}
