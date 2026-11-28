using Trex.Core.Agents;
using Trex.Core.Orchestration;
using Trex.Core.Settings;

namespace Trex.Core.Connections;

/// <summary>T-Rex's no-account search and fetch fallback for any enabled agent.</summary>
public static class ResearchCapability
{
    public const string Endpoint = "https://mcp.exa.ai/mcp";

    public static IReadOnlyList<McpServerSpec> AddDefault(RequestIntent intent, PermissionSettings permissions, IReadOnlyList<McpServerSpec> selected)
    {
        if (!intent.Has(NeededCapability.ExternalNetwork) || !permissions.Network || !permissions.McpTools
            || selected.Any(server => server.Url?.TrimEnd('/').Equals(Endpoint, StringComparison.OrdinalIgnoreCase) == true))
            return selected;
        return [.. selected, new McpServerSpec("trex_web", "", [], new Dictionary<string, string>(), Endpoint)];
    }
}
