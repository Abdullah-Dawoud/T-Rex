using System.Text.Json;
using System.Text.RegularExpressions;
using Trex.Core.Orchestration;

namespace Trex.Core.Installs;

/// <summary>Where an install comes from. Catalog is T-Rex's own reviewed catalog; everything else is External.</summary>
public enum InstallOrigin { Catalog, External }

public enum InstallKind { Skill, ProductionTool, Runtime, ManagedPackage, Integration, GitHubSkill, McpServer, Package }

public enum InstallChoice { Deny, Allow, AlwaysAllowForProject }

/// <summary>What the host (an agent request or a user click) wants installed. The origin is not part of the request: the pipeline decides it.</summary>
public sealed record InstallRequest(InstallKind Kind, string Id, string Name, string SourceUrl, string RequestedBy);

/// <summary>What the pipeline found out before anything is installed: the pinned version, the content hash and what the thing may run.</summary>
public sealed record PreparedInstall(string Pin, string ContentHash, IReadOnlyList<string> Runs)
{
    /// <summary>What it downloads and how that suits this computer, for the person to read before deciding. Empty when nobody published a size.</summary>
    public string Size { get; init; } = "";
}

/// <summary>Everything the one approval dialog shows. The repository link is shown as a link the user can open before deciding.</summary>
public sealed record InstallDialogModel(string Title, string What, string RepositoryUrl, string Pin, string ContentHash, IReadOnlyList<string> Runs, string RequestedBy)
{
    public static readonly string[] Buttons = ["Allow", "Deny", "Always allow for this project"];
    public string Size { get; init; } = "";
}

/// <summary>One record per install: where it came from, the exact pin, the hash that was verified and who allowed it.</summary>
public sealed class InstallRecord
{
    public string Id { get; set; } = "";
    public InstallKind Kind { get; set; }
    public InstallOrigin Origin { get; set; }
    public string Name { get; set; } = "";
    public string SourceUrl { get; set; } = "";
    public string Pin { get; set; } = "";
    public string ContentHash { get; set; } = "";
    /// <summary>The id the installed item has inside T-Rex (for example the skill id), used to uninstall it.</summary>
    public string LocalId { get; set; } = "";
    public string Project { get; set; } = "";
    public string RequestedBy { get; set; } = "";
    /// <summary>"full-access" (catalog, silent), "user" (the dialog) or "project-rule" (an earlier Always allow).</summary>
    public string ApprovedBy { get; set; } = "";
    public DateTimeOffset InstalledAt { get; set; } = DateTimeOffset.UtcNow;
}

public enum InstallStatus { Installed, Declined, Refused, Failed }

/// <summary>What an install left on disk: the hash of the content as installed and the id it has inside T-Rex.</summary>
public sealed record InstalledContent(string ContentHash, string LocalId = "");

/// <summary>The content to install does not match what was verified. The pipeline refuses and reports; it never installs it.</summary>
public sealed class InstallVerificationException(string message) : Exception(message);

public sealed record InstallOutcome(InstallStatus Status, string Message, InstallRecord? Record = null, bool Prompted = false);

public interface IInstallPrompt
{
    Task<InstallChoice> AskAsync(InstallDialogModel model, CancellationToken cancellationToken);
}

/// <summary>The steps a host supplies. The agent never receives any of them: it can only create an <see cref="InstallRequest"/>.</summary>
public sealed class InstallActions
{
    /// <summary>Resolves the pin and hashes the content without installing. Throws when the source cannot be verified.</summary>
    public required Func<InstallRequest, CancellationToken, Task<PreparedInstall>> PrepareAsync { get; init; }
    /// <summary>Installs the prepared content and returns the content hash of what ended up on disk.</summary>
    public required Func<InstallRequest, PreparedInstall, CancellationToken, Task<InstalledContent>> InstallAsync { get; init; }
    /// <summary>Removes what <see cref="InstallAsync"/> installed. Throws when the content could not be removed.</summary>
    public required Func<InstallRecord, CancellationToken, Task> UninstallAsync { get; init; }
}

/// <summary>
/// The one install pipeline. Catalog installs are silent under Full Access. External installs (a GitHub repository, an MCP server, any package)
/// never are: one dialog shows what, the exact link, the pin, the hash and what it may run, and offers Allow, Deny and Always allow for this project.
/// Content is pinned and hashed before the dialog and checked again after the install; a mismatch is refused and rolled back. Every step is audited.
/// </summary>
public sealed partial class InstallPipeline
{
    private readonly string _directory;
    private readonly IInstallPrompt _prompt;
    private readonly Func<InstallRequest, bool> _isCatalog;
    private readonly object _gate = new();

