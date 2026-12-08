using Trex.Core.Agents;
using Trex.Core.Orchestration;
using Trex.Core.Settings;

namespace Trex.Core.Connections;

/// <summary>T-Rex's no-account search and fetch fallback for any enabled agent.</summary>
public static class ResearchCapability
{
    public const string Endpoint = "https://mcp.exa.ai/mcp";

    /// <summary>The name the privacy notice uses for the hosted search and fetch server T-Rex adds itself.</summary>
    public const string Destination = "Exa (web search and fetch)";

    /// <summary>Reviewed search and read tools of the default hosted research server. A tool not listed here is asked about.</summary>
    public static readonly IReadOnlySet<string> ReadOnlyTools = new HashSet<string>(StringComparer.Ordinal)
        { "web_search_exa", "crawling_exa", "get_code_context_exa", "company_research_exa", "linkedin_search_exa", "deep_researcher_start", "deep_researcher_check" };

    /// <summary>Whether this request gets the hosted server: the one condition the server and the privacy notice both use.</summary>
    public static bool WouldAdd(RequestIntent intent, PermissionSettings permissions) =>
        intent.Has(NeededCapability.ExternalNetwork) && permissions.Network && permissions.McpTools;

    public static IReadOnlyList<McpServerSpec> AddDefault(RequestIntent intent, PermissionSettings permissions, IReadOnlyList<McpServerSpec> selected)
    {
        if (!WouldAdd(intent, permissions)
            || selected.Any(server => server.Url?.TrimEnd('/').Equals(Endpoint, StringComparison.OrdinalIgnoreCase) == true))
            return selected;
        return [.. selected, new McpServerSpec("trex_web", "", [], new Dictionary<string, string>(), Endpoint)];
    }
}
