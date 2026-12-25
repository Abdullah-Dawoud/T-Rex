using System.Text.Json;
using Trex.Core.Agents;
using Trex.Core.Runtime;
using Trex.Core.Settings;

namespace Trex.Tests;

public sealed class TrexModelDiscoveryTests
{
    [Fact]
    public void OpenCode_legacy_configuration_warning_returns_safe_guidance()
    {
        const string log = """
            level=WARN message="configuration normalization diagnostic" source="private-local-path" path=$.provider.example.models.model.reasoning kind=unsupported action="omitted unsupported legacy setting"
            """;
        var message = OpenCodeAdapter.CatalogCompatibilityDiagnostic(log);
        Assert.Contains("unsupported legacy provider settings", message);
        Assert.DoesNotContain("private-local-path", message);
        Assert.Equal("", OpenCodeAdapter.CatalogCompatibilityDiagnostic("provider could not be reached"));
    }

    [Fact]
    public async Task OpenCode_uses_native_API_when_text_catalog_is_empty()
    {
        using var sandbox = new Sandbox("opencode-v2-api-catalog");
        sandbox.Mode("opencode", "catalog-api-only");
        var discovery = await sandbox.Core().Models.RefreshAsync("opencode", true, CancellationToken.None, projectPath: sandbox.Project);
        Assert.Equal(ModelDiscoveryStatus.Ok, discovery.Status);
        Assert.Equal("opencode api model.list", discovery.Source);
        Assert.Equal("openrouter/listed", Assert.Single(discovery.Models).Id);
    }

    [Fact]
    public async Task OpenCode_v2_rechecks_an_empty_cold_start_catalog_once()
    {
        using var sandbox = new Sandbox("opencode-v2-cold-catalog");
        var core = sandbox.Core();
        sandbox.Mode("opencode", "catalog-cold");
        var discovery = await core.Models.RefreshAsync("opencode", true, CancellationToken.None, projectPath: sandbox.Project);
        Assert.Equal(ModelDiscoveryStatus.Ok, discovery.Status);
        Assert.Equal(2, discovery.Models.Count);
    }

    [Fact]
    public async Task OpenCode_v2_reuses_its_native_listing_and_enriches_matching_models()
    {
        using var sandbox = new Sandbox("opencode-v2-catalog");
        var core = sandbox.Core();
        sandbox.Mode("opencode", "catalog");
        var discovery = await core.Models.RefreshAsync("opencode", true, CancellationToken.None, projectPath: sandbox.Project);
        Assert.Equal(ModelDiscoveryStatus.Ok, discovery.Status);
        Assert.Equal(["connected/plugin-model", "openrouter/listed"], discovery.Models.Select(model => model.Id).Order().ToArray());
        Assert.Equal(["fast"], discovery.Models.Single(model => model.Id == "openrouter/listed").Efforts);
        Assert.Equal("opencode models", discovery.Source);

        sandbox.Mode("opencode", "catalog-empty");
        var empty = await core.Models.RefreshAsync("opencode", true, CancellationToken.None, projectPath: sandbox.Project);
        Assert.Equal(ModelDiscoveryStatus.Empty, empty.Status);
        Assert.True(empty.IsLastKnown);
        Assert.Equal(discovery.Models.Select(model => model.Id), empty.Models.Select(model => model.Id));

        sandbox.Mode("opencode", "catalog-invalid");
        var invalid = await core.Models.RefreshAsync("opencode", true, CancellationToken.None, projectPath: sandbox.Project);
        Assert.Equal(ModelDiscoveryStatus.Failed, invalid.Status);
        Assert.True(invalid.IsLastKnown);

        sandbox.Mode("opencode", "catalog-offline");
        var offline = await core.Models.RefreshAsync("opencode", true, CancellationToken.None, projectPath: sandbox.Project);
        Assert.Equal(ModelDiscoveryStatus.Offline, offline.Status);
        Assert.True(offline.IsLastKnown);
    }

