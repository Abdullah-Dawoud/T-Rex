using Trex.Core;
using Trex.Core.Connections;
using Trex.Core.Integrations;
using Trex.Core.Platform;
using Trex.Core.Skills;
using Xunit;
using Xunit.Abstractions;

namespace Trex.Tests;

/// <summary>What T-Rex offers suits the computer, says its size first, and is found by what the work needs.</summary>
public sealed class AbilityFinderTests(ITestOutputHelper output)
{
    private const long GB = 1024L * 1024 * 1024;
    private static readonly ComputerProfile Strong = new("Test processor", 16, 32 * GB, [new("NVIDIA GeForce RTX 4070", 12 * GB)], 500 * GB, false);
    private static readonly ComputerProfile Weak = new("Test processor", 4, 4 * GB, [new("Intel UHD Graphics", 0)], 500 * GB, false);

    [Fact]
    public void A_weak_computer_is_told_why_and_offered_the_lighter_tool()
    {
        var comfy = IntegrationCatalog.Get("comfyui")!;
        Assert.Equal(FitLevel.Good, ToolFits.For(comfy, Strong).Level);
        var weak = ToolFits.For(comfy, Weak);
        Assert.Equal(FitLevel.TooHeavy, weak.Level);
        Assert.NotEmpty(weak.Reason);
        Assert.Contains("Lighter:", weak.Line);
        // Without room nothing is started, however strong the computer.
        Assert.Equal(FitLevel.NoSpace, ToolFits.For(comfy, Strong with { FreeDisk = 2 * GB }).Level);
        Assert.Equal(FitLevel.Good, ToolFits.For(IntegrationCatalog.Get("yt-dlp")!, Weak).Level);
    }

    [Fact]
    public void Everything_T_Rex_installs_itself_says_its_size_before()
    {
        Assert.All(IntegrationCatalog.All.Where(entry => entry.Install == IntegrationInstall.Command), entry => Assert.NotNull(ToolFits.For(entry, Strong).Size));
        Assert.All(McpCatalog.Skills().Where(skill => skill.Id != "postgres-mcp"), skill => Assert.NotNull(ToolFits.For(skill, Strong).Size));
        Assert.All(new[] { ToolsCatalog.GraphifyId, ToolsCatalog.ScannerId }, id => Assert.NotNull(ToolFits.ForExtension(id, Strong).Size));
        Assert.All(ProductionTools.Catalog.Where(tool => tool.Portable is not null), tool => Assert.NotNull(ToolFits.For(tool, Strong).Size));
        Assert.All(SkillManager.BuiltInCatalog().Skills.Where(skill => skill.Source is not null), skill => Assert.NotNull(ToolFits.For(skill, Strong).Size));
    }

    [Fact]
    public void An_agent_finds_what_a_need_calls_for_and_never_a_long_list()
    {
        using var sandbox = new Sandbox("abilities");
        var core = new TrexCore(sandbox.Platform);
        foreach (var (need, id) in new[]
        {
            ("transcript of a youtube video", "yt-dlp"), ("speech to text subtitles", "faster-whisper"), ("tables from a scanned pdf", "docling"),
            ("convert word and excel to markdown", "markitdown"), ("read posts on reddit and twitter", "opencli"), ("resize images in a batch", "imagemagick"),
            ("remove signs of AI writing from text", "humanizer"),
        })
        {
            var found = AbilityFinder.Find(core, need, Strong);
            output.WriteLine(need + ": " + string.Join(", ", found.Select(ability => $"{ability.Id} {ability.Score:0.0}")));
            Assert.InRange(found.Count, 1, AbilityFinder.Most);
            Assert.Contains(id, found.Take(4).Select(ability => ability.Id));
            Assert.All(found.Where(ability => ability.State == "not here"), ability => Assert.NotEmpty(ability.Size));
        }
        Assert.Empty(AbilityFinder.Find(core, "the and for", Strong));
        // On a weak computer the heavy reader gives way to the light one.
        var light = AbilityFinder.Find(core, "read text of a pdf document to markdown", Weak).Select(ability => ability.Id).ToList();
        Assert.True(light.IndexOf("markitdown") >= 0 && (light.IndexOf("docling") < 0 || light.IndexOf("markitdown") < light.IndexOf("docling")), string.Join(", ", light));
    }

