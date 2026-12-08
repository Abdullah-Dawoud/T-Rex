using Xunit;

namespace Trex.Desktop.Tests;

/// <summary>
/// Finding 11: the AI Team page had two blue primary buttons, under two names, going to the same page.
/// </summary>
public sealed class OneTeamButtonTests
{
    [Fact]
    public void The_ai_team_page_offers_one_way_to_choose_a_team()
    {
        var repository = new DirectoryInfo(AppContext.BaseDirectory);
        while (repository is not null && !File.Exists(Path.Combine(repository.FullName, "Trex.slnx"))) repository = repository.Parent;
        Assert.NotNull(repository);
        var page = File.ReadAllText(Path.Combine(repository.FullName, "src", "Trex.Desktop", "Pages", "AgentsPage.cs"));
        Assert.Contains("Kit.Button(\"Open the Teams page\"", page);
        Assert.DoesNotContain("Professional teams", page);
        Assert.DoesNotContain("Choose team and check setup", page);
        Assert.Single(page.Split("Navigate(\"teams\")").Skip(1));
    }
}