    [Fact]
    public void OpenCode_global_and_project_catalog_errors_are_isolated()
    {
        using var sandbox = new Sandbox("opencode-catalog-scopes");
        var core = sandbox.Core();
        File.WriteAllText(Path.Combine(sandbox.Project, "opencode.json"), "{}"); // only a project with settings of its own has a list of its own
        var global = ModelDiscovery.From([new() { Id = "openrouter/global" }], "Fixture", "");
        Trex.Core.Json.WriteFile(Path.Combine(sandbox.Platform.Paths.CacheRoot, "models", "opencode.json"), global);
        Assert.Null(core.Models.Cached("opencode", "", sandbox.Project));
        core.Models.RecordFailure("opencode", "Project catalog did not respond.", "", sandbox.Project);
        Assert.Equal(ModelDiscoveryStatus.Failed, core.Models.Cached("opencode", "", sandbox.Project)!.Status);
        Assert.Equal("openrouter/global", Assert.Single(core.Models.Cached("opencode", "")!.Models).Id);
    }

    [Fact]
    public void OpenCode_uses_the_installed_major_versions_refresh_and_variant_arguments()
    {
        Assert.Equal(["models", "--refresh"], OpenCodeAdapter.DiscoveryArguments(v2: false, refresh: true));
        Assert.Equal(["models"], OpenCodeAdapter.DiscoveryArguments(v2: true, refresh: true));
        var catalog = OpenCodeAdapter.ParseCatalog("""
            {"data":[{"id":"fixture","providerID":"openrouter","name":"Fixture",
                      "variants":[{"id":"high"},{"id":"low"}],"limit":{"context":120000,"output":8000}}]}
            """);
        var model = Assert.Single(catalog);
        Assert.Equal("openrouter/fixture", model.Id);
        Assert.Equal(120000, model.ContextWindow);
        Assert.Equal(8000, model.MaxOutputTokens);
        Assert.Equal(["high", "low"], model.Efforts);
        var invocation = new AgentInvocation { Model = model.Id, Effort = "high", Prompt = "fixture", WorkingDirectory = Path.GetTempPath() };
        Assert.Contains("openrouter/fixture#high", OpenCodeAdapter.BuildArguments(invocation, v2: true));
        Assert.DoesNotContain("--variant", OpenCodeAdapter.BuildArguments(invocation, v2: true));
        // OpenCode 2 reuses a running background service that ignores this run's environment (T-Rex control entry, permission rules).
        // A private server is used only for OpenCode's own route with the T-Rex control entry; a user's own provider keeps the shared service.
        var control = new McpServerSpec("trex_control", "x", [], new Dictionary<string, string>()) { ConfigFile = "control.json" };
        Assert.Contains("--standalone", OpenCodeAdapter.BuildArguments(new AgentInvocation { Model = "opencode/free", Prompt = "x", WorkingDirectory = ".", McpServers = [control] }, v2: true));
        Assert.DoesNotContain("--standalone", OpenCodeAdapter.BuildArguments(new AgentInvocation { Model = "opencode/free", Prompt = "x", WorkingDirectory = ".", McpServers = [control] }));
        Assert.DoesNotContain("--standalone", OpenCodeAdapter.BuildArguments(new AgentInvocation { Model = "openrouter/x", Prompt = "x", WorkingDirectory = ".", McpServers = [control] }, v2: true));
        Assert.DoesNotContain("--standalone", OpenCodeAdapter.BuildArguments(invocation, v2: true));
        Assert.Contains("--variant", OpenCodeAdapter.BuildArguments(invocation));
        Assert.Throws<JsonException>(() => OpenCodeAdapter.ParseCatalog("""{"error":"service unavailable"}"""));
        Assert.Empty(OpenCodeAdapter.ParseCatalog("""{"data":[]}"""));
    }

