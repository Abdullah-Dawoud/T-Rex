using Trex.Core.Agents;
using Trex.Core.Settings;

namespace Trex.Core.Orchestration;

public enum RecoveryMode { AskBeforeSwitching, Preapproved, StaySelected }
public enum RecoveryOperation { ReadOnly, Write }

/// <summary>Exact configured destination identity. Contains no key; an endpoint/account change invalidates consent.</summary>
public sealed record RecoveryDestination(string Agent, string Account, string Endpoint, string Model, PrivacyKind Privacy)
{
    public static RecoveryDestination ForMember(TeamMember member)
    {
        var privacy = member.Privacy;
        var endpoint = member.Provider is null ? member.Adapter.DataDestination(member.Model) : member.Provider.BaseUrl;
        if (member.Provider is { } configured && !ProviderService.IsLoopbackEndpoint(configured.BaseUrl)) privacy = PrivacyKind.Cloud;
        if (member.Adapter is OllamaAdapter)
        {
            endpoint = OllamaAdapter.Endpoint().GetLeftPart(UriPartial.Authority);
            if (!OllamaAdapter.Endpoint().IsLoopback || OllamaAdapter.IsCloudModel(member.Model)) privacy = PrivacyKind.Cloud;
        }
        if (Uri.TryCreate(endpoint, UriKind.Absolute, out var uri) && uri.Scheme is "http" or "https")
            endpoint = new UriBuilder(uri) { UserName = "", Password = "", Query = "", Fragment = "" }.Uri.GetLeftPart(UriPartial.Path);
        // Native cloud CLIs do not expose an authenticated account identity on this path.
        // Such destinations always ask; a sign-in/account change cannot reuse stale automatic consent.
        var account = privacy == PrivacyKind.Local ? "local:" + Environment.UserName
            : member.Provider is { ApiKey: { Length: > 0 } key } provider
                ? provider.Id + ":" + Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(key))) : "";
        return new(member.Id, account, endpoint, member.Model ?? "Auto", privacy);
    }
}

public sealed class RecoveryGrant
{
    public string Project { get; set; } = "";
    public RecoveryDestination? Destination { get; set; }
    public List<RecoveryOperation> Operations { get; set; } = [];
    /// <summary>Invocation budget, not a monetary price guarantee.</summary>
    public int MaximumAdditionalRuns { get; set; } = 1;
    /// <summary>Explicit permission for this bounded invocation budget when the provider exposes no enforceable price cap.</summary>
    public bool AllowUnpricedUsage { get; set; }
}

public sealed class RecoveryPolicy
{
    public RecoveryMode Mode { get; set; } = RecoveryMode.AskBeforeSwitching;
    public List<RecoveryGrant> Grants { get; set; } = [];
    public bool CanAutoSwitch(RecoveryDestination destination, RecoveryOperation operation, int used, string project = "") =>
        Mode == RecoveryMode.Preapproved && destination.Account.Length > 0
        && (destination.Privacy == PrivacyKind.Local || destination.Privacy == PrivacyKind.Cloud && destination.Model is not ("" or "Auto"))
        && Grants.Any(grant => grant.Destination == destination && SameProject(grant.Project, project)
            && grant.Operations.Contains(operation) && grant.MaximumAdditionalRuns is > 0 and <= 10
            && used < grant.MaximumAdditionalRuns && (destination.Privacy == PrivacyKind.Local || grant.AllowUnpricedUsage));

    private static bool SameProject(string saved, string current)
    {
        if (saved.Length == 0 || current.Length == 0) return saved == current;
        try { return Path.IsPathFullyQualified(saved) && Path.GetFullPath(saved).TrimEnd('/', '\\').Equals(Path.GetFullPath(current).TrimEnd('/', '\\'),
            OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal); }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException) { return false; }
    }
}
