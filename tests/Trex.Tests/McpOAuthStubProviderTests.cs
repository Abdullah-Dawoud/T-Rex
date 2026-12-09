using System.Diagnostics;
using System.Net;
using System.Net.Http;
using System.Net.Security;
using System.Security.Cryptography;
using System.Text.Json;
using Trex.Core.Connections;
using Trex.Core.Platform;
using Trex.Core.Skills;

namespace Trex.Tests;

/// <summary>
/// T-Rex's own side of the sign-in, run against a real HTTPS server on this computer: the authorization URL it builds, the redirect its
/// loopback listener receives, the code it exchanges at a real token endpoint, the token it stores, and the refresh it sends. The "browser" is an
/// HTTP client that loads the consent page and follows the Allow link, so the redirect really reaches the loopback listener. No window opens.
///
/// THE LIMIT, stated plainly: this proves OUR client against a strict stub, not a third-party provider's quirks, and it does not prove the panel's
/// window or the system browser opening. A real provider and a real browser click remain the last mile; a green run here does not close them.
///
/// The stub (Fixtures/oauth_stub_provider.py) refuses a wrong client secret, an expired code, a replayed code, a redirect URI that differs
/// from the one the code was issued for, a wrong PKCE verifier and a replayed refresh token. The tests below fail if the client sends the
/// wrong thing (the stub refuses) or treats a refusal as success (a token appears). Skipped when Python or OpenSSL is not installed.
/// </summary>
public sealed class McpOAuthStubProviderTests
{
    private const string SkillId = "stub-hosted";

    [StubFact]
    public async Task Sign_in_exchanges_a_real_code_stores_the_token_and_refreshes_it()
    {
        await using var stub = await Stub.StartAsync("normal");
        var flow = new McpOAuthFlow(handler: stub.Handler());
        var request = stub.Request();
        var lines = new List<string>();

        var tokens = await flow.AuthorizeAsync(request, stub.Browser, lines.Add, CancellationToken.None);

        Assert.StartsWith("at-", tokens.AccessToken);
        Assert.False(string.IsNullOrEmpty(tokens.RefreshToken));
        Assert.Equal("Bearer", tokens.TokenType);
        Assert.NotNull(tokens.ExpiresAt);
        Assert.Contains(lines, line => line.Contains("Exchanging", StringComparison.Ordinal));

        // What the client put in the authorization URL, as the provider received it.
        var seen = (await stub.StateAsync()).GetProperty("last_authorize");
        Assert.Equal("code", seen.GetProperty("response_type").GetString());
        Assert.Equal(Stub.ClientId, seen.GetProperty("client_id").GetString());
        Assert.Equal("S256", seen.GetProperty("code_challenge_method").GetString());
        Assert.Equal(request.ServerUrl, seen.GetProperty("resource").GetString());
        Assert.Equal("read", seen.GetProperty("scope").GetString());
        Assert.StartsWith("http://127.0.0.1:", seen.GetProperty("redirect_uri").GetString());
        Assert.False(string.IsNullOrEmpty(seen.GetProperty("state").GetString()));

        // Stored the way the panel stores it, then renewed from what was stored.
        var store = new MemoryStore();
        McpOAuthStore.Save(store, SkillId, tokens, request, tokens.TokenEndpoint);
        Assert.Equal(tokens.AccessToken, store.Get(SkillManager.SecretKey(SkillId, McpOAuthStore.AccessToken)));
        var renewal = McpOAuthStore.RenewalRequest(store, SkillId, request.ServerUrl);
        Assert.NotNull(renewal);
        var oldRefresh = McpOAuthStore.RefreshTokenOf(store, SkillId)!;

        var renewed = await flow.RefreshAsync(renewal!, oldRefresh, tokens.TokenEndpoint, CancellationToken.None);
        Assert.StartsWith("at-", renewed.AccessToken);
        Assert.NotEqual(tokens.AccessToken, renewed.AccessToken);
        Assert.NotEqual(oldRefresh, renewed.RefreshToken);

        // The provider rotates refresh tokens: sending the old one again is refused and the client says so.
        var replay = await Assert.ThrowsAsync<McpOAuthException>(() => flow.RefreshAsync(renewal!, oldRefresh, tokens.TokenEndpoint, CancellationToken.None));
        Assert.Contains("invalid_grant", replay.Message, StringComparison.Ordinal);
    }

