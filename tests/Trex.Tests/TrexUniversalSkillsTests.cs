using Trex.Core.Agents;
using Trex.Core.Runtime;
using Trex.Core.Skills;

namespace Trex.Tests;

public sealed class TrexUniversalSkillsTests
{
    [Theory]
    [InlineData(PermissionChoice.Deny)]
    [InlineData((PermissionChoice)999)]
    public void Permission_revoked_after_approval_is_not_supplied_to_later_provider(PermissionChoice revoked)
    {
        using var box = new Sandbox("skill-revoked-dispatch");
        var folder = Path.Combine(box.Root, "selected-skill"); Directory.CreateDirectory(folder);
        File.WriteAllText(Path.Combine(folder,"SKILL.md"), "---\nname: selected-skill\ndescription: Inspect source.\n---\nRead source.");
        var manager = new SkillManager(box.Platform); var skill = manager.AddFromFolder(folder);
        var adapter = new CodexAdapter(new ProcessRunner(box.Platform),box.Platform);
        var active = manager.ForRequest(null);
        Assert.Single(active.Instructions);
        manager.SetPermission(skill.Id,SkillPermission.ReadFiles,revoked);
        Assert.Empty(manager.ForProvider(active,adapter).Instructions);

        var server = manager.AddMcpServer("Selected server","unused-fixture",[],new Dictionary<string,string>());
        foreach(var permission in server.Manifest.Permissions) manager.SetPermission(server.Id,permission,PermissionChoice.AlwaysAllow);
        var serverActive = manager.ForRequest(null,[server.Id]); Assert.Single(serverActive.McpServers);
        manager.SetPermission(server.Id,SkillPermission.Mcp,revoked);
        Assert.Empty(manager.ForProvider(serverActive,adapter).McpServers);
    }

    [Fact]
    public void Invalid_permission_key_is_not_a_dispatch_grant_but_explicit_selection_can_override_automatic_disable()
    {
        using var box = new Sandbox("skill-invalid-permission");
        var folder = Path.Combine(box.Root,"selected-skill"); Directory.CreateDirectory(folder);
        File.WriteAllText(Path.Combine(folder,"SKILL.md"),"---\nname: selected-skill\ndescription: Inspect source.\n---\nRead source.");
        var manager = new SkillManager(box.Platform); var skill = manager.AddFromFolder(folder);
        var adapter = new CodexAdapter(new ProcessRunner(box.Platform),box.Platform);
        manager.SetEnabled(skill.Id,false);
        var selected = manager.ForRequest(null,[skill.Id]);
        Assert.Single(manager.ForProvider(selected,adapter).Instructions);
        manager.SetPermission(skill.Id,(SkillPermission)999,PermissionChoice.AlwaysAllow);
        Assert.Empty(manager.ForProvider(selected,adapter).Instructions);
    }

