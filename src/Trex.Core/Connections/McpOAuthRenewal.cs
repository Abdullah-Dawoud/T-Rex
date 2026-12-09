using Trex.Core.Agents;
using Trex.Core.Platform;

namespace Trex.Core.Connections;

/// <summary>
/// Keeps a hosted server's token usable. Before a call goes out, a token whose stored expiry has passed is renewed from the refresh token
/// kept when the person signed in, the renewed token is stored, and the call goes out with it. One attempt per call: a refresh that fails
/// is the reason that call cannot go out, and it is never retried in a loop, because a dead refresh token needs the person to sign in again
/// rather than another request.
/// </summary>
public static class McpOAuthRenewal
{
    /// <summary>
    /// The spec to use for this call: the same one when the token is still good or the server is not one T-Rex signed in to, and a copy
    /// carrying the renewed token when it was not. Throws <see cref="McpOAuthException"/> when the provider refuses the refresh.
    /// </summary>
    public static async Task<McpServerSpec> EnsureFreshAsync(ISecureStore store, McpServerSpec spec, McpOAuthFlow flow, CancellationToken cancellationToken)
    {
        if (!spec.IsRemote || spec.BearerEnvironmentVariable is not { Length: > 0 } name || spec.SkillId.Length == 0) return spec;
        if (!McpOAuthStore.Expired(store, spec.SkillId, DateTimeOffset.UtcNow)) return spec;
        if (McpOAuthStore.RefreshTokenOf(store, spec.SkillId) is not { Length: > 0 } refresh) return spec;
        if (McpOAuthStore.RenewalRequest(store, spec.SkillId, spec.Url ?? "") is not { } request) return spec;
        var tokens = await flow.RefreshAsync(request, refresh, request.TokenEndpoint, cancellationToken).ConfigureAwait(false);
        McpOAuthStore.Save(store, spec.SkillId, tokens, request, tokens.TokenEndpoint);
        var secrets = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var (secretName, value) in spec.SecretEnvironment) secrets[secretName] = value;
        secrets[name] = tokens.AccessToken;
        return spec with { SecretEnvironment = secrets };
    }
}
