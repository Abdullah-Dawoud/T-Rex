using System.Text.Json;
using System.Text.RegularExpressions;

namespace Trex.Core.Skills;

/// <summary>One program a person uses, and the catalog servers that work with it.</summary>
public sealed class McpCatalogProgram
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    public string Group { get; set; } = "";
    public List<string> Keywords { get; set; } = [];
    /// <summary>Catalog skill ids for this program, in the order to show them. "builtin:" names a connection T-Rex ships itself.</summary>
    public List<string> Servers { get; set; } = [];
    /// <summary>One factual line about another way T-Rex already reaches this program; empty when there is nothing to add.</summary>
    public string Note { get; set; } = "";
}

public sealed class McpCatalogGroup
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    public string Summary { get; set; } = "";
}

/// <summary>The package an entry starts: npm or PyPI, pinned to an exact version.</summary>
public sealed class McpPackageRecord
{
    public string Kind { get; set; } = "";
    public string Name { get; set; } = "";
    public string Version { get; set; } = "";
}

public sealed class McpFileRecord
{
    public string Path { get; set; } = "";
    public string Sha256 { get; set; } = "";
    /// <summary>The licence identifier read from the file itself (MIT, Apache-2.0, MPL-2.0, GPL-3.0…).</summary>
    public string Spdx { get; set; } = "";
}

/// <summary>What was checked for one entry: the repository at a commit, its licence and README, and either the package it starts or the hosted
/// endpoint it connects to. Every entry carries one complete set of one of those two shapes.</summary>
public sealed class McpCatalogEvidence
{
    public string Repository { get; set; } = "";
    public string Commit { get; set; } = "";
    public McpPackageRecord? Package { get; set; }
    public McpFileRecord? License { get; set; }
    public McpFileRecord? Readme { get; set; }
    /// <summary>The hosted endpoint the entry connects to; empty for a server that starts a local package.</summary>
    public string Endpoint { get; set; } = "";
    public string Checked { get; set; } = "";
    /// <summary>
    /// "package-metadata" when the package registry itself names this repository; "readme-documents-package" when it does not and the
    /// repository's own README documents the package; "readme-documents-endpoint" when the repository's README documents the hosted endpoint
    /// the entry connects to.
    /// </summary>
    public string Binding { get; set; } = "";
}

public sealed class McpCatalogEntry
{
    public string Id { get; set; } = "";
    public List<string> Programs { get; set; } = [];
    /// <summary>"folder" or "file" when the server needs a path before it starts; empty when it starts on its own.</summary>
    public string PathArgument { get; set; } = "";
    /// <summary>
    /// One factual line about what the program needs before this works (a plug-in, a running app, a key from your own account).
    /// Setup facts live here and in docs/MCP-CATALOG.md. They are never a warning, a licence note or a caveat on the card.
    /// </summary>
    public string Setup { get; set; } = "";
    public SkillManifest Manifest { get; set; } = new();
    public McpCatalogEvidence Verify { get; set; } = new();
}

public sealed class McpCatalogFile
{
    public string Format { get; set; } = "";
    public int FormatVersion { get; set; }
    public string Updated { get; set; } = "";
    public string Source { get; set; } = "";
    public List<McpCatalogGroup> Groups { get; set; } = [];
    public List<McpCatalogProgram> Programs { get; set; } = [];
    public List<McpCatalogEntry> Servers { get; set; } = [];
}

/// <summary>
/// The MCP catalog: open-source servers for the programs people actually use, grouped by program rather than by server name.
///
/// Every entry carries the evidence it was accepted on: the repository, the commit it was read at, the licence file with its SHA-256 and the
/// identifier read from that file, the README hash, and the exact package version the entry starts. An entry that fails validation here is
/// dropped at load, one by one, so a broken entry never hides the rest and nothing unverified reaches the Tools page.
///
/// Selection rules, in the catalog's own words (docs/MCP-CATALOG.md): open source wherever a free open-source option exists, and every entry
/// says on its face whether it is free or paid, what the paid part is, and which account or key it needs and whose. Nothing is kept out for
/// cost. T-Rex never tells a person they may not use software they already own or pay for: a server that needs a plan is listed with that
/// plan named on its row, and with a free alternative beside it wherever one exists.
/// </summary>
public static partial class McpCatalog
{
    public const string ResourceName = "Trex.Core.Skills.mcp-catalog.json";
    public const string BridgeServerId = "builtin:autodesk-bridge";

    private static readonly Lazy<McpCatalogFile> Loaded = new(() => Load(out _), isThreadSafe: true);

    /// <summary>The catalog as shipped in this build, with entries that failed validation already removed.</summary>
    public static McpCatalogFile File => Loaded.Value;

    public static IReadOnlyList<McpCatalogGroup> Groups => File.Groups;
    public static IReadOnlyList<McpCatalogProgram> Programs => File.Programs;
    public static IReadOnlyList<McpCatalogEntry> Servers => File.Servers;

