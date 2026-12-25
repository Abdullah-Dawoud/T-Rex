using System.Security.Cryptography;
using System.Text;
using Trex.Core.Connections;
using Trex.Core.Downloads;
using Trex.Core.Skills;

namespace Trex.Core.Installs;

/// <summary>Steps for installing a skill of T-Rex's own catalog through <see cref="InstallPipeline"/>, for instance when an agent asks for it in the middle of its work.</summary>
public static class CatalogSkillInstall
{
    public static InstallRequest RequestFor(SkillManifest skill, string requestedBy) => new(InstallKind.Skill, skill.Id, skill.Name, skill.Homepage, requestedBy);

    /// <summary>What the skill's install may download: its commit and the SHA-256 the catalog lists for each file.</summary>
    internal static string DefinitionHash(SkillSource source) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(string.Join('\n',
        source.Files.Select(file => file.Path + " " + file.Sha256).Concat(source.ExtraFiles.Select(file => file.To + " " + file.Sha256)).Prepend(source.Commit))))).ToLowerInvariant();

    public static InstallActions Actions(SkillManager skills, ReviewStagedSkill? review = null) => new()
    {
        PrepareAsync = (request, _) =>
        {
            var source = Source(skills, request.Id).Source!;
            return Task.FromResult(new PreparedInstall(source.Commit, DefinitionHash(source),
                ["Nothing runs when it is installed. Its instructions go to agents, and a script it contains runs only when an agent runs it and your permissions allow it."])
                { Size = PackageSize.Text(source.Files.Sum(file => file.Size) + source.ExtraFiles.Sum(file => file.Size)) });
        },
        InstallAsync = async (request, prepared, token) =>
        {
            var manifest = Source(skills, request.Id);
            // SkillManager checks every file against the SHA-256 in the catalog before it registers the skill.
            var installed = await skills.InstallAsync(manifest, null, null, token, review).ConfigureAwait(false);
            return new InstalledContent(DefinitionHash(manifest.Source!), installed.Id);
        },
        UninstallAsync = (record, _) =>
        {
            if (record.LocalId.Length > 0) skills.Remove(record.LocalId);
            return Task.CompletedTask;
        },
    };

    private static SkillManifest Source(SkillManager skills, string id) =>
        skills.ManifestOf(id) is { Source.Commit.Length: > 0 } manifest ? manifest : throw new InvalidOperationException("That skill is not in T-Rex's catalog with a pinned source.");
}

/// <summary>Steps for installing one of the large programs T-Rex keeps itself (Blender, FreeCAD, OpenSCAD) through <see cref="InstallPipeline"/>.</summary>
public static class ProductionToolInstall
{
    public static InstallRequest RequestFor(ProductionTool tool, string requestedBy) => new(InstallKind.ProductionTool, tool.Id, tool.Name, tool.Source, requestedBy);

    public static InstallActions Actions(ProductionTools tools) => new()
    {
        PrepareAsync = (request, _) =>
        {
            var pin = Pin(request.Id);
            return Task.FromResult(new PreparedInstall(pin.Version, pin.Sha256, ["download " + pin.Source])
                { Size = PackageSize.Text(ProductionTools.DownloadBytes(pin)) + " download" });
        },
        InstallAsync = async (request, _, token) =>
        {
            await tools.InstallAsync(request.Id, token).ConfigureAwait(false); // refuses an archive whose SHA-256 is not the pinned one
            return new InstalledContent(Pin(request.Id).Sha256, request.Id);
        },
        UninstallAsync = (record, token) => tools.RemoveAsync(record.Id, token),
    };

    private static PortableProductionPackage Pin(string id) =>
        ProductionTools.FindDefinition(id)?.Portable ?? throw new InvalidOperationException("T-Rex can't install this program itself.");
}