    [Fact]
    public void Antigravity_offers_only_matching_levels_from_the_native_catalog()
    {
        var models = AntigravityAdapter.ParseModels("""
            example-flash        Example  Flash
            example-flash-low    Example  Flash (Low)
            example-flash-xhigh  Example  Flash
            provider-thinking    Provider Model (Thinking)
            another-high         Another Model
            """);
        var flash = models.First();
        Assert.Equal(["low", "xhigh"], flash.Efforts);
        Assert.Equal("Example  Flash", models[1].DisplayName);
        Assert.Equal("Example  Flash (Low)", models[1].ProviderDisplayName);
        Assert.Equal("example-flash", models[1].ReasoningFamilyId);
        Assert.Equal("example-flash", flash.ReasoningFamilyId);
        Assert.Equal("low", models[1].DefaultEffort);
        Assert.True(models[1].Reasoning);
        Assert.True(models[3].Reasoning);
        Assert.Empty(models[3].Efforts);
        Assert.Equal(["low", "xhigh"], AntigravityAdapter.AnnotateVariants(models)[1].Efforts);
        Assert.Empty(models.Last().Efforts);
        Assert.Null(models.Last().ReasoningFamilyId);
        using var box = new Sandbox("agy-effort");
        var adapter = new AntigravityAdapter(new ProcessRunner(box.Platform), box.Platform);
        var selection = ModelSelection.Configure(adapter, flash.Id, "xhigh", models);
        Assert.Empty(selection.Problem);
        var args = AntigravityAdapter.BuildArguments(new()
        {
            Model = selection.Model, Effort = selection.Effort, Prompt = "fixture", WorkingDirectory = box.Project,
        }, "fixture.log");
        Assert.Equal("example-flash-xhigh", args[args.IndexOf("--model") + 1]);
        Assert.DoesNotContain("--effort", args);
        Assert.NotEmpty(ModelSelection.Configure(adapter, flash.Id, "max", models).Problem);
        Assert.NotEmpty(ModelSelection.InvocationProblem(adapter, flash.Id, "xhigh"));
    }

    [Fact]
    public void Legacy_antigravity_cache_resolves_the_saved_house_configuration()
    {
        using var box = new Sandbox("agy-legacy-cache");
        var core = box.Core();
        var cached = ModelDiscovery.From([
            new() { Id = "gemini-3.8-flash-low", DisplayName = "Gemini 3.8 Flash (Low)" },
            new() { Id = "gemini-3.8-flash-high", DisplayName = "Gemini 3.8 Flash (High)" },
        ], "agy models", "");
        Trex.Core.Json.WriteFile(Path.Combine(box.Platform.Paths.CacheRoot, "models", "antigravity.json"), cached);
        var discovery = core.Models.Cached("antigravity", "");
        Assert.True(core.Models.IsStale("antigravity", ""));
        Assert.True(discovery!.IsCached);
        var configured = ModelSelection.Configure(core.Registry.Get("antigravity")!, "gemini-3.8-flash-low", "high", discovery!.Models);
        Assert.Equal(("gemini-3.8-flash-high", "high", ""), configured);
    }

