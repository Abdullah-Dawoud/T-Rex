using Trex.Core.Agents;
using Trex.Core.Orchestration;
using Trex.Core.Runtime;
using Trex.Core.Skills;

namespace Trex.Tests;

public sealed class TrexCavemanDiscoveryTests
{
    [Fact]
    public void General_styles_have_distinct_publishers_pins_aliases_and_actual_modes()
    {
        var catalog = SkillManager.BuiltInCatalog();
        var original = catalog.Skills.Single(skill => skill.Id == "caveman");
        var microsoft = catalog.Skills.Single(skill => skill.Id == "caveman-hve");
        Assert.Equal("JuliusBrussee/caveman", original.Source!.Repository);
        Assert.Equal("microsoft/hve-core", microsoft.Source!.Repository);
        Assert.Equal("854593cab3f35b3c57035c88794b705b4b64e6a0", microsoft.Source.Commit);
        Assert.Empty(SkillManager.ValidateManifest(microsoft, fromCatalog: true));
        Assert.Contains("Productivity", microsoft.Categories);
        foreach (var query in new[] { "caveman", "cave", "general", "response style", "hve", "microsoft", "lite" })
            Assert.True(SkillManager.MatchesSearch(microsoft, query), query);
        Assert.Contains("wenyan", microsoft.Modes);
        Assert.DoesNotContain("wenyan-lite", microsoft.Modes);
        Assert.Contains("wenyan-lite", original.Modes);
        Assert.True(microsoft.ExplicitInvocationOnly);
        Assert.Empty(microsoft.Permissions);
        Assert.Equal(SkillTrust.Curated, microsoft.Trust);
    }

    [Fact]
    public async Task Reviewed_package_installs_offline_and_supply_remains_explicit_and_provider_scoped()
    {
        using var box = new Sandbox("caveman-reviewed");
        var manager = new SkillManager(box.Platform);
        var manifest = manager.Catalog().Skills.Single(skill => skill.Id == "caveman-hve");
        Assert.Empty(manager.Installed()); // Discovery never installs.
        var installed = await manager.InstallAsync(manifest, null, null, default);
        Assert.True(installed.Enabled);
        Assert.Equal(2, installed.FileHashes.Count);
        Assert.Contains("Copyright (c) Microsoft Corporation", File.ReadAllText(Path.Combine(installed.Folder, "LICENSE")));
        Assert.Contains("disable-model-invocation: true", File.ReadAllText(Path.Combine(installed.Folder, "SKILL.md")));
        var ordinary = "Fix a source bug";
        Assert.DoesNotContain(installed.Id, SkillSelection.Suggested([installed], RequestClassifier.Classify(ordinary), ordinary, null, null));
        Assert.Empty(manager.ForRequest(null).Instructions);
        var activation = "/caveman full\nExplain this project.";
        Assert.Contains(installed.Id, SkillSelection.Suggested([installed], RequestClassifier.Classify(activation), activation, null, null));
        var explicitIds = SkillSelection.Resolve([installed], RequestClassifier.Classify(ordinary), ordinary, null, null,
            new Dictionary<string, bool> { [installed.Id] = true });
        var adapter = new CodexAdapter(new ProcessRunner(box.Platform), box.Platform);
        var supplied = manager.ForProvider(manager.ForRequest(null, explicitIds), adapter);
        Assert.Equal(installed.Id, Assert.Single(supplied.Instructions).Id);
        var status = manager.ProviderStatus(installed, adapter, suppliedSkillIds: explicitIds.ToHashSet());
        Assert.True(status.SuppliedToTask);
        Assert.False(status.UsageObserved);
        var captures = Path.Combine(box.Root, "captured-prompts");
        Environment.SetEnvironmentVariable("FAKE_PROMPT_DIR", captures);
        var reply = await adapter.RunAsync(new() { Id = adapter.Id, Name = adapter.Name, Path = Sandbox.FakeAgentPath },
            new() { Prompt = "/caveman full\nExplain the fixture.", WorkingDirectory = box.Project, Skills = supplied.Instructions }, default);
        Assert.True(reply.Success, reply.Reason);
        var prompt = File.ReadAllText(Assert.Single(Directory.GetFiles(captures)));
        Assert.Contains(Path.Combine(installed.Folder, "SKILL.md"), prompt);
        Assert.Contains("/caveman full", prompt);
        manager.SetEnabled(installed.Id, false);
        Assert.Empty(manager.ForRequest(null).Instructions);
        Assert.Single(manager.ForProvider(manager.ForRequest(null, [installed.Id]), adapter).Instructions);
        File.AppendAllText(Path.Combine(installed.Folder, "SKILL.md"), "\nChanged after review");
        Assert.Empty(manager.ForProvider(manager.ForRequest(null, [installed.Id]), adapter).Instructions);
    }

    [Fact]
    public async Task Reviewed_payload_rejects_catalog_source_substitution_before_install()
    {
        using var box = new Sandbox("caveman-source-substitution");
        var manager = new SkillManager(box.Platform);
        var manifest = ReviewedSkillPackages.Catalog()[0];
        manifest.Source!.Repository = "someone/other-source";
        await Assert.ThrowsAsync<SkillException>(() => manager.InstallAsync(manifest, null, null, default));
        Assert.Empty(manager.Installed());
    }

    [Fact]
    public void Alias_search_supports_multiple_terms_and_does_not_match_unrelated_publishers()
    {
        var manifest = new SkillManifest { Name = "General response style", Author = "Microsoft", Aliases = ["caveman", "short answers"] };
        Assert.True(SkillManager.MatchesSearch(manifest, "caveman microsoft"));
        Assert.True(SkillManager.MatchesSearch(manifest, "short ans"));
        Assert.False(SkillManager.MatchesSearch(manifest, "caveman unknown-publisher"));
    }
}
