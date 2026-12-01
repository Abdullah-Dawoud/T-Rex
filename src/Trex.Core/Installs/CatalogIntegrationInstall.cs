using System.Security.Cryptography;
using System.Text;
using Trex.Core.Integrations;

namespace Trex.Core.Installs;

/// <summary>Steps for installing an entry of T-Rex's own integration catalog through <see cref="InstallPipeline"/>.</summary>
public static class CatalogIntegrationInstall
{
    /// <summary>The identity of a catalog entry: what it is and exactly what its installer runs. It stands in for a content hash because the catalog ships the definition, not the files.</summary>
    public static string DefinitionHash(IntegrationEntry entry) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(entry.Id + "\n" + entry.Name + "\n" + entry.InstallCommandText))).ToLowerInvariant();

    public static InstallRequest RequestFor(IntegrationEntry entry, string requestedBy) =>
        new(InstallKind.Integration, entry.Id, entry.Name, entry.InstallUrl ?? "", requestedBy);

    public static InstallActions Actions(IntegrationManager integrations) => new()
    {
        PrepareAsync = (request, _) =>
        {
            var entry = IntegrationCatalog.Get(request.Id) ?? throw new InvalidOperationException("That tool is not in T-Rex's catalog.");
            return Task.FromResult(new PreparedInstall("catalog", DefinitionHash(entry), [entry.InstallCommandText]));
        },
        InstallAsync = async (request, prepared, token) =>
        {
            var entry = IntegrationCatalog.Get(request.Id) ?? throw new InvalidOperationException("That tool is not in T-Rex's catalog.");
            if (!string.Equals(DefinitionHash(entry), prepared.ContentHash, StringComparison.OrdinalIgnoreCase))
                throw new InstallVerificationException("The catalog entry changed after it was verified.");
            var result = await integrations.InstallAsync(entry, null, token).ConfigureAwait(false);
            if (!result.Succeeded) throw new InvalidOperationException(result.Message);
            return new InstalledContent(prepared.ContentHash, entry.Id);
        },
        UninstallAsync = (_, _) => Task.CompletedTask,
    };
}
