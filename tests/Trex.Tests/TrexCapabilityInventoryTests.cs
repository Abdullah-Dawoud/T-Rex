using Trex.Core.Connections;
using Trex.Core.Skills;
using Trex.Core.Teams;
using System.Text.Json;

namespace Trex.Tests;

public sealed class TrexCapabilityInventoryTests
{
    [Fact]
    public void Every_built_in_capability_has_valid_static_metadata_and_references()
    {
        using var box = new Sandbox("capability-inventory");
        var core = box.Core();
        var catalog = SkillManager.BuiltInCatalog();
        Assert.Equal(catalog.Skills.Count, catalog.Skills.Select(skill => skill.Id).Distinct().Count());
        foreach (var skill in catalog.Skills) Assert.Empty(SkillManager.ValidateManifest(skill, true));
        // A reference names a tool id, and an id resolves in both catalogues: the inventory checks the references against the
        // whole set the app can resolve, not against the skill catalog alone.
        var ids = catalog.Skills.Concat(McpCatalog.Skills()).Select(skill => skill.Id).ToHashSet(StringComparer.Ordinal);
        foreach (var pack in catalog.Packs) Assert.All(pack.Skills, id => Assert.Contains(id, ids));
        foreach (var connection in ConnectionCatalog.All)
            foreach (var id in connection.SkillIds ?? []) Assert.True(ids.Contains(id) || id == AutodeskBridge.SkillId, $"Unknown catalog reference: {connection.Id}/{id}");
        foreach (var (team, connections) in ConnectionCatalog.ForTeam)
        {
            Assert.NotNull(JobTeamCatalog.Get(team));
            Assert.All(connections, id => Assert.NotNull(ConnectionCatalog.Get(id)));
        }

        // Explicit opt-in writes an exhaustive local source audit, never account state.
        if (Environment.GetEnvironmentVariable("TREX_CAPABILITY_AUDIT_OUTPUT") is { Length: > 0 } destination)
        {
            var entries = catalog.Skills.Select(skill => new
            {
                skill.Id, skill.Name, Kind = skill.Kind.ToString(), skill.Description, skill.Version,
                skill.Homepage, Trust = skill.Trust.ToString(), skill.LastUpdated, skill.RequiredTools,
                skill.SupportedPlatforms, skill.SupportedAgents,
                Runtime = skill.Mcp is null ? null : new { skill.Mcp.Transport, skill.Mcp.Command, skill.Mcp.Args, skill.Mcp.Url },
                Account = new { Required = skill.RequiresAccount, Method = skill.Auth?.Type.ToString() ?? "None", skill.Auth?.Label,
                    skill.Auth?.Note, skill.Auth?.SetupUrl, DeclaredSecrets = skill.Mcp?.SecretEnv ?? [],
                    SafeCheckDeclared = skill.Auth?.Test is not null },
                Permissions = skill.Permissions.Select(permission => permission.ToString()).ToArray(),
                InstructionIntegrity = skill.Source is null ? null : new { skill.Source.Repository, skill.Source.Commit,
                    Files = skill.Source.Files.Count + skill.Source.ExtraFiles.Count, Bytes = skill.Source.Files.Sum(file => file.Size) + skill.Source.ExtraFiles.Sum(file => file.Size) },
                EligibleAdapters = core.Registry.Adapters.Where(adapter => SkillManager.ProviderCompatible(skill, adapter)).Select(adapter => adapter.Id).ToArray(),
                RecommendedTeams = JobTeamCatalog.All.Where(team => team.Requirements.Any(requirement => requirement.Id == skill.Id)).Select(team => team.Id).ToArray(),
                ValidationProblems = SkillManager.ValidateManifest(skill, true),
                LiveStatus = "Not checked: static audit only; no install, account, network or provider call",
            }).ToArray();
            var report = new
            {
                Scope = "All built-in capability metadata and relationships; no user profile or credential inspection",
                CatalogUpdated = catalog.Updated, Entries = entries,
                Packs = catalog.Packs,
                Connections = ConnectionCatalog.All.Select(connection => new { connection.Id, connection.Name, connection.Category,
                    Method = connection.Method.ToString(), connection.How, connection.ProgramId, connection.SkillIds,
                    connection.Homepage, connection.RegistryQuery, connection.Cost, connection.WebUrl,
                    MissingReferences = (connection.SkillIds ?? []).Where(id => !ids.Contains(id) && id != AutodeskBridge.SkillId).ToArray() }).ToArray(),
                Adapters = core.Registry.Adapters.Select(adapter => new { adapter.Id, adapter.Name, Capabilities = adapter.Capabilities.Select(capability => capability.ToString()).ToArray() }).ToArray(),
                Departments = JobTeamCatalog.All.Select(team => new { team.Id, team.Name, Requirements = team.Requirements.Select(requirement => new {
                    Kind = requirement.Kind.ToString(), requirement.Id, Level = requirement.Level.ToString(), requirement.Why,
                    StaticReferenceKnown = requirement.Kind != RequirementKind.Skill || ids.Contains(requirement.Id) || requirement.Id == AutodeskBridge.SkillId,
                }).ToArray() }).ToArray(),
            };
            Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(destination))!);
            File.WriteAllText(destination, JsonSerializer.Serialize(report, new JsonSerializerOptions { WriteIndented = true }));
        }
    }
}
