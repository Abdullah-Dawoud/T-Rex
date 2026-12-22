using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Trex.Core.Agents;
using Trex.Core.Connections;
using Trex.Core.Platform;
using Trex.Core.Runtime;
using Trex.Core.Downloads;

namespace Trex.Core.Skills;

public sealed class SkillException(string message, string stage = "", string nextAction = "", bool retryable = false) : Exception(message)
{
    public string Stage { get; } = stage;
    public string NextAction { get; } = nextAction;
    public bool Retryable { get; } = retryable;
}

public sealed record InstallProgress(string Step, int Done, int Total);

public sealed record CompatibilityReport(bool Installable, IReadOnlyList<string> Problems, IReadOnlyList<string> Warnings);

/// <summary>
/// Installs, verifies, updates and removes skills. T-Rex itself never executes
/// skill content: instruction skills are offered to agents as SKILL.md files,
/// and MCP skills are handed to agents that support MCP. Every download is
/// checked against a pinned SHA-256 before it is installed.
/// </summary>
public sealed partial class SkillManager
{
    public static bool RemovedCapability(string id) => id.Equals("serena", StringComparison.OrdinalIgnoreCase) || id.Equals("serena-agent", StringComparison.OrdinalIgnoreCase);
    public const string StartupFailurePrefix = "This skill was disabled because it failed during startup";
    private const long MaxTotalBytes = 20 * 1024 * 1024;
    private const int MaxFiles = 400;
    private static readonly HttpClient Http = CreateHttp();
    private readonly IPlatformService _platform;
    private readonly TrexLog? _log;
    private readonly HttpClient _downloads;
    private readonly DownloadManager? _downloadManager;
    private readonly object _lock = new();
    private readonly SemaphoreSlim _fileCacheGate = new(1);

    public SkillManager(IPlatformService platform, TrexLog? log = null, bool safeMode = false, HttpClient? downloads = null, DownloadManager? downloadManager = null)
    {
        _platform = platform;
        _log = log;
        _downloads = downloads ?? Http;
        _downloadManager = downloadManager;
        SafeMode = safeMode;
    }

    /// <summary>In safe mode no installed skill is offered to agents.</summary>
    public bool SafeMode { get; }
    private string Root => _platform.Paths.Skills;
    internal string SetupJobsDirectory => Path.Combine(Root, "setup-jobs");
    internal bool HasManagedPackage(string id) => IdPattern().IsMatch(id) && Directory.Exists(Path.Combine(_platform.Paths.DataRoot, "tools", id));
    private string RegistryPath => Path.Combine(Root, "installed.json");

    private static HttpClient CreateHttp()
    {
        var client = new HttpClient(new SocketsHttpHandler { AllowAutoRedirect = false, AutomaticDecompression = DecompressionMethods.All })
        {
            Timeout = TimeSpan.FromSeconds(60),
        };
        client.DefaultRequestHeaders.UserAgent.ParseAdd($"Trex/{TrexInfo.Version}");
        return client;
    }

    // ----------------------------------------------------------- catalog

    /// <summary>The built-in curated catalog (always available offline).</summary>
    public static SkillCatalog BuiltInCatalog()
    {
        using var stream = typeof(SkillManager).Assembly.GetManifestResourceStream("Trex.Core.Skills.skills-catalog.json")
            ?? throw new InvalidOperationException("The built-in skill catalog is missing.");
        var catalog = JsonSerializer.Deserialize<SkillCatalog>(stream, Json.Options) ?? new SkillCatalog();
        catalog.Skills.AddRange(BundledWorkflows.Catalog());
        catalog.Skills.AddRange(ReviewedSkillPackages.Catalog());
        catalog.Skills.AddRange(SpecKitPackage.Catalog());
        // The MCP catalog is a second catalog, not a part of this one: it is read where the Catalog tab builds its rows, so a server has
        // exactly one owner and one id. Folding it in here made this catalog claim the same servers as the other file, which is what the
        // duplicate-id check in McpCatalogTests exists to catch.
        catalog.Skills.RemoveAll(skill => RemovedCapability(skill.Id));
        foreach (var pack in catalog.Packs) pack.Skills.RemoveAll(RemovedCapability);
        return catalog;
    }

    /// <summary>
    /// The valid catalog: the one built into this T-Rex release. A catalog file on disk is never used, because nothing can
    /// verify it: its pinned commits and file hashes are what downloads are checked against, so an unverified file must not supply them.
    /// </summary>
    /// <remarks>
    /// The catalog is an embedded resource, so it is parsed and validated once per manager and reused; the Skills page
    /// asks for it on every search keystroke. A race between two first calls only builds it twice.
    /// </remarks>
    /// <summary>The skill catalog alone: use this to LIST skills. To RESOLVE an id, use ManifestOf, which reads both catalogues.</summary>
    public SkillCatalog Catalog() => _catalog ??= WithoutBrokenEntries(BuiltInCatalog());

    private SkillCatalog? _catalog;

    /// <summary>
    /// Drops catalog entries that fail validation, one by one, so a single broken
    /// entry never hides the rest of the catalog. Packs keep only known skills.
    /// </summary>
    public SkillCatalog WithoutBrokenEntries(SkillCatalog catalog)
    {
        var valid = new List<SkillManifest>();
        foreach (var skill in catalog.Skills)
        {
            var problems = ValidateManifest(skill, fromCatalog: true);
            if (problems.Count == 0 && valid.All(existing => existing.Id != skill.Id)) valid.Add(skill);
            else _log?.Write("skill_catalog_entry_skipped", new { id = skill.Id, problems });
        }
        var ids = valid.Select(skill => skill.Id).ToHashSet();
        var packs = catalog.Packs.Select(pack => new SkillPack { Id = pack.Id, Name = pack.Name, Description = pack.Description, Skills = pack.Skills.Where(ids.Contains).ToList() })
            .Where(pack => pack.Skills.Count > 0).ToList();
        return new SkillCatalog { Format = catalog.Format, FormatVersion = catalog.FormatVersion, Updated = catalog.Updated, Source = catalog.Source, Skills = valid, Packs = packs };
    }

    /// <summary>
    /// Every manifest this build can offer, from both catalogs: the skill catalog's entries and the MCP catalog's servers. A tool id resolves
    /// the same way on every page, so a server that lives in the MCP catalog cannot make a lookup come back empty on a page that reads the
    /// skill catalog.
    /// </summary>
    /// <summary>Both catalogues: use this to RESOLVE an id or to say what an agent can use, never to list skills on a page.</summary>
    public IReadOnlyList<SkillManifest> Everything() => Catalog().Skills.Concat(McpCatalog.Skills()).ToArray();

    /// <summary>One manifest from either catalog, by id; null when this build carries no such tool.</summary>
    public SkillManifest? ManifestOf(string id) => Everything().FirstOrDefault(skill => skill.Id.Equals(id, StringComparison.Ordinal));

    [GeneratedRegex("^[a-z0-9][a-z0-9-]{1,62}$")]
    private static partial Regex IdPattern();

    [GeneratedRegex("^[0-9a-f]{64}$")]
    private static partial Regex Sha256Pattern();

    [GeneratedRegex("^[0-9a-f]{40}$")]
    private static partial Regex CommitPattern();

    [GeneratedRegex(@"^[A-Za-z0-9_.\-]+/[A-Za-z0-9_.\-]+$")]
    private static partial Regex RepositoryPattern();

    /// <summary>Checks a manifest before anything is downloaded. Returns the problems found.</summary>
    public static List<string> ValidateManifest(SkillManifest manifest) => ValidateManifest(manifest, fromCatalog: false);

    /// <param name="fromCatalog">Catalog entries must always be pinned to a commit with a checksum per file, whatever their trust level.</param>
    public static List<string> ValidateManifest(SkillManifest manifest, bool fromCatalog)
    {
        var problems = new List<string>();
        if (!Enum.IsDefined(manifest.Kind) || !Enum.IsDefined(manifest.Trust)) problems.Add("Unknown skill kind or trust level.");
        if (manifest.Permissions.Any(permission => !Enum.IsDefined(permission))) problems.Add("Unknown skill permission.");
        if (manifest.Permissions.Distinct().Count() != manifest.Permissions.Count) problems.Add("Duplicate skill permissions.");
        if (RemovedCapability(manifest.Id)) problems.Add("This capability was removed from T-Rex. Retain legacy data for cleanup; it cannot run.");
        if (!IdPattern().IsMatch(manifest.Id)) problems.Add("The skill id is not valid.");
        if (string.IsNullOrWhiteSpace(manifest.Name) || manifest.Name.Length > 80) problems.Add("The skill name is missing or too long.");
        // The agent chooses in Auto and Full access, so a catalog entry without a description written for that choice is not offered.
        if (fromCatalog && string.IsNullOrWhiteSpace(manifest.Guidance)) problems.Add("The entry has no guidance for the agent that chooses it.");
        if (manifest.Auth is { } auth) problems.AddRange(ValidateAuth(manifest, auth));
        if (fromCatalog && manifest.Kind == SkillKind.Instructions && manifest.Source is null) problems.Add("The skill has no source.");
        // An instruction skill is always checked this way. An MCP entry that records what was checked is held to the same shape, without the
        // SKILL.md an instruction skill needs, so a server cannot carry half an evidence block.
        if ((manifest.Kind == SkillKind.Instructions && (fromCatalog || manifest.Source is not null || manifest.Trust is SkillTrust.Curated or SkillTrust.Verified))
            || (fromCatalog && manifest.Kind == SkillKind.Mcp && manifest.Source is not null))
        {
            var source = manifest.Source;
            if (source is null) { problems.Add("The skill has no source."); return problems; }
            if (!RepositoryPattern().IsMatch(source.Repository)) problems.Add("The source repository is not valid.");
            if (!CommitPattern().IsMatch(source.Commit)) problems.Add("The source is not pinned to a commit.");
            if (source.BasePath.Length > 0 && SafeArchive.SafeRelativePath(source.BasePath) is null) problems.Add("The source path is not valid.");
            if (source.Files.Count == 0 || source.Files.Count + source.ExtraFiles.Count > MaxFiles) problems.Add("The skill has no files or too many files.");
            if (manifest.Kind == SkillKind.Instructions && !source.Files.Any(file => file.Path == "SKILL.md")) problems.Add("The skill has no SKILL.md.");
            if (source.Files.Sum(file => (decimal)file.Size) + source.ExtraFiles.Sum(file => (decimal)file.Size) > MaxTotalBytes) problems.Add("The skill is too large.");
            foreach (var file in source.Files)
            {
                if (file.Size < 0 || file.Size > SafeArchive.MaxEntryBytes) problems.Add($"Invalid file size: {file.Path}");
                if (SafeArchive.SafeRelativePath(file.Path) is null) problems.Add($"Unsafe file path: {file.Path}");
                if (!Sha256Pattern().IsMatch(file.Sha256)) problems.Add($"Missing checksum for {file.Path}");
            }
            foreach (var extra in source.ExtraFiles)
            {
                if (extra.Size < 0 || extra.Size > SafeArchive.MaxEntryBytes) problems.Add($"Invalid file size: {extra.From}");
                if (SafeArchive.SafeRelativePath(extra.From) is null || SafeArchive.SafeRelativePath(extra.To) is null) problems.Add($"Unsafe file path: {extra.From}");
                if (!Sha256Pattern().IsMatch(extra.Sha256)) problems.Add($"Missing checksum for {extra.From}");
            }
            var targets = source.Files.Select(file => file.Path).Concat(source.ExtraFiles.Select(file => file.To))
                .Select(path => SafeArchive.SafeRelativePath(path) ?? path).ToArray();
            if (targets.Distinct(StringComparer.OrdinalIgnoreCase).Count() != targets.Length) problems.Add("Duplicate destination file paths are not allowed.");
        }
        if (manifest.Kind == SkillKind.Mcp)
        {
            var mcp = manifest.Mcp;
            if (mcp is null) problems.Add("The MCP skill has no server definition.");
            else if (mcp.Transport == "http")
            {
                if (!Uri.TryCreate(mcp.Url, UriKind.Absolute, out var url) || url.Scheme != Uri.UriSchemeHttps) problems.Add("Hosted MCP servers must use https.");
            }
            else if (mcp.Transport == "stdio")
            {
                if (string.IsNullOrWhiteSpace(mcp.Command) || mcp.Command.IndexOfAny(['&', '|', ';', '<', '>', '`', '$', '\n']) >= 0) problems.Add("The MCP command is not valid.");
            }
            else problems.Add("Unknown MCP transport.");
            if (mcp is not null && mcp.SecretEnv.Any(name => !Regex.IsMatch(name, "^[A-Z][A-Z0-9_]{1,63}$"))) problems.Add("A secret name is not valid.");
            if (mcp is not null && mcp.SecretHeaders.Any(header => !RemoteMcpCredentials.IsHeaderName(header.Key) || !mcp.SecretEnv.Contains(header.Value)))
                problems.Add("A named header is not valid or its secret is not declared.");
        }
        return problems;
    }