    [StubFact]
    public async Task A_wrong_client_secret_is_refused_and_no_token_is_issued()
    {
        await using var stub = await Stub.StartAsync("normal");
        var flow = new McpOAuthFlow(handler: stub.Handler());
        var request = stub.Request() with { ClientSecret = "not-the-secret" };

        var failure = await Assert.ThrowsAsync<McpOAuthException>(() => flow.AuthorizeAsync(request, stub.Browser, _ => { }, CancellationToken.None));

        Assert.Contains("invalid_client", failure.Message, StringComparison.Ordinal);
        Assert.Equal(0, (await stub.StateAsync()).GetProperty("tokens_issued").GetInt32());
    }

    [StubFact]
    public async Task An_expired_code_is_refused_and_no_token_is_issued()
    {
        await using var stub = await Stub.StartAsync("expired-code");
        var flow = new McpOAuthFlow(handler: stub.Handler());

        var failure = await Assert.ThrowsAsync<McpOAuthException>(() => flow.AuthorizeAsync(stub.Request(), stub.Browser, _ => { }, CancellationToken.None));

        Assert.Contains("code expired", failure.Message, StringComparison.Ordinal);
        Assert.Equal(0, (await stub.StateAsync()).GetProperty("tokens_issued").GetInt32());
    }

    [StubFact]
    public async Task A_replayed_code_is_refused_and_no_token_is_issued()
    {
        // The stub redeems the code itself before redirecting, so the client's exchange is the second use of that code.
        await using var stub = await Stub.StartAsync("burn-code");
        var flow = new McpOAuthFlow(handler: stub.Handler());

        var failure = await Assert.ThrowsAsync<McpOAuthException>(() => flow.AuthorizeAsync(stub.Request(), stub.Browser, _ => { }, CancellationToken.None));

        Assert.Contains("already used", failure.Message, StringComparison.Ordinal);
        Assert.Equal(0, (await stub.StateAsync()).GetProperty("tokens_issued").GetInt32());
    }

    [StubFact]
    public async Task A_redirect_uri_that_differs_at_the_token_endpoint_is_refused_and_no_token_is_issued()
    {
        await using var stub = await Stub.StartAsync("redirect-mismatch");
        var flow = new McpOAuthFlow(handler: stub.Handler());

        var failure = await Assert.ThrowsAsync<McpOAuthException>(() => flow.AuthorizeAsync(stub.Request(), stub.Browser, _ => { }, CancellationToken.None));

        Assert.Contains("redirect_uri does not match", failure.Message, StringComparison.Ordinal);
        Assert.Equal(0, (await stub.StateAsync()).GetProperty("tokens_issued").GetInt32());
    }

    [StubFact]
    public async Task A_redirect_the_provider_refuses_at_the_sign_in_page_never_reaches_the_token_endpoint()
    {
        await using var stub = await Stub.StartAsync("authorize-rejects-redirect");
        var flow = new McpOAuthFlow(handler: stub.Handler()) { Timeout = TimeSpan.FromSeconds(3) };

        var failure = await Assert.ThrowsAsync<McpOAuthException>(() => flow.AuthorizeAsync(stub.Request(), stub.Browser, _ => { }, CancellationToken.None));

        Assert.Contains("not finished", failure.Message, StringComparison.Ordinal);
        var state = await stub.StateAsync();
        Assert.Equal(0, state.GetProperty("token_requests").GetInt32());
        Assert.Equal(0, state.GetProperty("tokens_issued").GetInt32());
    }

    /// <summary>Runs the stub provider as a child process and acts as the person's browser.</summary>
    private sealed class Stub : IAsyncDisposable
    {
        public const string ClientId = "trex-test-client";
        public const string Secret = "correct-horse-battery";
        private readonly Process _process;
        private readonly string _thumbprint;
        private Task _browser = Task.CompletedTask;
        public string Base { get; }

