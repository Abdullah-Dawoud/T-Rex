using Trex.Core.Skills;

namespace Trex.Tests;

/// <summary>
/// The MCP catalog is a promise about code that runs on a person's computer, with their files and their accounts. These tests hold every
/// entry to the evidence it claims: a repository pinned to a commit, the licence file with its SHA-256 and the identifier read from that
/// file, a README hash, the package version it starts or the hosted endpoint it connects to, and a program a person would recognise.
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
    public void Every_entry_says_what_it_is_and_when_it_fits()
    {
        // An agent choosing in Auto or Full access reads this and nothing else, so an entry without it is not offered.
        foreach (var entry in Catalog.Servers)
            Assert.True(entry.Manifest.Guidance.Length >= 40, entry.Id + " has no guidance for the agent that chooses it.");
        foreach (var skill in SkillManager.BuiltInCatalog().Skills)
            Assert.False(string.IsNullOrWhiteSpace(skill.Guidance), skill.Id + " has no guidance for the agent that chooses it.");
    }

    [Fact]
    public void An_entry_that_loses_its_evidence_is_dropped_at_load()
    {
        var entry = Catalog.Servers[0];
        var broken = new McpCatalogEntry { Id = entry.Id, Programs = entry.Programs, Manifest = entry.Manifest, Verify = new McpCatalogEvidence() };
        Assert.NotEmpty(McpCatalog.Problems(broken));
    }

    [Fact]
    public void Every_entry_carries_one_complete_evidence_set_of_its_two_shapes()
    {
        foreach (var entry in Catalog.Servers)
        {
            Assert.Matches("^[0-9a-f]{40}$", entry.Verify.Commit);
            Assert.Matches("^[0-9a-f]{64}$", entry.Verify.License!.Sha256);
            Assert.Matches("^[0-9a-f]{64}$", entry.Verify.Readme!.Sha256);
            Assert.False(string.IsNullOrWhiteSpace(entry.Verify.License.Spdx));
            Assert.Equal(entry.Verify.License.Spdx, entry.Manifest.License);
            Assert.False(string.IsNullOrWhiteSpace(entry.Manifest.Version));
            if (entry.Manifest.Mcp!.Transport == "stdio")
            {
                // A local server proves the package it starts, and that the package and the repository are tied together by evidence.
                Assert.NotNull(entry.Verify.Package);
                Assert.Equal(entry.Verify.Package!.Version, entry.Manifest.Version);
                Assert.True(entry.Verify.Binding is "package-metadata" or "readme-documents-package", entry.Id + " does not say how its package was tied to its repository.");
                Assert.Empty(entry.Verify.Endpoint);
            }
            else
            {
                // A hosted server starts no package: what it proves is the endpoint, and that the recorded one is the one it connects to.
                Assert.Null(entry.Verify.Package);
                Assert.False(string.IsNullOrWhiteSpace(entry.Verify.Endpoint), entry.Id + " records no endpoint.");
                Assert.Equal(entry.Verify.Endpoint, entry.Manifest.Mcp.Url);
                Assert.Equal("readme-documents-endpoint", entry.Verify.Binding);
            }
        }
        // Both shapes are real, not a branch nobody exercises.
        Assert.Contains(Catalog.Servers, entry => entry.Manifest.Mcp!.Transport == "http");
        Assert.Contains(Catalog.Servers, entry => entry.Manifest.Mcp!.Transport == "stdio");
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
    public void Every_program_points_at_a_server_one_of_the_two_catalogs_carries()
    {
        var mine = Catalog.Servers.Select(entry => entry.Id).ToHashSet(StringComparer.Ordinal);
        var skills = SkillManager.BuiltInCatalog().Skills.Where(skill => skill.Kind == SkillKind.Mcp).Select(skill => skill.Id).ToHashSet(StringComparer.Ordinal);
        var available = McpCatalog.Available(SkillManager.BuiltInCatalog().Skills);
        foreach (var program in Catalog.Programs)
        {
            Assert.NotEmpty(program.Servers);
            Assert.Contains(Catalog.Groups, group => group.Id == program.Group);
            foreach (var id in program.Servers)
                Assert.True(id == McpCatalog.BridgeServerId || mine.Contains(id) || skills.Contains(id),
                    program.Id + " lists " + id + ", which neither catalog carries.");
            // The page shows a program only when it has something to put under it.
            Assert.Contains(program.Servers, id => available.Contains(id));
        }
        foreach (var entry in Catalog.Servers)
        {
            Assert.NotEmpty(entry.Programs);
            foreach (var program in entry.Programs)
                Assert.Contains(Catalog.Programs, item => item.Id == program && item.Servers.Contains(entry.Id));
        }
    }

    [Fact]
    public void Every_server_the_tab_offers_says_whether_it_is_free_or_paid_and_what_the_paid_part_is()
    {
        // Nothing is kept out for cost. A server that needs a plan stays in the catalog and its row says what the paid part is, so a person
        // can decide for themselves; what is not allowed is a row that leaves the price to be found on the vendor's pricing page, or a tab
        // that calls a list of mixed prices "free".
        var skills = SkillManager.BuiltInCatalog().Skills;
        var available = McpCatalog.Available(skills);
        var offered = Catalog.Servers.Select(entry => entry.Manifest).Concat(skills.Where(skill => skill.Kind == SkillKind.Mcp))
            .Where(manifest => available.Contains(manifest.Id)).ToList();
        Assert.NotEmpty(offered);
        foreach (var manifest in offered)
        {
            Assert.True(manifest.Cost is "free" or "free-tier" or "paid", manifest.Id + " does not say whether it is free or paid.");
            if (manifest.Cost != "free") Assert.True(manifest.CostNote.Length > 20, manifest.Id + " does not say what the paid part is.");
        }
        // The servers that used to be held back for cost are offered now, each with the paid part written on it. Linear's own server still
        // has no repository to check, so it is out for evidence rather than for price.
        foreach (var id in new[] { "brave-search", "tavily-search", "firecrawl", "exa-search", "figma-context", "supabase-mcp", "sentry-mcp" })
        {
            Assert.Contains(id, available);
            Assert.False(string.IsNullOrWhiteSpace(skills.First(skill => skill.Id == id).CostNote), id + " says nothing about what it costs.");
        }
        Assert.DoesNotContain("linear-mcp", available);
    }

    [Fact]
    public void No_two_programs_hold_the_same_set_of_servers()
    {
        // Two cards holding the same single server read as a copy-paste bug: they are one card.
        var seen = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var program in Catalog.Programs)
        {
            var key = string.Join(",", program.Servers.OrderBy(id => id, StringComparer.Ordinal));
            Assert.False(seen.ContainsKey(key), program.Id + " holds the same servers as " + seen.GetValueOrDefault(key) + ", so they are one card.");
            seen[key] = program.Id;
        }
    }

    [Fact]
    public void A_server_both_catalogs_carry_appears_once()
    {
        var mine = Catalog.Servers.Select(entry => entry.Id).ToHashSet(StringComparer.Ordinal);
        var skills = SkillManager.BuiltInCatalog().Skills.Where(skill => skill.Kind == SkillKind.Mcp).Select(skill => skill.Id).ToHashSet(StringComparer.Ordinal);
        var available = McpCatalog.Available(SkillManager.BuiltInCatalog().Skills);
        // The page is keyed by id, so the same server cannot be shown twice even when both files name it.
        Assert.Equal(available.Count, available.Distinct(StringComparer.Ordinal).Count());
        // And this file adds no second entry under an id the skill catalog already uses.
        Assert.Empty(mine.Intersect(skills, StringComparer.Ordinal));
        foreach (var program in Catalog.Programs)
            Assert.Equal(program.Servers.Count, program.Servers.Distinct(StringComparer.Ordinal).Count());
    }

    [Fact]
    public void Every_entry_states_its_cost_and_any_key_it_needs_is_one_of_its_settings()
    {
        foreach (var entry in Catalog.Servers)
        {
            Assert.True(entry.Manifest.Cost is "free" or "free-tier" or "paid", entry.Id + " does not say whether it is free or paid.");
            // A key the person pastes is one of the server's own settings. A command-line sign-in keeps its own credential and passes
            // no setting, so it is not asked for one here.
            if (entry.Manifest.Auth is { Type: SkillAuthType.ApiKey } auth) Assert.Contains(auth.Secret, entry.Manifest.Mcp!.SecretEnv);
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
        foreach (var program in new[] { "revit", "autocad", "blender", "freecad", "fusion360", "solidworks", "inkscape", "qgis", "google-workspace", "github", "gitlab", "notion", "jira-confluence", "obsidian", "postgres", "sqlite", "files", "search", "pdf", "word", "excel", "browser", "code-docs", "windows", "repomix", "youtube" })
            Assert.Contains(Catalog.Programs, item => item.Id == program && item.Servers.Count > 0);
        Assert.True(Catalog.Servers.Count >= 30, $"The catalog has {Catalog.Servers.Count} servers.");
    }

    [Fact]
    public void Every_server_that_asks_for_a_value_says_where_that_value_comes_from()
    {
        // A field left with only the generic store note makes the person work out where the value is made, so each
        // name a server asks for carries its own line, or the entry's one sentence on the field it names.
        foreach (var entry in Catalog.Servers.Where(item => item.Manifest.Mcp!.SecretEnv.Count > 0))
        {
            var auth = entry.Manifest.Auth;
            var perField = entry.Manifest.Mcp!.SecretNotes;
            foreach (var name in entry.Manifest.Mcp!.SecretEnv)
            {
                var covered = perField.TryGetValue(name, out var line) && line.Length > 0
                    || (auth is { Type: SkillAuthType.ApiKey } declared && declared.Secret == name && declared.Note.Length > 0);
                Assert.True(covered, $"{entry.Id} asks for {name} without saying where it comes from.");
            }
        }
    }

    [Fact]
    public void The_tab_offers_no_server_the_entry_cannot_prove()
    {
        // The rule follows the entry, not the file it lives in: a server reaches the tab only when that entry records what was checked, so
        // the other path into the tab (an MCP entry the skill catalog carries) cannot skip it.
        var skills = SkillManager.BuiltInCatalog().Skills;
        var available = McpCatalog.Available(skills);
        foreach (var skill in skills.Where(item => item.Kind == SkillKind.Mcp))
        {
            var offered = available.Contains(skill.Id);
            Assert.Equal(McpCatalog.Proven(skill) && !McpCatalog.Unproven.Contains(skill.Id), offered);
        }
    }

    [Fact]
    public void Every_mcp_entry_in_the_skill_catalog_is_proven_or_named_as_unproven()
    {
        // A new MCP entry with nothing to check cannot arrive without someone naming it here and saying why in docs/MCP-CATALOG.md.
        foreach (var skill in SkillManager.BuiltInCatalog().Skills.Where(item => item.Kind == SkillKind.Mcp))
            Assert.True(McpCatalog.Proven(skill) || McpCatalog.Unproven.Contains(skill.Id),
                skill.Id + " records nothing to check and is not named among the unproven entries.");
    }

    [Fact]
    public void A_page_opened_for_a_value_is_named_in_the_sentence_that_opens_it()
    {
        foreach (var entry in Catalog.Servers.Where(item => (item.Manifest.Auth?.SetupUrl.Length ?? 0) > 0))
            Assert.False(string.IsNullOrWhiteSpace(entry.Manifest.Auth!.Note), $"{entry.Id} opens a page with nothing said about it.");
    }
}