    [Fact]
    public async Task Antigravity_refresh_persists_effort_and_passes_the_exact_variant_to_the_process()
    {
        using var box = new Sandbox("agy-effort-process");
        box.Mode("agy", "effort-catalog");
        var core = box.Core();
        var catalog = await core.Models.RefreshAsync("antigravity", true, default, "");
        Assert.Equal(ModelDiscoveryStatus.Ok, catalog.Status);
        Assert.False(catalog.IsCached);
        Assert.False(core.Models.IsStale("antigravity", ""));
        var profile = core.SettingsStore.LoadProject(box.Project);
        var options = new AgentOptions { Model = "fixture-model-low" };
        options.SetEffort("", options.Model, "high");
        profile.AgentOptions["antigravity"] = options;
        core.SettingsStore.SaveProject(profile);

        var restarted = box.Core();
        profile = restarted.SettingsStore.LoadProject(box.Project);
        var member = Assert.Single(restarted.BuildMembers(profile, agentIds: ["antigravity"]));
        Assert.Equal("fixture-model-high", member.Model);
        Assert.Equal("high", member.Effort);
        var run = await member.Adapter.RunAsync(restarted.Registry.DetectionForRun("antigravity"),
            new() { Prompt = "T-Rex direct reply. Fixture", WorkingDirectory = box.Project, Model = member.Model,
                Effort = member.Effort, Timeout = TimeSpan.FromSeconds(10) }, default);
        Assert.True(run.Success, run.Reason);

        box.Mode("agy", "effort-signed-out");
        var failedRefresh = await restarted.Models.RefreshAsync("antigravity", true, default, "");
        Assert.Equal(ModelDiscoveryStatus.AuthenticationRequired, failedRefresh.Status);
        Assert.True(failedRefresh.IsLastKnown);
        Assert.Equal(catalog.Models.Select(model => model.Id), failedRefresh.Models.Select(model => model.Id));

        box.Mode("agy", "effort-offline");
        var offlineRefresh = await restarted.Models.RefreshAsync("antigravity", true, default, "");
        Assert.Equal(ModelDiscoveryStatus.Offline, offlineRefresh.Status);
        Assert.True(offlineRefresh.IsLastKnown);
        Assert.Equal(catalog.RetrievedAt, offlineRefresh.LastKnownAt);
        Assert.Equal("fixture-model-high", Assert.Single(restarted.BuildMembers(profile, agentIds: ["antigravity"])).Model);
    }

    [Theory]
    [InlineData("codex", "codex-fixture", "high")]
    [InlineData("claude-code", "sonnet", "high")]
    [InlineData("opencode", "provider/model", "high")]
    public void Effort_must_be_offered_for_the_selected_model(string id, string model, string unsupported)
    {
        using var box = new Sandbox("model-effort-validation");
        var adapter = box.Core().Registry.Get(id)!;
        var catalog = new ModelInfo[] { new() { Id = model, Efforts = ["low"] }, new() { Id = "other", Efforts = [unsupported] } };
        Assert.NotEmpty(ModelSelection.Configure(adapter, model, unsupported, catalog).Problem);
        Assert.NotEmpty(ModelSelection.Configure(adapter, null, unsupported, catalog).Problem);
        Assert.Equal((model, "low", ""), ModelSelection.Configure(adapter, model, "low", catalog));
        Assert.Equal((model, null, ""), ModelSelection.Configure(adapter, model, null, catalog));
    }

    [Fact]
    public void Codex_and_Claude_use_the_catalog_effort_in_the_real_command_builders()
    {
        using var page = JsonDocument.Parse("""
            {"data":[{"model":"codex-fixture","displayName":"Fixture","defaultReasoningEffort":"medium",
                      "supportedReasoningEfforts":[{"reasoningEffort":"medium"},{"reasoningEffort":"xhigh"},{"reasoningEffort":"ultra"}]},
                     {"model":"hidden","hidden":true}],"nextCursor":null}
            """);
        var model = Assert.Single(CodexAdapter.ParseModelPage(page.RootElement));
        Assert.Equal(["medium", "xhigh", "ultra"], model.Efforts);
        Assert.Equal("medium", model.DefaultEffort);
        var args = CodexAdapter.BuildArguments(new()
        {
            Model = model.Id, Effort = "xhigh", Prompt = "fixture", WorkingDirectory = Path.GetTempPath(),
        }, "fixture.txt");
        Assert.Contains("model_reasoning_effort=\"xhigh\"", args);
        using var claude = JsonDocument.Parse("""{"models":[{"value":"sonnet","supportedEffortLevels":["low","high"]}]}""");
        var sonnet = Assert.Single(ClaudeCodeAdapter.ParseModelCatalog(claude.RootElement));
        Assert.Equal(["low", "high"], sonnet.Efforts);
        args = ClaudeCodeAdapter.BuildArguments(new()
        {
            Model = sonnet.Id, Effort = "high", Prompt = "fixture", WorkingDirectory = Path.GetTempPath(),
        });
        Assert.Equal("high", args[args.IndexOf("--effort") + 1]);
    }

