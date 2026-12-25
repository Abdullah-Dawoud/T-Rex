using Trex.Core.Integrations;

namespace Trex.Core.Installs;

/// <summary>Steps for installing an entry of T-Rex's own integration catalog through <see cref="InstallPipeline"/>.</summary>
public static class CatalogIntegrationInstall
{
    /// <summary>
    /// What the entry's installer may download: the per-file SHA-256 hashes of its pip requirements or npm lock, its exact winget version, or its
    /// skill commit. Skill entries add the hash of the files themselves once they are downloaded (see <see cref="Actions"/>).
    /// </summary>
    public static string DefinitionHash(IntegrationEntry entry) => IntegrationPins.DefinitionHash(entry);

    public static InstallRequest RequestFor(IntegrationEntry entry, string requestedBy) =>
        new(InstallKind.Integration, entry.Id, entry.Name, entry.InstallUrl ?? "", requestedBy);

    public static InstallActions Actions(IntegrationManager integrations, Platform.ComputerProfile? computer = null) => new()
    {
        PrepareAsync = async (request, token) =>
        {
            var entry = IntegrationCatalog.Get(request.Id) ?? throw new InvalidOperationException("That tool is not in T-Rex's catalog.");
            if (IntegrationPins.Problem(entry) is { } unpinned) throw new InvalidOperationException(unpinned);
            // Skills are hashed from the files at the pinned commit, so the dialog shows the hash of what will really be registered.
            var hash = entry.SkillFolders.Count > 0
                ? IntegrationManager.SkillsContentHash(entry, await integrations.StageSkillsAsync(entry, token).ConfigureAwait(false))
                : DefinitionHash(entry);
            return new PreparedInstall(IntegrationPins.Pin(entry), hash, [entry.InstallCommandText])
                { Size = computer is null ? "" : ToolFits.For(entry, computer).Line };
        },
        InstallAsync = async (request, prepared, token) =>
        {
            var entry = IntegrationCatalog.Get(request.Id) ?? throw new InvalidOperationException("That tool is not in T-Rex's catalog.");
            IReadOnlyDictionary<string, string>? expected = null;
            if (entry.SkillFolders.Count > 0)
            {
                expected = await integrations.StageSkillsAsync(entry, token).ConfigureAwait(false);
                if (!string.Equals(IntegrationManager.SkillsContentHash(entry, expected), prepared.ContentHash, StringComparison.OrdinalIgnoreCase))
                    throw new InstallVerificationException("The skill files at the pinned commit no longer match the hash that was verified.");
            }
            else if (!string.Equals(DefinitionHash(entry), prepared.ContentHash, StringComparison.OrdinalIgnoreCase))
                throw new InstallVerificationException("The catalog entry changed after it was verified.");
            var result = await integrations.InstallAsync(entry, null, token, expected).ConfigureAwait(false);
            if (!result.Succeeded) throw new InvalidOperationException(result.Message);
            // Already present: nothing was downloaded, so there is nothing new to verify and the verified definition stands.
            if (result.AlreadyPresent) return new InstalledContent(prepared.ContentHash, entry.Id);
            // Otherwise the hash comes from what the installer really used and checked. An empty or different hash makes the pipeline roll back.
            return new InstalledContent(result.ContentHash, entry.Id);
        },
        UninstallAsync = async (record, token) =>
        {
            if (IntegrationCatalog.Get(record.Id) is not { } entry)
                throw new IOException(record.Name + " is no longer in T-Rex's catalog, so T-Rex could not remove it.");
            var removal = await integrations.UninstallAsync(entry, token).ConfigureAwait(false);
            if (!removal.Succeeded) throw new IOException(removal.Message);
        },
    };
}