    private static IEnumerable<string> ValidateAuth(SkillManifest manifest, SkillAuth auth)
    {
        static bool IsHttps(string url) => Uri.TryCreate(url, UriKind.Absolute, out var uri) && uri.Scheme == Uri.UriSchemeHttps;
        if (auth.SetupUrl.Length > 0 && !IsHttps(auth.SetupUrl)) yield return "The account setup link must use https.";
        if (auth.Type == SkillAuthType.ApiKey)
        {
            var secrets = manifest.Mcp?.SecretEnv ?? [];
            if (auth.Secret.Length == 0 || !secrets.Contains(auth.Secret)) yield return "The account key is not one of the skill's declared secrets.";
            if (auth.Test is { } test)
            {
                if (!IsHttps(test.Url)) yield return "The connection test must use https.";
                if (!Regex.IsMatch(test.Header, "^[A-Za-z][A-Za-z0-9-]{1,40}$") || test.ExtraHeaders.Keys.Any(key => !Regex.IsMatch(key, "^[A-Za-z][A-Za-z0-9-]{1,40}$"))) yield return "The connection test headers are not valid.";
            }
        }
        if (auth.Type == SkillAuthType.CliLogin)
        {
            // The login command must be one of the skill's declared tools with plain word arguments:
            // catalog metadata can never become an arbitrary command line.
            if (!manifest.RequiredTools.Contains(auth.LoginTool) || !Regex.IsMatch(auth.LoginTool, "^[a-z][a-z0-9-]{1,30}$")) yield return "The sign-in tool is not one of the skill's tools.";
            if (auth.LoginArgs.Count > 4 || auth.LoginArgs.Any(arg => !Regex.IsMatch(arg, "^[a-z][a-z0-9-]{0,30}$"))) yield return "The sign-in command is not valid.";
        }
    }

    // ------------------------------------------------------------ readiness

    /// <summary>Tools a skill may need, with the official page for installing each one.</summary>
    public static ToolRequirement Tool(string id) => id switch
    {
        "node" => new(id, "Node.js (npx)", "https://nodejs.org/en/download"),
        "uv" => new(id, "uv (uvx)", "https://docs.astral.sh/uv/getting-started/installation/"),
        "python" => new(id, "Python 3", "https://www.python.org/downloads/"),
        "gh" => new(id, "GitHub CLI (gh)", "https://cli.github.com/"),
        "git" => new(id, "Git", "https://git-scm.com/downloads"),
        "vercel" => new(id, "Vercel CLI", "https://vercel.com/docs/cli"),
        "netlify" => new(id, "Netlify CLI", "https://docs.netlify.com/cli/get-started/"),
        "wrangler" => new(id, "Cloudflare Wrangler", "https://developers.cloudflare.com/workers/wrangler/install-and-update/"),
        "render" => new(id, "Render CLI", "https://render.com/docs/cli"),
        "dotnet" => new(id, ".NET SDK", "https://dotnet.microsoft.com/download"),
        "semgrep" => new(id, "Semgrep", "https://semgrep.dev/docs/getting-started/quickstart"),
        "codeql" => new(id, "CodeQL CLI", "https://docs.github.com/en/code-security/codeql-cli/getting-started-with-the-codeql-cli/setting-up-the-codeql-cli"),
        "chrome" => new(id, "Google Chrome", "https://www.google.com/chrome/"),
        _ => new(id, id, ""),
    };

    [ThreadStatic] private static Dictionary<string, string?>? _toolsSeen;

    /// <summary>
    /// Looks each program up once until the result is disposed, on this thread only. Listing the whole catalog asks for the same few programs
    /// hundreds of times, and every question walks the search path on disk.
    /// </summary>
    public static IDisposable LookUpToolsOnce()
    {
        var outer = _toolsSeen;
        _toolsSeen ??= new(StringComparer.Ordinal);
        return new ToolLookup(outer);
    }

    private sealed class ToolLookup(Dictionary<string, string?>? outer) : IDisposable
    {
        public void Dispose() => _toolsSeen = outer;
    }

    private string? FindTool(string id)
    {
        if (_toolsSeen is not { } seen) return LocateTool(id);
        return seen.TryGetValue(id, out var known) ? known : seen[id] = LocateTool(id);
    }

    private string? LocateTool(string id)
    {
        var command = id switch { "node" => "npx", "uv" => "uvx", "python" => _platform.Os == OsKind.Windows ? "python" : "python3", _ => id };
        if (_platform.FindExecutable(command) is { } found) return found;
        if (id == "chrome")
        {
            var candidates = _platform.Os switch
            {
                OsKind.Windows => new[] { Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "Google", "Chrome", "Application", "chrome.exe"), Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Google", "Chrome", "Application", "chrome.exe") },
                OsKind.MacOS => ["/Applications/Google Chrome.app"],
                _ => [],
            };
            return candidates.FirstOrDefault(path => File.Exists(path) || Directory.Exists(path)) ?? _platform.FindExecutable("google-chrome");
        }
        return null;
    }

    /// <summary>Full path of a skill tool (for "node" this is npx), or null when it is not installed.</summary>
    public string? ToolPath(string id) => FindTool(id);

    public IReadOnlyList<ToolRequirement> MissingTools(SkillManifest manifest) =>
        manifest.RequiredTools.Where(tool => !string.IsNullOrWhiteSpace(tool) && FindTool(tool) is null).Select(Tool).ToList();

    /// <summary>
    /// Whether the account this skill needs is connected: for a pasted key or for a sign-in, that a token is actually stored under
    /// <see cref="AccountSecretName"/>. A skill that declares a sign-in needs the token whatever its auth type says, so one that declares
    /// OAuth never reads as connected before anyone has signed in.
    /// </summary>
    public bool HasAccountKey(string skillId, SkillManifest manifest) =>
        manifest.Auth is not { } auth || (auth.Type != SkillAuthType.ApiKey && auth.OAuth is null)
        || !string.IsNullOrEmpty(_platform.SecureStore.Get(SecretKey(skillId, AccountSecretName(auth))));

    /// <summary>The name an account's key or token is stored under: its own secret name, or the shared access-token name for a sign-in that names none.</summary>
    public static string AccountSecretName(SkillAuth auth) =>
        auth.Secret.Length > 0 ? auth.Secret : auth.OAuth is not null ? Trex.Core.Connections.McpOAuthStore.AccessToken : "";

    /// <summary>The one thing the user should do next for this skill, if anything.</summary>
    public SkillState State(SkillManifest manifest, InstalledSkill? installed, IEnumerable<string> enabledAgents)
    {
        var os = _platform.Os switch { OsKind.Windows => "windows", OsKind.MacOS => "macos", _ => "linux" };
        if (manifest.SupportedPlatforms.Count > 0 && !manifest.SupportedPlatforms.Contains(os)) return new(SkillReadiness.PlatformUnsupported, $"Works on {string.Join(", ", manifest.SupportedPlatforms)} only.", []);
        if (manifest.Kind != SkillKind.Mcp && !enabledAgents.Any(agent => manifest.SupportedAgents.Count == 0 || manifest.SupportedAgents.Contains(agent, StringComparer.OrdinalIgnoreCase)))
            return new(SkillReadiness.AgentIncompatible, manifest.SupportedAgents.Count == 0
                ? "Choose and enable an agent in AI Team before this skill can be used. It does not have to be a particular one."
                : "Enable a compatible agent in AI Team; this skill supports " + string.Join(", ", manifest.SupportedAgents) + ".", []);
        var missing = MissingTools(manifest);
        if (missing.Count > 0) return new(SkillReadiness.DependencyMissing, string.Join(", ", missing.Select(tool => tool.Label)) + " required.", missing);
        if (installed is null) return new(SkillReadiness.NotInstalled, manifest.RequiresAccount ? "Requires an account." : "", []);
        if (installed.DisabledReason.Length > 0) return new(SkillReadiness.Broken, installed.DisabledReason, []);
        if (!HasAccountKey(installed.Id, installed.Manifest)) return new(SkillReadiness.AccountRequired, (manifest.Auth?.Label is { Length: > 0 } label ? label : "An account key") + " is needed before agents can use it.", []);
        if (!installed.Enabled) return new(SkillReadiness.Disabled, "", []);
        return new(SkillReadiness.Ready, "", []);
    }

    // ------------------------------------------------------------- accounts

    public void Disconnect(string skillId, SkillManifest manifest)
    {
        foreach (var secret in manifest.Mcp?.SecretEnv ?? []) _platform.SecureStore.Delete(SecretKey(skillId, secret));
        // A sign-in's refresh token and registered client go too: Disconnect must not leave a working credential behind.
        Trex.Core.Connections.McpOAuthStore.Forget(_platform.SecureStore, skillId);
        ForgetServerCredentials(skillId);
        _log?.Write("skill_disconnected", new { id = skillId });
    }

