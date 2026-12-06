using System.Security.Cryptography;
using System.Text;

namespace Trex.Core.Agents;

/// <summary>
/// How the secrets of the MCP servers given to one native agent process reach that process. Every server's secrets are kept apart: each is
/// passed under a variable name derived from the server's identity, and the server's own configuration expands that name, so two servers that
/// use the same variable name (every custom hosted server uses MCP_ACCESS_TOKEN) never read each other's token.
/// </summary>
internal static class McpServerEnvironment
{
    /// <summary>The variable that carries <paramref name="name"/> for <paramref name="server"/> in the agent's environment.</summary>
    internal static string Scoped(McpServerSpec server, string name) =>
        "TREX_MCP_" + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(server.Name)))[..8] + "_" + name;

    /// <summary>
    /// The variables to add to the agent's environment. With <paramref name="localByOwnName"/> a local (stdio) server's secrets keep their own
    /// names, because that agent forwards them to the server by name and has no way to rename them (Codex's env_vars); a name that two such
    /// servers declare with different values cannot be told apart, so it is withheld from both and returned in <c>Withheld</c>. Hosted servers,
    /// and local servers of an agent that maps names itself, always get scoped names.
    /// </summary>
    internal static (Dictionary<string, string> Values, IReadOnlyList<string> Withheld) For(IEnumerable<McpServerSpec> servers, bool localByOwnName)
    {
        var values = new Dictionary<string, string>(StringComparer.Ordinal);
        var shared = new Dictionary<string, string>(StringComparer.Ordinal);
        var withheld = new SortedSet<string>(StringComparer.Ordinal);
        foreach (var server in servers)
            foreach (var (name, value) in server.SecretEnvironment)
            {
                if (server.IsRemote || !localByOwnName) { values[Scoped(server, name)] = value; continue; }
                if (shared.TryGetValue(name, out var earlier) && !string.Equals(earlier, value, StringComparison.Ordinal)) withheld.Add(name);
                else shared[name] = value;
            }
        foreach (var (name, value) in shared)
            if (!withheld.Contains(name)) values[name] = value;
        return (values, [.. withheld]);
    }

    /// <summary>Adds <paramref name="values"/> to the agent's environment and removes every withheld name, so no inherited value stands in.</summary>
    internal static void Apply(IDictionary<string, string?> environment, (Dictionary<string, string> Values, IReadOnlyList<string> Withheld) secrets)
    {
        foreach (var name in secrets.Withheld) environment.Remove(name);
        foreach (var (name, value) in secrets.Values) environment[name] = value;
    }

    /// <summary>The activity line for withheld names: names only, never a value.</summary>
    internal static string WithheldNotice(IReadOnlyList<string> withheld) =>
        "Two connected tool servers use " + string.Join(", ", withheld) + " with different values. Codex passes it to local servers by that name, so"
        + " T-Rex withheld it from both rather than give one server the other's secret. Use one of these servers at a time with Codex.";
}
