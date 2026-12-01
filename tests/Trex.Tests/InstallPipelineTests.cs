using Trex.Core.Installs;
using Trex.Core.Orchestration;

namespace Trex.Tests;

/// <summary>Catalog installs are silent under Full Access. External installs always show one dialog, are pinned and hash-checked, and are audited.</summary>
public sealed class InstallPipelineTests : IDisposable
{
    private const string Commit = "0123456789012345678901234567890123456789";
    private const string Repo = "https://github.com/example/skills/tree/main/demo";
    private readonly string _directory = Path.Combine(Path.GetTempPath(), "trex-installs-" + Guid.NewGuid().ToString("N"));

    public void Dispose() { try { Directory.Delete(_directory, true); } catch (IOException) { } }

    private sealed class Prompt(InstallChoice choice) : IInstallPrompt
    {
        public List<InstallDialogModel> Shown { get; } = [];
        public Task<InstallChoice> AskAsync(InstallDialogModel model, CancellationToken cancellationToken) { Shown.Add(model); return Task.FromResult(choice); }
    }

    private sealed class Fake(string pin = Commit, string hash = "aa11", string installedHash = "aa11", bool failPrepare = false)
    {
        public int Installs, Uninstalls;
        public InstallActions Actions => new()
        {
            PrepareAsync = (_, _) => failPrepare ? throw new IOException("blob sha mismatch") : Task.FromResult(new PreparedInstall(pin, hash, ["nothing runs on install"])),
            InstallAsync = (request, _, _) => { Installs++; return Task.FromResult(new InstalledContent(installedHash, "local-" + request.Id)); },
            UninstallAsync = (_, _) => { Uninstalls++; return Task.CompletedTask; },
        };
    }

    private InstallPipeline Pipeline(Prompt prompt) => new(_directory, prompt, request => request.Kind is InstallKind.Skill or InstallKind.Integration && request.Id.StartsWith("catalog-", StringComparison.Ordinal));

    private static InstallRequest Catalog(string requestedBy = "agent") => new(InstallKind.Integration, "catalog-tool", "Catalog tool", "https://example.invalid/tool", requestedBy);
    private static InstallRequest External(string url = Repo) => new(InstallKind.GitHubSkill, "github-demo", "demo", url, "agent");

    [Fact]
    public async Task A_catalog_install_under_Full_Access_is_silent()
    {
        var prompt = new Prompt(InstallChoice.Deny);
        var pipeline = Pipeline(prompt);
        Assert.True(pipeline.WouldBeSilent(Catalog(), FullAccessPolicy.On, "p"));
        var outcome = await pipeline.RunAsync(Catalog(), new Fake().Actions, FullAccessPolicy.On, "p", default);
        Assert.Equal(InstallStatus.Installed, outcome.Status);
        Assert.False(outcome.Prompted);
        Assert.Empty(prompt.Shown);
        Assert.Equal("full-access", outcome.Record!.ApprovedBy);
        Assert.Equal(InstallOrigin.Catalog, outcome.Record.Origin);
        Assert.Contains(pipeline.AuditLines(), line => line.Contains("\"step\":\"installed\""));
    }

    [Fact]
    public async Task A_catalog_install_without_Full_Access_asks_once()
    {
        var prompt = new Prompt(InstallChoice.Allow);
        var outcome = await Pipeline(prompt).RunAsync(Catalog(), new Fake().Actions, FullAccessPolicy.Off, "p", default);
        Assert.Equal(InstallStatus.Installed, outcome.Status);
        Assert.Single(prompt.Shown);
    }

