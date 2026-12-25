using System.Text.Json;
using Trex.Core.Agents;
using Trex.Core.Platform;
using Trex.Core.Runtime;

namespace Trex.Tests;

/// <summary>A model a company released or changed reaches T-Rex's lists without waiting for a new program version.</summary>
public sealed class ModelListFreshnessTests
{
    private static ModelInfo Alias(string id, string exact, string name) => new() { Id = id, ResolvedId = exact, DisplayName = name };

    [Fact]
    public void Claude_alias_shows_the_version_behind_it_and_the_exact_id_is_accepted_too()
    {
        using var document = JsonDocument.Parse("""
            {"models":[{"value":"default","displayName":"Default (recommended)","description":"Opus 5.5 · Best","resolvedModel":"claude-opus-5-5"},
                       {"value":"opus","displayName":"Opus 5.6","description":"Complex work","resolvedModel":"claude-opus-5-6","supportedEffortLevels":["low","high"]},
                       {"value":"claude-opus-5-5","displayName":"Opus 5.5","resolvedModel":"claude-opus-5-5"}]}
            """);
        var models = ClaudeCodeAdapter.ParseModelCatalog(document.RootElement);
        Assert.Equal("Opus 5.6 (opus)", models[1].Label);
        Assert.Equal("claude-opus-5-6", models[1].ResolvedId);
        Assert.Null(models[2].ResolvedId);
        Assert.Equal("opus", ModelSelection.Find(models, "claude-opus-5-6")!.Id);
        Assert.Equal("claude-opus-5-5", ModelSelection.Find(models, "claude-opus-5-5")!.Id); // its own row before an alias
        Assert.Null(ModelSelection.Find(models, "claude-opus-4"));
        var list = ModelDiscovery.From(models, "fixture", "");
        Assert.False(ModelSelection.Resolve("claude-opus-5-6", false, list).Disappeared);
        Assert.Equal(("claude-opus-4", true), ModelSelection.Resolve("claude-opus-4", false, list));
        using var box = new Sandbox("exact-id-effort");
        var claude = box.Core().Registry.Get("claude-code")!;
        Assert.Equal(("claude-opus-5-6", "high", ""), ModelSelection.Configure(claude, "claude-opus-5-6", "high", models));
    }

    [Fact]
    public void New_models_are_dated_by_what_they_are_and_not_by_their_row()
    {
        var now = DateTimeOffset.UtcNow;
        // The list as an earlier T-Rex saved it: no exact IDs, the version only in the name.
        var saved = ModelDiscovery.From([new() { Id = "opus", DisplayName = "Opus 5.5" }, new() { Id = "sonnet", DisplayName = "Sonnet 5.5" }], "fixture", "");
        Assert.All(ModelCatalog.MarkNew(saved, null, now).Models, model => Assert.False(model.IsNew)); // the first list is not news
        var fresh = ModelCatalog.MarkNew(ModelDiscovery.From([Alias("opus", "claude-opus-5-6", "Opus 5.6"), new() { Id = "claude-opus-5-5", DisplayName = "Opus 5.5" },
            Alias("sonnet", "claude-sonnet-5-5", "Sonnet 5.5")], "fixture", ""), saved, now);
        Assert.Equal(["opus"], fresh.Models.Where(model => model.IsNew).Select(model => model.Id));

        // The next refresh keeps the date, a version that moves to its own row is not new again, and the mark ends after some days.
        var next = ModelCatalog.MarkNew(ModelDiscovery.From([Alias("opus", "claude-opus-5-7", "Opus 5.7"), new() { Id = "claude-opus-5-6", DisplayName = "Opus 5.6" }],
            "fixture", ""), fresh, now.AddHours(3));
        Assert.Equal(now.AddHours(3), next.Models[0].NewSince);
        Assert.Equal(now, next.Models[1].NewSince);
        Assert.False(new ModelInfo { Id = "x", NewSince = now - TimeSpan.FromDays(8) }.IsNew);
    }

    [Fact]
    public void A_whole_list_arriving_at_once_is_not_marked_new()
    {
        var previous = ModelDiscovery.From([new() { Id = "a/1" }], "fixture", "");
        var many = ModelDiscovery.From(Enumerable.Range(1, 40).Select(index => new ModelInfo { Id = "a/" + index }).ToArray(), "fixture", "");
        Assert.DoesNotContain(ModelCatalog.MarkNew(many, previous, DateTimeOffset.UtcNow).Models, model => model.IsNew);
    }

