using System.Net;
using System.Text;
using Trex.Core.Agents;
using Trex.Core.Connections;
using Trex.Core.Platform;
using Trex.Core.Skills;

namespace Trex.Tests;

/// <summary>
/// The sign-in for a hosted MCP server runs in the person's own browser and ends with a token stored on this computer. These tests hold the
/// parts that can be checked without a provider: the PKCE pair the provider will verify, the header that says where a server's
/// authorization server lives, the redirect receiver, and the renewal that decides whether a call goes out with the stored token or a
/// fresh one.
/// </summary>
public sealed class McpOAuthTests
{
    private const string SkillId = "custom-hosted";
    private const string TokenUrl = "https://provider.example.com/token";

    [Fact]
    public void The_pkce_challenge_matches_the_rfc_example()
    {
        // RFC 7636, appendix B: the verifier and the S256 challenge the specification prints for it.
        Assert.Equal("E9Melhoa2OwvFrEMTJguCHaoeK1t8URWbuGJSstw-cM", McpOAuthFlow.PkceChallenge("dBjftJeZ4CVP-mB92K27uhbUJU1p1r_wW1gFWFOEjXk"));
    }

    [Fact]
    public void A_new_verifier_is_url_safe_and_inside_the_length_the_specification_allows()
    {
        for (var attempt = 0; attempt < 20; attempt++)
        {
            var verifier = McpOAuthFlow.PkceVerifier();
            Assert.InRange(verifier.Length, 43, 128);
            Assert.All(verifier, character => Assert.True(char.IsAsciiLetterOrDigit(character) || character is '-' or '_', "A verifier is base64url: " + verifier));
        }
        Assert.NotEqual(McpOAuthFlow.PkceVerifier(), McpOAuthFlow.PkceVerifier());
    }

    [Fact]
    public void The_metadata_address_is_read_from_the_servers_own_401()
    {
        using var response = new HttpResponseMessage(HttpStatusCode.Unauthorized);
        response.Headers.TryAddWithoutValidation("WWW-Authenticate", "Bearer resource_metadata=\"https://example.com/.well-known/oauth-protected-resource\"");
        Assert.Equal("https://example.com/.well-known/oauth-protected-resource", McpOAuthDiscovery.AdvertisedMetadata(response)?.ToString());
    }

    [Fact]
    public void A_header_without_a_usable_address_gives_nothing()
    {
        using var bare = new HttpResponseMessage(HttpStatusCode.Unauthorized);
        Assert.Null(McpOAuthDiscovery.AdvertisedMetadata(bare));

        // An address that is not https is not followed: the metadata decides where a browser is sent.
        using var plain = new HttpResponseMessage(HttpStatusCode.Unauthorized);
        plain.Headers.TryAddWithoutValidation("WWW-Authenticate", "Bearer resource_metadata=\"http://example.com/metadata\"");
        Assert.Null(McpOAuthDiscovery.AdvertisedMetadata(plain));
    }

    [Fact]
    public void Typed_endpoints_are_used_only_when_both_are_https()
    {
        Assert.True(new McpOAuthRequest { AuthorizationEndpoint = "https://provider.example.com/authorize", TokenEndpoint = TokenUrl }.HasTypedEndpoints);
        Assert.False(new McpOAuthRequest { AuthorizationEndpoint = "https://provider.example.com/authorize" }.HasTypedEndpoints);
        Assert.False(new McpOAuthRequest { AuthorizationEndpoint = "http://provider.example.com/authorize", TokenEndpoint = TokenUrl }.HasTypedEndpoints);
    }

    [Fact]
    public async Task The_loopback_listener_answers_with_the_code_and_ignores_another_attempts_state()
    {
        using var listener = McpOAuthFlow.LoopbackListener.Start();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        var waiting = listener.WaitForCallbackAsync("state-123", timeout.Token);
        using var http = new HttpClient();
        // Another sign-in's answer, and then this one's: only the code carrying our state is returned.
        using var ignored = await http.GetAsync(new Uri(listener.RedirectUri + "?state=someone-else&code=wrong"), timeout.Token);
        using var accepted = await http.GetAsync(new Uri(listener.RedirectUri + "?state=state-123&code=right"), timeout.Token);
        Assert.Equal("right", await waiting);
        Assert.Equal(HttpStatusCode.OK, accepted.StatusCode);
    }

