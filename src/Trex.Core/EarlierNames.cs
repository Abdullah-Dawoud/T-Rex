namespace Trex.Core;

/// <summary>
/// The name versions before 3.1 used inside the user's own files: a settings key, the snapshot folder in a repository, saved keys, imported
/// chats and the start-with-system entry. It is only recognised here, so that nothing a person saved is lost; every new file carries T-Rex's
/// own name, and an old one gets it the next time it is written.
/// </summary>
internal static class EarlierNames
{
    /// <summary>The provider name of imported chats, the keyring service on Linux and the start entry.</summary>
    public const string Short = "agex";

    /// <summary>Snapshots taken before an agent worked. Sessions remember the full reference, so undo still finds them.</summary>
    public const string SnapshotRefs = "refs/agex/snapshots/";

    /// <summary>The label of the macOS start entry.</summary>
    public const string MacStartLabel = "com.agex.desktop";

    /// <summary>
    /// One of the inputs hashed into the local search model's fingerprint. Saved vectors are matched by that fingerprint, so another text here
    /// would make every one of them useless.
    /// </summary>
    public const string EmbeddingRecipe = "agex-xlmr-mean-l2-v1";

    private const string ModelsAgent = "\"agex-models\"";

    /// <summary>The provider of an imported chat under its current name.</summary>
    public static string Provider(string name) => name == Short ? Memory.TrexSessionImporter.Name : name;

    /// <summary>The text of a saved JSON file with the T-Rex Models agent under its current id.</summary>
    public static string Upgrade(string json) =>
        json.Contains(ModelsAgent, StringComparison.Ordinal) ? json.Replace(ModelsAgent, "\"" + Agents.ProviderAdapter.AgentId + "\"", StringComparison.Ordinal) : json;
}