    [Fact]
    public async Task A_list_is_asked_for_again_by_age_and_after_the_program_file_changed()
    {
        using var box = new Sandbox("model-freshness");
        var core = box.Core();
        var program = Path.Combine(box.Root, "agent.exe");
        File.WriteAllText(program, "one");
        var adapter = new ListingAdapter(box.Platform, program) { Models = [new() { Id = "old", ContextWindow = 1000 }, new() { Id = "kept" }] };
        ((List<IAgentAdapter>)core.Registry.Adapters).Add(adapter);
        await core.Models.RefreshAsync(adapter.Id, false, default);
        adapter.Models = [new() { Id = "old", ContextWindow = 2000, DisplayName = "Old, renamed" }, new() { Id = "brand-new" }];

        // Fresh enough: nothing is asked. Opening the list asks again after a much shorter age than the ordinary limit.
        await core.Models.RefreshAsync(adapter.Id, false, default);
        Assert.Equal(1, adapter.Asked);
        Assert.False(core.Models.IsStale(adapter.Id));
        Assert.True(core.Models.IsStale(adapter.Id, maxAge: TimeSpan.Zero));
        var fresh = await core.Models.RefreshAsync(adapter.Id, false, default, maxAge: TimeSpan.Zero);
        Assert.Equal(2, adapter.Asked);
        Assert.Equal(["old", "brand-new"], fresh.Models.Select(model => model.Id)); // "kept" was withdrawn
        Assert.Equal((2000, "Old, renamed", false), (fresh.Models[0].ContextWindow, fresh.Models[0].DisplayName, fresh.Models[0].IsNew));
        Assert.True(fresh.Models[1].IsNew);
        Assert.True(box.Core().Models.Cached(adapter.Id)!.Models[1].IsNew); // remembered over a restart

        // The same version updated in place.
        File.WriteAllText(program, "two, longer");
        Assert.True(core.Models.IsStale(adapter.Id));
        await core.Models.RefreshAsync(adapter.Id, false, default);
        Assert.Equal(3, adapter.Asked);
        Assert.False(core.Models.IsStale(adapter.Id));

        // A failure keeps the last good list with its age.
        adapter.Models = null;
        var failed = await core.Models.RefreshAsync(adapter.Id, true, default);
        Assert.True(failed.IsLastKnown);
        Assert.Equal(["old", "brand-new"], failed.Models.Select(model => model.Id));
        Assert.True(core.Models.IsStale(adapter.Id));
    }

    [Fact]
    public async Task Two_callers_at_once_share_one_answer()
    {
        using var box = new Sandbox("model-single-refresh");
        var core = box.Core();
        var adapter = new ListingAdapter(box.Platform, Sandbox.FakeAgentPath) { Models = [new() { Id = "one" }], Wait = TimeSpan.FromMilliseconds(150) };
        ((List<IAgentAdapter>)core.Registry.Adapters).Add(adapter);
        await Task.WhenAll(core.Models.RefreshAsync(adapter.Id, true, default), core.Models.RefreshAsync(adapter.Id, true, default));
        Assert.Equal(1, adapter.Asked);
    }

    [Fact]
    public async Task OpenCode_2_waits_for_the_downloaded_catalog_and_never_settles_for_the_saved_one()
    {
        using var box = new Sandbox("opencode-served");
        box.Mode("opencode", "catalog-served"); // nothing, then the saved list for a while, then the downloaded one of the same length
        var list = await box.Core().Models.RefreshAsync("opencode", true, default, projectPath: box.Project);
        Assert.Equal(ModelDiscoveryStatus.Ok, list.Status);
        Assert.Equal(["opencode/fixture-free", "gateway/big"], list.Models.Select(model => model.Id));
        Assert.Equal(("Fixture Free", "OpenCode Zen", "Free (OpenCode Zen)", 200000), (list.Models[0].DisplayName, list.Models[0].Provider, list.Models[0].CostHint, list.Models[0].ContextWindow));
        Assert.Equal(["high"], list.Models[1].Efforts);
        // A project without OpenCode settings of its own reads the same list as T-Rex and Spino everywhere else.
        Assert.Equal(list.Models.Select(model => model.Id), box.Core().Models.Cached("opencode")!.Models.Select(model => model.Id));
        Assert.Null(ModelCatalog.NativeProject("opencode", box.Project));
        var own = Path.Combine(box.Project, "own");
        Directory.CreateDirectory(own);
        File.WriteAllText(Path.Combine(own, "opencode.json"), "{}");
        Assert.Equal(own, ModelCatalog.NativeProject("opencode", own));
    }

