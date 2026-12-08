using Trex.Core.Orchestration;
using Trex.Core.Teams;

namespace Trex.Tests;

/// <summary>
/// The "always confirmed" list is written once. Three screens state it (Permissions, the team card's permissions line and the team badge), and a list
/// written three times drifts: one screen ends up promising a confirmation no code path performs. These tests read the words the screens ship.
/// </summary>
public sealed class ApprovalPromiseSourceTests
{
    [Fact]
    public void Every_form_of_the_list_comes_from_one_source_and_states_what_is_enforced()
    {
        Assert.Contains(ApprovalPromises.List, ApprovalPromises.Full);
        Assert.Contains("always needs your confirmation", ApprovalPromises.Badge);
        // The shell exception stays in the full sentence: it is the one thing T-Rex does not intercept.
        Assert.Contains("does not intercept that shell", ApprovalPromises.Full);

        var sensitive = JobTeamCatalog.ApprovalText(ApprovalLevel.Sensitive);
        Assert.Contains(ApprovalPromises.List, sensitive);
        // Account changes were never enforced as "always confirmed"; the team card may not say they are.
        Assert.DoesNotContain("changing accounts", sensitive);
    }

    [Fact]
    public void The_screens_take_the_words_from_that_source_instead_of_writing_their_own()
    {
        var pages = Path.Combine(RepositoryRoot(), "src", "Trex.Desktop", "Pages");
        var teams = File.ReadAllText(Path.Combine(pages, "TeamsPage.cs"));
        Assert.Contains("ApprovalPromises.Badge", teams);
        Assert.DoesNotContain("always needs your confirmation", teams);

        var permissions = File.ReadAllText(Path.Combine(pages, "PermissionsView.cs"));
        Assert.Contains("ApprovalPromises.Full", permissions);
        Assert.DoesNotContain("Always confirmed, in every mode", permissions);
    }

    private static string RepositoryRoot()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "Trex.slnx"))) directory = directory.Parent;
        return directory?.FullName ?? throw new InvalidOperationException("Repository root not found.");
    }
}
