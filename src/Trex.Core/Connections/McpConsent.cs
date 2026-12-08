namespace Trex.Core.Connections;

/// <summary>
/// What a person approved when they chose "Use as-is", and the check that the thing running is still the thing they approved.
///
/// The acknowledgement used to be keyed on the server's source and name alone. A config that later changed its command, its arguments or its
/// address kept the old approval, so T-Rex used a definition nobody had seen: the thing approved and the thing that runs could be two different
/// things, silently. An entry now stores the key and the definition it was approved at, which both makes the comparison honest and lets a changed
/// definition be shown as a change instead of as a second blank question.
/// </summary>
public static class McpConsent
{
    private const char Separator = '|';

    /// <summary>The definition a person is approving: the transport and everything it runs or contacts.</summary>
    public static string Definition(ExternalMcpServer server) =>
        server.Transport == "http" ? "http " + server.Url.Trim() : "command " + server.Summary.Trim();

    /// <summary>The stored entry: the server key, then the definition it was approved at.</summary>
    public static string Entry(string key, string definition) => key + Separator + definition;

    /// <summary>The definition approved for this key, or null when nothing was approved for it.</summary>
    public static string? Approved(string key, IEnumerable<string> acknowledged)
    {
        var prefix = key + Separator;
        var entry = acknowledged.LastOrDefault(item => item.StartsWith(prefix, StringComparison.Ordinal));
        return entry is null ? null : entry[prefix.Length..];
    }

    /// <summary>True when this exact definition was approved for this server, so nothing has changed since.</summary>
    public static bool IsApproved(ExternalMcpServer server, IEnumerable<string> acknowledged) =>
        Approved(server.Key, acknowledged) == Definition(server);

    /// <summary>
    /// The definition that was approved before, when it is not the one in front of the person now. Null when nothing was approved, or when what
    /// was approved is what is running.
    /// </summary>
    public static string? ChangedFrom(ExternalMcpServer server, IEnumerable<string> acknowledged) =>
        Approved(server.Key, acknowledged) is { } approved && approved != Definition(server) ? approved : null;
}