    [Fact]
    public async Task An_external_install_is_never_silent_even_with_Full_Access_and_the_dialog_shows_everything()
    {
        var prompt = new Prompt(InstallChoice.Allow);
        var pipeline = Pipeline(prompt);
        Assert.False(pipeline.WouldBeSilent(External(), FullAccessPolicy.On, "p", new PreparedInstall(Commit, "aa11", [])));
        var outcome = await pipeline.RunAsync(External(), new Fake().Actions, FullAccessPolicy.On, "p", default);
        Assert.Equal(InstallStatus.Installed, outcome.Status);
        var dialog = Assert.Single(prompt.Shown);
        Assert.Equal(Repo, dialog.RepositoryUrl);
        Assert.Equal(Commit, dialog.Pin);
        Assert.Equal("aa11", dialog.ContentHash);
        Assert.Equal(["nothing runs on install"], dialog.Runs);
        Assert.Contains("demo", dialog.What);
        Assert.Equal(["Allow", "Deny", "Always allow for this project"], InstallDialogModel.Buttons);
        Assert.Equal((Commit, "aa11", Repo, "user"), (outcome.Record!.Pin, outcome.Record.ContentHash, outcome.Record.SourceUrl, outcome.Record.ApprovedBy));
    }

    [Fact]
    public async Task Deny_installs_nothing_and_leaves_no_record()
    {
        var fake = new Fake();
        var pipeline = Pipeline(new Prompt(InstallChoice.Deny));
        var outcome = await pipeline.RunAsync(External(), fake.Actions, FullAccessPolicy.Off, "p", default);
        Assert.Equal(InstallStatus.Declined, outcome.Status);
        Assert.Equal(0, fake.Installs);
        Assert.Empty(pipeline.Records());
        Assert.Contains(pipeline.AuditLines(), line => line.Contains("\"step\":\"declined\""));
    }

    [Fact]
    public async Task Always_allow_covers_the_same_project_source_and_pin_only()
    {
        var prompt = new Prompt(InstallChoice.AlwaysAllowForProject);
        var pipeline = Pipeline(prompt);
        await pipeline.RunAsync(External(), new Fake().Actions, FullAccessPolicy.Off, "project-a", default);
        Assert.Single(prompt.Shown);
        var again = await pipeline.RunAsync(External(), new Fake().Actions, FullAccessPolicy.Off, "project-a", default);
        Assert.False(again.Prompted);
        Assert.Equal("project-rule", again.Record!.ApprovedBy);
        // Another project, another pin or another repository asks again.
        await pipeline.RunAsync(External(), new Fake().Actions, FullAccessPolicy.Off, "project-b", default);
        await pipeline.RunAsync(External(), new Fake(pin: "v1.2.3").Actions, FullAccessPolicy.Off, "project-a", default);
        await pipeline.RunAsync(External("https://github.com/other/skills/tree/main/demo"), new Fake().Actions, FullAccessPolicy.Off, "project-a", default);
        Assert.Equal(4, prompt.Shown.Count);
    }

    [Fact]
    public async Task A_source_that_cannot_be_verified_is_refused_without_a_dialog()
    {
        var prompt = new Prompt(InstallChoice.Allow);
        var fake = new Fake(failPrepare: true);
        var outcome = await Pipeline(prompt).RunAsync(External(), fake.Actions, FullAccessPolicy.On, "p", default);
        Assert.Equal(InstallStatus.Refused, outcome.Status);
        Assert.Contains("could not verify", outcome.Message);
        Assert.Empty(prompt.Shown);
        Assert.Equal(0, fake.Installs);
    }

    [Theory]
    [InlineData("main")]
    [InlineData("latest")]
    [InlineData("")]
    public async Task An_external_source_must_be_pinned_to_a_commit_or_a_version(string pin)
    {
        var prompt = new Prompt(InstallChoice.Allow);
        var outcome = await Pipeline(prompt).RunAsync(External(), new Fake(pin: pin).Actions, FullAccessPolicy.On, "p", default);
        Assert.Equal(InstallStatus.Refused, outcome.Status);
        Assert.Empty(prompt.Shown);
        Assert.False(InstallPipeline.IsPin(pin));
    }

    [Theory]
    [InlineData("0123456789012345678901234567890123456789")]
    [InlineData("v1.2.3")]
    [InlineData("2.0.14")]
    public void A_commit_hash_a_version_tag_and_an_exact_version_are_pins(string pin) => Assert.True(InstallPipeline.IsPin(pin));

