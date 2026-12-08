using Trex.Core.Orchestration;
using Trex.Core.Sessions;
using Trex.Core.Settings;

namespace Trex.Tests;

/// <summary>
/// What a prompt carries and what it leaves out: the earlier-conversation block, the compaction summary and the project-file pack.
/// Each test pins one case where a prompt was unbounded, or lost the information it was there to keep.
/// </summary>
public sealed class PromptContextTests
{
    private static readonly string Emoji = char.ConvertFromUtf32(0x1F600);

    [Fact]
    public void Text_that_fits_is_sent_unchanged() => Assert.Equal("short", PromptClip.HeadAndTail("short", 100));

    [Fact]
    public void A_long_block_keeps_its_start_and_its_end()
    {
        var text = "START " + new string('a', 20_000) + "DROPPED-MIDDLE" + new string('b', 20_000) + " END";
        var clipped = PromptClip.HeadAndTail(text, 4_000);
        Assert.True(clipped.Length <= 4_000, clipped.Length.ToString());
        Assert.StartsWith("START ", clipped);
        Assert.EndsWith(" END", clipped);
        Assert.Contains(PromptClip.Omitted, clipped);
        Assert.DoesNotContain("DROPPED-MIDDLE", clipped);
    }

    [Fact]
    public void A_cut_never_splits_a_surrogate_pair()
    {
        var text = string.Concat(Enumerable.Repeat(Emoji, 3_000));
        foreach (var maximum in new[] { 999, 1_000, 1_001, 2_345 })
        {
            var clipped = PromptClip.HeadAndTail(text, maximum);
            Assert.True(clipped.Length <= maximum, $"{maximum}: {clipped.Length}");
            for (var index = 0; index < clipped.Length; index++)
            {
                if (char.IsHighSurrogate(clipped[index])) Assert.True(index + 1 < clipped.Length && char.IsLowSurrogate(clipped[index + 1]), $"{maximum} at {index}");
                else if (char.IsLowSurrogate(clipped[index])) Assert.True(index > 0 && char.IsHighSurrogate(clipped[index - 1]), $"{maximum} at {index}");
            }
        }
    }

    [Fact]
    public void A_compacted_summary_keeps_the_first_ask_and_the_latest_turn()
    {
        var turns = Enumerable.Range(0, 40).Select(index => new Session { Request = $"ask-{index} " + new string('x', 300), Status = SessionStatus.Complete }).ToList();
        var summary = ContextBreakdown.Summarize(turns, 6_000);
        Assert.True(summary.Length <= 6_000, summary.Length.ToString());
        Assert.Contains("ask-0 ", summary);
        Assert.Contains("ask-39 ", summary);
        Assert.DoesNotContain("ask-20 ", summary);
    }

    [Fact]
    public void A_packed_file_is_measured_by_its_characters_not_its_bytes()
    {
        var root = Directory.CreateTempSubdirectory("trex-pack-").FullName;
        try
        {
            // 40,000 Arabic characters: 80,000 bytes in UTF-8, so a byte count says it does not fit a 60,000 character budget.
            var text = new string('م', 40_000);
            var path = Path.Combine(root, "arabic.txt");
            File.WriteAllText(path, text);
            Assert.True(new FileInfo(path).Length > 60_000, new FileInfo(path).Length.ToString());
            var pack = RequestEngine.FilePack(root, ["arabic.txt"], 60_000);
            Assert.Contains("--- FILE arabic.txt ---", pack);
            Assert.Contains(text, pack);
        }
        finally { Directory.Delete(root, recursive: true); }
    }

    [Fact]
    public void A_pack_stays_within_its_budget_and_has_no_header_without_files()
    {
        var root = Directory.CreateTempSubdirectory("trex-pack-").FullName;
        try
        {
            File.WriteAllText(Path.Combine(root, "big.txt"), new string('z', 50_000));
            File.WriteAllText(Path.Combine(root, "small.txt"), new string('y', 100));
            var pack = RequestEngine.FilePack(root, ["big.txt", "small.txt"], 10_000);
            Assert.True(pack.Length <= 10_000, pack.Length.ToString());
            Assert.DoesNotContain("big.txt", pack);
            Assert.Contains("--- FILE small.txt ---", pack);
            Assert.Equal("", RequestEngine.FilePack(root, [], 10_000));
            Assert.Equal("", RequestEngine.FilePack(root, ["missing.txt"], 10_000));
        }
        finally { Directory.Delete(root, recursive: true); }
    }

    [Fact]
    public void Reading_a_file_stops_at_the_character_limit()
    {
        var root = Directory.CreateTempSubdirectory("trex-read-").FullName;
        try
        {
            var path = Path.Combine(root, "text.txt");
            File.WriteAllText(path, new string('q', 800));
            Assert.Equal(800, RequestEngine.ReadAtMost(path, 800)!.Length);
            Assert.Null(RequestEngine.ReadAtMost(path, 799));
            Assert.Null(RequestEngine.ReadAtMost(path, 0));
        }
        finally { Directory.Delete(root, recursive: true); }
    }

    [Fact]
    public async Task The_leader_prompt_carries_a_bounded_earlier_conversation()
    {
        using var sandbox = new Sandbox("context");
        var prompts = Path.Combine(sandbox.Root, "prompts");
        Environment.SetEnvironmentVariable("FAKE_PROMPT_DIR", prompts);
        sandbox.LeaderPlans("""{"goal_status":"COMPLETE","reason":"Done.","verification":"Checked.","tasks":[]}""");
        var core = sandbox.Core();
        core.Settings.Leader = "codex";
        var profile = core.SettingsStore.LoadProject(sandbox.Project);
        var earlier = "FIRST-ASK " + new string('a', 20_000) + "DROPPED-MIDDLE" + new string('b', 20_000) + " LAST-TURN";
        var engine = core.CreateRequest(sandbox.Project, "continue the earlier work", new ScriptedHost(), core.BuildMembers(profile, agentIds: ["codex"]),
            profile, [], [], previousContext: earlier, mode: ChatMode.Build);
        await engine.RunAsync(CancellationToken.None);
        var files = Directory.GetFiles(prompts, "*-leader.txt");
        Assert.NotEmpty(files);
        var prompt = File.ReadAllText(files.OrderBy(file => file, StringComparer.Ordinal).First());
        Assert.Contains("EARLIER SESSION THIS REQUEST CONTINUES:", prompt);
        Assert.Contains("FIRST-ASK", prompt);
        Assert.Contains("LAST-TURN", prompt);
        Assert.DoesNotContain("DROPPED-MIDDLE", prompt);
    }
}