    [Theory]
    [InlineData("Unauthorized", ModelDiscoveryStatus.AuthenticationRequired)]
    [InlineData("connect ECONNREFUSED", ModelDiscoveryStatus.Offline)]
    [InlineData("Invalid response format", ModelDiscoveryStatus.Failed)]
    public void Cli_failures_have_separate_states(string error, ModelDiscoveryStatus expected)
    {
        Assert.Equal(expected, ModelDiscovery.CliFailure(new() { Outcome = ProcessOutcome.ExitNonZero, Stderr = error },
            "Fixture", "fixture models").Status);
    }

    [Fact]
    public void Provider_and_model_settings_survive_copy_and_serialization_independently()
    {
        var settings = new AgentOptions { ProviderId = "first", Model = "one", Effort = "high" }.Clone();
        settings.RememberModel("second", "other", true);
        settings.SetEffort("first", "two", "low");
        settings.SetEffort("second", "one", "medium");
        var restored = JsonSerializer.Deserialize<AgentOptions>(JsonSerializer.Serialize(settings))!;
        Assert.Equal("high", restored.GetEffort("first", "one"));
        Assert.Equal("low", restored.GetEffort("first", "two"));
        Assert.Equal("medium", restored.GetEffort("second", "one"));
        Assert.Equal(("other", true), restored.GetModel("second"));
        var project = restored.Clone();
        project.SetEffort("first", "one", "");
        Assert.Equal("high", restored.GetEffort("first", "one"));
        Assert.Empty(project.GetEffort("first", "one"));
    }

    [Fact]
    public void OpenCode_reports_a_configured_endpoint_that_is_down_instead_of_waiting_forever()
    {
        using var sandbox = new Sandbox("opencode-endpoint");
        var config = Path.Combine(sandbox.Root, "opencode.json");
        File.WriteAllText(config, """
            // JSON with comments is valid OpenCode configuration
            { "provider": { "gateway": { "options": { "baseURL": "http://localhost:20128/v1" } }, "plain": { "options": {} } }, }
            """);
        var down = OpenCodeAdapter.EndpointProblem("gateway/auto/vision", [config], _ => false);
        Assert.Contains("gateway", down);
        Assert.Contains("localhost:20128", down);
        Assert.DoesNotContain("/v1", down);
        Assert.Equal("", OpenCodeAdapter.EndpointProblem("gateway/auto/vision", [config], _ => true));
        // No custom endpoint, an unknown provider and a missing file never block a model.
        Assert.Equal("", OpenCodeAdapter.EndpointProblem("plain/model", [config], _ => false));
        Assert.Equal("", OpenCodeAdapter.EndpointProblem("opencode/big-pickle", [config], _ => false));
        Assert.Equal("", OpenCodeAdapter.EndpointProblem("gateway/model", [Path.Combine(sandbox.Root, "missing.json")], _ => false));
    }

    [Fact]
    public async Task OpenCode_native_listing_is_not_replaced_by_a_smaller_api_catalog()
    {
        using var sandbox = new Sandbox("opencode-listing-authority");
        sandbox.Mode("opencode", "catalog");
        var discovery = await sandbox.Core().Models.RefreshAsync("opencode", true, CancellationToken.None, projectPath: sandbox.Project);
        // The API fixture knows one model; the native listing also has a plugin model that must survive.
        Assert.Contains(discovery.Models, model => model.Id == "connected/plugin-model");
        Assert.Contains(discovery.Models, model => model.Id == "openrouter/listed");
    }
}
