using Trex.Core.Projects;
using Trex.Core.Runtime;

namespace Trex.Core.Sessions;

/// <summary>
/// Removes snapshot references that belong to no session: a session deleted outside the app, or one whose file was removed by hand. It only
/// ever removes a reference whose name is a session id that no saved session has, and only inside a project the app already knows about
/// (a project with at least one saved session). A repository that was moved or copied has no sessions pointing at it, so nothing it carries
/// is touched. Anything the sweep cannot classify is left in place and logged: it never guesses.
/// </summary>
public sealed class SnapshotSweep(SessionStore sessions, GitService git, TrexLog? log = null)
{
    private const string Prefix = "refs/agex/snapshots/";

    public async Task<(int Removed, int Kept)> RunAsync(CancellationToken cancellationToken = default)
    {
        var summaries = sessions.List();
        var known = summaries.Select(item => item.Id).ToHashSet(StringComparer.OrdinalIgnoreCase);
        int removed = 0, kept = 0;
        foreach (var project in summaries.Where(item => item.Project.Length > 0 && !item.Projectless)
                     .Select(item => item.Project).Distinct(StringComparer.OrdinalIgnoreCase))
        {
            if (!Directory.Exists(project) || !git.IsRepository(project)) continue;
            foreach (var reference in await git.SnapshotRefsAsync(project, cancellationToken).ConfigureAwait(false))
            {
                var name = reference.StartsWith(Prefix, StringComparison.Ordinal) ? reference[Prefix.Length..] : "";
                if (!IsSessionId(name))
                {
                    // Not provably one of ours: leave it and say so.
                    log?.Write("snapshot_sweep_left", new { project, reference });
                    kept++;
                    continue;
                }
                if (known.Contains(name)) { kept++; continue; }
                if (await git.DeleteSnapshotAsync(project, reference, cancellationToken).ConfigureAwait(false)) removed++;
                else kept++;
            }
        }
        if (removed > 0) log?.Write("snapshot_sweep_removed", new { removed, kept });
        return (removed, kept);
    }

    /// <summary>A session id is a timestamp and a short suffix; anything else is not a snapshot this app can vouch for.</summary>
    public static bool IsSessionId(string name) =>
        System.Text.RegularExpressions.Regex.IsMatch(name, "^[0-9]{8}-[0-9]{6}-[0-9a-f]{6}$",
            System.Text.RegularExpressions.RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(50));
}
