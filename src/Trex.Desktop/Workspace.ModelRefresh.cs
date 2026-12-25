using Trex.Core.Agents;
using Trex.Core.Settings;
using Avalonia.Threading;

namespace Trex.Desktop;

/// <summary>Keeps the agents' model lists current while T-Rex stays open, and says when a chosen model is gone.</summary>
public sealed partial class Workspace
{
    private DispatcherTimer? _modelTimer;
    private readonly HashSet<string> _toldMissingModels = new(StringComparer.Ordinal);

    /// <summary>Looks at the lists every few minutes; an agent is asked only when its list is stale (see <see cref="ModelCatalog.Lifetime"/>).</summary>
    internal void StartModelRefresh()
    {
        if (_modelTimer is not null || _shutdown) return;
        _modelTimer = new DispatcherTimer { Interval = TimeSpan.FromMinutes(5) };
        _modelTimer.Tick += (_, _) => _ = RefreshStaleModelsAsync();
        _modelTimer.Start();
    }

    private void StopModelRefresh() { _modelTimer?.Stop(); _modelTimer = null; }

    private readonly Dictionary<string, DateTimeOffset> _modelRetryAt = new(StringComparer.Ordinal);

    /// <summary>
    /// Asks again for every list that is stale: too old, or from another version or file of the agent's program. Only lists T-Rex already
    /// has are asked for, so an agent the person never signed in to is left alone. A list whose last refresh failed is tried again after a while.
    /// </summary>
    internal async Task RefreshStaleModelsAsync()
    {
        if (_shutdown || Scanning) return;
        var project = Project?.Path;
        var lists = Core.Registry.Adapters.Select(adapter => (adapter.Id, Provider: ModelProviderId(adapter.Id, ModelOptions(adapter.Id, Project)), Path: (string?)null)).ToList();
        // OpenCode's list can also belong to a project; it is kept current once the person has loaded it there.
        // Finding the programs and reading the lists touches the disk: never on the UI thread.
        var stale = await Task.Run(() =>
        {
            if (project is not null && ModelCatalog.NativeProject("opencode", project) is not null)
                lists.AddRange(lists.Where(item => item.Id == "opencode").Select(item => item with { Path = project }).ToArray());
            return lists.Where(item =>
            {
                if (Core.Registry.DetectionForRun(item.Id).Status is not (AgentStatus.Supported or AgentStatus.Available)) return false;
                // An agent the person already used here but whose list is missing (a new computer, a cleared cache) is asked too.
                var known = Core.Models.Cached(item.Id, item.Provider, item.Path);
                if (known is null) return item.Id == "opencode" || Core.WasVerified(item.Id);
                return known.Status != ModelDiscoveryStatus.Unavailable && Core.Models.IsStale(item.Id, item.Provider, item.Path);
            }).ToArray();
        });
        var now = DateTimeOffset.UtcNow;
        await Task.WhenAll(stale.Where(item => !_modelRetryAt.TryGetValue(item.ToString(), out var at) || at <= now).Select(async item =>
        {
            var result = await RefreshModelsAsync(item.Id, item.Provider, force: false, item.Path);
            if (result?.Status is ModelDiscoveryStatus.Ok) _modelRetryAt.Remove(item.ToString());
            else _modelRetryAt[item.ToString()] = now + TimeSpan.FromMinutes(result?.Status is ModelDiscoveryStatus.Offline ? 5 : 15);
        }));
    }

    /// <summary>The one sentence for a chosen model that a freshly read list no longer has; empty when it is there, typed by hand, or unknown.</summary>
    internal static string MissingModelText(string agent, AgentOptions options, ModelDiscovery discovery) =>
        discovery is { Status: ModelDiscoveryStatus.Ok, IsCached: false, IsLastKnown: false }
        && ModelSelection.Resolve(options.Model, options.CustomModel, discovery).Disappeared
            ? $"{agent} no longer offers {options.Model}, the model you chose. Choose another model; T-Rex does not switch models for you." : "";

    /// <summary>Said once per model while T-Rex is open.</summary>
    private void TellMissingModel(IAgentAdapter adapter, string? providerId, ModelDiscovery discovery)
    {
        var options = ModelOptions(adapter.Id, Project);
        if (providerId is not null && providerId != ModelProviderId(adapter.Id, options)) return;
        if (MissingModelText(adapter.Name, options, discovery) is { Length: > 0 } text && _toldMissingModels.Add(adapter.Id + "|" + options.Model))
            Ui?.Toast("Model no longer offered", text, ToastKind.Info);
    }
}
