using System.IO.Compression;
using System.Text.Json;
using Trex.Core.Connections;
using Trex.Core.Settings;
using Trex.Core.Skills;
using Xunit;

namespace Trex.Tests;

public sealed class TrexLocalExtensionTests
{
    [Fact]
    public async Task Bundled_skill_install_records_one_completed_product_job()
    {
        using var fixture = new Sandbox();
        var core = new Trex.Core.TrexCore(fixture.Platform);
        var manifest = Assert.Single(core.Skills.Catalog().Skills, item => item.Id == "tirex-software-workflow");
        await core.Skills.InstallAsync(manifest, null, null, CancellationToken.None);
        var job = Assert.Single(core.Downloads.GetAll());
        Assert.Equal(manifest.Name, job.Group?.Title);
        Assert.True(job.Group?.IsOwner);
        Assert.Equal(Trex.Core.Downloads.DownloadState.Installed, job.State);
        Assert.Null(job.TotalBytes);
    }

    public sealed class RealExtensionsFactAttribute : FactAttribute
    {
        public RealExtensionsFactAttribute()
        {
            if (Environment.GetEnvironmentVariable("TREX_TEST_REAL_EXTENSIONS") != "1")
                Skip = "Set TREX_TEST_REAL_EXTENSIONS=1 to install pinned packages in an isolated profile.";
        }
    }

    [RealExtensionsFact]
    public async Task Real_packages_index_query_serve_scan_and_reinstall()
    {
        using var fixture = new Sandbox();
        var core = new Trex.Core.TrexCore(fixture.Platform);
        var token = CancellationToken.None;
        File.WriteAllText(Path.Combine(fixture.Project, "renderer.py"), "def build_workflow():\n    return 'workflow'\n");
        await core.Graphify.InstallAsync(token);
        await core.Graphify.IndexAsync(fixture.Project, token);
        Assert.True(File.Exists(core.Graphify.GraphFile(fixture.Project)));
        var browser = GraphifyGraph.Read(core.Graphify.GraphFile(fixture.Project));
        Assert.Contains(browser.Search("build_workflow"), symbol => symbol.File == "renderer.py");
        Assert.Contains("build_workflow", await core.Graphify.QueryAsync(fixture.Project, "build_workflow", token), StringComparison.Ordinal);
        var profile = new ProjectProfile { Path = fixture.Project, GraphifyEnabled = true, GraphifyAgentAccess = true };
        var spec = Assert.IsType<Trex.Core.Agents.McpServerSpec>(core.Graphify.ServerFor(profile));
        await using (var session = await McpSession.OpenAsync(core.Platform, core.Runner, spec, token))
        {
            var stats = await session.CallAsync("graph_stats", JsonSerializer.SerializeToElement(new { }), token);
            Assert.Contains("nodes", stats, StringComparison.OrdinalIgnoreCase);
        }
        profile.GraphifyEnabled = false;
        Assert.Null(core.Graphify.ServerFor(profile));
        await core.Graphify.UninstallAsync(token);
        Assert.Null(core.Graphify.Installed);
        await core.Graphify.InstallAsync(token);
        Assert.NotNull(core.Graphify.Installed);

        await core.SkillScanner.InstallAsync(token);
        var skill = Directory.CreateDirectory(Path.Combine(fixture.Root, "review-fixture")).FullName;
        File.WriteAllText(Path.Combine(skill, "SKILL.md"), "---\nname: review-fixture\ndescription: Review sample notes.\n---\nReview the provided notes.");
        var report = await core.SkillScanner.ScanAsync(skill, token);
        Assert.Contains(report.Findings, finding => finding.File == "SKILL.md" && finding.Severity == "INFO");
        await core.SkillScanner.UninstallAsync(token);
        Assert.Null(core.SkillScanner.Installed);
        await core.SkillScanner.InstallAsync(token);
        Assert.NotNull(core.SkillScanner.Installed);
    }

