using Trex.Core.Settings;

namespace Trex.Core.Teams;

/// <summary>How a project picks its team: Auto per request, General work (no team), or one Specific team.</summary>
public enum TeamMode { Auto, General, Specific }

/// <summary>
/// The single source of truth for "which team mode is in use". It is evaluated per project; the app-wide
/// <see cref="TrexSettings.ActiveJobTeam"/> is only the default for a project (or chat) that has not chosen.
/// </summary>
public readonly record struct TeamChoice(TeamMode Mode, string TeamId, bool Inherited = false)
{
    public bool IsAuto => Mode == TeamMode.Auto;
    public bool IsGeneral => Mode == TeamMode.General;

    /// <summary>
    /// True when this project has not chosen a team and the value came from the app-wide default. Without it a project that never
    /// chose reads exactly like a project that chose Automatic, because both resolve to the same mode and the same team id, and a
    /// caller cannot tell "this follows the app setting" from "this was decided here".
    /// </summary>
    public bool Chosen => !Inherited;

    public static TeamChoice For(TrexSettings settings, ProjectProfile? project)
    {
        if (project?.UseGeneralWork == true) return new(TeamMode.General, "");
        var chosen = project?.Department ?? "";
        // A project with no department of its own follows the app-wide setting, and says so in the value rather than in a comment.
        var inherited = project is not null && string.IsNullOrWhiteSpace(chosen);
        var id = string.IsNullOrWhiteSpace(chosen) ? settings.ActiveJobTeam : chosen;
        if (string.IsNullOrWhiteSpace(id)) return new(TeamMode.General, "", inherited);
        return AutoTeams.IsAuto(id) ? new(TeamMode.Auto, AutoTeams.Id, inherited) : new(TeamMode.Specific, id, inherited);
    }
}
