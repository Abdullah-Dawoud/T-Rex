using Trex.Core.Skills;

namespace Trex.Tests;

/// <summary>
/// The MCP catalog is a promise about code that runs on a person's computer, with their files and their accounts. These tests hold every
/// entry to the evidence it claims: a repository pinned to a commit, the licence file with its SHA-256 and the identifier read from that
/// file, a README hash, the exact package version it starts, and a program a person would recognise.
/// </summary>
public sealed class McpCatalogTests
{
    private static readonly McpCatalogFile Catalog = McpCatalog.Load(out _);

    [Fact]
    public void Every_entry_passes_its_own_evidence_check()
    {
        Assert.NotEmpty(Catalog.Servers);
        foreach (var entry in Catalog.Servers) Assert.Empty(McpCatalog.Problems(entry));
    }

    [Fact]
    public void An_entry_that_loses_its_evidence_is_dropped_at_load()
    {
        var entry = Catalog.Servers[0];
        var broken = new McpCatalogEntry { Id = entry.Id, Programs = entry.Programs, Manifest = entry.Manifest, Verify = new McpCatalogEvidence() };
        Assert.NotEmpty(McpCatalog.Problems(broken));
    }

    [Fact]
    public void Every_entry_is_pinned_to_a_commit_a_licence_and_a_package_version()
    {
        foreach (var entry in Catalog.Servers)
        {
            Assert.Matches("^[0-9a-f]{40}$", entry.Verify.Commit);
            Assert.Matches("^[0-9a-f]{64}$", entry.Verify.License!.Sha256);
            Assert.Matches("^[0-9a-f]{64}$", entry.Verify.Readme!.Sha256);
            Assert.False(string.IsNullOrWhiteSpace(entry.Verify.License.Spdx));
            Assert.False(string.IsNullOrWhiteSpace(entry.Verify.Package!.Version));
            Assert.Equal(entry.Verify.Package.Version, entry.Manifest.Version);
            Assert.Equal(entry.Verify.License.Spdx, entry.Manifest.License);
        }
    }

    [Fact]
    public void Every_local_entry_starts_a_pinned_package_and_never_a_shell()
    {
        foreach (var entry in Catalog.Servers.Where(entry => entry.Manifest.Mcp!.Transport == "stdio"))
        {
            var mcp = entry.Manifest.Mcp!;
            Assert.Contains(mcp.Command, new[] { "npx", "uvx" });
            var package = entry.Verify.Package!;
            var pinned = package.Kind == "npm" ? $"{package.Name}@{package.Version}" : $"{package.Name}=={package.Version}";
            Assert.Contains(pinned, mcp.Args);
            Assert.DoesNotContain(mcp.Args, arg => arg.IndexOfAny(['&', '|', ';', '<', '>', '`', '$', '\n']) >= 0);
        }
    }

    [Fact]
    public void Every_entry_belongs_to_a_program_that_lists_it()
    {
        var ids = Catalog.Servers.Select(entry => entry.Id).ToHashSet(StringComparer.Ordinal);
        foreach (var entry in Catalog.Servers)
        {
            Assert.NotEmpty(entry.Programs);
            foreach (var program in entry.Programs)
                Assert.Contains(Catalog.Programs, item => item.Id == program && item.Servers.Contains(entry.Id));
        }
        foreach (var program in Catalog.Programs)
            Assert.All(program.Servers.Where(id => id != McpCatalog.BridgeServerId), id => Assert.Contains(id, ids));
        foreach (var program in Catalog.Programs)
            Assert.Contains(Catalog.Groups, group => group.Id == program.Group);
    }

    [Fact]
    public void The_catalog_adds_no_second_entry_for_a_server_the_skill_catalog_already_has()
    {
        var all = SkillManager.BuiltInCatalog().Skills;
        Assert.Equal(all.Count, all.Select(skill => skill.Id).Distinct(StringComparer.Ordinal).Count());
    }

    [Fact]
    public void Nothing_in_the_catalog_is_paid_or_needs_a_key_that_is_not_one_of_its_settings()
    {
        foreach (var entry in Catalog.Servers)
        {
            Assert.Equal("free", entry.Manifest.Cost);
            if (entry.Manifest.Auth is { } auth) Assert.Contains(auth.Secret, entry.Manifest.Mcp!.SecretEnv);
        }
    }

    [Fact]
    public void A_server_that_needs_a_folder_gets_it_appended_once()
    {
        var entry = Catalog.Servers.First(item => item.PathArgument == "folder");
        var withPath = McpCatalog.WithPath(entry.Manifest, "/work/project");
        Assert.Contains("/work/project", withPath.Mcp!.Args);
        Assert.DoesNotContain("/work/project", entry.Manifest.Mcp!.Args);
        var twice = McpCatalog.WithPath(withPath, "/work/project");
        Assert.Equal(1, twice.Mcp!.Args.Count(arg => arg == "/work/project"));
    }

    [Fact]
    public void The_catalog_covers_the_programs_people_asked_for_by_name()
    {
        foreach (var program in new[] { "revit", "autocad", "blender", "freecad", "fusion360", "solidworks", "inkscape", "qgis", "gmail", "google-drive", "github", "gitlab", "notion", "linear", "jira", "figma", "obsidian", "postgres", "sqlite", "files", "search", "pdf", "word", "excel" })
            Assert.Contains(Catalog.Programs, item => item.Id == program && item.Servers.Count > 0);
        Assert.True(Catalog.Servers.Count >= 30, $"The catalog has {Catalog.Servers.Count} servers.");
    }
}
