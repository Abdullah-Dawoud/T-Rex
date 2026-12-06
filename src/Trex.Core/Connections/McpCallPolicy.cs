using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Trex.Core.Agents;

namespace Trex.Core.Connections;

/// <summary>
/// A server definition object T-Rex created and reviewed. <paramref name="Tools"/> lists the read-only tools; null means the
/// whole server is read-only by T-Rex's own contract (for example the local Graphify reader). Matching is by object identity.
/// </summary>
public sealed record TrustedMcpServer(McpServerSpec Spec, IReadOnlySet<string>? Tools)
{
    public bool Covers(McpServerSpec spec, string tool) => ReferenceEquals(Spec, spec) && (Tools is null || Tools.Contains(tool));
}

/// <summary>What T-Rex can say about a connected tool's effect. Names and descriptions never lower this value.</summary>
public enum McpEffectHint { Unknown, ExternalSend, Destructive, Financial }

/// <summary>
/// One connected-tool call waiting for the user's answer. The approval covers exactly this server identity, this tool and these
/// canonical arguments. The gateway compares all three again immediately before dispatch.
/// </summary>
public sealed record McpCallApproval(string Server, string Tool, string ArgumentsDigest, string ArgumentsPreview, string ServerFingerprint, McpEffectHint Hint)
{
    /// <summary>How many recognised secret tokens <see cref="ArgumentsPreview"/> masks. Every other character of the arguments is shown.</summary>
    public int MaskedSecrets { get; init; }
    /// <summary>False when the arguments are too long to show in full. Such a call is refused, never approved in part.</summary>
    public bool Approvable { get; init; } = true;
    /// <summary>The exact action shown to the user: server, tool, the complete arguments (secret tokens masked) and the short server fingerprint.</summary>
    public string ExactAction => $"{Server}/{Tool} {ArgumentsPreview} [server {ServerFingerprint[..Math.Min(12, ServerFingerprint.Length)]}]";
    /// <summary>The action for logs and audit: also masks values after words such as "token=".</summary>
    public string AuditText => Runtime.Redactor.Redact(ExactAction);
}

/// <summary>
/// Deny-by-default policy for connected (MCP) tool calls. A server's tool names, descriptions and annotations are untrusted
/// metadata: they can raise the warning shown to the user but can never prove a call is harmless. A call runs without a
/// per-call approval only when a trusted T-Rex source classified it as read-only (see <see cref="AgentInvocation.TrustedReadOnlyMcpTool"/>)
/// or it is one of T-Rex's own protocol-level resource reads.
/// </summary>
public static class McpCallPolicy
{
    /// <summary>T-Rex's own resource tools. They map to MCP resources/list and resources/read, which are reads by protocol.</summary>
    public const string ListResources = "trex_list_resources";
    public const string ReadResource = "trex_read_resource";

    private static readonly HashSet<string> Financial = new(StringComparer.Ordinal)
        { "pay", "payment", "payments", "purchase", "buy", "checkout", "charge", "refund", "transfer", "transfers", "withdraw", "fund", "funds", "invoice", "order", "trade", "swap", "wire" };
    private static readonly HashSet<string> Destructive = new(StringComparer.Ordinal)
        { "delete", "del", "remove", "rm", "destroy", "drop", "purge", "erase", "wipe", "truncate", "kill", "revoke", "reset", "overwrite", "unlink", "trash" };
    private static readonly HashSet<string> Sending = new(StringComparer.Ordinal)
        { "send", "post", "publish", "email", "mail", "sendmail", "message", "reply", "forward", "tweet", "share", "submit", "deploy", "push", "merge", "invite", "notify", "upload", "comment" };

    /// <summary>
    /// A warning hint from the tool name: camelCase, digits and punctuation are split, and each word and the whole
    /// lower-case name are compared. This only chooses the wording and the permission switch of the question; it never skips it.
    /// </summary>
    public static McpEffectHint Hint(string toolName)
    {
        var words = Words(toolName);
        if (words.Any(Financial.Contains)) return McpEffectHint.Financial;
        if (words.Any(Destructive.Contains)) return McpEffectHint.Destructive;
        if (words.Any(Sending.Contains)) return McpEffectHint.ExternalSend;
        return McpEffectHint.Unknown;
    }

