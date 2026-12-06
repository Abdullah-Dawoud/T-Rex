namespace Trex.Core.Connections;

/// <summary>
/// How the settings of a hosted MCP server are sent. Only a setting named as a header is sent, and only under that name: an
/// Authorization header with the Bearer scheme becomes the bearer token, every other header (for example X-API-Key) is sent as it is.
/// A setting that is not a header (an environment entry such as a base URL) is never promoted to a token; it is listed in
/// <see cref="NotSent"/> so the user can see it is not used.
/// </summary>
public sealed record RemoteMcpCredentials(string? BearerToken, IReadOnlyDictionary<string, string> Headers, IReadOnlyList<string> NotSent)
{
    /// <summary>Maps <paramref name="values"/> (setting name to value); the names in <paramref name="headerNames"/> are headers.</summary>
    public static RemoteMcpCredentials Map(IReadOnlyDictionary<string, string> values, IEnumerable<string> headerNames)
    {
        var headerSet = new HashSet<string>(headerNames, StringComparer.OrdinalIgnoreCase);
        string? bearer = null;
        var headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var notSent = new List<string>();
        foreach (var (name, raw) in values.OrderBy(pair => pair.Key, StringComparer.Ordinal))
        {
            var value = raw.Trim();
            if (value.Length == 0) continue;
            if (!headerSet.Contains(name) || !IsHeaderName(name)) { notSent.Add(name); continue; }
            if (name.Equals("Authorization", StringComparison.OrdinalIgnoreCase))
            {
                if (value.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase)) { bearer = value["Bearer ".Length..].Trim(); continue; }
                // A bare token (no scheme, as a registry form asks for it) is the bearer token.
                if (!value.Contains(' ')) { bearer = value; continue; }
                // Another scheme (for example Basic) cannot be sent as a bearer token and is not sent at all rather than sent wrongly.
                notSent.Add(name);
                continue;
            }
            headers[name] = value;
        }
        return new RemoteMcpCredentials(bearer, headers, notSent);
    }

    /// <summary>An HTTP header name (RFC 9110 token characters only).</summary>
    public static bool IsHeaderName(string name) =>
        name.Length is > 0 and <= 64 && name.All(c => char.IsAsciiLetterOrDigit(c) || "!#$%&'*+-.^_`|~".Contains(c));

    /// <summary>A value as the import dialog shows it: never the secret itself, only its length and its last characters when it is long.</summary>
    public static string Masked(string value) =>
        value.Length >= 12 ? $"•••• {value[^4..]} ({value.Length} characters)" : $"•••• ({value.Length} characters)";

    /// <summary>One line per setting saying where it goes, for the dialog that confirms the import.</summary>
    public IEnumerable<string> Describe()
    {
        if (BearerToken is { Length: > 0 } token) yield return $"Authorization: Bearer {Masked(token)}";
        foreach (var (name, value) in Headers.OrderBy(pair => pair.Key, StringComparer.OrdinalIgnoreCase)) yield return $"{name}: {Masked(value)}";
        foreach (var name in NotSent)
            yield return name.Equals("Authorization", StringComparison.OrdinalIgnoreCase)
                ? $"{name}: not sent (only the Bearer scheme is supported)"
                : $"{name}: not sent (a hosted server receives only headers)";
    }
}
