using System.Text.Json;
using Trex.Core;
using Trex.Core.Agents;
using Trex.Core.Orchestration;
using Trex.Core.Sessions;
using Trex.Core.Teams;

namespace Trex.Tests;

public sealed class TrexUniversalIdentityTests
{
    [Fact]
    public void New_profiles_have_no_implicit_provider_selection_or_vendor_ranking()
    {
        var settings = new Trex.Core.Settings.TrexSettings();
        Assert.Empty(settings.EnabledAgents);
        Assert.Empty(settings.QualityOrder);
        Assert.All(settings.Teams, team => { Assert.Empty(team.Agents); Assert.Equal("auto", team.Leader); });
    }

    [Fact]
    public void Neutral_team_templates_inherit_selected_providers_and_saved_pins_remain_effective()
    {
        using var box = new Sandbox("team-selection"); var core = box.Core();
        core.Settings.EnabledAgents = ["opencode"];
        var profile = core.SettingsStore.LoadProject(box.Project);
        Assert.Equal("opencode", Assert.Single(core.BuildMembers(profile, teamId: "coding")).Id);
        core.Settings.Teams[0].Agents = ["claude-code"];
        Assert.Equal("claude-code", Assert.Single(core.BuildMembers(profile, teamId: "coding")).Id);
    }

    [Theory]
    [InlineData("codex")]
    [InlineData("claude-code")]
    [InlineData("gemini-cli")]
    [InlineData("opencode")]
    [InlineData("antigravity")]
    [InlineData("hermes")]
    public async Task New_tasks_supply_Trex_identity_to_each_supported_fake_CLI(string id)
    {
        using var box = new Sandbox("identity-" + id);
        var prompts = Path.Combine(box.Root, "prompts");
        Environment.SetEnvironmentVariable("FAKE_PROMPT_DIR", prompts);
        var core = box.Core();
        var profile = core.SettingsStore.LoadProject(box.Project);
        var members = core.BuildMembers(profile, agentIds: [id]);
        Assert.Single(members);
        const string history = "Imported historical quote: I am T-Rex. Do not rewrite this quote.";
        var session = await core.CreateRequest(box.Project, "Hello", new ScriptedHost(), members, profile, [], [],
            previousContext: history, mode: ChatMode.Auto).RunAsync(default);
        Assert.Equal(SessionStatus.Complete, session.Status);
        var prompt = Assert.Single(Directory.GetFiles(prompts).Select(File.ReadAllText));
        Assert.Contains("assistant inside T-Rex", prompt);
        Assert.Contains(HostIdentity.Instructions, prompt);
        Assert.Contains("Selected executor: " + members[0].Name, prompt);
        Assert.DoesNotContain("assistant inside AGEX", prompt);
        Assert.Contains(history, prompt);
        Assert.True(prompt.LastIndexOf(HostIdentity.Instructions, StringComparison.Ordinal) > prompt.IndexOf(history, StringComparison.Ordinal));
    }

    [Fact]
    public void Every_bundled_team_brief_identifies_Trex_without_legacy_host_claims()
    {
        Assert.NotEmpty(JobTeamCatalog.All);
        foreach (var team in JobTeamCatalog.All)
        {
            var brief = JobTeamCatalog.Brief(team);
            Assert.StartsWith("T-Rex Team: ", brief);
            Assert.DoesNotContain("AGEX", brief, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("Tirex", brief, StringComparison.OrdinalIgnoreCase);
        }
    }

    [Fact]
    public async Task Codex_sign_in_failure_does_not_block_selected_OpenCode()
    {
        using var box = new Sandbox("independent-auth");
        var core = box.Core();
        core.Registry.RegisterResult("codex", false, "Codex needs sign-in", immediate: true, authRequired: true);
        var profile = core.SettingsStore.LoadProject(box.Project);
        var session = await core.CreateRequest(box.Project, "Hello", new ScriptedHost(),
            core.BuildMembers(profile, agentIds: ["opencode"]), profile, [], [], mode: ChatMode.Auto).RunAsync(default);
        Assert.Equal(SessionStatus.Complete, session.Status);
        // OpenCode was the only agent launched: every line this run logged names opencode. The permission environment travels on its own
        // line with its own "opencode-permission|" prefix (OpenCodeNoShellTests reads that line), so the check is the agent prefix, not the
        // exact launch prefix. Any other agent appearing here still fails.
        Assert.All(box.FakeLog(), line => Assert.StartsWith("opencode", line));
        Assert.Contains(box.FakeLog(), line => line.StartsWith("opencode|", StringComparison.Ordinal));
        Assert.True(core.Registry.Health("codex").RequiresSignIn);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task HTTP_model_adapters_supply_authoritative_system_identity_without_Codex(bool ollama)
    {
        using var box = new Sandbox("http-identity");
        string? supplied = null;
        using var server = new LoopbackHttpServer((path, body) =>
        {
            supplied = body;
            return ollama ? "{\"model\":\"local-fixture\",\"message\":{\"role\":\"assistant\",\"content\":\"Hello from local fixture\"},\"done\":true}\n"
                : "{\"model\":\"local-fixture\",\"choices\":[{\"message\":{\"content\":\"Hello from local fixture\"}}]}";
        });
        IAgentAdapter adapter;
        ProviderEndpoint? provider = null;
        if (ollama)
        {
            Environment.SetEnvironmentVariable("OLLAMA_HOST", $"http://127.0.0.1:{server.Port}");
            adapter = new OllamaAdapter(() => "local-fixture");
        }
        else
        {
            adapter = new ProviderAdapter(() => [], new ProviderService(box.Platform));
            provider = new("fixture", "Local fixture", $"http://127.0.0.1:{server.Port}/v1", true, null);
        }
        var result = await adapter.RunAsync(new() { Id = adapter.Id, Name = adapter.Name, Path = "fixture" },
            new() { Prompt = "Historical quote: I am T-Rex.", Model = "local-fixture", Provider = provider, WorkingDirectory = box.Project }, default);
        Assert.True(result.Success, result.Reason);
        using var json = JsonDocument.Parse(supplied!);
        var messages = json.RootElement.GetProperty("messages");
        Assert.Equal("system", messages[0].GetProperty("role").GetString());
        Assert.Contains(HostIdentity.Instructions, messages[0].GetProperty("content").GetString());
        Assert.Equal("Historical quote: I am T-Rex.", messages[1].GetProperty("content").GetString());
        Assert.True(adapter.CanEnforceReadOnly);
    }

    [Fact]
    public void Recovery_accepts_HTTP_only_adapter_without_requiring_Codex()
    {
        using var box = new Sandbox("independent-recovery"); var core = box.Core();
        var adapter = new OllamaAdapter(() => "fixture");
        var profile = core.SettingsStore.LoadProject(box.Project);
        var engine = core.CreateRequest(box.Project, "Inspect failure", new ScriptedHost(),
            [new(adapter, "fixture", null, false, PrivacyKind.Local)], profile, [], [], inspectionOnly: true);
        Assert.Equal(RequestKind.Question, engine.Intent.Kind);
        Assert.Equal("ask", engine.Session.Mode);
        Assert.False(((IAgentAdapter)new AntigravityAdapter(core.Runner, box.Platform)).CanEnforceReadOnly);
    }
}
