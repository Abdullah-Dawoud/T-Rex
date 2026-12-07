using Trex.Core.Teams;

namespace Trex.Tests;

/// <summary>
/// Work order item 77: a production that matches all seven pipeline teams keeps production QA, and any team cut by the limit is listed
/// with the reason instead of disappearing silently.
/// </summary>
public sealed class AutoTeamCapTests
{
    [Fact]
    public void A_full_production_keeps_production_QA()
    {
        const string request = "Make a 3D advertising commercial video with a voice-over, a poster storyboard and the final montage";
        var selection = AutoTeams.Select(request);
        Assert.Equal(7, selection.TeamIds.Count);
        Assert.Contains("production-qa", selection.TeamIds);
        Assert.Contains("production-qa", selection.Describe(id => id));
    }

    [Fact]
    public void Teams_cut_by_the_limit_are_named_with_the_reason()
    {
        // Seven non-production teams: research, software, documents, data, security, devops, CAD.
        const string request = "Research competitors, fix the bugs in the codebase, write the proposal slides, analyse the dataset, run a security review, prepare the docker deployment and the openscad part";
        var selection = AutoTeams.Select(request);
        Assert.Equal(AutoTeams.MaximumTeams, selection.TeamIds.Count);
        var cut = Assert.Single(selection.Skipped);
        Assert.Contains($"a request combines at most {AutoTeams.MaximumTeams} teams", cut, StringComparison.Ordinal);
        Assert.Contains("Not used: ", selection.Describe(id => id), StringComparison.Ordinal);
    }
}