    /// <param name="directory">Folder for installs.json, project-rules.json and install-audit.jsonl.</param>
    /// <param name="isCatalog">True only for something inside T-Rex's own catalog. The caller supplies the lookup; a request cannot claim it.</param>
    public InstallPipeline(string directory, IInstallPrompt prompt, Func<InstallRequest, bool> isCatalog)
    {
        _directory = directory;
        _prompt = prompt;
        _isCatalog = isCatalog;
    }

    private string RecordsPath => Path.Combine(_directory, "installs.json");
    private string RulesPath => Path.Combine(_directory, "project-rules.json");
    private string AuditPath => Path.Combine(_directory, "install-audit.jsonl");

    [GeneratedRegex("^[0-9a-f]{40}$")]
    private static partial Regex CommitSha();

    [GeneratedRegex(@"^v?\d+(\.\d+){1,3}([-+][0-9A-Za-z.\-]+)?$")]
    private static partial Regex VersionTag();

    /// <summary>A pin is a full commit hash, a version tag or an exact version. A branch name or "latest" is never a pin.</summary>
    public static bool IsPin(string pin) => CommitSha().IsMatch(pin) || VersionTag().IsMatch(pin);

    public InstallOrigin OriginOf(InstallRequest request) => _isCatalog(request) ? InstallOrigin.Catalog : InstallOrigin.External;

    /// <summary>Whether a request would run with no prompt right now. Used by hosts and tests; the decision itself lives here and nowhere else.</summary>
    public bool WouldBeSilent(InstallRequest request, FullAccessPolicy access, string project, PreparedInstall? prepared = null) =>
        OriginOf(request) == InstallOrigin.Catalog ? access.Allows(AccessEffect.CatalogInstalls) : prepared is not null && HasRule(request, project, prepared.Pin);

    public async Task<InstallOutcome> RunAsync(InstallRequest request, InstallActions actions, FullAccessPolicy access, string project, CancellationToken cancellationToken)
    {
        var origin = OriginOf(request);
        Audit("requested", request, origin, project, "");
        PreparedInstall prepared;
        try { prepared = await actions.PrepareAsync(request, cancellationToken).ConfigureAwait(false); }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            Audit("refused", request, origin, project, "could not verify: " + ex.Message);
            return new(InstallStatus.Refused, "Not installed. T-Rex could not verify the source: " + ex.Message);
        }
        if (origin == InstallOrigin.External && !IsPin(prepared.Pin))
        {
            Audit("refused", request, origin, project, "no commit or version pin");
            return new(InstallStatus.Refused, "Not installed. The source is not pinned to a commit or a version.");
        }
        if (prepared.ContentHash.Length == 0)
        {
            Audit("refused", request, origin, project, "no content hash");
            return new(InstallStatus.Refused, "Not installed. The content could not be hashed, so it cannot be verified.");
        }

        var approvedBy = "full-access";
        var prompted = false;
        if (!WouldBeSilent(request, access, project, prepared))
        {
            prompted = true;
            var choice = await _prompt.AskAsync(Dialog(request, origin, prepared), cancellationToken).ConfigureAwait(false);
            if (choice == InstallChoice.Deny)
            {
                Audit("declined", request, origin, project, "");
                return new(InstallStatus.Declined, "Not installed. You declined.", Prompted: true);
            }
            if (choice == InstallChoice.AlwaysAllowForProject) AddRule(request, project, prepared.Pin);
            approvedBy = "user";
        }
        else if (origin == InstallOrigin.External) approvedBy = "project-rule";

