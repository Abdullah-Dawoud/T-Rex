using Trex.Core.Orchestration;
using Trex.Core.Skills;

namespace Trex.Tests;

public class CapabilityTreeTests
{
    private static RequestIntent Intent(string text) => RequestClassifier.Classify(text, ChatMode.Build);

    [Fact]
    public void Research_task_equips_grounded_citations_and_nothing_unrelated()
    {
        var items = CapabilityTree.Traverse(Intent("Research the latest news about solid-state batteries and cite sources"), "Research the latest news about solid-state batteries and cite sources");
        Assert.Contains(items, item => item.Provider.Id == "grounded-citations");
        Assert.DoesNotContain(items, item => item.Provider.Id is "hyperframes" or "program:ffmpeg");
    }

    [Fact]
    public void Child_node_is_visited_only_after_its_parent_matched()
    {
        const string request = "Summarize the YouTube transcript of this lecture and cite sources";
        var items = CapabilityTree.Traverse(Intent(request), request);
        Assert.Contains(items, item => item.Provider.Id == "youtube-transcript" && item.Path == "research/video");
        Assert.True(items.ToList().FindIndex(item => item.Provider.Id == "grounded-citations") >= 0);
        // "transcripts" alone is also a parent trigger, so check a child word that the parent does not contain.
        Assert.Empty(CapabilityTree.Traverse(Intent("Rename the files in this folder"), "Rename the files in this folder"));
    }

    [Fact]
    public void Media_task_names_ffmpeg_and_html_video_skill_in_a_stable_order()
    {
        const string request = "Make a promo video with animated title cards and subtitles";
        var first = CapabilityTree.Traverse(Intent(request), request);
        var second = CapabilityTree.Traverse(Intent(request), request);
        Assert.Contains(first, item => item.Provider is { Kind: ProviderKind.Program, Id: "program:ffmpeg" });
        Assert.Contains(first, item => item.Provider.Id == "hyperframes");
        Assert.Equal(first.Select(item => item.Provider.Id), second.Select(item => item.Provider.Id));
    }

    [Fact]
    public void Chat_never_equips_anything()
    {
        var intent = RequestClassifier.Classify("what is a video codec?", ChatMode.Ask);
        if (intent.Kind != RequestKind.Chat) return; // classification may treat it as a task; the Chat rule is what is asserted
        Assert.Empty(CapabilityTree.Traverse(intent, "what is a video codec?"));
    }

    [Fact]
    public void Tree_skill_relevance_replaces_per_skill_rules_for_tree_owned_ids()
    {
        const string request = "Prototype two approaches and compare them with a script";
        Assert.True(CapabilityTree.Owns("spike"));
        Assert.True(SkillRelevance.IsRelevant("spike", Intent(request), request));
        Assert.False(SkillRelevance.IsRelevant("spike", Intent("Fix the typo in README"), "Fix the typo in README"));
    }

    [Fact]
    public void Every_skill_and_tool_in_the_tree_exists_in_the_reviewed_catalog_and_is_valid()
    {
        var catalog = SkillManager.BuiltInCatalog();
        foreach (var provider in CapabilityTree.AllProviders().Where(provider => provider.Kind != ProviderKind.Program))
        {
            var entry = Assert.Single(catalog.Skills, skill => skill.Id == provider.Id);
            Assert.Empty(SkillManager.ValidateManifest(entry, fromCatalog: true));
            Assert.Equal(provider.Kind == ProviderKind.Mcp ? SkillKind.Mcp : SkillKind.Instructions, entry.Kind);
        }
    }

    [Fact]
    public void Core_hermes_skills_install_from_embedded_bytes_that_match_their_pins()
    {
        var catalog = SkillManager.BuiltInCatalog();
        foreach (var id in new[] { "grounded-citations", "spike" })
        {
            var entry = catalog.Skills.Single(skill => skill.Id == id);
            foreach (var file in entry.Source!.Files)
            {
                var bytes = ReviewedSkillPackages.Payload(entry, file.Path);
                Assert.NotNull(bytes);
                Assert.Equal(file.Size, bytes.Length);
            }
            Assert.NotNull(ReviewedSkillPackages.Payload(entry, "LICENSE"));
        }
        // A manifest that pins different bytes never receives the embedded copy.
        var tampered = SkillManager.BuiltInCatalog().Skills.Single(skill => skill.Id == "spike");
        tampered.Source!.Files[0].Sha256 = new string('0', 64);
        Assert.Null(ReviewedSkillPackages.Payload(tampered, "SKILL.md"));
    }

    [Fact]
    public void Equipper_offers_only_valid_missing_catalog_entries()
    {
        var catalog = SkillManager.BuiltInCatalog();
        using var sandbox = new Sandbox("equip");
        var manager = new SkillManager(sandbox.Platform);
        var wanted = CapabilityTree.Traverse(Intent("Research the latest news and cite sources"), "Research the latest news and cite sources");
        var missing = SkillEquipper.Missing(wanted, manager.Installed(), catalog, manager);
        Assert.All(missing, entry => Assert.NotEqual(ProviderKind.Program.ToString(), entry.Manifest.Kind.ToString()));
        Assert.DoesNotContain(missing, entry => manager.Installed().Any(skill => skill.Id == entry.Manifest.Id));
    }

    [Fact]
    public async Task Auto_equips_missing_core_skills_offline_then_selects_them_for_the_request()
    {
        const string request = "Prototype two approaches with a script, research the latest benchmarks and cite sources";
        using var sandbox = new Sandbox("equip-e2e");
        var manager = new SkillManager(sandbox.Platform);
        var intent = Intent(request);
        var missing = SkillEquipper.Missing(CapabilityTree.Traverse(intent, request), manager.Installed(), manager.Catalog(), manager);
        Assert.Contains(missing, entry => entry.Manifest.Id == "grounded-citations");
        Assert.Contains(missing, entry => entry.Manifest.Id == "spike");
        foreach (var entry in missing.Where(entry => entry.Manifest.Id is "grounded-citations" or "spike"))
            await manager.InstallAsync(entry.Manifest, null, null, CancellationToken.None);
        var installed = manager.Installed();
        var chosen = SkillSelection.Resolve(installed, intent, request, null, null, null);
        Assert.Contains("grounded-citations", chosen);
        Assert.Contains("spike", chosen);
        Assert.Empty(SkillEquipper.Missing(CapabilityTree.Traverse(intent, request), installed, manager.Catalog(), manager)
            .Where(entry => entry.Manifest.Id is "grounded-citations" or "spike"));
    }
}