    internal static IReadOnlyList<string> Words(string name)
    {
        var spaced = Regex.Replace(name, @"(?<=[a-z0-9])(?=[A-Z])|(?<=[A-Z])(?=[A-Z][a-z])", " ");
        var words = Regex.Split(spaced.ToLowerInvariant(), @"[^\p{L}]+").Where(word => word.Length > 0).ToList();
        words.Add(Regex.Replace(name.ToLowerInvariant(), @"[^\p{L}]+", ""));
        // Concatenated names such as "sendmail" or "deleterecord": a known verb at the start or end of the joined name.
        var joined = words[^1];
        foreach (var verb in Financial.Concat(Destructive).Concat(Sending).Where(verb => verb.Length >= 4))
            if (joined.StartsWith(verb, StringComparison.Ordinal) || joined.EndsWith(verb, StringComparison.Ordinal)) words.Add(verb);
        return words;
    }

    /// <summary>A stable SHA-256 over the server's identity: name, program, arguments, URL, owning skill and environment (values hashed).</summary>
    public static string Fingerprint(McpServerSpec spec)
    {
        var text = new StringBuilder();
        text.Append(spec.Name).Append('\n').Append(spec.Command).Append('\n');
        foreach (var argument in spec.Arguments) text.Append(argument).Append('\u0001');
        text.Append('\n').Append(spec.Url ?? "").Append('\n').Append(spec.BearerEnvironmentVariable ?? "").Append('\n').Append(spec.SkillId).Append('\n');
        foreach (var (key, value) in spec.SecretEnvironment.OrderBy(pair => pair.Key, StringComparer.Ordinal))
            text.Append(key).Append('=').Append(Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(value)))).Append('\u0001');
        // Named headers are part of the identity only when present, so the fingerprint of a server without them is unchanged.
        if (spec.SecretHeaders is { Count: > 0 } headers)
        {
            text.Append("\nheaders\n");
            foreach (var (name, secret) in headers.OrderBy(pair => pair.Key, StringComparer.OrdinalIgnoreCase)) text.Append(name).Append('=').Append(secret).Append('\u0001');
        }
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text.ToString())));
    }

    /// <summary>Canonical JSON (object keys sorted, ordinal) of the arguments.</summary>
    public static string CanonicalJson(JsonElement arguments)
    {
        using var stream = new MemoryStream();
        using (var writer = new Utf8JsonWriter(stream)) Write(arguments, writer);
        return Encoding.UTF8.GetString(stream.ToArray());

        static void Write(JsonElement value, Utf8JsonWriter writer)
        {
            switch (value.ValueKind)
            {
                case JsonValueKind.Object:
                    writer.WriteStartObject();
                    foreach (var property in value.EnumerateObject().OrderBy(property => property.Name, StringComparer.Ordinal))
                    {
                        writer.WritePropertyName(property.Name);
                        Write(property.Value, writer);
                    }
                    writer.WriteEndObject();
                    break;
                case JsonValueKind.Array:
                    writer.WriteStartArray();
                    foreach (var item in value.EnumerateArray()) Write(item, writer);
                    writer.WriteEndArray();
                    break;
                default: value.WriteTo(writer); break;
            }
        }
    }

    public static string Digest(JsonElement arguments) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(CanonicalJson(arguments))));

    /// <summary>
    /// The longest arguments (canonical JSON) the approval dialog shows in full. Larger calls are refused. It is above the longest command the
    /// T-Rex terminal accepts (<see cref="Orchestration.CommandPolicy.MaxApprovableLength"/>) plus its JSON wrapping.
    /// </summary>
    public const int MaxApprovalArgumentsLength = 4000;

    /// <summary>
    /// The complete arguments for the approval dialog: never cut. Only recognised secret tokens are masked, each with a visible marker
    /// (see <see cref="Runtime.Redactor.MaskForApproval"/>), so no part of a command the user approves is hidden.
    /// </summary>
    public static string Preview(JsonElement arguments, out int masked) => Runtime.Redactor.MaskForApproval(CanonicalJson(arguments), out masked);

    public static string Preview(JsonElement arguments) => Preview(arguments, out _);

    public static McpCallApproval Request(McpServerSpec spec, string tool, JsonElement arguments)
    {
        var canonical = CanonicalJson(arguments);
        return new(spec.Name, tool, Digest(arguments), Preview(arguments, out var masked), Fingerprint(spec), Hint(tool))
        {
            MaskedSecrets = masked, Approvable = canonical.Length <= MaxApprovalArgumentsLength,
        };
    }

    /// <summary>True when the approval still names exactly this server identity, tool and arguments.</summary>
    public static bool StillMatches(McpCallApproval approval, McpServerSpec spec, string tool, JsonElement arguments) =>
        approval.Server == spec.Name && approval.Tool == tool
        && approval.ServerFingerprint == Fingerprint(spec) && approval.ArgumentsDigest == Digest(arguments);
}