    [Fact]
    public void The_free_library_is_whole_and_says_the_next_step()
    {
        Assert.True(ToolLibrary.All.Count > 2000);
        Assert.Equal(ToolLibrary.All.Count, ToolLibrary.All.Select(tool => tool.Id).Distinct(StringComparer.OrdinalIgnoreCase).Count());
        Assert.All(ToolLibrary.All, tool =>
        {
            Assert.True(Uri.TryCreate(tool.Url, UriKind.Absolute, out var link) && link.Scheme is "https" or "http", tool.Id);
            Assert.NotEmpty(tool.What);
            Assert.InRange(tool.Rating, 1, 5);
            Assert.All(tool.Sections, id => Assert.True(ToolLibrary.Sections.ContainsKey(id), id));
            Assert.Contains(tool.Url, ToolLibrary.Next(tool));
            // An agent may run this line: one package command, nothing chained to it.
            Assert.Matches(@"^$|^(pip install|npm install( -g)?|winget install --id) @?[\w./+-]+( -e)?$", tool.Install);
        });
    }

    [Fact]
    public void A_need_with_no_tool_of_its_own_is_answered_from_the_free_library()
    {
        using var sandbox = new Sandbox("library");
        var core = new TrexCore(sandbox.Platform);
        foreach (var (need, id) in new[]
        {
            ("remove a pdf password", "qpdf/qpdf"), ("recover a deleted file", "cgsecurity/testdisk"), ("geocode an address", "osm-search/nominatim"),
            ("separate vocals from music", "adefossez/demucs"), ("circuit board pcb design", "kicad"), ("find duplicate files on disk", "qarmin/czkawka"),
        })
        {
            var found = AbilityFinder.Find(core, need, Strong);
            output.WriteLine(need + ": " + string.Join(", ", found.Select(ability => ability.Id)));
            Assert.Contains(id, found.Take(3).Select(ability => ability.Id));
        }
        // Work with several parts is one question, with a short answer for each part.
        var each = AbilityFinder.FindEach(core, "cut a video; text to speech voice\ncompress jpeg images", Strong);
        Assert.Equal(["cut a video", "text to speech voice", "compress jpeg images"], each.Select(part => part.Need));
        Assert.All(each, part => Assert.InRange(part.Found.Count, 1, 3));
        Assert.Empty(AbilityFinder.FindEach(core, " ; ", Strong));
    }

    [Theory]
    [InlineData("compression", "compress"), InlineData("editing", "editor"), InlineData("images", "image"), InlineData("libraries", "library")]
    public void Words_of_one_family_meet(string one, string other) => Assert.Equal(NeedMatcher.Stem(one), NeedMatcher.Stem(other));

    [Fact]
    public void Words_that_only_begin_alike_do_not_meet() => Assert.NotEqual(NeedMatcher.Stem("remove"), NeedMatcher.Stem("remotion"));

    [Fact]
    public void A_skill_is_read_inside_its_own_folder_only()
    {
        using var sandbox = new Sandbox("skill-reader");
        var folder = Path.Combine(sandbox.Root, "skill"); Directory.CreateDirectory(Path.Combine(folder, "references"));
        File.WriteAllText(Path.Combine(folder, "SKILL.md"), "Do the work.");
        File.WriteAllText(Path.Combine(folder, "references", "more.md"), "More.");
        File.WriteAllText(Path.Combine(sandbox.Root, "secret.txt"), "no");
        var read = SkillReader.Read(folder, "");
        Assert.Equal("Do the work.", read.Text);
        Assert.Equal(["references/more.md"], read.Files);
        Assert.Equal("More.", SkillReader.Read(folder, "references/more.md").Text);
        Assert.Throws<UnauthorizedAccessException>(() => SkillReader.Read(folder, "../secret.txt"));
    }

    [Fact]
    public void This_computer_is_described()
    {
        var computer = ComputerProfile.Read(Path.GetTempPath());
        output.WriteLine(computer.Describe());
        Assert.True(computer.Threads > 0 && computer.Memory > 0);
        Assert.Contains("memory", computer.Describe());
    }
}
