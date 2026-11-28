using Trex.Core.Skills;

namespace Trex.Tests;

public sealed class GuidedSkillSetupTests
{
    [Fact]
    public async Task Pinned_skill_retry_reuses_the_verified_payload_and_still_runs_review()
    {
        using var sandbox = new Sandbox("skill-cache-reuse");
        var payload = "---\nname: fixture\ndescription: An installer test fixture\n---\nFollow the workflow.\n"u8.ToArray();
        using var handler = new SkillPayloadHandler(payload);
        using var http = new HttpClient(handler);
        var downloads = new Trex.Core.Downloads.DownloadManager(sandbox.Home, http);
        var manager = new SkillManager(sandbox.Platform, downloads: http, downloadManager: downloads);
        var checksum = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(payload)).ToLowerInvariant();
        var manifest = new SkillManifest
        {
            Id = "fixture", Name = "Fixture", Version = "1.0.0", Author = "Fixture publisher",
            Source = new() { Repository = "fixtures/pinned-skill", Commit = new string('a', 40),
                Files = [new() { Path = "SKILL.md", Size = payload.Length, Sha256 = checksum }] },
        };
        await Assert.ThrowsAsync<SkillException>(() => manager.InstallAsync(manifest, null, null, default,
            (_, _) => Task.FromResult(false)));
        Assert.Empty(manager.Installed());
        var reviewed = false;
        var installed = await manager.InstallAsync(manifest, null, null, default, (folder, _) =>
        {
            reviewed = File.ReadAllBytes(Path.Combine(folder, "SKILL.md")).SequenceEqual(payload);
            return Task.FromResult(reviewed);
        });
        Assert.True(reviewed);
        Assert.Single(manager.Installed());
        Assert.Equal(1, handler.Requests);
        Assert.Equal(payload, File.ReadAllBytes(Path.Combine(installed.Folder, "SKILL.md")));
    }

    private sealed class SkillPayloadHandler(byte[] payload) : HttpMessageHandler
    {
        public int Requests { get; private set; }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Requests++;
            return Task.FromResult(new HttpResponseMessage(System.Net.HttpStatusCode.OK)
            {
                Content = new ByteArrayContent(payload), RequestMessage = request,
            });
        }
    }
    [Fact]
    public void MCP_configuration_and_local_diagnostics_do_not_require_a_selected_AI_worker()
    {
        using var sandbox = new Sandbox("neutral-mcp-setup");
        var manager = new SkillManager(sandbox.Platform);
        var installed = manager.AddMcpServer("Local MCP fixture", "must-not-start", [], new Dictionary<string, string>());
        Assert.NotEqual(SkillReadiness.AgentIncompatible, manager.State(installed.Manifest, installed, []).Readiness);
        var core = sandbox.Core(); core.Settings.EnabledAgents = [];
        var row = Assert.Single(Trex.Core.Connections.CapabilityHub.Build(core, core.Connections.Build(new Dictionary<string, string>())), item => item.Id == installed.Id);
        Assert.Equal(Trex.Core.Connections.CapabilityNextAction.Check, row.NextAction);
        Assert.False(row.Connected);
    }

    [Fact]
    public void Universal_skill_without_selected_workers_gives_provider_neutral_setup_action()
    {
        using var sandbox = new Sandbox("neutral-skill-setup");
        var manager = new SkillManager(sandbox.Platform);
        var manifest = manager.Catalog().Skills.Single(skill => skill.Id == "tirex-data-workflow");
        Assert.Empty(manifest.SupportedAgents);
        var state = manager.State(manifest, null, []);
        Assert.Equal(SkillReadiness.AgentIncompatible, state.Readiness);
        Assert.Contains("AI Team", state.Detail);
        Assert.DoesNotContain("restricted to", state.Detail);
    }

    [Fact]
    public async Task Attachment_save_failure_retains_install_and_retry_does_not_duplicate_it()
    {
        using var sandbox = new Sandbox("workflow-save");
        var manager = new SkillManager(sandbox.Platform);
        var settings = new Trex.Core.Settings.TrexSettings();
        settings.EnabledAgents.Add("codex"); // Select a compatible fixture worker; new profiles do not preselect a provider.
        var setup = new SkillSetupService(manager, settings, () => throw new IOException("simulated disk failure"));
        await Assert.ThrowsAsync<IOException>(() => setup.ApplyAsync("tirex-data-workflow", "data-analyst", true, true, null, default));
        Assert.Single(manager.Installed());
        Assert.False(settings.TeamSkills.ContainsKey("data-analyst"));
        var retry = new SkillSetupService(manager, settings, () => { });
        Assert.True((await retry.ApplyAsync("tirex-data-workflow", "data-analyst", true, true, null, default)).Attached);
        Assert.Single(manager.Installed());
    }

    [Fact]
    public async Task Forged_bundle_source_is_rejected_without_registering_or_downloading()
    {
        using var sandbox = new Sandbox("workflow-forged");
        var manager = new SkillManager(sandbox.Platform);
        var manifest = manager.Catalog().Skills.Single(skill => skill.Id == "tirex-private-workflow");
        manifest.Source!.Files[0].Sha256 = new string('a', 64);
        await Assert.ThrowsAsync<SkillException>(() => manager.InstallAsync(manifest, null, null, default));
        Assert.Empty(manager.Installed());
    }

    [Fact]
    public async Task Setup_reuses_install_preserves_denial_and_does_not_attach_until_repaired()
    {
        using var sandbox = new Sandbox("workflow-setup");
        var manager = new SkillManager(sandbox.Platform);
        var settings = new Trex.Core.Settings.TrexSettings();
        settings.EnabledAgents.Add("codex");
        var manifest = manager.Catalog().Skills.Single(s => s.Id == "tirex-software-workflow");
        var installed = await manager.InstallAsync(manifest, new Dictionary<SkillPermission, PermissionChoice> { [SkillPermission.ReadFiles] = PermissionChoice.Deny }, null, default);
        var setup = new SkillSetupService(manager, settings, () => { });
        var denied = await setup.ApplyAsync(manifest.Id, "software-builder", true, true, null, default);
        Assert.False(denied.Attached);
        Assert.Equal(PermissionChoice.Deny, manager.Installed().Single().PermissionChoices[SkillPermission.ReadFiles]);
        manager.SetPermission(manifest.Id, SkillPermission.ReadFiles, PermissionChoice.AskEachTime);
        var repaired = await setup.ApplyAsync(manifest.Id, "software-builder", true, true, null, default);
        Assert.True(repaired.Attached);
        Assert.False(repaired.PermittedWithoutApproval);
        Assert.Equal(installed.InstalledAt, manager.Installed().Single().InstalledAt);
        Assert.Single(settings.TeamSkills["software-builder"]);
        await setup.ApplyAsync(manifest.Id, "software-builder", true, true, null, default);
        Assert.Single(settings.TeamSkills["software-builder"]);
    }

    [Fact]
    public async Task Bundled_workflow_installs_offline_and_retains_verifiable_substantive_content()
    {
        using var sandbox = new Sandbox("workflow");
        var manager = new SkillManager(sandbox.Platform);
        var manifest = Assert.Single(manager.Catalog().Skills, s => s.Id == "tirex-software-workflow");
        var installed = await manager.InstallAsync(manifest, null, null, CancellationToken.None);
        var content = File.ReadAllText(Path.Combine(installed.Folder, "SKILL.md"));
        Assert.Contains("Quality gates", content);
        Assert.Contains("Handoff", content);
        Assert.True(content.Length > 1500);
        Assert.All(installed.PermissionChoices.Values, choice => Assert.Equal(PermissionChoice.AskEachTime, choice));
        Assert.Empty(manager.ValidateInstalled());
        File.AppendAllText(Path.Combine(installed.Folder, "SKILL.md"), "tampered");
        Assert.Contains(installed.Id, manager.ValidateInstalled());
    }

    [Fact]
    public async Task Cancelled_install_leaves_no_registry_or_files_and_retry_preserves_explicit_denial()
    {
        using var sandbox = new Sandbox("workflow-cancel");
        var manager = new SkillManager(sandbox.Platform);
        var manifest = Assert.Single(manager.Catalog().Skills, s => s.Id == "tirex-research-workflow");
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => manager.InstallAsync(manifest, null, null, new CancellationToken(true)));
        Assert.Empty(manager.Installed());
        var choices = manifest.Permissions.ToDictionary(p => p, _ => PermissionChoice.Deny);
        var installed = await manager.InstallAsync(manifest, choices, null, CancellationToken.None);
        Assert.All(installed.PermissionChoices.Values, c => Assert.Equal(PermissionChoice.Deny, c));
        Assert.Empty(manager.ForRequest(null).Instructions);
    }
}
