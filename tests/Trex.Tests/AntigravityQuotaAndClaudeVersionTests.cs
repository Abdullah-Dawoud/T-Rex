using Trex.Core.Agents;
using Xunit;

namespace Trex.Tests;

public sealed class AntigravityQuotaAndClaudeVersionTests
{
    [Theory]
    [InlineData("2.1.328", "2.0.14", 1)]
    [InlineData("2.0.14", "2.1.328", -1)]
    [InlineData("2.1.328 (Claude Code)", "2.1.328", 0)]
    [InlineData("2.10.0", "2.9.9", 1)]
    [InlineData(null, "2.0.1", -1)]
    [InlineData(null, null, 0)]
    public void Claude_versions_compare_numerically(string? left, string? right, int expected) =>
        Assert.Equal(expected, Math.Sign(ClaudeCodeAdapter.CompareVersions(left, right)));

    [Fact]
    public void Quota_parses_remaining_fraction_reset_and_plan()
    {
        var usage = AntigravityQuota.Parse("""
            {"userStatus":{"planStatus":{"planInfo":{"planName":"Pro"}},
             "cascadeModelConfigData":{"clientModelConfigs":[
               {"label":"Gemini 3 Pro","quotaInfo":{"remainingFraction":0.25,"resetTime":"2026-11-24T10:00:00Z"}},
               {"label":"No quota model"},
               {"label":"Exhausted","quotaInfo":{"resetTime":"2026-11-24T11:00:00Z"}}]}}}
            """);
        Assert.NotNull(usage);
        Assert.True(usage!.Reported);
        Assert.Equal("Pro", usage.Plan);
        Assert.Equal(UsageOrigin.ProviderQuota, usage.Origin);
        Assert.Equal(2, usage.Windows.Count);
        Assert.Equal(75, usage.Windows[0].UsedPercent, 3);
        Assert.Equal(100, usage.Windows[1].UsedPercent, 3); // reset time without a fraction means nothing left
    }

    [Fact]
    public void Quota_without_model_data_is_reported_as_unavailable_not_guessed()
    {
        var usage = AntigravityQuota.Parse("""{"userStatus":{"cascadeModelConfigData":{"clientModelConfigs":[{"label":"A"}]}}}""");
        Assert.NotNull(usage);
        Assert.False(usage!.Reported);
        Assert.Null(AntigravityQuota.Parse("not json"));
        Assert.Null(AntigravityQuota.Parse("{}"));
    }

    [Fact]
    public void Live_hubs_ignore_dead_processes_and_malformed_files()
    {
        var folder = Path.Combine(Path.GetTempPath(), "trex-hubs-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        try
        {
            File.WriteAllText(Path.Combine(folder, "hub_1.json"), """{"pid":111,"httpPort":5001,"csrfToken":"a","lsVersion":"1.0"}""");
            File.WriteAllText(Path.Combine(folder, "hub_2.json"), """{"pid":222,"httpPort":5002,"csrfToken":"b"}""");
            File.WriteAllText(Path.Combine(folder, "hub_3.json"), "{broken");
            File.WriteAllText(Path.Combine(folder, "hub_4.json"), """{"pid":111,"httpPort":0,"csrfToken":"c"}""");
            var hubs = AntigravityQuota.LiveHubs(folder, pid => pid == 111);
            var hub = Assert.Single(hubs);
            Assert.Equal(5001, hub.HttpPort);
            Assert.Empty(AntigravityQuota.LiveHubs(Path.Combine(folder, "missing")));
        }
        finally { Directory.Delete(folder, true); }
    }
}