    /// <summary>The catalog's servers as ordinary skill manifests, so install, permissions, the gateway and the probe all work unchanged.</summary>
    public static IReadOnlyList<SkillManifest> Skills() => File.Servers.Select(entry => entry.Manifest).ToArray();

    public static McpCatalogEntry? Entry(string id) => File.Servers.FirstOrDefault(entry => entry.Id.Equals(id, StringComparison.Ordinal));

    /// <summary>
    /// Every server the Catalog tab can offer: the entries in this file, plus the MCP entries the skill catalog carries, which is where the
    /// browsers, the documentation servers and the rest live.
    /// </summary>
    public static IReadOnlySet<string> Available(IEnumerable<SkillManifest> skills)
    {
        var ids = new HashSet<string>(StringComparer.Ordinal) { BridgeServerId };
        foreach (var entry in File.Servers) ids.Add(entry.Id);
        // The rule is on the entry, not on the file it arrived in. An entry from this file was checked at load by Problems; an entry the
        // skill catalog carries is asked the same question here, so the other path into this tab cannot skip the check quietly.
        foreach (var skill in skills)
            if (skill.Kind == SkillKind.Mcp && Proven(skill)) ids.Add(skill.Id);
        return ids;
    }

    /// <summary>
    /// Whether an entry records what was checked, whichever file it lives in: a repository pinned to a commit, and the files read there.
    /// </summary>
    public static bool Proven(SkillManifest skill) =>
        skill.Source is { } source && source.Repository.Length > 0 && source.Commit.Length == 40 && source.Files.Count > 0;

    /// <summary>
    /// Servers the skill catalog carries that no repository can vouch for: a hosted service whose only published description is its own page.
    /// Named here so one cannot appear without a decision, and kept out of the Catalog tab because nothing about it can be checked.
    /// </summary>
    public static IReadOnlySet<string> Unproven { get; } = new HashSet<string>(StringComparer.Ordinal)
    {
        "microsoft-learn", "deepwiki", "linear-mcp",
        // The same hosted server as the row above, reached by signing in instead of with a key: still no repository, no commit and no
        // package to check, so it is named here rather than left looking verified.
        "linear-mcp-oauth",
        // The same kind: each provider's own hosted server, reached by signing in.
        "canva-mcp", "higgsfield-mcp",
    };

    /// <summary>Programs with at least one server the tab can show.</summary>
    public static IReadOnlyList<McpCatalogProgram> ProgramsWith(IReadOnlyCollection<string> available) =>
        File.Programs.Where(program => program.Servers.Any(id => available.Contains(id))).ToArray();

    /// <summary>
    /// A copy of the manifest with the person's path appended, for a server that cannot start without one (a folder to work in, or a
    /// database file). Copied through the serializer so a field added later is never silently dropped.
    /// </summary>
    public static SkillManifest WithPath(SkillManifest manifest, string path)
    {
        var copy = JsonSerializer.Deserialize<SkillManifest>(JsonSerializer.Serialize(manifest, Json.Compact), Json.Options)
            ?? throw new InvalidOperationException("The catalog entry could not be copied.");
        copy.Mcp ??= new McpSpec();
        if (!copy.Mcp.Args.Contains(path, StringComparer.Ordinal)) copy.Mcp.Args.Add(path);
        return copy;
    }

    /// <summary>Reads the embedded catalog and drops the entries that fail <see cref="Problems"/>.</summary>
    public static McpCatalogFile Load(out IReadOnlyList<string> skipped)
    {
        var problems = new List<string>();
        using var stream = typeof(McpCatalog).Assembly.GetManifestResourceStream(ResourceName);
        if (stream is null) { skipped = ["The MCP catalog is missing from this build."]; return new McpCatalogFile(); }
        McpCatalogFile file;
        try { file = JsonSerializer.Deserialize<McpCatalogFile>(stream, Json.Options) ?? new McpCatalogFile(); }
        catch (JsonException) { skipped = ["The MCP catalog is not valid JSON."]; return new McpCatalogFile(); }
        var valid = new List<McpCatalogEntry>();
        foreach (var entry in file.Servers)
        {
            var found = Problems(entry);
            if (found.Count == 0 && valid.All(other => other.Id != entry.Id)) valid.Add(entry);
            else problems.Add(entry.Id + ": " + string.Join(" ", found));
        }
        skipped = problems;
        // The program index spans both catalogs, so a heading may name a server this file does not carry because the skill catalog does.
        // Which headings the page shows is decided by ProgramsWith, against every server this build can actually offer. Pruning here would
        // throw a heading away before the other catalog had a chance to satisfy it, which is what emptied GitHub, Notion and the rest.
        return new McpCatalogFile
        {
            Format = file.Format, FormatVersion = file.FormatVersion, Updated = file.Updated, Source = file.Source,
            Groups = file.Groups, Programs = file.Programs, Servers = valid,
        };
    }

    [GeneratedRegex("^[A-Za-z0-9_.-]+/[A-Za-z0-9_.-]+$")]
    private static partial Regex RepositoryPattern();

    [GeneratedRegex("^[0-9a-f]{40}$")]
    private static partial Regex CommitPattern();

