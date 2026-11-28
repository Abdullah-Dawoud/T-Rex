using System.Text.Json;
using Trex.Core.Agents;

namespace Trex.Tests;

public class ModelLabelsAndUsageTests
{
    [Theory]
    [InlineData("sonnet", "Sonnet", "Sonnet 4.5 for daily use", "Sonnet 4.5")]
    [InlineData("default", "Sonnet", "Sonnet 4.5 for daily use", "Sonnet 4.5")]
    [InlineData("default", "Default (recommended)", "Use the default model (currently Opus 5.5)", "Default (recommended) · Opus 5.5")]
    [InlineData("claude-sonnet-5-5", "", "", "Claude Sonnet 5.5")]
    [InlineData("claude-opus-4-1-20250805", "Opus", "", "Claude Opus 4.1")]
    [InlineData("claude-3-5-haiku-20241022", "", "", "Claude Haiku 3.5")]
    [InlineData("gpt-5.5", "", "", "GPT-5.5")]
    [InlineData("gpt-5.5-codex", "", "", "GPT-5.5 Codex")]
    [InlineData("gpt-6-astra", "GPT-6-Astra", "", "GPT-6-Astra")]
    [InlineData("o3", "o3", "", "o3")]
    public void Labels_keep_family_and_version_visible(string id, string display, string description, string expected) =>
        Assert.Equal(expected, ModelLabels.Complete(id, display, description));

    [Fact]
    public void Claude_catalog_keeps_the_provider_id_and_shows_the_version()
    {
        using var document = JsonDocument.Parse("""{"models":[{"value":"default","displayName":"Sonnet","description":"Sonnet 4.5 for daily use"}]}""");
        var model = Assert.Single(ClaudeCodeAdapter.ParseModelCatalog(document.RootElement));
        Assert.Equal("default", model.Id); // never replaced by the display label
        Assert.Equal("Sonnet 4.5", model.DisplayName);
    }

    [Fact]
    public void OpenCode_lists_routes_with_spaces_and_brackets_instead_of_hiding_them()
    {
        var models = OpenCodeAdapter.ParseModels("omniroute/aihorde/AlbedoBase XL (SDXL)\nomniroute/aihorde/Anything v5\nopencode/big-pickle\nbad/evil & calc\n-x/flag\n");
        Assert.Contains(models, model => model.Id == "omniroute/aihorde/AlbedoBase XL (SDXL)");
        Assert.Contains(models, model => model.Id == "omniroute/aihorde/Anything v5");
        Assert.Contains(models, model => model.Id == "opencode/big-pickle");
        Assert.DoesNotContain(models, model => model.Id.Contains('&'));
        Assert.DoesNotContain(models, model => model.Id.StartsWith('-'));
        var args = OpenCodeAdapter.BuildArguments(new AgentInvocation { Model = "omniroute/aihorde/AlbedoBase XL (SDXL)", Prompt = "x", WorkingDirectory = "." });
        Assert.Contains("omniroute/aihorde/AlbedoBase XL (SDXL)", args); // one argument, passed through ArgumentList
        Assert.False(ModelName.IsValidRoute("a/b; rm"));
        Assert.False(ModelName.IsValidRoute("a/b\"c"));
    }

    [Fact]
    public void OpenCode_stats_json_counts_new_tokens_not_cache_reads()
    {
        var parsed = LocalUsageReaders.ParseOpenCodeStats("""{"tokens":{"input":100,"output":20,"reasoning":5,"cache":{"read":9999,"write":0}},"cost":0.5}""");
        Assert.Equal((125L, 0.5m), parsed);
        Assert.Null(LocalUsageReaders.ParseOpenCodeStats("not json"));
        Assert.Null(LocalUsageReaders.ParseOpenCodeStats("""{"sessions":1}"""));
    }

    [Fact]
    public void Claude_transcript_tokens_count_each_message_once_within_windows()
    {
        var folder = Path.Combine(Path.GetTempPath(), "trex-claude-usage-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Path.Combine(folder, "project"));
        var now = DateTimeOffset.UtcNow;
        string Line(string id, DateTimeOffset at, int input, int output) =>
            JsonSerializer.Serialize(new { timestamp = at.ToString("O"), message = new { id, usage = new { input_tokens = input, cache_creation_input_tokens = 10, cache_read_input_tokens = 5000, output_tokens = output } } });
        try
        {
            File.WriteAllLines(Path.Combine(folder, "project", "a.jsonl"),
            [
                Line("m1", now.AddHours(-1), 100, 50),
                Line("m1", now.AddHours(-1), 100, 50), // streamed duplicate
                Line("m2", now.AddDays(-2), 1000, 0),
                Line("m3", now.AddDays(-9), 99999, 0), // outside 7 days
                """{"type":"user","message":{"role":"user","content":"hi"}}""",
            ]);
            var windows = LocalUsageReaders.ClaudeTranscriptTokens(folder, now);
            Assert.Equal(160, windows.Single(window => window.Label == "Last 5 hours").Tokens);
            Assert.Equal(160 + 1010, windows.Single(window => window.Label == "Last 7 days").Tokens);
        }
        finally { Directory.Delete(folder, true); }
    }
}
