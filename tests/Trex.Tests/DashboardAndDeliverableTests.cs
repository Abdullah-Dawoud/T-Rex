using Trex.Core.Agents;
using Trex.Core.Sessions;

namespace Trex.Tests;

public sealed class DashboardAndDeliverableTests
{
    [Fact]
    public void Reported_account_usage_drives_the_ring_from_the_fullest_window()
    {
        var account = new AccountUsage { Reported = true, Plan = "pro", Windows = [new("5 hours", 20, null), new("Weekly", 85, null)] };
        var summary = AgentUsageSummary.Build("codex", account, []);
        Assert.Equal(UsageEvidence.Reported, summary.Evidence);
        Assert.Equal(0.85, summary.UsedFraction);
    }

    [Fact]
    public void Agents_without_account_usage_never_get_an_invented_fraction()
    {
        var runs = new[]
        {
            new RunRecord { AgentId = "opencode", Model = "free-a", Usage = new UsageReport { InputTokens = 10, OutputTokens = 5 } },
            new RunRecord { AgentId = "opencode", Model = "free-b" },
            new RunRecord { AgentId = "other", Model = "x", Usage = new UsageReport { InputTokens = 99, OutputTokens = 99 } },
        };
        var summary = AgentUsageSummary.Build("opencode", AccountUsage.NotReported(), runs);
        Assert.Null(summary.UsedFraction);
        Assert.Equal(UsageEvidence.SessionReported, summary.Evidence);
        Assert.Equal(2, summary.Models.Count);
        Assert.Null(summary.Models.Single(row => row.Model == "free-b").InputTokens);
        Assert.False(summary.Models.Single(row => row.Model == "free-b").Complete);
    }

    [Fact]
    public void No_reports_at_all_is_unavailable()
    {
        var summary = AgentUsageSummary.Build("ollama", null, [new RunRecord { AgentId = "ollama", Model = "m" }]);
        Assert.Equal(UsageEvidence.Unavailable, summary.Evidence);
    }

    [Theory]
    [InlineData("C:/p/run.log", true)]
    [InlineData("C:/p/node_modules/x/index.js", true)]
    [InlineData("C:/p/tmp/out.txt", true)]
    [InlineData("C:/p/report.pdf", false)]
    [InlineData("C:/p/src/app.cs", false)]
    public void Scratch_files_are_not_deliverables(string path, bool noise) => Assert.Equal(noise, ArtifactDelivery.IsNoise(path));

    [Fact]
    public void Project_living_under_a_temp_folder_is_not_treated_as_scratch()
    {
        // A fully qualified path on every OS: "C:/..." is a relative path on Linux and macOS.
        var project = Path.Combine(Path.GetTempPath(), "trex-scratch-check", "proj");
        Assert.False(ArtifactDelivery.IsNoise(Path.Combine(project, "note.txt"), project));
        Assert.True(ArtifactDelivery.IsNoise(Path.Combine(project, "tmp", "out.txt"), project));
    }
}