    /// <summary>
    /// Proves a saved key works with one read-only request to the provider's own
    /// https host from the catalog. Returns the account name when the provider reports one.
    /// </summary>
    public async Task<(bool Success, string Message)> TestConnectionAsync(string skillId, SkillManifest manifest, CancellationToken cancellationToken)
    {
        if (manifest.Auth is not { Type: SkillAuthType.ApiKey, Test: { } test } auth) return (false, "This service has no connection test in T-Rex. The key is checked the first time an agent uses it.");
        var key = _platform.SecureStore.Get(SecretKey(skillId, auth.Secret));
        if (string.IsNullOrEmpty(key)) return (false, "No key saved yet.");
        if (!Uri.TryCreate(test.Url, UriKind.Absolute, out var url) || url.Scheme != Uri.UriSchemeHttps) return (false, "The connection test is not valid.");
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, url);
            request.Headers.TryAddWithoutValidation(test.Header, test.Scheme + key);
            foreach (var (name, value) in test.ExtraHeaders) request.Headers.TryAddWithoutValidation(name, value);
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeout.CancelAfter(TimeSpan.FromSeconds(15));
            using var response = await Http.SendAsync(request, timeout.Token).ConfigureAwait(false);
            if (response.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden) return (false, "The key was rejected. Check it and try again.");
            if (!response.IsSuccessStatusCode) return (false, $"The service answered {(int)response.StatusCode}. Try again later.");
            var identity = "";
            if (test.IdentityField.Length > 0)
            {
                try
                {
                    using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync(timeout.Token).ConfigureAwait(false));
                    if (document.RootElement.ValueKind == JsonValueKind.Object && document.RootElement.TryGetProperty(test.IdentityField, out var value) && value.ValueKind == JsonValueKind.String)
                        identity = value.GetString() ?? "";
                }
                catch (JsonException) { }
            }
            _log?.Write("skill_connection_tested", new { id = skillId, ok = true });
            return (true, identity.Length > 0 ? $"Connected as {identity}." : "Connected.");
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException && !cancellationToken.IsCancellationRequested)
        {
            return (false, "The service could not be reached. Check your internet connection.");
        }
    }

    public CompatibilityReport CheckCompatibility(SkillManifest manifest, IEnumerable<string> enabledAgents)
    {
        var problems = ValidateManifest(manifest);
        var warnings = new List<string>();
        var os = _platform.Os switch { OsKind.Windows => "windows", OsKind.MacOS => "macos", _ => "linux" };
        if (manifest.SupportedPlatforms.Count > 0 && !manifest.SupportedPlatforms.Contains(os)) problems.Add($"This skill does not support {os}.");
        if (manifest.MinTrexVersion.Length > 0 && TrexInfo.CompareVersions(TrexInfo.Version, manifest.MinTrexVersion) < 0)
            problems.Add($"This skill needs T-Rex {manifest.MinTrexVersion} or newer (you have {TrexInfo.Version}).");
        if (manifest.TestedTrexVersion.Length > 0 && TrexInfo.CompareVersions(TrexInfo.Version, manifest.TestedTrexVersion) > 0)
            warnings.Add($"This skill was tested up to T-Rex {manifest.TestedTrexVersion}.");
        foreach (var tool in MissingTools(manifest)) warnings.Add($"Needs {tool.Label}, which was not found on this computer.");
        return new CompatibilityReport(problems.Count == 0, problems, warnings);
    }


    // --------------------------------------------------------- installed

    public List<InstalledSkill> Installed()
    {
        lock (_lock)
        {
            try { return File.Exists(RegistryPath) ? JsonSerializer.Deserialize<List<InstalledSkill>>(File.ReadAllText(RegistryPath), Json.Options) ?? [] : []; }
            catch (Exception ex) when (ex is JsonException or IOException)
            {
                _log?.Error("skill_registry_damaged", ex);
                return [];
            }
        }
    }

    /// <summary>
    /// Skill folders that sit in the skills directory but are not registered (for example copied there by hand).
    /// They are reported as found, never loaded or offered to agents, until the user registers them.
    /// </summary>
    public IReadOnlyList<UnregisteredSkill> DiscoverUnregistered()
    {
        var result = new List<UnregisteredSkill>();
        try
        {
            if (!Directory.Exists(Root)) return result;
            var known = Installed();
            var ids = known.Select(skill => skill.Id).ToHashSet(StringComparer.OrdinalIgnoreCase);
            var folders = known.Select(skill => skill.Folder).Where(folder => folder.Length > 0)
                .Select(folder => Path.TrimEndingDirectorySeparator(Path.GetFullPath(folder))).ToHashSet(StringComparer.OrdinalIgnoreCase);
            foreach (var directory in Directory.EnumerateDirectories(Root).Take(200))
            {
                var full = Path.TrimEndingDirectorySeparator(Path.GetFullPath(directory));
                var name = Path.GetFileName(full);
                var skillMd = Path.Combine(full, "SKILL.md");
                if (ids.Contains(name) || folders.Contains(full) || !File.Exists(skillMd)) continue;
                if ((File.GetAttributes(full) & FileAttributes.ReparsePoint) != 0) continue;
                try
                {
                    var (title, description) = ReadSkillMd(File.ReadAllText(skillMd));
                    // Already registered under its own id (the registered copy was made from this folder): not new.
                    if (known.Any(skill => skill.Manifest.Name.Equals(title, StringComparison.OrdinalIgnoreCase))) continue;
                    result.Add(new(full, title, description, ""));
                }
                catch (Exception ex) when (ex is SkillException or IOException or UnauthorizedAccessException)
                { result.Add(new(full, name, "", ex.Message)); }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { _log?.Error("skill_discovery_failed", ex); }
        return result;
    }

    private void SaveInstalled(List<InstalledSkill> skills)
    {
        lock (_lock) { Json.WriteFile(RegistryPath, skills.OrderBy(skill => skill.Id).ToList()); }
    }

    private void Upsert(InstalledSkill skill)
    {
        lock (_lock)
        {
            var list = Installed();
            list.RemoveAll(item => item.Id == skill.Id);
            list.Add(skill);
            SaveInstalled(list);
        }
    }

    public void SetEnabled(string id, bool enabled)
    {
        lock (_lock)
        {
            var list = Installed();
            var skill = list.FirstOrDefault(item => item.Id == id) ?? throw new SkillException($"Skill '{id}' is not installed.");
            skill.Enabled = enabled;
            if (enabled) skill.DisabledReason = "";
            SaveInstalled(list);
        }
    }

    public void SetPermission(string id, SkillPermission permission, PermissionChoice choice)
    {
        lock (_lock)
        {
            var list = Installed();
            var skill = list.FirstOrDefault(item => item.Id == id) ?? throw new SkillException($"Skill '{id}' is not installed.");
            skill.PermissionChoices[permission] = choice;
            SaveInstalled(list);
        }
    }

    /// <exception cref="SkillRemovalException">A file in the skill's folder could not be deleted; the skill stays registered.</exception>
    public void Remove(string id)
    {
        lock (_lock)
        {
            var list = Installed();
            var skill = list.FirstOrDefault(item => item.Id == id);
            if (skill is null) return;
            var folder = Path.Combine(Root, id);
            // The registration, keys and connection record go only once the folder is gone, so a
            // locked file leaves the skill registered and removable again instead of half deleted.
            if (IdPattern().IsMatch(id) && Directory.Exists(folder))
                try { Directory.Delete(folder, recursive: true); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    _log?.Write("skill_remove_failed", new { id, error = ex.GetType().Name });
                    throw new SkillRemovalException(skill.Manifest.Name, ex);
                }
            foreach (var secret in skill.Manifest.Mcp?.SecretEnv ?? []) _platform.SecureStore.Delete(SecretKey(id, secret));
            Trex.Core.Connections.McpOAuthStore.Forget(_platform.SecureStore, id);
            ForgetServerCredentials(id);
            // Its last connection test no longer applies: connecting again needs a new test.
            new Trex.Core.Connections.ConnectionCheckStore(_platform).Forget(id);
            // The package T-Rex installed for this skill goes too.
            var tools = Path.Combine(_platform.Paths.DataRoot, "tools", id);
            if (IdPattern().IsMatch(id) && Directory.Exists(tools))
                try { Directory.Delete(tools, recursive: true); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { _log?.Error("mcp_package_remove_failed", ex); }
            list.Remove(skill);
            SaveInstalled(list);
            _log?.Write("skill_removed", new { id });
        }
    }

    public static string SecretKey(string skillId, string name) => $"skill:{skillId}:{name}";

    /// <summary>Catalog servers that store their own sign-in, and the variable that says where (from each server's own documentation).</summary>
    internal static readonly IReadOnlyDictionary<string, string> ServerCredentialVariables =
        new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase) { ["workspace-mcp"] = "WORKSPACE_MCP_CREDENTIALS_DIR" };

    /// <summary>The folder under T-Rex's data folder where a server in <see cref="ServerCredentialVariables"/> keeps its sign-in.</summary>
    internal string ServerCredentialFolder(string skillId)
    {
        var folder = Path.Combine(_platform.Paths.DataRoot, "mcp-credentials", skillId);
        try { Directory.CreateDirectory(folder); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { _log?.Error("mcp_credentials_folder_failed", ex); }
        return folder;
    }

    /// <summary>Deletes the sign-in a server kept in its T-Rex folder, so Disconnect and Remove leave no working credential on disk.</summary>
    private void ForgetServerCredentials(string skillId)
    {
        if (!IdPattern().IsMatch(skillId)) return;
        var folder = Path.Combine(_platform.Paths.DataRoot, "mcp-credentials", skillId);
        if (!Directory.Exists(folder)) return;
        try { Directory.Delete(folder, recursive: true); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { _log?.Error("mcp_credentials_remove_failed", ex); }
    }

    // ----------------------------------------------------------- install

    /// <summary>
    /// Installs a catalog skill: validate, check compatibility, download every
    /// file from the pinned commit, verify each SHA-256, then register and
    /// enable. Nothing is installed if any step fails.
    /// </summary>
    public async Task<InstalledSkill> InstallAsync(SkillManifest manifest, IDictionary<SkillPermission, PermissionChoice>? choices, IProgress<InstallProgress>? progress, CancellationToken cancellationToken, ReviewStagedSkill? review = null)
    {
        var step = "Review";
        DownloadManager.ExternalDownloadOperation? job = null;
        var tracked = new InstallReporter(item =>
        {
            step = item.Step.StartsWith("Downloading", StringComparison.Ordinal) ? "Download"
                : item.Step.StartsWith("Verifying", StringComparison.Ordinal) ? "Verify"
                : item.Step == "Installing" ? "Install" : item.Step == "Installed" ? "Complete" : "Review";
            progress?.Report(item);
            job?.ReportProgress(item.Step);
        });
        DownloadGroup? group = null;
        try
        {
            if (_downloadManager is not null && manifest.Kind == SkillKind.Instructions && manifest.Source is { } source
                && ValidateManifest(manifest).Count == 0)
            {
                var id = "install-skill-" + manifest.Id + "-" + Guid.NewGuid().ToString("N")[..12];
                var bytes = source.Files.Where(file => ReviewedSkillPackages.Payload(manifest, file.Path) is null && SpecKitPackage.Payload(manifest, file.Path) is null && BundledWorkflows.Payload(manifest) is null).Sum(file => file.Size)
                    + source.ExtraFiles.Where(file => ReviewedSkillPackages.Payload(manifest, file.To) is null && SpecKitPackage.Payload(manifest, file.To) is null).Sum(file => file.Size);
                group = new(id, manifest.Name, "Skill installation", IsOwner: true, PlannedBytes: bytes > 0 ? bytes : null, Staged: true);
                job = _downloadManager.RegisterExternalOperation(id, manifest.Name, group.Purpose, manifest.Author,
                    new Uri("https://github.com/"), manifest.License, _platform.Paths.Temp, cancellationToken, group);
                cancellationToken = job.CancellationToken;
            }
            var installed = await InstallCoreAsync(manifest, choices, tracked, cancellationToken, review, group).ConfigureAwait(false);
            job?.Complete(installed: true);
            return installed;
        }
        catch (OperationCanceledException) { job?.Cancelled(); throw; }
        catch (Exception ex) when (ex is SkillException or IOException or UnauthorizedAccessException or HttpRequestException)
        {
            job?.Fail(Redactor.Redact(ex.Message));
            var verification = ex.Message.Contains("checksum", StringComparison.OrdinalIgnoreCase);
            var stage = verification ? "Verify" : step;
            var next = stage == "Verify" ? "Review the pinned source, published checksums and SKILL.md content, then retry. The previous installation was retained."
                : stage == "Review" ? "Correct the manifest or compatibility problem before retrying."
                : stage == "Download" ? "Check source availability and connection, then retry the same pinned version."
                : "Close processes locking the package or registry and check profile-folder access, then retry. The previous installation was retained.";
            throw new SkillException(Redactor.Redact(ex.Message), stage, next, stage is "Download" or "Install");
        }
        catch { job?.Fail("Skill installation failed."); throw; }
    }

    private sealed class InstallReporter(Action<InstallProgress> report) : IProgress<InstallProgress>
    {
        public void Report(InstallProgress value) => report(value);
    }

    private async Task<InstalledSkill> InstallCoreAsync(SkillManifest manifest, IDictionary<SkillPermission, PermissionChoice>? choices, IProgress<InstallProgress>? progress, CancellationToken cancellationToken, ReviewStagedSkill? review, DownloadGroup? group)
    {
        cancellationToken.ThrowIfCancellationRequested();
        progress?.Report(new InstallProgress("Checking the skill", 0, 1));
        var problems = ValidateManifest(manifest);
        if (manifest.Kind == SkillKind.Instructions && manifest.Source is null) problems.Add("A downloaded instruction skill needs a pinned, checksummed source.");
        if (problems.Count > 0) throw new SkillException(string.Join(" ", problems));
        var compatibility = CheckCompatibility(manifest, manifest.SupportedAgents);
        if (!compatibility.Installable) throw new SkillException(string.Join(" ", compatibility.Problems));

        var previous = Installed().FirstOrDefault(skill => skill.Id == manifest.Id);
        var installed = new InstalledSkill
        {
            Id = manifest.Id, Manifest = manifest, Enabled = previous?.Enabled ?? true,
            PermissionChoices = manifest.Permissions.ToDictionary(permission => permission, permission => choices is not null && choices.TryGetValue(permission, out var choice) ? choice : previous?.PermissionChoices.GetValueOrDefault(permission, PermissionChoice.AskEachTime) ?? PermissionChoice.AskEachTime),
        };
        if (manifest.Kind == SkillKind.Instructions)
        {
            var source = manifest.Source!;
            var current = Path.Combine(Root, manifest.Id);
            var staging = Path.Combine(_platform.Paths.Temp, "skill-" + Guid.NewGuid().ToString("N"));
            try
            {
                var total = source.Files.Count + source.ExtraFiles.Count;
                var done = 0;
                foreach (var file in source.Files)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    progress?.Report(new InstallProgress($"Downloading {file.Path}", done, total));
                    var relative = SafeArchive.SafeRelativePath(file.Path)!;
                    var destination = Path.Combine(staging, relative);
                    if ((ReviewedSkillPackages.Payload(manifest, file.Path) ?? SpecKitPackage.Payload(manifest, file.Path) ?? BundledWorkflows.Payload(manifest)) is { } payload)
                    {
                        Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
                        await File.WriteAllBytesAsync(destination, payload, cancellationToken).ConfigureAwait(false);
                    }
                    else
                    {
                        if (source.Repository == "tirex/bundled-workflows") throw new SkillException("The bundled workflow does not match this application's reviewed content.");
                        if (!await CopyVerifiedSkillFileAsync(Path.Combine(current, relative), destination, file.Sha256, file.Size, cancellationToken).ConfigureAwait(false))
                        {
                            var url = RawUrl(source.Repository, source.Commit, source.BasePath.TrimEnd('/') + "/" + file.Path);
                            await DownloadVerifiedAsync(url, destination, file.Sha256, file.Size, cancellationToken, group).ConfigureAwait(false);
                        }
                    }
                    installed.FileHashes[file.Path.Replace('\\', '/')] = file.Sha256;
                    done++;
                }
                foreach (var extra in source.ExtraFiles)
                {
                    progress?.Report(new InstallProgress($"Downloading {extra.From}", done, total));
                    var relative = SafeArchive.SafeRelativePath(extra.To)!;
                    var destination = Path.Combine(staging, relative);
                    if ((ReviewedSkillPackages.Payload(manifest, extra.To) ?? SpecKitPackage.Payload(manifest, extra.To)) is { } payload)
                    {
                        Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
                        await File.WriteAllBytesAsync(destination, payload, cancellationToken).ConfigureAwait(false);
                    }
                    else if (!await CopyVerifiedSkillFileAsync(Path.Combine(current, relative), destination, extra.Sha256, extra.Size, cancellationToken).ConfigureAwait(false))
                        await DownloadVerifiedAsync(RawUrl(source.Repository, source.Commit, extra.From), destination, extra.Sha256, extra.Size, cancellationToken, group).ConfigureAwait(false);
                    installed.FileHashes[extra.To.Replace('\\', '/')] = extra.Sha256;
                    done++;
                }
                progress?.Report(new InstallProgress("Verifying content", total, total));
                cancellationToken.ThrowIfCancellationRequested();
                ReadSkillMd(await File.ReadAllTextAsync(Path.Combine(staging, "SKILL.md"), cancellationToken).ConfigureAwait(false));
                if (ContainsExecutableContent(staging))
                {
                    if (!manifest.Permissions.Contains(SkillPermission.RunCommands)) manifest.Permissions.Add(SkillPermission.RunCommands);
                    installed.PermissionChoices.TryAdd(SkillPermission.RunCommands, PermissionChoice.AskEachTime);
                }
                progress?.Report(new InstallProgress("Reviewing skill security", total, total));
                await ReviewStagingAsync(staging, review, cancellationToken).ConfigureAwait(false);
                progress?.Report(new InstallProgress("Installing", total, total));
                installed.Folder = Promote(staging, manifest.Id, installed);
            }
            finally
            {
                if (Directory.Exists(staging)) Directory.Delete(staging, recursive: true);
            }
        }
        if (manifest.Kind != SkillKind.Instructions) Upsert(installed);
        _log?.Write("skill_installed", new { id = manifest.Id, version = manifest.Version, trust = manifest.Trust.ToString() });
        progress?.Report(new InstallProgress("Installed", 1, 1));
        return installed;
    }

    private static string RawUrl(string repository, string commit, string path) =>
        $"https://raw.githubusercontent.com/{repository}/{commit}/{string.Join('/', path.Replace('\\', '/').Trim('/').Split('/').Select(Uri.EscapeDataString))}";

    private static async Task<bool> CopyVerifiedSkillFileAsync(string source, string destination, string checksum, long size, CancellationToken token)
    {
        try
        {
            if (!File.Exists(source)) return false;
            Memory.MemorySelectedFiles.DemandRegular(source);
            await using (var input = File.OpenRead(source))
            {
                if (input.Length != size) return false;
                Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
                await using var output = File.Create(destination);
                await input.CopyToAsync(output, token).ConfigureAwait(false);
            }
            return string.Equals(await Updates.UpdateService.HashFileAsync(destination, token).ConfigureAwait(false), checksum, StringComparison.OrdinalIgnoreCase);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException) { return false; }
    }

    private async Task DownloadVerifiedAsync(string url, string destination, string expectedSha256, long expectedSize, CancellationToken cancellationToken, DownloadGroup? group)
    {
        if (_downloadManager is not null)
        {
            var source = new Uri(url);
            if (source.Scheme != Uri.UriSchemeHttps) throw new SkillException("Skill downloads require HTTPS.");
            var key = expectedSha256.ToLowerInvariant();
            var cache = Path.Combine(_platform.Paths.DataRoot, "skill-cache", key);
            await _fileCacheGate.WaitAsync(cancellationToken).ConfigureAwait(false);
            try
            {
                if (await CopyVerifiedSkillFileAsync(cache, destination, expectedSha256, expectedSize, cancellationToken).ConfigureAwait(false)) return;
                var id = "skill-" + key + "-" + Guid.NewGuid().ToString("N")[..12];
                var operation = _downloadManager.Start(new DownloadRequest(id, Path.GetFileName(destination), "Reviewed skill file",
                    source.Host, source, null, expectedSize, cache, expectedSha256, group is null ? null : group with { IsOwner = false }), cancellationToken);
                await operation.Completion.ConfigureAwait(false);
                if (!await CopyVerifiedSkillFileAsync(cache, destination, expectedSha256, expectedSize, cancellationToken).ConfigureAwait(false))
                    throw new InvalidDataException("The cached skill file failed verification.");
            }
            catch (InvalidDataException ex) { throw new SkillException(ex.Message, "Download", "Check the pinned skill revision and retry.", false); }
            finally { _fileCacheGate.Release(); }
            return;
        }
        byte[] data;
        try
        {
            using var response = await _downloads.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, cancellationToken).ConfigureAwait(false);
            if (response.RequestMessage?.RequestUri?.Scheme != Uri.UriSchemeHttps) throw new SkillException("The download was redirected to an insecure address.");
            if (!response.IsSuccessStatusCode) throw new SkillException($"Download failed ({(int)response.StatusCode}) for {Path.GetFileName(destination)}.");
            if (response.Content.Headers.ContentLength > Math.Max(expectedSize, 1) * 2 + 1024) throw new SkillException("The download is larger than expected.");
            data = await ReadBoundedAsync(response.Content, SafeArchive.MaxEntryBytes, cancellationToken).ConfigureAwait(false);
        }
        catch (HttpRequestException ex) { throw new SkillException("Could not reach the skill source. Check your internet connection. (" + ex.Message + ")"); }
        catch (TaskCanceledException) when (!cancellationToken.IsCancellationRequested) { throw new SkillException("The download timed out."); }
        var actual = Convert.ToHexString(SHA256.HashData(data)).ToLowerInvariant();
        if (!string.Equals(actual, expectedSha256, StringComparison.OrdinalIgnoreCase))
            throw new SkillException($"{Path.GetFileName(destination)} does not match its published checksum. The skill was not installed.");
        Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
        await File.WriteAllBytesAsync(destination, data, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Moves a verified staging folder into place, replacing an older version atomically where possible.</summary>
    private string Promote(string staging, string id, InstalledSkill installed)
    {
        lock (_lock)
        {
            Directory.CreateDirectory(Root);
            var target = Path.Combine(Root, id);
            var recovery = Path.Combine(Root, id + ".previous");
            var recoveryRecord = recovery + ".json";
            if (Directory.Exists(recoveryRecord)) throw new SkillException("Recovery metadata is blocked by a directory; repair that profile-local path and retry.");
            if (Directory.Exists(recovery) && (File.GetAttributes(recovery) & FileAttributes.ReparsePoint) != 0)
                throw new SkillException("Recovery destination is a link; the installed package was not replaced.");
            var old = target + ".old-" + Guid.NewGuid().ToString("N")[..6];
            var savedRecovery = recovery + ".saved-" + Guid.NewGuid().ToString("N");
            var savedRecord = File.Exists(recoveryRecord) ? File.ReadAllBytes(recoveryRecord) : null;
            var previous = Installed().FirstOrDefault(skill => skill.Id == id);
            var promotedRecovery = false;
            if (Directory.Exists(target)) Directory.Move(target, old);
            try
            {
                try { Directory.Move(staging, target); }
                catch (IOException)
                {
                    // Different volume: copy instead. Keep the previous package until the full copy succeeds.
                    CopyDirectory(staging, target);
                }
                if (Directory.Exists(old) && previous is not null)
                {
                    if (Directory.Exists(recovery)) Directory.Move(recovery, savedRecovery);
                    Directory.Move(old, recovery);
                    promotedRecovery = true;
                    Json.WriteFile(recoveryRecord, previous);
                }
                installed.Folder = target;
                Upsert(installed);
            }
            catch
            {
                if (Directory.Exists(target)) Directory.Delete(target, recursive: true);
                if (promotedRecovery && Directory.Exists(recovery)) Directory.Move(recovery, old);
                if (Directory.Exists(savedRecovery)) Directory.Move(savedRecovery, recovery);
                if (Directory.Exists(old)) Directory.Move(old, target);
                if (promotedRecovery)
                {
                    if (savedRecord is null) File.Delete(recoveryRecord);
                    else File.WriteAllBytes(recoveryRecord, savedRecord);
                }
                throw;
            }
            // Registration has committed. Cleanup cannot turn a successful install into a reported failure.
            foreach (var obsolete in new[] { old, savedRecovery })
            {
                try { if (Directory.Exists(obsolete)) Directory.Delete(obsolete, recursive: true); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { _log?.Error("skill_obsolete_cleanup_failed", ex); }
            }
            return target;
        }
    }

    private static void CopyDirectory(string from, string to)
    {
        foreach (var directory in Directory.GetDirectories(from, "*", SearchOption.AllDirectories))
            Directory.CreateDirectory(Path.Combine(to, Path.GetRelativePath(from, directory)));
        Directory.CreateDirectory(to);
        foreach (var file in Directory.GetFiles(from, "*", SearchOption.AllDirectories))
            File.Copy(file, Path.Combine(to, Path.GetRelativePath(from, file)), overwrite: true);
    }

    // ---------------------------------------------------------- updates

    public IReadOnlyList<(InstalledSkill Installed, SkillManifest Available)> AvailableUpdates()
    {
        var catalog = Catalog().Skills.ToDictionary(skill => skill.Id);
        return Installed()
            .Where(skill => skill.Manifest.Trust is SkillTrust.Curated or SkillTrust.Verified && catalog.ContainsKey(skill.Id))
            .Select(skill => (skill, catalog[skill.Id]))
            .Where(pair => pair.Item2.Version != pair.skill.Manifest.Version || pair.Item2.Source?.Commit != pair.skill.Manifest.Source?.Commit)
            .ToList();
    }

    public Task<int> UpdateAllAsync(IProgress<InstallProgress>? progress, CancellationToken cancellationToken, ReviewStagedSkill? review = null) =>
        UpdateAsync(null, progress, cancellationToken, review);

    /// <summary>Updates only the skills the user chose (null means every skill that has an update). Nothing is downloaded for any other skill.</summary>
    public async Task<int> UpdateAsync(IReadOnlyCollection<string>? ids, IProgress<InstallProgress>? progress, CancellationToken cancellationToken, ReviewStagedSkill? review = null)
    {
        var count = 0;
        foreach (var (installed, available) in AvailableUpdates().Where(pair => ids is null || ids.Contains(pair.Installed.Id, StringComparer.OrdinalIgnoreCase)))
        {
            await InstallAsync(available, installed.PermissionChoices, progress, cancellationToken, review).ConfigureAwait(false);
            if (!installed.Enabled) SetEnabled(available.Id, false);
            count++;
        }
        return count;
    }

    // ------------------------------------------------------ custom skills

    [GeneratedRegex(@"\A---[ \t]*\n(?<front>[\s\S]*?)\n---[ \t]*(?:\n|\z)")]
    private static partial Regex FrontMatter();

    /// <summary>Reads name and description from SKILL.md front matter (the Agent Skills format).</summary>
    public static (string Name, string Description) ReadSkillMd(string text)
    {
        if (text.Length > SafeArchive.MaxEntryBytes) throw new SkillException("SKILL.md is too large.");
        var match = FrontMatter().Match(text.Replace("\r\n", "\n"));
        if (!match.Success) throw new SkillException("SKILL.md must start with front matter (--- name: ... description: ... ---).");
        string Field(string key)
        {
            var lines = match.Groups["front"].Value.Split('\n');
            var matches = lines.Select((value, index) => (value, index))
                .Where(line => Regex.IsMatch(line.value, $"^{key}\\s*:")).ToArray();
            if (matches.Length > 1) throw new SkillException($"SKILL.md repeats '{key}'.");
            if (matches.Length == 0) return "";
            var entry = matches[0];
            var value = entry.value[(entry.value.IndexOf(':') + 1)..].Trim();
            if (value is ">" or ">-" or "|" or "|-")
            {
                var block = lines.Skip(entry.index + 1).TakeWhile(line => line.Length == 0 || char.IsWhiteSpace(line[0])).Select(line => line.Trim()).ToArray();
                value = string.Join(value.StartsWith('>') ? " " : "\n", block).Trim();
            }
            else if (value.StartsWith('!') || value.StartsWith('&') || value.StartsWith('*') || value.StartsWith('{') || value.StartsWith('['))
                throw new SkillException($"SKILL.md '{key}' must be a plain or quoted string; YAML tags, aliases and collections are not supported.");
            else if (value.StartsWith('"') || value.StartsWith('\''))
            {
                var quote = value[0];
                if (value.Length < 2 || value[^1] != quote) throw new SkillException($"SKILL.md '{key}' has an unterminated quoted string.");
                if (quote == '"')
                {
                    try { value = JsonSerializer.Deserialize<string>(value) ?? ""; }
                    catch (JsonException) { throw new SkillException($"SKILL.md '{key}' uses unsupported quoted-string escapes."); }
                }
                else value = value[1..^1].Replace("''", "'");
            }
            else if (value.IndexOf(" #", StringComparison.Ordinal) is var comment && comment >= 0) value = value[..comment].TrimEnd();
            if (value.Any(c => char.IsControl(c) && c != '\n')) throw new SkillException($"SKILL.md '{key}' contains control characters.");
            return value;
        }
        var name = Field("name");
        var description = Field("description");
        if (name.Length == 0 || description.Length == 0) throw new SkillException("SKILL.md front matter needs both 'name' and 'description'.");
        // Existing T-Rex imports used display names. Preserve them as legacy instructions,
        // without advertising full Agent Skills format compatibility.
        if (name.Length > 80 || name.Contains('\n')) throw new SkillException("SKILL.md name is too long or contains multiple lines.");
        if (description.Length > 1024) throw new SkillException("SKILL.md description exceeds 1024 characters.");
        return (name, description);
    }

    /// <summary>Installs a skill from a local folder (copied, never linked).</summary>
    public InstalledSkill AddFromFolder(string folder) => AddFromFolderAsync(folder, CancellationToken.None).GetAwaiter().GetResult();

    public async Task<InstalledSkill> AddFromFolderAsync(string folder, CancellationToken cancellationToken, ReviewStagedSkill? review = null)
    {
        var root = Path.GetFullPath(folder);
        var skillMd = Path.Combine(root, "SKILL.md");
        if (!File.Exists(skillMd)) throw new SkillException("The folder has no SKILL.md file.");
        var files = new List<string>();
        long total = 0;
        foreach (var path in EnumerateSafeFiles(root))
        {
            var file = new FileInfo(path);
            total += file.Length;
            files.Add(file.FullName);
        }
        if (files.Count > MaxFiles || total > MaxTotalBytes) throw new SkillException("The skill folder is too large (limit 400 files, 20 MB).");
        var staging = Path.Combine(_platform.Paths.Temp, "skill-" + Guid.NewGuid().ToString("N"));
        try
        {
            foreach (var file in files)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var relative = Path.GetRelativePath(root, file);
                if (SafeArchive.SafeRelativePath(relative) is null) throw new SkillException($"Unsafe file name: {relative}");
                var destination = Path.Combine(staging, relative);
                Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
                File.Copy(file, destination);
            }
            var stagedManifest = Path.Combine(staging, "SKILL.md");
            if (!File.Exists(stagedManifest)) throw new SkillException("The skill folder has no regular SKILL.md file.");
            var (name, description) = ReadSkillMd(File.ReadAllText(stagedManifest));
            await ReviewStagingAsync(staging, review, cancellationToken).ConfigureAwait(false);
            return RegisterLocal(staging, name, description, SkillTrust.Local, "Local folder: " + Redactor.RedactPaths(root));
        }
        finally { if (Directory.Exists(staging)) Directory.Delete(staging, recursive: true); }
    }

    /// <summary>Installs a skill package (.zip) with safe extraction.</summary>
    public InstalledSkill ImportPackage(string zipPath) => ImportPackageAsync(zipPath, CancellationToken.None).GetAwaiter().GetResult();

    public async Task<InstalledSkill> ImportPackageAsync(string zipPath, CancellationToken cancellationToken, ReviewStagedSkill? review = null)
    {
        if (new FileInfo(zipPath).Length > MaxTotalBytes) throw new SkillException("The package is larger than 20 MB.");
        var staging = Path.Combine(_platform.Paths.Temp, "skill-" + Guid.NewGuid().ToString("N"));
        try
        {
            try { SafeArchive.Extract(zipPath, staging); }
            catch (InvalidDataException ex) { throw new SkillException("The package was rejected: " + ex.Message); }
            var root = staging;
            if (!File.Exists(Path.Combine(root, "SKILL.md")) && Directory.GetFiles(root).Length == 0 && Directory.GetDirectories(root) is [var single]) root = single;
            var skillMd = Path.Combine(root, "SKILL.md");
            if (!File.Exists(skillMd)) throw new SkillException("The package has no SKILL.md at its top level.");
            var (name, description) = ReadSkillMd(File.ReadAllText(skillMd));
            await ReviewStagingAsync(root, review, cancellationToken).ConfigureAwait(false);
            return RegisterLocal(root, name, description, SkillTrust.Local, "Package: " + Path.GetFileName(zipPath));
        }
        finally { if (Directory.Exists(staging)) Directory.Delete(staging, recursive: true); }
    }

    /// <summary>SHA-256 over the sorted relative paths and file hashes of a staged folder. The same files always give the same value.</summary>
    public static string ContentHash(string folder)
    {
        var lines = Directory.EnumerateFiles(folder, "*", SearchOption.AllDirectories)
            .Select(path => (Relative: Path.GetRelativePath(folder, path).Replace(Path.DirectorySeparatorChar, '/'), Hash: Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(path))).ToLowerInvariant()))
            .OrderBy(item => item.Relative, StringComparer.Ordinal).Select(item => item.Relative + (char)0 + item.Hash);
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(string.Join((char)10, lines)))).ToLowerInvariant();
    }

    [GeneratedRegex(@"^https://github\.com/(?<owner>[A-Za-z0-9_.\-]+)/(?<repo>[A-Za-z0-9_.\-]+)/tree/(?<ref>[^/]+)/(?<path>.+?)/?$")]
    private static partial Regex GitHubTreeUrl();

    /// <summary>
    /// Installs a community skill from a GitHub folder URL. The reference is
    /// resolved to a commit and every file is hashed at install time, so later
    /// changes upstream are detected. The files are not reviewed by T-Rex.
    /// </summary>
    public async Task<InstalledSkill> AddFromGitHubAsync(string url, IProgress<InstallProgress>? progress, CancellationToken cancellationToken, ReviewStagedSkill? review = null, GitHubInstallGate? gate = null)
    {
        if (!Uri.TryCreate(url.Trim(), UriKind.Absolute, out var sourceUri) || sourceUri.Scheme != Uri.UriSchemeHttps
            || !sourceUri.Host.Equals("github.com", StringComparison.OrdinalIgnoreCase) || !sourceUri.IsDefaultPort || sourceUri.UserInfo.Length > 0)
            throw new SkillException("Use an HTTPS GitHub folder link without credentials or a custom port.");
        var match = GitHubTreeUrl().Match(sourceUri.GetLeftPart(UriPartial.Path));
        if (!match.Success) throw new SkillException("Use a GitHub folder link like https://github.com/owner/repo/tree/main/skills/my-skill");
        var repository = match.Groups["owner"].Value + "/" + match.Groups["repo"].Value;
        var basePath = Uri.UnescapeDataString(match.Groups["path"].Value).Trim('/');
        if (SafeArchive.SafeRelativePath(basePath) is null) throw new SkillException("The link contains an unsafe path.");
        var commitRef = Uri.EscapeDataString(Uri.UnescapeDataString(match.Groups["ref"].Value));
        var metadataSource = new Uri($"https://github.com/{repository}/tree/{commitRef}/{Uri.EscapeDataString(basePath)}");
        var cacheRoot = Path.Combine(_platform.Paths.CacheRoot, "community-skills");
        var importId = "skill-import-" + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(repository + "\n" + basePath + "\n" + match.Groups["ref"].Value))).ToLowerInvariant();
        var packageTitle = basePath.Split('/', StringSplitOptions.RemoveEmptyEntries).LastOrDefault() ?? "Community skill";
        var importGroup = new DownloadGroup(importId, packageTitle, "Community skill import", IsOwner: true);
        var inventory = _downloadManager?.RegisterExternalOperation(importId, packageTitle,
            "Community skill import", "GitHub", metadataSource, null, cacheRoot, cancellationToken, importGroup);
        using var linked = inventory is null ? null : CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, inventory.CancellationToken);
        var operationToken = linked?.Token ?? cancellationToken;
        var importCompleted = false;
        try
        {
        using var metadataTimeout = CancellationTokenSource.CreateLinkedTokenSource(operationToken);
        metadataTimeout.CancelAfter(TimeSpan.FromSeconds(60));
        progress?.Report(new InstallProgress("Resolving the version", 0, 1));
        string commit;
        try { commit = await GetJsonStringAsync($"https://api.github.com/repos/{repository}/commits/{commitRef}", "sha", metadataTimeout.Token).ConfigureAwait(false); }
        catch (SkillException ex) when (ex.Stage == "github-not-found")
        {
            // GitHub tree URLs do not delimit slash-bearing branch names. Try
            // longer prefixes only after a genuine 404, never after auth/rate limits.
            var parts = basePath.Split('/');
            commit = "";
            for (var length = 1; length < parts.Length && length <= 8; length++)
            {
                var candidate = Uri.EscapeDataString(Uri.UnescapeDataString(commitRef) + "/" + string.Join('/', parts.Take(length)));
                try
                {
                    commit = await GetJsonStringAsync($"https://api.github.com/repos/{repository}/commits/{candidate}", "sha", metadataTimeout.Token).ConfigureAwait(false);
                    basePath = string.Join('/', parts.Skip(length));
                    break;
                }
                catch (SkillException missing) when (missing.Stage == "github-not-found") { }
            }
            if (commit.Length == 0) throw;
        }
        if (!CommitPattern().IsMatch(commit)) throw new SkillException("Could not resolve that link to a commit.");
        using var tree = await GetJsonAsync($"https://api.github.com/repos/{repository}/git/trees/{commit}?recursive=1", metadataTimeout.Token).ConfigureAwait(false);
        if (tree.RootElement.TryGetProperty("truncated", out var truncated) && truncated.GetBoolean())
            throw new SkillException("GitHub returned an incomplete repository tree; use a smaller reviewed folder package.");
        var files = tree.RootElement.GetProperty("tree").EnumerateArray()
            .Where(item => item.GetProperty("type").GetString() == "blob" && item.GetProperty("path").GetString()!.StartsWith(basePath + "/", StringComparison.Ordinal))
            .Select(item => (Path: item.GetProperty("path").GetString()!, Size: item.TryGetProperty("size", out var size) ? size.GetInt64() : 0, Mode: item.GetProperty("mode").GetString(), Sha: item.GetProperty("sha").GetString()!.ToLowerInvariant()))
            .ToList();
        if (files.Any(file => file.Sha.Length != 40 || !file.Sha.All(Uri.IsHexDigit)))
            throw new SkillException("GitHub returned an invalid file content identity.");
        if (files.Any(file => file.Mode == "120000")) throw new SkillException("The skill contains symbolic links, which are not allowed.");
        if (!files.Any(file => file.Path == basePath + "/SKILL.md")) throw new SkillException("That folder has no SKILL.md file.");
        if (files.Count > MaxFiles || files.Sum(file => file.Size) > MaxTotalBytes) throw new SkillException("The skill is too large (limit 400 files, 20 MB).");
        var staging = Path.Combine(_platform.Paths.DataRoot, "skill-imports", "skill-" + Guid.NewGuid().ToString("N"));
        try
        {
            var done = 0;
            Directory.CreateDirectory(staging);
            foreach (var file in files)
            {
                var relative = file.Path[(basePath.Length + 1)..];
                var safe = SafeArchive.SafeRelativePath(relative) ?? throw new SkillException($"Unsafe file name: {relative}");
                progress?.Report(new InstallProgress($"Downloading {relative}", done++, files.Count));
                var cachePath = Path.Combine(cacheRoot, commit, file.Sha);
                Directory.CreateDirectory(Path.GetDirectoryName(cachePath)!);
                var destination = Path.Combine(staging, safe);
                Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
                var cached = IsRegularFile(cachePath) && new FileInfo(cachePath).Length == file.Size && string.Equals(GitBlobSha1(cachePath), file.Sha, StringComparison.OrdinalIgnoreCase);
                if (_downloadManager is null)
                {
                    if (!cached)
                    {
                        using var response = await _downloads.GetAsync(RawUrl(repository, commit, file.Path), HttpCompletionOption.ResponseHeadersRead, operationToken).ConfigureAwait(false);
                        if (!response.IsSuccessStatusCode) throw new SkillException($"Download failed for {relative}.");
                        var data = await ReadBoundedAsync(response.Content, Math.Min(SafeArchive.MaxEntryBytes, 5 * 1024 * 1024), operationToken).ConfigureAwait(false);
                        await File.WriteAllBytesAsync(cachePath, data, operationToken).ConfigureAwait(false);
                    }
                }
                else
                {
                    var downloadId = "skill-file-" + file.Sha;
                    var prior = _downloadManager.GetAll().FirstOrDefault(entry => entry.Id == downloadId && entry.State == DownloadState.Ready && entry.Destination == cachePath);
                    if (!cached || prior is null)
                    {
                        var transfer = _downloadManager.Start(new DownloadRequest(downloadId, relative, "Community skill file", $"GitHub: {repository}",
                            new Uri(RawUrl(repository, commit, file.Path)), null, file.Size, cachePath,
                            Group: importGroup with { IsOwner = false }), operationToken,
                            new Progress<long>(bytes => progress?.Report(new InstallProgress($"Downloading {relative} ({bytes} bytes)", done, files.Count))));
                        await transfer.Completion.ConfigureAwait(false);
                    }
                }
                if (new FileInfo(cachePath).Length != file.Size || !string.Equals(GitBlobSha1(cachePath), file.Sha, StringComparison.OrdinalIgnoreCase))
                    throw new SkillException($"GitHub content integrity check failed for {relative}.");
                File.Copy(cachePath, destination);
            }
            var (name, description) = ReadSkillMd(File.ReadAllText(Path.Combine(staging, "SKILL.md")));
            // The files are staged and every blob hash matched GitHub's tree. The gate sees the exact commit and content hash before anything is registered.
            if (gate is not null && !await gate(new GitHubStagedSkill(repository, commit, basePath, ContentHash(staging), files.Select(file => file.Path[(basePath.Length + 1)..]).Order(StringComparer.Ordinal).ToList()), operationToken).ConfigureAwait(false))
                throw new SkillException("The install was not approved.");
            await ReviewStagingAsync(staging, review, operationToken).ConfigureAwait(false);
            _downloadManager?.UpdateGroupMetadata(importId, name, "Community skill import");
            var skill = RegisterLocal(staging, name, description, SkillTrust.Community, $"https://github.com/{repository}/tree/{commit}/{basePath}");
            skill.Manifest.Source = new SkillSource { Repository = repository, Commit = commit, BasePath = basePath,
                Files = skill.FileHashes.Select(pair => new CatalogFile { Path = pair.Key, Sha256 = pair.Value, Size = new FileInfo(Path.Combine(skill.Folder, pair.Key)).Length }).ToList() };
            skill.Manifest.Version = commit[..7];
            Upsert(skill);
            importCompleted = true;
            return skill;
        }
        finally { if (Directory.Exists(staging)) Directory.Delete(staging, recursive: true); }
        }
        catch (OperationCanceledException) when (!operationToken.IsCancellationRequested)
        {
            const string message = "GitHub request timed out. Check your connection and retry.";
            inventory?.Fail(message);
            throw new SkillException(message);
        }
        catch (OperationCanceledException) { inventory?.Cancelled(); throw; }
        catch (HttpRequestException ex) { inventory?.Fail("Could not reach GitHub."); throw new SkillException("Could not reach GitHub: " + ex.Message); }
        catch (Exception ex) { inventory?.Fail(ex is SkillException ? ex.Message : "Community skill import failed."); throw; }
        finally { if (importCompleted) inventory?.Complete(installed: true); }
    }

    private static async Task ReviewStagingAsync(string folder, ReviewStagedSkill? review, CancellationToken token)
    {
        if (review is not null && !await review(folder, token).ConfigureAwait(false))
            throw new SkillException("Installation cancelled during security review.");
        token.ThrowIfCancellationRequested();
    }

    private static string GitBlobSha1(string path)
    {
        using var sha = SHA1.Create();
        using var stream = File.OpenRead(path);
        var header = Encoding.ASCII.GetBytes($"blob {stream.Length}\0");
        sha.TransformBlock(header, 0, header.Length, null, 0);
        var buffer = new byte[81920];
        int read;
        while ((read = stream.Read(buffer, 0, buffer.Length)) > 0) sha.TransformBlock(buffer, 0, read, null, 0);
        sha.TransformFinalBlock([], 0, 0);
        return Convert.ToHexString(sha.Hash!).ToLowerInvariant();
    }

    private static bool IsRegularFile(string path)
    {
        try { return File.Exists(path) && (File.GetAttributes(path) & FileAttributes.ReparsePoint) == 0; }
        catch (IOException) { return false; }
        catch (UnauthorizedAccessException) { return false; }
    }

    private async Task<JsonDocument> GetJsonAsync(string url, CancellationToken cancellationToken)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, url);
        request.Headers.Accept.ParseAdd("application/vnd.github+json");
        using var response = await _downloads.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken).ConfigureAwait(false);
        if (response.StatusCode == HttpStatusCode.NotFound)
            throw new SkillException("GitHub could not find this repository or reference. Check the link; private repositories are not available through this public importer.", "github-not-found");
        if (response.StatusCode == HttpStatusCode.Unauthorized)
            throw new SkillException("GitHub requires authentication. This importer supports public repositories; use a reviewed local folder for private content.");
        if (response.StatusCode is HttpStatusCode.Forbidden or HttpStatusCode.TooManyRequests)
            throw new SkillException("GitHub refused access or limited requests. Check repository visibility and retry after the GitHub rate limit resets.");
        if (!response.IsSuccessStatusCode) throw new SkillException($"GitHub answered {(int)response.StatusCode} for that link.");
        return JsonDocument.Parse(await ReadBoundedAsync(response.Content, MaxTotalBytes, cancellationToken).ConfigureAwait(false));
    }

    private static async Task<byte[]> ReadBoundedAsync(HttpContent content, long maximum, CancellationToken cancellationToken)
    {
        if (content.Headers.ContentLength > maximum) throw new SkillException("The source response exceeds size limits.");
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(60));
        await using var input = await content.ReadAsStreamAsync(timeout.Token).ConfigureAwait(false);
        using var output = new MemoryStream();
        var buffer = new byte[81920];
        int read;
        while ((read = await input.ReadAsync(buffer, timeout.Token).ConfigureAwait(false)) != 0)
        {
            if (output.Length + read > maximum) throw new SkillException("The source response exceeds size limits.");
            await output.WriteAsync(buffer.AsMemory(0, read), timeout.Token).ConfigureAwait(false);
        }
        return output.ToArray();
    }

    private async Task<string> GetJsonStringAsync(string url, string property, CancellationToken cancellationToken)
    {
        using var document = await GetJsonAsync(url, cancellationToken).ConfigureAwait(false);
        return document.RootElement.TryGetProperty(property, out var value) ? value.GetString() ?? "" : "";
    }

    private InstalledSkill RegisterLocal(string sourceFolder, string name, string description, SkillTrust trust, string origin)
    {
        var hashes = Directory.EnumerateFiles(sourceFolder, "*", SearchOption.AllDirectories).ToDictionary(
            file => Path.GetRelativePath(sourceFolder, file).Replace('\\', '/'),
            file => Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(file))).ToLowerInvariant());
        var identical = Installed().FirstOrDefault(skill => skill.Manifest.Name == name && skill.FileHashes.Count == hashes.Count
            && hashes.All(pair => skill.FileHashes.GetValueOrDefault(pair.Key) == pair.Value));
        if (identical is not null) return identical;
        var id = MakeId(name);
        var hasScripts = ContainsExecutableContent(sourceFolder);
        var manifest = new SkillManifest
        {
            Id = id, Name = name, Kind = SkillKind.Instructions, Description = description, Author = trust == SkillTrust.Local ? "You" : "Unknown (community)",
            Version = DateTime.UtcNow.ToString("yyyyMMdd"), Homepage = origin.StartsWith("https://", StringComparison.Ordinal) ? origin : "", Trust = trust,
            Categories = ["Custom"], Permissions = hasScripts ? [SkillPermission.ReadFiles, SkillPermission.RunCommands] : [SkillPermission.ReadFiles],
            SupportedAgents = [], ReleaseNotes = origin,
            CompatibilityNote = (hasScripts ? "Contains scripts that an agent may run. T-Rex has not reviewed them. " : "")
                + (!IsStandardSkillName(name) ? "Legacy T-Rex display name; not a conforming Agent Skills name. Supplied only through T-Rex instruction discovery." : "Agent Skills name/description validated. Provider-specific dependencies still require review."),
        };
        var installed = new InstalledSkill
        {
            Id = id, Manifest = manifest, Enabled = true,
            PermissionChoices = manifest.Permissions.ToDictionary(permission => permission, permission => hasScripts && permission == SkillPermission.RunCommands ? PermissionChoice.AskEachTime : PermissionChoice.AlwaysAllow),
        };
        installed.FileHashes = hashes;
        var staging = Path.Combine(_platform.Paths.Temp, "skill-" + Guid.NewGuid().ToString("N"));
        CopyDirectory(sourceFolder, staging);
        installed.Folder = Promote(staging, id, installed);
        _log?.Write("skill_installed", new { id, trust = trust.ToString(), origin = Redactor.RedactPaths(origin) });
        return installed;
    }

    private static bool ContainsExecutableContent(string folder) => Directory.EnumerateFiles(folder, "*", SearchOption.AllDirectories)
        .Any(file => Path.GetExtension(file).ToLowerInvariant() is ".py" or ".sh" or ".js" or ".ts" or ".ps1" or ".bat" or ".cmd" or ".mjs" or ".cjs" or ".exe" or ".dll" or ".com" or ".wasm");

    public static bool IsStandardSkillName(string name) => name.Length <= 64 && Regex.IsMatch(name, "^[a-z0-9]+(?:-[a-z0-9]+)*$");

    /// <summary>Registers a user-defined MCP server (local command). Secrets are stored in the OS secure store.</summary>
    /// <param name="id">A fixed id (for connections T-Rex knows, such as the Autodesk bridge); otherwise one is made from the name.</param>
    /// <param name="description">Where the server comes from (for example the public MCP Registry), shown in the skill's details.</param>
    public InstalledSkill AddMcpServer(string name, string command, IReadOnlyList<string> arguments, IReadOnlyDictionary<string, string> secrets, string? id = null, string? description = null)
    {
        var manifest = new SkillManifest
        {
            Id = id ?? MakeId(name), Name = name, Kind = SkillKind.Mcp, Description = description ?? $"Custom MCP server: {command} {string.Join(' ', arguments)}".Trim(),
            Author = "You", Version = "custom", Trust = SkillTrust.Local, Categories = ["Custom"],
            Permissions = [SkillPermission.RunCommands, SkillPermission.Mcp, SkillPermission.Network], SupportedAgents = [],
            Mcp = new McpSpec { Transport = "stdio", Command = command, Args = arguments.ToList(), SecretEnv = secrets.Keys.ToList() },
            CompatibilityNote = "T-Rex has not reviewed this server. It runs with your user account whenever an agent uses it.",
        };
        var problems = ValidateManifest(manifest);
        if (problems.Count > 0) throw new SkillException(string.Join(" ", problems));
        foreach (var (key, value) in secrets) _platform.SecureStore.Set(SecretKey(manifest.Id, key), value);
        var installed = new InstalledSkill
        {
            Id = manifest.Id, Manifest = manifest, Enabled = true,
            PermissionChoices = manifest.Permissions.ToDictionary(permission => permission, _ => PermissionChoice.AskEachTime),
        };
        Upsert(installed);
        return installed;
    }

    /// <summary>
    /// Registers a hosted MCP server (https). An access token, when given, is stored in the OS secure store and sent as a bearer token.
    /// Each named header in <paramref name="headers"/> (for example X-API-Key) is stored there too and sent under its own name.
    /// </summary>
    public InstalledSkill AddRemoteMcpServer(string name, string url, string? token, string? description = null, IReadOnlyDictionary<string, string>? headers = null)
    {
        const string tokenName = "MCP_ACCESS_TOKEN";
        var named = (headers ?? new Dictionary<string, string>()).Where(header => header.Value.Length > 0)
            .ToDictionary(header => header.Key, header => "MCP_HEADER_" + Regex.Replace(header.Key.ToUpperInvariant(), "[^A-Z0-9]", "_"), StringComparer.OrdinalIgnoreCase);
        if (named.Keys.FirstOrDefault(header => !RemoteMcpCredentials.IsHeaderName(header) || header.Equals("Authorization", StringComparison.OrdinalIgnoreCase)) is { } bad)
            throw new SkillException($"\"{bad}\" cannot be sent as a named header.");
        if (named.Values.Distinct(StringComparer.Ordinal).Count() != named.Count) throw new SkillException("Two headers map to the same stored name.");
        var manifest = new SkillManifest
        {
            Id = MakeId(name), Name = name, Kind = SkillKind.Mcp, Description = description ?? $"Hosted MCP server: {url}",
            Author = "You", Version = "custom", Trust = SkillTrust.Local, Categories = ["Custom"],
            Permissions = [SkillPermission.Network, SkillPermission.Mcp], SupportedAgents = [],
            Mcp = new McpSpec
            {
                Transport = "http", Url = url, BearerSecret = string.IsNullOrEmpty(token) ? "" : tokenName,
                SecretEnv = [.. string.IsNullOrEmpty(token) ? Array.Empty<string>() : [tokenName], .. named.Values],
                SecretHeaders = new Dictionary<string, string>(named, StringComparer.OrdinalIgnoreCase),
            },
            CompatibilityNote = "T-Rex has not reviewed this server. Requests from agents go to its address.",
        };
        var problems = ValidateManifest(manifest);
        if (problems.Count > 0) throw new SkillException(string.Join(" ", problems));
        if (!string.IsNullOrEmpty(token)) _platform.SecureStore.Set(SecretKey(manifest.Id, tokenName), token);
        foreach (var (header, key) in named) _platform.SecureStore.Set(SecretKey(manifest.Id, key), headers![header]);
        var installed = new InstalledSkill
        {
            Id = manifest.Id, Manifest = manifest, Enabled = true,
            PermissionChoices = manifest.Permissions.ToDictionary(permission => permission, _ => PermissionChoice.AskEachTime),
        };
        Upsert(installed);
        return installed;
    }

    private string MakeId(string name)
    {
        var slug = Regex.Replace(name.ToLowerInvariant(), "[^a-z0-9]+", "-").Trim('-');
        if (slug.Length < 2) slug = "skill";
        if (slug.Length > 40) slug = slug[..40].Trim('-');
        var id = "custom-" + slug;
        var existing = Installed().Select(skill => skill.Id).ToHashSet();
        var candidate = id;
        for (var index = 2; existing.Contains(candidate); index++) candidate = $"{id}-{index}";
        return candidate;
    }

    // --------------------------------------------------- startup checks

    /// <summary>
    /// Validates every installed skill. A skill whose files are missing,
    /// changed or unreadable is disabled with a clear reason; one broken skill
    /// never stops T-Rex. Returns the ids that were disabled.
    /// </summary>
    public IReadOnlyList<string> ValidateInstalled()
    {
        var disabled = new List<string>();
        lock (_lock)
        {
            var list = Installed();
            foreach (var skill in list.Where(skill => skill.Enabled))
            {
                string? problem = null;
                try
                {
                    if (RemovedCapability(skill.Id)) problem = "removed from T-Rex; legacy data retained for cleanup";
                    else if (skill.Manifest.Kind == SkillKind.Instructions)
                    {
                        var folder = Path.Combine(Root, skill.Id);
                        if (!Directory.Exists(folder)) problem = "its files are missing";
                        else if (!File.Exists(Path.Combine(folder, "SKILL.md"))) problem = "SKILL.md is missing";
                        else
                        {
                            ReadSkillMd(File.ReadAllText(Path.Combine(folder, "SKILL.md")));
                            foreach (var (relative, hash) in skill.FileHashes)
                            {
                                var path = Path.Combine(folder, SafeArchive.SafeRelativePath(relative) ?? throw new SkillException("unsafe path"));
                                if (!File.Exists(path)) { problem = $"{relative} is missing"; break; }
                                if (!string.Equals(Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(path))), hash, StringComparison.OrdinalIgnoreCase)) { problem = $"{relative} was changed after installation"; break; }
                            }
                        }
                    }
                    else if (ValidateManifest(skill.Manifest) is { Count: > 0 } problems) problem = string.Join(" ", problems);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or SkillException) { problem = ex.Message; }
                if (problem is null) continue;
                skill.Enabled = false;
                skill.DisabledReason = $"{StartupFailurePrefix}: {problem}.";
                disabled.Add(skill.Id);
                _log?.Write("skill_disabled", new { id = skill.Id, reason = problem });
            }
            if (disabled.Count > 0) SaveInstalled(list);
        }
        return disabled;
    }

    // ---------------------------------------------- use during requests

    public sealed record ActiveSkills(IReadOnlyList<SkillContext> Instructions, IReadOnlyList<McpServerSpec> McpServers, IReadOnlyList<(InstalledSkill Skill, IReadOnlyList<SkillPermission> Ask)> NeedApproval);

    /// <summary>
    /// Skills for one request: enabled, healthy, allowed on this project, with
    /// no denied permission. Skills with "ask each time" permissions are
    /// returned separately so the caller can ask the user.
    /// </summary>
    /// <param name="requestSkillIds">
    /// Skills chosen for this request only (the composer's skill selector). When
    /// set, exactly these installed skills are used, even ones switched off for
    /// automatic use; otherwise enabled skills allowed on the project, plus
    /// <paramref name="pinnedSkillIds"/> (skills pinned to the team in use).
    /// </param>
    public ActiveSkills ForRequest(IReadOnlyCollection<string>? projectSkillIds, IReadOnlyCollection<string>? requestSkillIds = null, IReadOnlyCollection<string>? pinnedSkillIds = null)
    {
        if (SafeMode) return new ActiveSkills([], [], []);
        var instructions = new List<SkillContext>();
        var servers = new List<McpServerSpec>();
        var ask = new List<(InstalledSkill, IReadOnlyList<SkillPermission>)>();
        foreach (var skill in Installed().Where(skill => skill.DisabledReason.Length == 0 && !SkillManager.RemovedCapability(skill.Id)))
        {
            if (requestSkillIds is not null) { if (!requestSkillIds.Contains(skill.Id)) continue; }
            else if (skill.Manifest.ExplicitInvocationOnly) continue;
            else if (pinnedSkillIds?.Contains(skill.Id) == true) { }
            else if (!skill.Enabled || projectSkillIds is not null && !projectSkillIds.Contains(skill.Id)) continue;
            if (IntegrityProblem(skill) is not null) continue;
            if (skill.PermissionChoices.Values.Any(choice => choice == PermissionChoice.Deny)) continue;
            if (skill.Manifest.Permissions.Any(permission => skill.PermissionChoices.GetValueOrDefault(permission, PermissionChoice.AskEachTime) == PermissionChoice.Deny)) continue;
            var askList = skill.Manifest.Permissions.Where(permission => skill.PermissionChoices.GetValueOrDefault(permission, PermissionChoice.AskEachTime) == PermissionChoice.AskEachTime)
                .Concat(skill.PermissionChoices.Where(pair => pair.Value == PermissionChoice.AskEachTime).Select(pair => pair.Key)).Distinct().ToList();
            if (askList.Count > 0) { ask.Add((skill, askList)); continue; }
            Add(skill, instructions, servers);
        }
        return new ActiveSkills(instructions, servers, ask);
    }

    /// <summary>The MCP server of an installed skill, or null (not an MCP skill, or a required key is missing).</summary>
    public McpServerSpec? SpecFor(InstalledSkill skill)
    {
        if (SafeMode || SkillManager.RemovedCapability(skill.Id) || skill.Manifest.Kind != SkillKind.Mcp) return null;
        var servers = new List<McpServerSpec>();
        Add(skill, [], servers);
        return servers.FirstOrDefault();
    }

    /// <summary>Adds a skill the user approved for this request.</summary>
    public void AddApproved(InstalledSkill skill, List<SkillContext> instructions, List<McpServerSpec> servers) => Add(skill, instructions, servers);

    private void Add(InstalledSkill skill, List<SkillContext> instructions, List<McpServerSpec> servers)
    {
        if (SkillManager.RemovedCapability(skill.Id)) return;
        if (IntegrityProblem(skill) is not null) return;
        if (skill.Manifest.Kind == SkillKind.Instructions)
        {
            instructions.Add(new SkillContext(skill.Id, skill.Manifest.Name, skill.Manifest.Description, Path.Combine(Root, skill.Id), null, skill.Manifest.Guidance));
            return;
        }
        var mcp = skill.Manifest.Mcp!;
        var secrets = new Dictionary<string, string>();
        foreach (var name in mcp.SecretEnv)
            if (_platform.SecureStore.Get(SecretKey(skill.Id, name)) is { Length: > 0 } value) secrets[name] = value;
        // A server whose account key is missing would only fail inside the agent: leave it out until connected.
        if (mcp.SecretEnv.Any(name => !secrets.ContainsKey(name))) return;
        // A server that keeps its own sign-in (a Google refresh token, say) is pointed at a folder T-Rex owns, so Disconnect and Remove
        // can delete it; left to itself it writes under the user's home folder, where nothing in T-Rex would ever clean it up.
        if (ServerCredentialVariables.TryGetValue(skill.Id, out var credentialVariable))
            secrets[credentialVariable] = ServerCredentialFolder(skill.Id);
        var key = Regex.Replace(skill.Id, "[^A-Za-z0-9_]", "_");
        if (mcp.Transport == "http")
        {
            if (mcp.BearerSecret.Length > 0 && !secrets.ContainsKey(mcp.BearerSecret)) return; // token not set yet
            servers.Add(new McpServerSpec(key, "", [], secrets, mcp.Url, mcp.BearerSecret.Length > 0 ? mcp.BearerSecret : null, skill.Id,
                mcp.SecretHeaders.Count > 0 ? new Dictionary<string, string>(mcp.SecretHeaders, StringComparer.OrdinalIgnoreCase) : null));
            return;
        }
        // A reviewed package T-Rex installed (pinned version) starts directly; otherwise npx/uvx fetch it on first use.
        if (ManagedLaunch(skill) is { } managed)
        {
            servers.Add(new McpServerSpec(key, managed.Command, managed.Arguments, secrets, SkillId: skill.Id));
            return;
        }
        var command = _platform.FindExecutable(mcp.Command) ?? mcp.Command;
        servers.Add(new McpServerSpec(key, command, mcp.Args, secrets, SkillId: skill.Id));
    }

    /// <summary>The managed install of this skill's package, when it matches the skill's pinned version.</summary>
    public Trex.Core.Connections.ManagedInstall? ManagedLaunch(InstalledSkill skill)
    {
        try
        {
            var record = Json.ReadFile<Trex.Core.Connections.ManagedInstall>(Path.Combine(_platform.Paths.DataRoot, "tools", skill.Id, "installed.json"));
            return record is not null && File.Exists(record.Command) && record.Version == skill.Manifest.Version ? record : null;
        }
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException) { return null; }
    }

    /// <summary>True when an MCP skill still needs a secret (for example a GitHub token) before it can be used.</summary>
    public bool MissingSecret(InstalledSkill skill) =>
        skill.Manifest.Mcp?.SecretEnv.Any(name => string.IsNullOrEmpty(_platform.SecureStore.Get(SecretKey(skill.Id, name)))) == true;

    /// <summary>True when this server's named setting already has a value in the secure store.</summary>
    public bool HasSecret(string skillId, string name) => _platform.SecureStore.Get(SecretKey(skillId, name)) is { Length: > 0 };

    /// <summary>Forgets one stored setting, for a connection that was never installed and so must not keep a token.</summary>
    public void ForgetSecret(string skillId, string name) => _platform.SecureStore.Delete(SecretKey(skillId, name));

    public void SetSecret(string skillId, string name, string value)
    {
        _platform.SecureStore.Set(SecretKey(skillId, name), value);
        new Trex.Core.Connections.ConnectionCheckStore(_platform).Forget(skillId);
    }
}
