using Trex.Core.Connections;
using Trex.Core.Skills;

namespace Trex.Tests;

public sealed class TrexCapabilityHubTests
{
    [Fact]
    public void Shared_connection_evidence_rejects_newer_failure_and_future_or_old_checks()
    {
        var now = DateTimeOffset.UtcNow;
        var checks = new Dictionary<string, ConnectionCheck>
        {
            ["tool"] = new() { SkillId = "tool", Agent = "fixture", Configuration = "current", Ok = true, ToolSeen = true, At = now.AddMinutes(-1) },
            ["diagnostic|tool"] = new() { SkillId = "tool", Agent = "diagnostics", Configuration = "current", At = now },
            ["handshake|tool"] = new() { SkillId = "tool", Agent = "handshake", Configuration = "current", Ok = true, At = now.AddMinutes(1) },
        };
        var evidence = ConnectionEvidence.From(checks, "tool", "current", now);
        Assert.False(evidence.AgentVerified);
        Assert.Same(checks["diagnostic|tool"], evidence.Latest);
        Assert.Null(evidence.Handshake);
        Assert.Null(ConnectionEvidence.From(checks, "tool", "changed", now).Latest);
        Assert.Null(ConnectionEvidence.From(checks, "tool", "current", now.AddDays(2)).Latest);
    }

    [Fact]
    public void Graphify_context_uses_current_extracted_neighbors_and_omits_stale_or_external_paths()
    {
        using var box = new Sandbox("graph-source-leads");
        foreach (var file in new[] { "root.cs", "neighbor.cs", "stale.cs" })
            File.WriteAllText(Path.Combine(box.Project, file), "fixture");
        var index = Path.Combine(box.Project, "graph.json");
        File.WriteAllText(index, """
            {"nodes":[
              {"id":"a","label":"SearchRoot","source_file":"root.cs","source_location":"L1"},
              {"id":"b","label":"Related","source_file":"neighbor.cs","source_location":"L1"},
              {"id":"c","label":"SearchRootStale","source_file":"stale.cs","source_location":"L1"},
              {"id":"d","label":"SearchRootExternal","source_file":"../external.cs","source_location":"L1"}
            ],"edges":[{"source":"a","target":"b","confidence":"EXTRACTED"}]}
            """);
        var stamp = DateTime.UtcNow.AddMinutes(1);
        File.SetLastWriteTimeUtc(Path.Combine(box.Project, "stale.cs"), stamp.AddMinutes(1));
        var leads = GraphifyGraph.Read(index).CurrentSourceLeads(box.Project, "SearchRoot", stamp, 6);
        Assert.Equal(new[] { "root.cs", "neighbor.cs" }, leads.Select(item => item.File));
    }

    [Theory]
    [InlineData("Analyze PDF", "pdf-documents")]
    [InlineData("Debug code", "systematic-debugging")]
    public void Outcome_search_finds_existing_owner_or_truthful_external_setup(string query, string expectedId)
    {
        using var box = new Sandbox("capability-outcome"); var core = box.Core();
        var rows = CapabilityHub.Build(core, []);
        var match = Assert.Single(CapabilityHub.Filter(rows, query, "Discover", "All types"), item => item.Id == expectedId);
        Assert.False(match.Installed); Assert.False(match.Enabled); Assert.False(match.Connected); Assert.True(match.NeedsConfiguration);
        Assert.Contains(match, CapabilityHub.Filter(rows, query, "Needs configuration", "All types"));
        Assert.DoesNotContain(match, CapabilityHub.Filter(rows, query, "Installed", "All types"));
        Assert.DoesNotContain(match, CapabilityHub.Filter(rows, query, "Connected", "All types"));
        if (expectedId.StartsWith("recommendation:", StringComparison.Ordinal))
        {
            Assert.Equal(CapabilityKind.Program, match.Kind); Assert.Null(match.Manifest);
            Assert.Equal(CapabilityNextAction.Existing, match.NextAction);
            Assert.Equal(ConnectionActionKind.LearnMore, Assert.Single(match.Connection!.Actions).Kind);
            Assert.StartsWith("https://github.com/", match.Source); Assert.NotEmpty(match.Publisher);
            Assert.Contains("unverified", match.Status); Assert.Contains("External", match.Requirements);
            Assert.Empty(CapabilityHub.Filter([match], query, "Discover", "Skills"));
            Assert.Empty(CapabilityHub.Filter([match], query, "Discover", "Connected tools"));
        }
        Assert.Empty(core.Skills.Installed()); Assert.Empty(core.ConnectionChecks.Snapshot());
    }