    [Fact]
    public async Task An_expired_token_is_renewed_before_the_call_goes_out()
    {
        var store = SignedIn(expiresAt: DateTimeOffset.UtcNow.AddMinutes(-5));
        var handler = new TokenHandler(HttpStatusCode.OK, """{"access_token":"renewed","token_type":"Bearer","expires_in":3600,"refresh_token":"refresh-2"}""");

        var fresh = await McpOAuthRenewal.EnsureFreshAsync(store, Spec("stale"), new McpOAuthFlow(handler: handler), CancellationToken.None);

        Assert.Equal("renewed", fresh.SecretEnvironment["MCP_ACCESS_TOKEN"]);
        Assert.Equal(1, handler.Calls);
        Assert.Equal("renewed", store.Get(SkillManager.SecretKey(SkillId, McpOAuthStore.AccessToken)));
        Assert.Equal("refresh-2", store.Get(SkillManager.SecretKey(SkillId, McpOAuthStore.RefreshToken)));
    }

    [Fact]
    public async Task A_token_that_is_still_good_is_not_renewed()
    {
        var store = SignedIn(expiresAt: DateTimeOffset.UtcNow.AddMinutes(30));
        var handler = new TokenHandler(HttpStatusCode.OK, """{"access_token":"unused"}""");

        var spec = Spec("still-good");
        var same = await McpOAuthRenewal.EnsureFreshAsync(store, spec, new McpOAuthFlow(handler: handler), CancellationToken.None);

        Assert.Equal("still-good", same.SecretEnvironment["MCP_ACCESS_TOKEN"]);
        Assert.Equal(0, handler.Calls);
    }

    [Fact]
    public async Task A_refused_refresh_fails_the_call_once_and_says_why()
    {
        var store = SignedIn(expiresAt: DateTimeOffset.UtcNow.AddMinutes(-5));
        var handler = new TokenHandler(HttpStatusCode.BadRequest, """{"error":"invalid_grant","error_description":"refresh token expired"}""");

        var failure = await Assert.ThrowsAsync<McpOAuthException>(() =>
            McpOAuthRenewal.EnsureFreshAsync(store, Spec("stale"), new McpOAuthFlow(handler: handler), CancellationToken.None));

        Assert.Contains("invalid_grant", failure.Message);
        Assert.Equal(1, handler.Calls);
        Assert.Equal("stale", store.Get(SkillManager.SecretKey(SkillId, McpOAuthStore.AccessToken)));
    }

    [Fact]
    public async Task A_server_T_rex_did_not_sign_in_to_is_left_alone()
    {
        var store = new MemoryStore();
        var handler = new TokenHandler(HttpStatusCode.OK, """{"access_token":"unused"}""");
        var spec = Spec("pasted-key");

        var same = await McpOAuthRenewal.EnsureFreshAsync(store, spec, new McpOAuthFlow(handler: handler), CancellationToken.None);

        Assert.Same(spec, same);
        Assert.Equal(0, handler.Calls);
    }

    private static McpServerSpec Spec(string token) => new(
        "hosted", "", [], new Dictionary<string, string> { ["MCP_ACCESS_TOKEN"] = token },
        "https://server.example.com/mcp", "MCP_ACCESS_TOKEN", SkillId);

    /// <summary>A secure store holding what the panel saves when a person finishes signing in.</summary>
    private static MemoryStore SignedIn(DateTimeOffset expiresAt)
    {
        var store = new MemoryStore();
        store.Set(SkillManager.SecretKey(SkillId, McpOAuthStore.AccessToken), "stale");
        store.Set(SkillManager.SecretKey(SkillId, McpOAuthStore.RefreshToken), "refresh-1");
        store.Set(SkillManager.SecretKey(SkillId, McpOAuthStore.ClientId), "client-id");
        store.Set(SkillManager.SecretKey(SkillId, McpOAuthStore.TokenEndpoint), TokenUrl);
        store.Set(SkillManager.SecretKey(SkillId, McpOAuthStore.ExpiresAt), expiresAt.ToString("O"));
        return store;
    }

    private sealed class MemoryStore : ISecureStore
    {
        private readonly Dictionary<string, string> _values = new(StringComparer.Ordinal);
        public string Mechanism => "in memory";
        public bool IsOsProtected => false;
        public bool Set(string key, string value) { _values[key] = value; return true; }
        public string? Get(string key) => _values.GetValueOrDefault(key);
        public bool Delete(string key) => _values.Remove(key);
        public IReadOnlyList<string> Keys() => _values.Keys.ToList();
    }

    /// <summary>Answers the token endpoint without a provider, and counts how many times it was asked.</summary>
    private sealed class TokenHandler(HttpStatusCode status, string body) : HttpMessageHandler
    {
        public int Calls { get; private set; }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Calls++;
            return Task.FromResult(new HttpResponseMessage(status) { Content = new StringContent(body, Encoding.UTF8, "application/json") });
        }
    }
}