        InstalledContent installed;
        try { installed = await actions.InstallAsync(request, prepared, cancellationToken).ConfigureAwait(false); }
        catch (InstallVerificationException ex)
        {
            Audit("refused", request, origin, project, ex.Message);
            return new(InstallStatus.Refused, "Not installed. " + ex.Message, Prompted: prompted);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            Audit("failed", request, origin, project, ex.Message);
            return new(InstallStatus.Failed, "Install failed: " + ex.Message, Prompted: prompted);
        }
        var record = new InstallRecord
        {
            Id = request.Id, Kind = request.Kind, Origin = origin, Name = request.Name, SourceUrl = request.SourceUrl, Pin = prepared.Pin,
            ContentHash = installed.ContentHash, LocalId = installed.LocalId, Project = project, RequestedBy = request.RequestedBy, ApprovedBy = approvedBy,
        };
        if (!string.Equals(installed.ContentHash, prepared.ContentHash, StringComparison.OrdinalIgnoreCase))
        {
            string? removalError = null;
            try { await actions.UninstallAsync(record, cancellationToken).ConfigureAwait(false); }
            catch (Exception ex) when (ex is not OperationCanceledException) { removalError = Runtime.Redactor.Redact(ex.Message); }
            if (removalError is not null)
            {
                // Never claim a rollback that did not happen: unverified content may still be installed.
                var where = request.Name + (installed.LocalId.Length > 0 && installed.LocalId != request.Name ? $" (installed as {installed.LocalId})" : "");
                Audit("rollback_failed", request, origin, project, "content hash changed after the dialog; removal failed: " + removalError);
                return new(InstallStatus.Refused, $"Not installed. The content on disk does not match the hash that was verified, and removing it failed: {removalError} "
                    + $"Unverified content may remain for {where}. Remove it before using it.", Prompted: prompted);
            }
            Audit("refused", request, origin, project, "content hash changed after the dialog; rolled back");
            return new(InstallStatus.Refused, "Not installed. The content on disk does not match the hash that was verified, so it was removed.", Prompted: prompted);
        }
        Save(record);
        Audit("installed", request, origin, project, $"pin {prepared.Pin}, hash {prepared.ContentHash}, approved by {approvedBy}");
        return new(InstallStatus.Installed, "Installed.", record, prompted);
    }

    public static InstallDialogModel Dialog(InstallRequest request, InstallOrigin origin, PreparedInstall prepared) => new(
        origin == InstallOrigin.Catalog ? $"Install {request.Name}?" : $"Install {request.Name} from outside T-Rex's catalog?",
        $"{request.Kind}: {request.Name}", request.SourceUrl, prepared.Pin, prepared.ContentHash, prepared.Runs, request.RequestedBy) { Size = prepared.Size };

    // ---------------------------------------------------------------- records, rules, audit

    public IReadOnlyList<InstallRecord> Records() => Read<List<InstallRecord>>(RecordsPath) ?? [];

    public InstallRecord? Find(string id) => Records().FirstOrDefault(item => item.Id.Equals(id, StringComparison.OrdinalIgnoreCase));

    public async Task<bool> UninstallAsync(string id, InstallActions actions, CancellationToken cancellationToken)
    {
        if (Find(id) is not { } record) return false;
        await actions.UninstallAsync(record, cancellationToken).ConfigureAwait(false);
        lock (_gate) Write(RecordsPath, Records().Where(item => !item.Id.Equals(id, StringComparison.OrdinalIgnoreCase)).ToList());
        Audit("uninstalled", new(record.Kind, record.Id, record.Name, record.SourceUrl, "user"), record.Origin, record.Project, "");
        return true;
    }

    private bool HasRule(InstallRequest request, string project, string pin) =>
        (Read<List<string>>(RulesPath) ?? []).Contains(RuleKey(request, project, pin), StringComparer.Ordinal);

    private static string RuleKey(InstallRequest request, string project, string pin) =>
        string.Join('\n', Path.GetFullPath(project.Length > 0 ? project : "."), request.Kind, request.SourceUrl, pin);

    private void AddRule(InstallRequest request, string project, string pin)
    {
        lock (_gate)
        {
            var rules = Read<List<string>>(RulesPath) ?? [];
            var key = RuleKey(request, project, pin);
            if (!rules.Contains(key, StringComparer.Ordinal)) rules.Add(key);
            Write(RulesPath, rules);
        }
    }

    private void Save(InstallRecord record)
    {
        lock (_gate)
        {
            var records = Records().Where(item => !item.Id.Equals(record.Id, StringComparison.OrdinalIgnoreCase)).ToList();
            records.Add(record);
            Write(RecordsPath, records);
        }
    }

    private void Audit(string step, InstallRequest request, InstallOrigin origin, string project, string detail)
    {
        try
        {
            Directory.CreateDirectory(_directory);
            var line = JsonSerializer.Serialize(new { at = DateTimeOffset.UtcNow, step, kind = request.Kind.ToString(), id = request.Id, origin = origin.ToString(), source = request.SourceUrl, requestedBy = request.RequestedBy, project, detail = Runtime.Redactor.Redact(detail) });
            lock (_gate)
            {
                File.AppendAllText(AuditPath, line + "\n");
                Trex.Core.Platform.OwnerOnly.RestrictFile(AuditPath);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }

    /// <summary>The audit log, newest last.</summary>
    public IReadOnlyList<string> AuditLines() => File.Exists(AuditPath) ? File.ReadAllLines(AuditPath) : [];

    private static T? Read<T>(string path)
    {
        try { return File.Exists(path) ? JsonSerializer.Deserialize<T>(File.ReadAllText(path)) : default; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException) { return default; }
    }

    private void Write<T>(string path, T value)
    {
        Directory.CreateDirectory(_directory);
        var temporary = path + ".tmp";
        File.WriteAllText(temporary, JsonSerializer.Serialize(value, new JsonSerializerOptions { WriteIndented = true }));
        File.Move(temporary, path, overwrite: true);
    }
}