    [Fact]
    public async Task Auto_selection_supplies_no_installed_workflow_until_the_model_chooses_it()
    {
        using var box = new Sandbox("capability-proportional"); var core = box.Core();
        foreach (var manifest in core.Skills.Catalog().Skills.Where(item => BundledWorkflows.Payload(item) is not null))
            await core.Skills.InstallAsync(manifest, null, null, default);
        const string request = "Fix a failing C# test";
        // Nothing is supplied from the wording of the request; every enabled workflow is only a candidate the planner may pick per task.
        var chosen = Trex.Core.Orchestration.SkillSelection.Resolve(core.Skills.Installed(), request, null);
        Assert.Empty(chosen);
        var candidates = Trex.Core.Orchestration.SkillSelection.Candidates(core.Skills.Installed(), null, null);
        Assert.Contains(candidates, skill => skill.Id == "tirex-software-workflow");
        Assert.Contains(candidates, skill => skill.Id == "tirex-marketing-workflow");
    }

    [Fact]
    public void Profile_denial_and_old_server_success_cannot_offer_use_or_connection()
    {
        using var box = new Sandbox("capability-policy"); var core = box.Core();
        var folder = Path.Combine(box.Root, "source-reader"); Directory.CreateDirectory(folder);
        File.WriteAllText(Path.Combine(folder, "SKILL.md"), "---\nname: source-reader\ndescription: Read actual source.\n---\nInspect source.");
        var instructions = core.Skills.AddFromFolder(folder);
        core.Settings.Permissions.ReadFiles = false;
        Assert.Equal(CapabilityNextAction.Profile, Assert.Single(CapabilityHub.Build(core, []), item => item.Id == instructions.Id).NextAction);
        var server = core.Skills.AddMcpServer("Old server", "unused-fixture", [], new Dictionary<string, string>());
        core.ConnectionChecks.RecordHandshake(new() { SkillId = server.Id, Agent = "fixture", Ok = true,
            At = DateTimeOffset.UtcNow.AddDays(-3), Configuration = ConnectionTester.Configuration(server, core.Skills.SpecFor(server)) });
        var row = Assert.Single(CapabilityHub.Build(core, []), item => item.Id == server.Id);
        Assert.False(row.Connected);
        Assert.Equal(CapabilityNextAction.Check, row.NextAction);
    }

    [Fact]
    public void Discovery_unifies_catalog_and_installed_instructions_without_installing_or_probing()
    {
        using var box = new Sandbox("capability-discover"); var core = box.Core();
        var folder = Path.Combine(box.Root, "local-debug"); Directory.CreateDirectory(folder);
        File.WriteAllText(Path.Combine(folder, "SKILL.md"), "---\nname: local-debug\ndescription: Debug actual source.\n---\nInspect source first.");
        var installed = core.Skills.AddFromFolder(folder);
        var before = core.Skills.Installed().Count;
        var rows = CapabilityHub.Build(core, [], ["project.csproj"]);
        var local = Assert.Single(rows, item => item.Id == installed.Id);
        Assert.Equal(CapabilityKind.Skill, local.Kind);
        Assert.Equal(CapabilityNextAction.Attach, local.NextAction);
        Assert.Contains("No account", local.Account);
        Assert.False(local.Connected);
        Assert.Contains(rows, item => item.Kind == CapabilityKind.Tool && item.IsConnector);
        Assert.Single(CapabilityHub.Filter(rows, "local-debug", "Installed", "Skills"));
        Assert.Equal(before, core.Skills.Installed().Count);
        Assert.Null(core.ConnectionChecks.GetHandshake(installed.Id));
    }

    [Fact]
    public void Revoked_access_cannot_show_connected_or_use_even_after_successful_handshake()
    {
        using var box = new Sandbox("capability-revoked"); var core = box.Core();
        var skill = core.Skills.AddMcpServer("Local bounded tool", "unused-test-command", [], new Dictionary<string, string>());
        core.Skills.SetPermission(skill.Id, SkillPermission.Mcp, PermissionChoice.Deny);
        var item = Assert.Single(CapabilityHub.Build(core, []), item => item.Id == skill.Id);
        Assert.Equal(CapabilityNextAction.Permissions, item.NextAction);
        Assert.False(item.Connected);
        Assert.True(item.NeedsAttention);
        Assert.Single(CapabilityHub.Filter([item], "", "Needs attention", "Connected tools"));
    }

    [Fact]
    public void Account_configuration_is_not_reported_as_authenticated_or_AI_tested()
    {
        using var box = new Sandbox("capability-account"); var core = box.Core();
        var rows = CapabilityHub.Build(core, []);
        var github = Assert.Single(rows, item => item.Id == "github-mcp");
        Assert.True(github.IsConnector);
        Assert.False(github.Connected);
        Assert.Contains("account", github.Account, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(CapabilityNextAction.Install, github.NextAction);
        Assert.Contains(github, CapabilityHub.Filter(rows, "github", "Discover", "Connectors"));
        Assert.DoesNotContain(github, CapabilityHub.Filter(rows, "github", "Connected", "Connectors"));
        var slack = Assert.Single(CapabilityHub.Build(core, core.Connections.Build(new Dictionary<string, string>())), item => item.Id == "connection:slack");
        Assert.Equal(CapabilityKind.Connector, slack.Kind);
        Assert.False(slack.Installed); Assert.False(slack.Connected);
        Assert.Single(CapabilityHub.Filter([slack], "slack", "Discover", "Connectors"));
    }
}