        private Stub(Process process, int port, string thumbprint)
        {
            _process = process;
            _thumbprint = thumbprint;
            Base = "https://127.0.0.1:" + port;
        }

        public static async Task<Stub> StartAsync(string mode)
        {
            var script = Path.Combine(AppContext.BaseDirectory, "Fixtures", "oauth_stub_provider.py");
            var info = new ProcessStartInfo(StubFactAttribute.Python() ?? "python3") { RedirectStandardOutput = true, UseShellExecute = false };
            info.ArgumentList.Add(script);
            info.ArgumentList.Add("--mode");
            info.ArgumentList.Add(mode);
            var process = Process.Start(info) ?? throw new InvalidOperationException("The stub provider did not start.");
            using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(30));
            var line = await process.StandardOutput.ReadLineAsync(limit.Token);
            if (line is null) throw new InvalidOperationException("The stub provider printed nothing.");
            using var ready = JsonDocument.Parse(line);
            return new Stub(process, ready.RootElement.GetProperty("port").GetInt32(), ready.RootElement.GetProperty("thumbprint").GetString()!);
        }

        /// <summary>Trusts exactly the stub's own certificate, by its SHA-256, and nothing else.</summary>
        public HttpMessageHandler Handler() => new SocketsHttpHandler
        {
            AllowAutoRedirect = false,
            SslOptions = new SslClientAuthenticationOptions
            {
                RemoteCertificateValidationCallback = (_, certificate, _, _) =>
                    certificate is not null && Convert.ToHexString(SHA256.HashData(certificate.GetRawCertData())).Equals(_thumbprint, StringComparison.OrdinalIgnoreCase),
            },
        };

        public McpOAuthRequest Request() => new()
        {
            ServerUrl = Base + "/mcp",
            ClientId = ClientId,
            ClientSecret = Secret,
            Scopes = ["read"],
            AuthorizationEndpoint = Base + "/authorize",
            TokenEndpoint = Base + "/token",
        };

        /// <summary>Opens the sign-in page the way a browser would: load it, follow its Allow link, follow the redirect to the loopback listener.</summary>
        public bool Browser(Uri authorize)
        {
            _browser = Task.Run(async () =>
            {
                using var secure = new HttpClient(Handler(), disposeHandler: true);
                var page = await secure.GetAsync(authorize);
                if (page.StatusCode != HttpStatusCode.OK) return;   // the provider refused the request; a person would see an error page
                var html = await page.Content.ReadAsStringAsync();
                var start = html.IndexOf("href=\"", StringComparison.Ordinal) + "href=\"".Length;
                var allow = WebUtility.HtmlDecode(html[start..html.IndexOf('"', start)]);
                var approved = await secure.GetAsync(Base + allow);
                var location = approved.Headers.Location ?? throw new InvalidOperationException("The provider did not redirect after Allow.");
                using var loopback = new HttpClient();
                await loopback.GetAsync(location);
            });
            return true;
        }

        public async Task<JsonElement> StateAsync()
        {
            try { await _browser; } catch (HttpRequestException) { }
            using var client = new HttpClient(Handler(), disposeHandler: true);
            return JsonDocument.Parse(await client.GetStringAsync(Base + "/_state")).RootElement.Clone();
        }

        public ValueTask DisposeAsync()
        {
            try { _process.Kill(entireProcessTree: true); } catch (InvalidOperationException) { }
            _process.Dispose();
            return ValueTask.CompletedTask;
        }
    }

    private sealed class StubFactAttribute : FactAttribute
    {
        public StubFactAttribute()
        {
            if (Python() is null) Skip = "Python is not installed.";
            else if (PlatformFactory.Create(Path.GetTempPath()).FindExecutable("openssl") is null) Skip = "OpenSSL is not installed.";
        }

        public static string? Python()
        {
            var platform = PlatformFactory.Create(Path.GetTempPath());
            return platform.FindExecutable("python3") ?? platform.FindExecutable("python");
        }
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
}
