using System.Net;
using Trex.Core.Connections;

namespace Trex.Tests;

/// <summary>
/// The sign-in for a hosted MCP server runs in the person's own browser and ends with a token stored on this computer, so the parts that
/// can be checked without a provider are checked here: the PKCE pair the provider will verify, and the one header that tells T-Rex where
/// a server's authorization server lives. Everything else in that flow needs a real client id and a real consent page.
/// </summary>
public sealed class McpOAuthTests
{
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
        Assert.True(new McpOAuthRequest { AuthorizationEndpoint = "https://provider.example.com/authorize", TokenEndpoint = "https://provider.example.com/token" }.HasTypedEndpoints);
        Assert.False(new McpOAuthRequest { AuthorizationEndpoint = "https://provider.example.com/authorize" }.HasTypedEndpoints);
        Assert.False(new McpOAuthRequest { AuthorizationEndpoint = "http://provider.example.com/authorize", TokenEndpoint = "https://provider.example.com/token" }.HasTypedEndpoints);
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
        Assert.Equal(System.Net.HttpStatusCode.OK, accepted.StatusCode);
    }
}
