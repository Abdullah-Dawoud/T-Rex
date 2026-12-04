using System.Text.RegularExpressions;
using Trex.Core.Teams;

namespace Trex.Core.Orchestration;

/// <summary>
/// Planning rules for a creative production team the user picked. They are generic: nothing here knows a client, a product or a medium.
/// No rule reads the user's words: the planner decides which teams, techniques (2D or 3D) and programs the brief needs.
/// </summary>
public static partial class CreativeProduction
{
    public const string ThreeDMarker = "3D-REQUIRED:";
    public static readonly string[] CreativeTeamIds = ["creative-director", "advertising-marketing", "graphic-design-photo", "modeling-animation", "video-cinematography", "voice-sound", "production-qa"];

    /// <summary>
    /// True when the user picked a creative production team (a structured choice in the team picker). Words in the message never decide this:
    /// the planner reads the request and plans production work itself.
    /// </summary>
    public static bool IsProduction(string request, JobTeam? team)
    {
        // A combined team counts when any team it combines is a production team.
        IReadOnlyList<string> ids = team is null ? [] : team.ComponentTeamIds.Count > 0 ? team.ComponentTeamIds : [team.OriginId.Length > 0 ? team.OriginId : team.Id];
        return ids.Any(id => id is "creative-director" or "video-cinematography" or "voice-sound" or "production-qa");
    }

    /// <summary>
    /// Told to every agent of a production run. Any model, including a text-only one, makes media by writing and running code in the project folder.
    /// This replaces "I can't generate video or audio". A missing program is reported by name so T-Rex can show an install button.
    /// </summary>
    public const string Bridge =
        "MEDIA: if your own tools can generate an image, clip, voice or music directly, use them: that is the best route. "
        + "Anything they cannot make, build with commands in the project folder, and never answer that you cannot. "
        + "Use whichever registered tool or program on this computer fits each asset; no particular one is required. "
        + "Check each file in the task that makes it; a trivial check is not a separate task. One clip or asset is one task. "
        + "If the tool you need is missing, stop and name it in one line so T-Rex can offer the install. Never ask the user to write or run code.";

    /// <summary>Planning guidance for a production team the user picked. The planner decides on 2D or 3D from the brief and says why.</summary>
    public static string Guidance() =>
        Bridge + "\n"
        + "CREATIVE PLAN: use only the teams this request needs and say in reason which you skipped. Order: creative director (brief, technique per shot), copywriting (timed script), images and graphics, "
        + "video (assemble, titles, grade) with voice and sound (voice-over, music, mix), then quality assurance (probe the final file, inspect frames, re-render if needed). "
        + "Independent teams run in parallel; dependencies carry handoffs. Each task names the project-relative files it reads and writes, and the task that produced each input. "
        + "Never invent client facts, prices, offers or addresses; label creative assumptions. "
        + "Choose 2D or 3D from the brief and give the reason in the plan. A program that is not installed yet is downloaded only after the user allows downloads.";
}