    [Fact]
    public async Task Declining_staged_archive_review_never_registers_the_skill()
    {
        using var fixture = new Sandbox();
        var core = new Trex.Core.TrexCore(fixture.Platform);
        var path = Path.Combine(fixture.Root, "fixture.zip");
        using (var zip = ZipFile.Open(path, ZipArchiveMode.Create))
        using (var file = new StreamWriter(zip.CreateEntry("SKILL.md").Open()))
            file.Write("---\nname: fixture\ndescription: Review sample notes.\n---\nReview only the provided notes.");
        string? staging = null;
        var token = CancellationToken.None;
        await Assert.ThrowsAsync<SkillException>(() => core.Skills.ImportPackageAsync(path, token, (folder, _) =>
        {
            staging = folder;
            Assert.True(File.Exists(Path.Combine(folder, "SKILL.md")));
            Assert.DoesNotContain(core.Skills.Installed(), skill => skill.Manifest.Name == "fixture");
            return Task.FromResult(false);
        }));
        Assert.NotNull(staging);
        Assert.False(Directory.Exists(staging));
        Assert.DoesNotContain(core.Skills.Installed(), skill => skill.Manifest.Name == "fixture");
    }

    [Fact]
    public void Scanner_requires_findings_and_preserves_severity_and_recommendation()
    {
        Assert.Throws<InvalidDataException>(() => CiscoSkillScanner.ParseReport("{}"));
        var report = CiscoSkillScanner.ParseReport("""
            {"findings":[{"severity":"HIGH","title":"Unsafe instruction","file_path":"SKILL.md","remediation":"Remove the instruction."}]}
            """);
        var finding = Assert.Single(report.Findings);
        Assert.Equal("HIGH", finding.Severity);
        Assert.Equal("SKILL.md", finding.File);
        Assert.Equal("Remove the instruction.", finding.Recommendation);
    }

    [Fact]
    public void Project_graphs_have_distinct_paths_and_require_an_installed_extension()
    {
        using var fixture = new Sandbox();
        var core = new Trex.Core.TrexCore(fixture.Platform);
        Assert.NotEqual(core.Graphify.GraphFile(fixture.Project), core.Graphify.GraphFile(fixture.Root));
        Assert.StartsWith(fixture.Home, core.Graphify.GraphFile(fixture.Project), StringComparison.OrdinalIgnoreCase);
        Assert.Null(core.Graphify.Installed);
        Assert.Equal(GraphifyIndexState.Missing, core.Graphify.IndexState(fixture.Project));
        var graph = core.Graphify.GraphFile(fixture.Project);
        Directory.CreateDirectory(Path.GetDirectoryName(graph)!);
        File.WriteAllText(graph, "{");
        Assert.Equal(GraphifyIndexState.Invalid, core.Graphify.IndexState(fixture.Project));
        File.WriteAllText(graph, """{"nodes":[{"id":"one","label":"source"}],"links":[]}""");
        Assert.Equal(GraphifyIndexState.Ready, core.Graphify.IndexState(fixture.Project));
        Assert.Equal(GraphifyIndexState.Missing, core.Graphify.IndexState(fixture.Root));
        Assert.Null(core.Graphify.ServerFor(new ProjectProfile
        {
            Path = fixture.Project, GraphifyEnabled = true, GraphifyAgentAccess = true,
        }));
    }

    [Fact]
    public void Graph_browser_reports_a_malformed_shape_and_shows_real_self_references_once()
    {
        using var fixture = new Sandbox();
        var graphFile = Path.Combine(fixture.Root, "graph.json");
        File.WriteAllText(graphFile, """{"nodes":[],"links":{}}""");
        Assert.Throws<InvalidDataException>(() => GraphifyGraph.Read(graphFile));
        File.WriteAllText(graphFile, """
            {"nodes":[{"id":"one","label":"recursion"}],
             "links":[{"source":"one","target":"one","relation":"calls","confidence":"EXTRACTED","source_location":"L1"}]}
            """);
        var graph = GraphifyGraph.Read(graphFile);
        var edge = Assert.Single(graph.Neighbors(Assert.Single(graph.Search("recursion"))));
        Assert.Equal("calls", edge.Relation);
        Assert.Equal("L1", edge.Source);
    }
}
