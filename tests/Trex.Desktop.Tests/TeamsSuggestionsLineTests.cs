using Trex.Desktop.Pages;
using Xunit;

namespace Trex.Desktop.Tests;

/// <summary>
/// The Teams suggestions block when no project is open. It used to describe the feature and leave a person to work out why nothing was there,
/// which reads as a control that cannot do its job. It now names what is missing first, in the same voice as the Permissions reason line.
/// </summary>
public sealed class TeamsSuggestionsLineTests
{
    [Fact]
    public void The_line_names_what_is_missing_first()
    {
        Assert.StartsWith("Open a project first.", TeamsPage.SuggestionsNeedProject);
    }

    [Fact]
    public void The_line_keeps_the_promise_that_suggestions_change_nothing()
    {
        Assert.Contains("never change your selection", TeamsPage.SuggestionsNeedProject);
    }

    [Fact]
    public void The_line_says_where_the_evidence_comes_from()
    {
        Assert.Contains("read the project's files offline", TeamsPage.SuggestionsNeedProject);
    }
}