    [Fact]
    public void Community_downloads_require_safe_pinned_checksummed_sources()
    {
        var manifest = new SkillManifest { Id = "bad", Name = "Bad", Kind = SkillKind.Instructions, Trust = SkillTrust.Community,
            Source = new() { Repository = "owner/repo", Commit = "main", BasePath = "../../escape", Files = [new() { Path = "../escape", Sha256 = "bad", Size = -1 }] } };
        var problems = SkillManager.ValidateManifest(manifest);
        Assert.Contains(problems, text => text.Contains("pinned"));
        Assert.Contains(problems, text => text.Contains("Unsafe"));
        Assert.Contains(problems, text => text.Contains("size", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void Agent_skills_block_description_is_read_but_tools_cannot_grant_permissions()
    {
        var parsed = SkillManager.ReadSkillMd("---\nname: safe-debug\ndescription: >\n  Diagnose failures.\n  Keep evidence.\nallowed-tools: Bash(*)\n---\nNever broaden permissions.");
        Assert.Equal("Diagnose failures. Keep evidence.", parsed.Description);
        Assert.Throws<SkillException>(() => SkillManager.ReadSkillMd("---\nname: one\nname: two\ndescription: test\n---\n"));
        Assert.Throws<SkillException>(() => SkillManager.ReadSkillMd("---\nname: safe\ndescription: !!python/object dangerous\n---\n"));
        Assert.Throws<SkillException>(() => SkillManager.ReadSkillMd("prefix\n---\nname: safe\ndescription: Hidden document metadata\n---\n"));
        Assert.Throws<SkillException>(() => SkillManager.ReadSkillMd("---\nname: safe\ndescription: \"unterminated\n---\n"));
    }

    [Fact]
    public async Task Install_once_supplies_same_skill_through_two_real_adapters_with_fake_clis()
    {
        using var box = new Sandbox("universal-skills");
        var folder = Path.Combine(box.Root, "safe-debug");
        Directory.CreateDirectory(folder);
        File.WriteAllText(Path.Combine(folder, "SKILL.md"), "---\nname: safe-debug\ndescription: Diagnose errors from evidence.\nallowed-tools: Bash(*)\n---\nInspect before changing files.");
        var manager = new SkillManager(box.Platform);
        var installed = manager.AddFromFolder(folder);
        manager.AddFromFolder(folder);
        Assert.Single(manager.Installed());
        Assert.DoesNotContain(SkillPermission.RunCommands, installed.PermissionChoices.Keys);
        var runner = new ProcessRunner(box.Platform);
        IAgentAdapter[] adapters = [new CodexAdapter(runner, box.Platform), new ClaudeCodeAdapter(runner, box.Platform)];
        var prompts = Path.Combine(box.Root, "prompts");
        Environment.SetEnvironmentVariable("FAKE_PROMPT_DIR", prompts);
        foreach (var adapter in adapters)
        {
            var active = manager.ForProvider(manager.ForRequest(null), adapter);
            Assert.Single(active.Instructions);
            var view = manager.ProviderStatus(installed, adapter, attachedToTeam: true);
            Assert.True(view.Available);
            Assert.True(view.AttachedToTeam);
            Assert.False(view.UsageObserved);
            var result = await adapter.RunAsync(new() { Id = adapter.Id, Name = adapter.Name, Path = Sandbox.FakeAgentPath },
                new() { Prompt = "T-Rex direct reply. Inspect issue.", WorkingDirectory = box.Project, Skills = active.Instructions }, default);
            Assert.True(result.Success, result.Reason);
        }
        var captured = Directory.GetFiles(prompts).Select(File.ReadAllText).ToArray();
        Assert.Equal(2, captured.Length);
        Assert.All(captured, prompt => Assert.Contains(Path.Combine(installed.Folder, "SKILL.md"), prompt));
    }

    [Fact]
    public void Incompatible_provider_is_explained_and_not_supplied()
    {
        using var box = new Sandbox("skill-incompatible");
        var manager = new SkillManager(box.Platform);
        var skill = new InstalledSkill { Id = "test", Manifest = new() { Id = "test", Name = "Test", SupportedAgents = ["claude"] } };
        var adapter = new CodexAdapter(new ProcessRunner(box.Platform), box.Platform);
        var status = manager.ProviderStatus(skill, adapter);
        Assert.False(status.Available);
        Assert.Contains("restricted", status.Detail);
    }

    [Fact]
    public void Historical_native_mcp_agent_list_does_not_disable_the_existing_gateway_bridge()
    {
        using var box = new Sandbox("skill-mcp-bridge");
        var manager = new SkillManager(box.Platform);
        var manifest = new SkillManifest { Id = "gateway", Name = "Gateway", Kind = SkillKind.Mcp, SupportedAgents = ["codex"], Mcp = new() { Command = "unused-fixture" } };
        var adapter = new ClaudeCodeAdapter(new ProcessRunner(box.Platform), box.Platform);
        Assert.True(SkillManager.ProviderCompatible(manifest, adapter));
        Assert.Equal(SkillReadiness.NotInstalled, manager.State(manifest, null, [adapter.Id]).Readiness);
        manifest.Kind = SkillKind.Instructions;
        Assert.False(SkillManager.ProviderCompatible(manifest, adapter));
        Assert.Equal(SkillReadiness.AgentIncompatible, manager.State(manifest, null, [adapter.Id]).Readiness);
    }

    [Fact]
    public void Tampering_after_startup_is_not_supplied_even_with_prior_approval()
    {
        using var box = new Sandbox("skill-runtime-tamper");
        var folder = Path.Combine(box.Root, "safe-check");
        Directory.CreateDirectory(folder);
        File.WriteAllText(Path.Combine(folder, "SKILL.md"), "---\nname: safe-check\ndescription: Read evidence.\n---\nInspect.");
        var manager = new SkillManager(box.Platform);
        var skill = manager.AddFromFolder(folder);
        Assert.Single(manager.ForRequest(null).Instructions);
        File.AppendAllText(Path.Combine(skill.Folder, "SKILL.md"), "\nChanged after installation.");
        Assert.Empty(manager.ForRequest(null).Instructions);
        var instructions = new List<SkillContext>();
        manager.AddApproved(skill, instructions, []);
        Assert.Empty(instructions);
    }

    [Fact]
    public async Task Update_keeps_verified_previous_package_and_permissions_for_rollback()
    {
        using var box = new Sandbox("skill-rollback");
        var manager = new SkillManager(box.Platform);
        var manifest = manager.Catalog().Skills.Single(skill => skill.Id == "tirex-software-workflow");
        await manager.InstallAsync(manifest, new Dictionary<SkillPermission, PermissionChoice> { [SkillPermission.ReadFiles] = PermissionChoice.Deny }, null, default);
        await manager.InstallAsync(manifest, null, null, default);
        Assert.True(manager.HasRollback(manifest.Id));
        var restored = manager.Rollback(manifest.Id);
        Assert.Equal(PermissionChoice.Deny, restored.PermissionChoices[SkillPermission.ReadFiles]);
        Assert.Null(manager.IntegrityProblem(restored));
        Assert.Single(manager.Installed());
        File.AppendAllText(Path.Combine(box.Platform.Paths.Skills, manifest.Id + ".previous", "SKILL.md"), "tamper");
        Assert.Throws<SkillException>(() => manager.Rollback(manifest.Id));
        Assert.Null(manager.IntegrityProblem(manager.Installed().Single()));
    }

    [Fact]
    public void Catalog_search_includes_repository_and_capability_without_fabricated_popularity()
    {
        var manifest = new SkillManifest { Source = new() { Repository = "trusted/debug-tools" }, Capabilities = ["trace-failures"] };
        Assert.True(SkillManager.MatchesSearch(manifest, "debug-tools"));
        Assert.True(SkillManager.MatchesSearch(manifest, "trace-failures"));
        Assert.False(SkillManager.MatchesSearch(manifest, "unrelated"));
        Assert.Null(manifest.Popularity);
    }
}
