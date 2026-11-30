using Trex.Core.Settings;

namespace Trex.Core.Teams;

/// <summary>How a project picks its team: Auto per request, General work (no team), or one Specific team.</summary>
public enum TeamMode { Auto, General, Specific }

/// <summary>
/// The single source of truth for "which team mode is in use". It is evaluated per project; the app-wide
/// <see cref="TrexSettings.ActiveJobTeam"/> is only the default for a project (or chat) that has not chosen.
/// </summary>
public readonly record struct TeamChoice(TeamMode Mode, string TeamId)
{
    public bool IsAuto => Mode == TeamMode.Auto;
    public bool IsGeneral => Mode == TeamMode.General;

    public static TeamChoice For(TrexSettings settings, ProjectProfile? project)
    {
        if (project?.UseGeneralWork == true) return new(TeamMode.General, "");
        var id = string.IsNullOrWhiteSpace(project?.Department) ? settings.ActiveJobTeam : project.Department;
        if (string.IsNullOrWhiteSpace(id)) return new(TeamMode.General, "");
        return AutoTeams.IsAuto(id) ? new(TeamMode.Auto, AutoTeams.Id) : new(TeamMode.Specific, id);
    }
}