    [GeneratedRegex("^[0-9a-f]{64}$")]
    private static partial Regex Sha256Pattern();

    [GeneratedRegex("^[0-9]{4}-[0-9]{2}-[0-9]{2}$")]
    private static partial Regex DatePattern();

    [GeneratedRegex("^[A-Z][A-Z0-9_]{1,63}$")]
    private static partial Regex SecretNamePattern();

    /// <summary>Everything an entry must prove before it is offered. Empty means it is acceptable.</summary>
    public static List<string> Problems(McpCatalogEntry entry)
    {
        var problems = new List<string>();
        var manifest = entry.Manifest;
        var verify = entry.Verify;
        if (entry.Id.Length == 0 || !entry.Id.Equals(manifest.Id, StringComparison.Ordinal)) problems.Add("The entry id and the manifest id differ.");
        if (manifest.Kind != SkillKind.Mcp || manifest.Mcp is null) { problems.Add("It is not an MCP server."); return problems; }
        // An agent that never sees the card still has to understand the server before it calls it.
        if ((manifest.Guidance ?? "").Length < 40) problems.Add("The entry has no guidance for the agent that chooses it.");
        if (entry.Programs.Count == 0) problems.Add("It belongs to no program.");
        if (entry.PathArgument is not ("" or "folder" or "file")) problems.Add("The path argument is not folder or file.");
        // Cost is stated, not assumed. A server that needs a plan stays in the catalog and says on its row what the paid part is, so a
        // person can decide for themselves; what is not allowed is leaving the price to be found on the vendor's pricing page.
        if (manifest.Cost is not ("free" or "free-tier" or "paid")) problems.Add("The entry does not say whether it is free or paid.");
        else if (manifest.Cost != "free" && manifest.CostNote.Length < 20) problems.Add("The entry does not say what the paid part is.");
        var mcp = manifest.Mcp!;
        if (mcp.Transport == "stdio")
        {
            if (mcp.Command is not ("npx" or "uvx")) problems.Add("A local server must start from npx or uvx.");
            var package = entry.Verify.Package;
            if (package is null || package.Version.Length == 0 || package.Name.Length == 0) problems.Add("The package it starts is not recorded.");
            else if (!mcp.Args.Any(arg => arg.Equals($"{package.Name}@{package.Version}", StringComparison.Ordinal)
                    || arg.Equals($"{package.Name}=={package.Version}", StringComparison.Ordinal)))
                problems.Add("The command line does not pin the recorded package version.");
            if (mcp.Args.Any(arg => arg.IndexOfAny(['&', '|', ';', '<', '>', '`', '$', '\n']) >= 0)) problems.Add("An argument could be read by a shell.");
        }
        else if (mcp.Transport == "http")
        {
            // A hosted server starts no package. What it proves instead is the endpoint, and that the recorded one is the one it connects to.
            if (verify.Endpoint.Length == 0) problems.Add("The hosted endpoint is not recorded.");
            else if (!verify.Endpoint.Equals(mcp.Url, StringComparison.Ordinal)) problems.Add("The recorded endpoint is not the one the entry connects to.");
            if (verify.Package is not null) problems.Add("A hosted server starts no package.");
            if (verify.Binding != "readme-documents-endpoint") problems.Add("How the endpoint was tied to the repository is not recorded.");
        }
        else problems.Add("Unknown transport.");
        if (!RepositoryPattern().IsMatch(verify.Repository)) problems.Add("The repository is not recorded.");
        if (!CommitPattern().IsMatch(verify.Commit)) problems.Add("The repository is not pinned to a commit.");
        var license = verify.License;
        if (license is null || license.Path.Length == 0) problems.Add("The licence file is not recorded.");
        else
        {
            if (!Sha256Pattern().IsMatch(license.Sha256)) problems.Add("The licence file has no SHA-256.");
            if (license.Spdx.Length == 0) problems.Add("The licence was not identified.");
            if (manifest.License.Length > 0 && !manifest.License.Equals(license.Spdx, StringComparison.OrdinalIgnoreCase)) problems.Add("The manifest licence differs from the licence file.");
        }
        var readme = verify.Readme;
        if (readme is null || readme.Path.Length == 0 || !Sha256Pattern().IsMatch(readme.Sha256)) problems.Add("The README hash is not recorded.");
        if (!DatePattern().IsMatch(verify.Checked)) problems.Add("The date it was checked is not recorded.");
        if (verify.Binding is not ("package-metadata" or "readme-documents-package" or "readme-documents-endpoint")) problems.Add("How the entry was tied to the repository is not recorded.");
        if (mcp.SecretEnv.Any(name => !SecretNamePattern().IsMatch(name))) problems.Add("A setting name is not valid.");
        if (manifest.Auth is { Type: SkillAuthType.ApiKey } auth && !mcp.SecretEnv.Contains(auth.Secret)) problems.Add("The account key is not one of the server's settings.");
        if (manifest.Auth is not null && !manifest.Permissions.Contains(SkillPermission.Mcp)) problems.Add("A server that needs an account must declare the MCP permission.");
        return problems;
    }
}