    [Fact]
    public async Task Claude_Code_may_save_its_current_list_before_it_is_stopped_and_is_asked_again()
    {
        using var box = new Sandbox("claude-catalog-due");
        var before = Environment.GetEnvironmentVariable("CLAUDE_CONFIG_DIR");
        var folder = Path.Combine(box.Root, "claude", "cache", "model-catalog");
        Directory.CreateDirectory(folder);
        File.WriteAllText(Path.Combine(folder, "account-cc.json"), """{"staleAt":1000,"catalog":{"config":{"models":[{"id":"claude-opus-5-5"}]}}}""");
        try
        {
            Environment.SetEnvironmentVariable("CLAUDE_CONFIG_DIR", Path.Combine(box.Root, "claude"));
            box.Mode("claude", "catalog-due");
            var list = await box.Core().Models.RefreshAsync("claude-code", true, default);
            Assert.Equal(ModelDiscoveryStatus.Ok, list.Status);
            Assert.Equal("Opus 5.6 (opus)", Assert.Single(list.Models).Label);
        }
        finally { Environment.SetEnvironmentVariable("CLAUDE_CONFIG_DIR", before); }
    }

    [Fact]
    public void An_old_Claude_Code_says_which_models_need_an_update()
    {
        using var box = new Sandbox("claude-too-old");
        var cache = Path.Combine(box.Root, "cache");
        Directory.CreateDirectory(Path.Combine(cache, "model-catalog"));
        File.WriteAllText(Path.Combine(cache, "changelog.md"), "# Changelog\n\n## 2.1.351\n\n- Fixes\n");
        File.WriteAllText(Path.Combine(cache, "model-catalog", "account-cc.json"), """
            {"catalog":{"config":{"models":[{"id":"claude-opus-5-6","name":"Opus 5.6","section":"main"},{"id":"claude-haiku-5-5","name":"Haiku 5.5","section":"main"},
                                            {"id":"claude-old","name":"Old","section":"deprecated"}]}}}
            """);
        ModelInfo[] offered = [Alias("haiku", "claude-haiku-5-5", "Haiku 5.5")];
        var now = DateTimeOffset.UtcNow;
        Assert.Equal("Claude Code 2.1.332 is too old for Opus 5.6. Update it with: claude update", ClaudeCodeAdapter.TooOldNotice(box.Root, "2.1.332.0", offered, now));
        Assert.Equal("", ClaudeCodeAdapter.TooOldNotice(box.Root, "2.1.354", offered, now)); // not too old: the account's own choice
        Assert.Equal("", ClaudeCodeAdapter.TooOldNotice(box.Root, "2.1.332", [.. offered, Alias("opus", "claude-opus-5-6", "Opus 5.6")], now));
        Assert.Equal("", ClaudeCodeAdapter.TooOldNotice(Path.Combine(box.Root, "missing"), "2.1.332", offered, now));
    }

    private sealed class ListingAdapter(IPlatformService platform, string program) : CliAgentAdapter(new ProcessRunner(platform), platform)
    {
        public IReadOnlyList<ModelInfo>? Models { get; set; }
        public TimeSpan Wait { get; init; }
        public int Asked { get; private set; }
        public override string Id => "listing-fixture";
        public override string Name => "Listing fixture";
        public override string Provider => "Fixture";
        public override string Description => "Lists models.";
        public override IReadOnlySet<Capability> Capabilities { get; } = new HashSet<Capability>();
        protected override string[] CommandNames => [];
        public override AgentSetupInfo Setup { get; } = new() { OfficialUrl = "https://example.invalid" };
        public override string DataDestination(string? model) => "In-process fixture";
        public override AgentDetection Detect(IPlatformService _) => new() { Id = Id, Name = Name, Status = AgentStatus.Supported, Path = program, Version = "1.0.0" };
        public override async Task<ModelDiscovery> GetModelsAsync(AgentDetection _, CancellationToken cancellationToken)
        {
            Asked++;
            await Task.Delay(Wait, cancellationToken);
            return Models is null ? ModelDiscovery.Offline("Fixture offline", "fixture") : ModelDiscovery.From(Models, "fixture", "");
        }
        public override Task<AgentRunResult> RunAsync(AgentDetection _, AgentInvocation __, CancellationToken cancellationToken) =>
            Task.FromResult(new AgentRunResult { Outcome = RunOutcome.Ok, Text = "fixture" });
    }
}