    [Fact]
    public async Task Content_that_changed_after_the_dialog_is_refused_and_rolled_back()
    {
        var fake = new Fake(hash: "aa11", installedHash: "bb22");
        var pipeline = Pipeline(new Prompt(InstallChoice.Allow));
        var outcome = await pipeline.RunAsync(External(), fake.Actions, FullAccessPolicy.Off, "p", default);
        Assert.Equal(InstallStatus.Refused, outcome.Status);
        Assert.Equal(1, fake.Uninstalls);
        Assert.Empty(pipeline.Records());
    }

    [Fact]
    public async Task Uninstall_removes_the_record_and_is_audited()
    {
        var fake = new Fake();
        var pipeline = Pipeline(new Prompt(InstallChoice.Allow));
        await pipeline.RunAsync(External(), fake.Actions, FullAccessPolicy.Off, "p", default);
        Assert.Single(pipeline.Records());
        Assert.True(await pipeline.UninstallAsync("github-demo", fake.Actions, default));
        Assert.Empty(pipeline.Records());
        Assert.Equal(1, fake.Uninstalls);
        Assert.Contains(pipeline.AuditLines(), line => line.Contains("\"step\":\"uninstalled\""));
    }

    [Fact]
    public void A_request_cannot_claim_to_be_a_catalog_item()
    {
        var pipeline = Pipeline(new Prompt(InstallChoice.Allow));
        // The origin comes from T-Rex's own lookup, never from who asks or what the request says.
        Assert.Equal(InstallOrigin.External, pipeline.OriginOf(new(InstallKind.GitHubSkill, "catalog-tool", "x", Repo, "agent")));
        Assert.Equal(InstallOrigin.External, pipeline.OriginOf(new(InstallKind.McpServer, "catalog-tool", "x", Repo, "user")));
        Assert.Equal(InstallOrigin.Catalog, pipeline.OriginOf(Catalog("someone")));
    }

    [Fact]
    public void The_agent_request_type_carries_no_way_to_perform_an_install()
    {
        // An agent can only create an InstallRequest (data). Performing it needs InstallActions, which only the host builds.
        Assert.All(typeof(InstallRequest).GetProperties(), property => Assert.False(typeof(Delegate).IsAssignableFrom(property.PropertyType)));
    }

    [Fact]
    public async Task Without_a_dialog_handler_an_install_that_needs_a_decision_is_declined()
    {
        using var box = new Sandbox("install-no-handler");
        var core = box.Core();
        var fake = new Fake();
        var outcome = await core.Installs.RunAsync(External(), fake.Actions, FullAccessPolicy.On, "p", default);
        Assert.Equal(InstallStatus.Declined, outcome.Status);
        Assert.Equal(0, fake.Installs);
    }

    [Fact]
    public void T_Rex_s_own_integration_catalog_is_the_catalog_and_nothing_an_agent_names_is()
    {
        using var box = new Sandbox("install-catalog-origin");
        var core = box.Core();
        var entry = Trex.Core.Integrations.IntegrationCatalog.All[0];
        var request = CatalogIntegrationInstall.RequestFor(entry, "an agent");
        Assert.Equal(InstallOrigin.Catalog, core.Installs.OriginOf(request));
        Assert.True(core.Installs.WouldBeSilent(request, FullAccessPolicy.On, box.Project));
        Assert.False(core.Installs.WouldBeSilent(request, FullAccessPolicy.Off, box.Project));
        Assert.Equal(InstallOrigin.External, core.Installs.OriginOf(request with { Id = "not-in-the-catalog" }));
        Assert.Equal(CatalogIntegrationInstall.DefinitionHash(entry), CatalogIntegrationInstall.DefinitionHash(entry));
        Assert.Equal(64, CatalogIntegrationInstall.DefinitionHash(entry).Length);
    }
}
