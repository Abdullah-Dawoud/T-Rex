using Trex.Core.Agents;
using Trex.Core.Connections;
using Trex.Core.Skills;
using Trex.Core.Teams;

namespace Trex.Tests;

public sealed class TrexCapabilityProjectionTests
{
    [Fact]
    public void Instruction_compatibility_matches_dispatch_but_MCP_gateway_remains_universal()
    {
        using var box = new Sandbox("capability-instructions");
        var adapter = box.Core().Registry.Get("agex-models")!;
        Assert.False(AgentToolSupport.CanReceive(adapter, new SkillManifest { Kind = SkillKind.Instructions }));
        Assert.True(AgentToolSupport.CanReceive(new OllamaAdapter(() => "fixture"), new SkillManifest { Kind = SkillKind.Instructions }));
        Assert.True(AgentToolSupport.CanReceive(adapter, new SkillManifest { Kind = SkillKind.Mcp, SupportedAgents = ["codex"] }));
    }

    [Fact]
    public async Task Revoked_permission_cannot_retain_connected_projection_or_run_a_test()
    {
        using var box = new Sandbox("capability-revocation");
        var core = box.Core();
        var skill = core.Skills.AddMcpServer("Projection fixture", Sandbox.FakeAgentPath, ["mcp-server"], new Dictionary<string, string>());
        foreach (var permission in skill.Manifest.Permissions) core.Skills.SetPermission(skill.Id, permission, PermissionChoice.AlwaysAllow);
        skill = core.Skills.Installed().Single(item => item.Id == skill.Id);
        core.ConnectionChecks.Record(new() { SkillId = skill.Id, Agent = "codex", Ok = true, ToolSeen = true,
            Configuration = ConnectionTester.Configuration(skill, core.Skills.SpecFor(skill)), Message = "Fixture evidence" });
        Assert.Equal(ConnectionState.Connected, core.Connections.Build(new Dictionary<string, string>()).Single(item => item.SkillId == skill.Id).State);
        core.Skills.SetPermission(skill.Id, SkillPermission.Mcp, PermissionChoice.Deny);
        var item = core.Connections.Build(new Dictionary<string, string>()).Single(item => item.SkillId == skill.Id);
        Assert.NotEqual(ConnectionState.Connected, item.State);
        Assert.Contains("permission", item.Detail, StringComparison.OrdinalIgnoreCase);
        var check = await core.ConnectionTester.TestAsync(skill.Id, "codex", CancellationToken.None);
        Assert.False(check.Ok);
        Assert.Contains("Permission", check.Message);
        Assert.Empty(box.FakeLog());
    }

    [Fact]
    public async Task Team_projection_accepts_gateway_compatibility_instead_of_historical_native_agent_list()
    {
        using var box = new Sandbox("team-gateway-projection");
        var core = box.Core();
        core.Settings.EnabledAgents = ["gemini-cli"];
        await core.Registry.CheckHealthAsync("gemini-cli", CancellationToken.None);
        var skill = core.Skills.AddMcpServer("Team gateway fixture", Sandbox.FakeAgentPath, ["mcp-server"], new Dictionary<string, string>());
        skill.Manifest.SupportedAgents = ["codex"];
        skill.PermissionChoices = skill.Manifest.Permissions.ToDictionary(permission => permission, _ => PermissionChoice.AlwaysAllow);
        typeof(SkillManager).GetMethod("Upsert", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!.Invoke(core.Skills, [skill]);
        var team = new JobTeam { Id = "fixture-team", Name = "Fixture", Summary = "Fixture",
            Requirements = [new(RequirementKind.Skill, skill.Id, skill.Manifest.Name, RequirementLevel.Required, "Fixture")] };
        core.Settings.TeamSkills[team.Id] = [skill.Id];
        core.Settings.Permissions.Network = true; core.Settings.Permissions.McpTools = true; core.Settings.Permissions.RunCommands = true;
        core.ConnectionChecks.Record(new() { SkillId = skill.Id, Agent = "gemini-cli", Ok = true, ToolSeen = true,
            Configuration = ConnectionTester.Configuration(skill, core.Skills.SpecFor(skill)) });
        Assert.Equal(RequirementState.Ready, Assert.Single(core.Teams.Check(team)).State);
    }

    [Fact]
    public void Connection_evidence_fingerprint_changes_when_account_or_environment_changes_without_exposing_secrets()
    {
        var skill = new InstalledSkill { Manifest = new() { Version = "1" } };
        var original = new McpServerSpec("fixture", "tool", ["--mode", "read"], new Dictionary<string, string> { ["TOKEN"] = "secret-original" });
        var changed = original with { SecretEnvironment = new Dictionary<string, string> { ["TOKEN"] = "secret-replaced" } };
        var first = ConnectionTester.Configuration(skill, original);
        Assert.NotEqual(first, ConnectionTester.Configuration(skill, changed));
        Assert.DoesNotContain("secret-original", first);
        Assert.DoesNotContain("secret-replaced", ConnectionTester.Configuration(skill, changed));
        Assert.NotEqual(first, ConnectionTester.Configuration(skill, original with { BearerEnvironmentVariable = "TOKEN" }));
    }
}
