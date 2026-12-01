using System.Text.RegularExpressions;
using Trex.Core.Skills;

namespace Trex.Core.Installs;

/// <summary>
/// Steps for installing a skill from a GitHub folder through <see cref="InstallPipeline"/>. Preparation resolves the link to an exact commit and
/// hashes the files without registering anything. The install then fetches that same commit, checks the hash again and registers it.
/// </summary>
public static partial class GitHubSkillInstall
{
    [GeneratedRegex(@"^(?<head>https://github\.com/[^/]+/[^/]+/tree/)[^/]+(?<tail>/.+)$")]
    private static partial Regex TreeUrl();

    /// <summary>The same folder link with the branch or tag replaced by the exact commit.</summary>
    public static string PinnedUrl(string url, string commit)
    {
        var match = TreeUrl().Match(url.Split('?', '#')[0].TrimEnd('/'));
        return match.Success ? match.Groups["head"].Value + commit + match.Groups["tail"].Value : url;
    }

    public static InstallActions Actions(SkillManager skills, ReviewStagedSkill? review = null) => new()
    {
        PrepareAsync = async (request, token) =>
        {
            GitHubStagedSkill? found = null;
            try
            {
                await skills.AddFromGitHubAsync(request.SourceUrl, null, token, null, gate: (staged, _) => { found = staged; return Task.FromResult(false); }).ConfigureAwait(false);
            }
            catch (SkillException) when (found is not null) { }
            if (found is null) throw new InvalidOperationException("The link could not be resolved to a commit.");
            return new PreparedInstall(found.Commit, found.ContentHash,
                ["Nothing runs when it is installed. Its instructions go to agents, and a script it contains runs only when an agent runs it and your permissions allow it."]);
        },
        InstallAsync = async (request, prepared, token) =>
        {
            GitHubStagedSkill? seen = null;
            var matches = true;
            InstalledSkill skill;
            try
            {
                skill = await skills.AddFromGitHubAsync(PinnedUrl(request.SourceUrl, prepared.Pin), null, token, review, gate: (staged, _) =>
                {
                    seen = staged;
                    matches = staged.Commit == prepared.Pin && string.Equals(staged.ContentHash, prepared.ContentHash, StringComparison.OrdinalIgnoreCase);
                    return Task.FromResult(matches);
                }).ConfigureAwait(false);
            }
            catch (SkillException) when (!matches)
            {
                throw new InstallVerificationException("The files at the pinned commit no longer match the hash that was verified.");
            }
            return new InstalledContent(seen?.ContentHash ?? "", skill.Id);
        },
        UninstallAsync = (record, _) =>
        {
            if (record.LocalId.Length > 0) skills.Remove(record.LocalId);
            return Task.CompletedTask;
        },
    };
}
