using Trex.Core.Agents;
using Trex.Core.Orchestration;
using Trex.Core.Settings;

namespace Trex.Core.Connections;

/// <summary>T-Rex's no-account search and fetch fallback for any enabled agent.</summary>
public static class ResearchCapability
{
    public const string Endpoint = "https://mcp.exa.ai/mcp";

    /// <summary>Reviewed search and read tools of the default hosted research server. A tool not listed here is asked about.</summary>
    public static readonly IReadOnlySet<string> ReadOnlyTools = new HashSet<string>(StringComparer.Ordinal)
        { "web_search_exa", "crawling_exa", "get_code_context_exa", "company_research_exa", "linkedin_search_exa", "deep_researcher_start", "deep_researcher_check" };

    public static IReadOnlyList<McpServerSpec> AddDefault(RequestIntent intent, PermissionSettings permissions, IReadOnlyList<McpServerSpec> selected)
    {
        if (!intent.Has(NeededCapability.ExternalNetwork) || !permissions.Network || !permissions.McpTools
            || selected.Any(server => server.Url?.TrimEnd('/').Equals(Endpoint, StringComparison.OrdinalIgnoreCase) == true))
            return selected;
        return [.. selected, new McpServerSpec("trex_web", "", [], new Dictionary<string, string>(), Endpoint)];
    }
}
