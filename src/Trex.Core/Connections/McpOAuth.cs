using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Trex.Core.Platform;
using Trex.Core.Runtime;

namespace Trex.Core.Connections;

/// <summary>
/// What a hosted MCP server's authorization server advertises: the two endpoints the browser flow needs, and where they were read from
/// so the person can see whether the server told us or they typed them.
/// </summary>
public sealed record McpOAuthEndpoints(string AuthorizationEndpoint, string TokenEndpoint, string Issuer, string Source)
{
    /// <summary>True when the server itself advertised the endpoints rather than the person typing them.</summary>
    public bool Discovered => Source.Length > 0 && Source != TypedSource;
    internal const string TypedSource = "typed";
}

/// <summary>
/// One authorization attempt. The client id and secret are the person's own registration with the provider; T-Rex ships none.
/// The endpoints are optional: when they are empty they are discovered from the server, and the typed values are used when they are not.
/// </summary>
public sealed record McpOAuthRequest
{
    public string ServerUrl { get; init; } = "";
    public string ClientId { get; init; } = "";
    public string ClientSecret { get; init; } = "";
    public IReadOnlyList<string> Scopes { get; init; } = [];
    public string AuthorizationEndpoint { get; init; } = "";
    public string TokenEndpoint { get; init; } = "";

    public bool HasTypedEndpoints =>
        Uri.TryCreate(AuthorizationEndpoint, UriKind.Absolute, out var a) && a.Scheme == Uri.UriSchemeHttps &&
        Uri.TryCreate(TokenEndpoint, UriKind.Absolute, out var t) && t.Scheme == Uri.UriSchemeHttps;
}

/// <summary>What the token endpoint returned, with the times worked out so a caller never has to do the arithmetic.</summary>
public sealed record McpOAuthTokens(string AccessToken, string TokenType, string? RefreshToken, DateTimeOffset? ExpiresAt, string Scope)
{
    /// <summary>The token endpoint the token came from, so it can be stored and used to renew it later.</summary>
    public string TokenEndpoint { get; init; } = "";
    public bool HasRefreshToken => !string.IsNullOrEmpty(RefreshToken);
    public bool Expired(DateTimeOffset now) => ExpiresAt is { } at && now >= at.AddMinutes(-1);
}

public sealed class McpOAuthException(string message) : Exception(message);

/// <summary>
/// Finds the authorization server of a hosted MCP server the way the MCP authorization specification says to: the server answers an
/// unauthenticated request with a 401 and a WWW-Authenticate header naming its protected-resource metadata, that document names the
/// authorization servers, and each names its own endpoints. A server that advertises none of this is not guessed at: the caller asks the
/// person for the two endpoints instead.
/// </summary>
public static class McpOAuthDiscovery
{
    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(20) };

    /// <summary>Reads the endpoints for a server, or null when it advertises nothing this can use.</summary>
    public static async Task<McpOAuthEndpoints?> DiscoverAsync(string serverUrl, CancellationToken cancellationToken)
    {
        if (!Uri.TryCreate(serverUrl, UriKind.Absolute, out var server) || server.Scheme != Uri.UriSchemeHttps) return null;
        var metadata = await ResourceMetadataUrlAsync(server, cancellationToken).ConfigureAwait(false);
        if (metadata is null) return null;
        var issuer = await IssuerFromAsync(metadata.Value, cancellationToken).ConfigureAwait(false);
        return issuer is null ? null : await EndpointsFromAsync(issuer, metadata.Value.ToString(), cancellationToken).ConfigureAwait(false);
    }

    /// <summary>The protected-resource metadata address: from the server's own 401 when it gives one, else the well-known paths of RFC 9728.</summary>
    private static async Task<Uri?> ResourceMetadataUrlAsync(Uri server, CancellationToken cancellationToken)
    {
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Post, server)
            {
                Content = new StringContent("""{"jsonrpc":"2.0","id":1,"method":"initialize","params":{"protocolVersion":"2025-06-18","capabilities":{},"clientInfo":{"name":"trex","version":"2.3"}}}""", Encoding.UTF8, "application/json"),
            };
            request.Headers.Accept.ParseAdd("application/json");
            request.Headers.Accept.ParseAdd("text/event-stream");
            request.Headers.TryAddWithoutValidation("MCP-Protocol-Version", "2025-06-18");
            using var response = await Http.SendAsync(request, cancellationToken).ConfigureAwait(false);
            if (response.StatusCode is not (HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden)) return null;
            var advertised = AdvertisedMetadata(response);
            if (advertised is not null && await ExistsAsync(advertised, cancellationToken).ConfigureAwait(false)) return advertised;
        }
        catch (HttpRequestException) { }
        catch (TaskCanceledException) when (!cancellationToken.IsCancellationRequested) { }
        // A server that answers without naming its metadata still publishes it at the well-known address of RFC 9728.
        foreach (var candidate in WellKnown(server, "oauth-protected-resource"))
        {
            if (await ExistsAsync(candidate, cancellationToken).ConfigureAwait(false)) return candidate;
        }
        return null;
    }

    /// <summary>The resource_metadata value of a WWW-Authenticate: Bearer header, when it names an https address.</summary>
    internal static Uri? AdvertisedMetadata(HttpResponseMessage response)
    {
        if (!response.Headers.TryGetValues("WWW-Authenticate", out var values)) return null;
        foreach (var value in values)
        {
            var at = value.IndexOf("resource_metadata=", StringComparison.OrdinalIgnoreCase);
            if (at < 0) continue;
            var rest = value[(at + "resource_metadata=".Length)..].Trim();
            var quote = rest.StartsWith('"') ? '"' : rest.StartsWith('\'') ? '\'' : '\0';
            var text = quote == '\0'
                ? rest.Split([',', ' '], StringSplitOptions.RemoveEmptyEntries).FirstOrDefault()
                : rest[1..(rest.IndexOf(quote, 1) is var end && end > 0 ? end : rest.Length)];
            if (Uri.TryCreate(text, UriKind.Absolute, out var uri) && uri.Scheme == Uri.UriSchemeHttps) return uri;
        }
        return null;
    }

    /// <summary>The first authorization server named by the protected-resource metadata.</summary>
    private static async Task<Uri?> IssuerFromAsync(Uri metadata, CancellationToken cancellationToken)
    {
        using var document = await ReadJsonAsync(metadata, cancellationToken).ConfigureAwait(false);
        if (document is null) return null;
        if (!document.RootElement.TryGetProperty("authorization_servers", out var servers) || servers.ValueKind != JsonValueKind.Array) return null;
        foreach (var entry in servers.EnumerateArray())
        {
            if (entry.ValueKind == JsonValueKind.String && Uri.TryCreate(entry.GetString(), UriKind.Absolute, out var issuer) && issuer.Scheme == Uri.UriSchemeHttps) return issuer;
        }
        return null;
    }

    /// <summary>The authorization and token endpoints of one issuer, from RFC 8414 metadata or OpenID configuration.</summary>
    private static async Task<McpOAuthEndpoints?> EndpointsFromAsync(Uri issuer, string source, CancellationToken cancellationToken)
    {
        foreach (var candidate in WellKnown(issuer, "oauth-authorization-server").Concat(WellKnown(issuer, "openid-configuration")))
        {
            using var document = await ReadJsonAsync(candidate, cancellationToken).ConfigureAwait(false);
            if (document is null) continue;
            var root = document.RootElement;
            var authorization = Text(root, "authorization_endpoint");
            var token = Text(root, "token_endpoint");
            if (authorization.Length == 0 || token.Length == 0) continue;
            if (!Uri.TryCreate(authorization, UriKind.Absolute, out var a) || a.Scheme != Uri.UriSchemeHttps) continue;
            if (!Uri.TryCreate(token, UriKind.Absolute, out var t) || t.Scheme != Uri.UriSchemeHttps) continue;
            return new McpOAuthEndpoints(authorization, token, Text(root, "issuer") is { Length: > 0 } named ? named : issuer.ToString(), source + " (" + candidate + ")");
        }
        return null;
    }

    /// <summary>The well-known addresses of one issuer: the plain one and the path-inserted form both appear in the specifications.</summary>
    private static IEnumerable<Uri> WellKnown(Uri issuer, string name)
    {
        var origin = issuer.GetLeftPart(UriPartial.Authority);
        yield return new Uri(origin + "/.well-known/" + name);
        var path = issuer.AbsolutePath.TrimEnd('/');
        if (path.Length > 1) yield return new Uri(origin + "/.well-known/" + name + path);
    }

    private static async Task<bool> ExistsAsync(Uri address, CancellationToken cancellationToken)
    {
        using var document = await ReadJsonAsync(address, cancellationToken).ConfigureAwait(false);
        return document is not null;
    }

    private static async Task<JsonDocument?> ReadJsonAsync(Uri address, CancellationToken cancellationToken)
    {
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, address);
            request.Headers.Accept.ParseAdd("application/json");
            using var response = await Http.SendAsync(request, cancellationToken).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode) return null;
            var text = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
            return text.Length == 0 ? null : JsonDocument.Parse(text);
        }
        catch (HttpRequestException) { return null; }
        catch (JsonException) { return null; }
        catch (TaskCanceledException) when (!cancellationToken.IsCancellationRequested) { return null; }
    }

    private static string Text(JsonElement element, string name) =>
        element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() ?? "" : "";
}

/// <summary>
/// The browser authorization flow for one hosted MCP server: a PKCE challenge, the provider's consent page in the person's own browser,
/// a loopback listener on 127.0.0.1 for the redirect, and the code exchanged for a token. Nothing is stored here; the caller decides
/// where the token goes.
/// </summary>
public sealed class McpOAuthFlow(TrexLog? log = null, HttpMessageHandler? handler = null)
{
    /// <summary>How long the person has to finish signing in before the attempt is abandoned.</summary>
    public TimeSpan Timeout { get; init; } = TimeSpan.FromMinutes(5);

    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(30) };

    /// <summary>The client this flow uses; a handler is given only by tests, so a token exchange can be checked without a provider.</summary>
    private readonly HttpClient _http = handler is null ? Http : new HttpClient(handler, disposeHandler: false) { Timeout = TimeSpan.FromSeconds(30) };

    /// <param name="openBrowser">Opens the consent page. Returns false when no browser could be opened, so the flow can say so and
    /// still show the address for copying.</param>
    /// <param name="status">Progress lines for the panel.</param>
    public async Task<McpOAuthTokens> AuthorizeAsync(McpOAuthRequest request, Func<Uri, bool> openBrowser, Action<string> status, CancellationToken cancellationToken)
    {
        if (!Uri.TryCreate(request.ServerUrl, UriKind.Absolute, out var server) || server.Scheme != Uri.UriSchemeHttps)
            throw new McpOAuthException("The server address has to be an https address.");
        if (request.ClientId.Trim().Length == 0)
            throw new McpOAuthException("A client id is needed. Register T-Rex with the provider and paste the id it gives you.");

        var endpoints = await ResolveEndpointsAsync(request, status, cancellationToken).ConfigureAwait(false);
        var verifier = PkceVerifier();
        var challenge = PkceChallenge(verifier);
        var state = PkceVerifier();
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(Timeout);
        using var listener = LoopbackListener.Start();
        var redirect = listener.RedirectUri;
        var authorize = AuthorizeUrl(endpoints.AuthorizationEndpoint, request, redirect, challenge, state);
        status(endpoints.Discovered ? "Sign-in page ready. Waiting for the provider." : "Sign-in page ready from the endpoints you typed. Waiting for the provider.");
        if (!openBrowser(authorize))
            throw new McpOAuthException("T-Rex could not open a browser. Open this address yourself: " + authorize);

        string code;
        try
        {
            var callback = await listener.WaitForCallbackAsync(state, timeout.Token).ConfigureAwait(false);
            code = callback;
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            throw new McpOAuthException("Sign-in was not finished in " + (int)Timeout.TotalMinutes + " minutes. Nothing was connected.");
        }

        status("Signed in. Exchanging the code for a token.");
        var tokens = await ExchangeAsync(endpoints.TokenEndpoint, request, code, redirect, verifier, cancellationToken).ConfigureAwait(false);
        log?.Write("mcp_oauth_connected", new { host = server.Host, issuer = endpoints.Issuer, discovered = endpoints.Discovered });
        return tokens;
    }

    /// <summary>A new access token from a stored refresh token, for a server that expires its tokens.</summary>
    public async Task<McpOAuthTokens> RefreshAsync(McpOAuthRequest request, string refreshToken, string tokenEndpoint, CancellationToken cancellationToken)
    {
        var form = new Dictionary<string, string>
        {
            ["grant_type"] = "refresh_token",
            ["refresh_token"] = refreshToken,
            ["client_id"] = request.ClientId,
        };
        if (request.ClientSecret.Length > 0) form["client_secret"] = request.ClientSecret;
        return await PostTokenAsync(tokenEndpoint, form, request, cancellationToken).ConfigureAwait(false);
    }

    private async Task<McpOAuthEndpoints> ResolveEndpointsAsync(McpOAuthRequest request, Action<string> status, CancellationToken cancellationToken)
    {
        if (request.HasTypedEndpoints)
            return new McpOAuthEndpoints(request.AuthorizationEndpoint, request.TokenEndpoint, new Uri(request.AuthorizationEndpoint).GetLeftPart(UriPartial.Authority), McpOAuthEndpoints.TypedSource);
        status("Asking the server where its sign-in lives.");
        var discovered = await McpOAuthDiscovery.DiscoverAsync(request.ServerUrl, cancellationToken).ConfigureAwait(false);
        return discovered ?? throw new McpOAuthException("This server does not advertise an authorization server, so its two endpoints have to be typed. Its documentation names them.");
    }

    private static Uri AuthorizeUrl(string endpoint, McpOAuthRequest request, Uri redirect, string challenge, string state)
    {
        var query = new List<string>
        {
            "response_type=code",
            "client_id=" + Escape(request.ClientId),
            "redirect_uri=" + Escape(redirect.ToString()),
            "state=" + Escape(state),
            "code_challenge=" + Escape(challenge),
            "code_challenge_method=S256",
            "resource=" + Escape(request.ServerUrl),
        };
        if (request.Scopes.Count > 0) query.Add("scope=" + Escape(string.Join(' ', request.Scopes)));
        return new Uri(endpoint + (endpoint.Contains('?') ? "&" : "?") + string.Join('&', query));
    }

    private async Task<McpOAuthTokens> ExchangeAsync(string endpoint, McpOAuthRequest request, string code, Uri redirect, string verifier, CancellationToken cancellationToken)
    {
        var form = new Dictionary<string, string>
        {
            ["grant_type"] = "authorization_code",
            ["code"] = code,
            ["redirect_uri"] = redirect.ToString(),
            ["client_id"] = request.ClientId,
            ["code_verifier"] = verifier,
        };
        if (request.ClientSecret.Length > 0) form["client_secret"] = request.ClientSecret;
        return await PostTokenAsync(endpoint, form, request, cancellationToken).ConfigureAwait(false);
    }

    private async Task<McpOAuthTokens> PostTokenAsync(string endpoint, Dictionary<string, string> form, McpOAuthRequest request, CancellationToken cancellationToken)
    {
        if (!Uri.TryCreate(endpoint, UriKind.Absolute, out var address) || address.Scheme != Uri.UriSchemeHttps)
            throw new McpOAuthException("The token endpoint has to be an https address.");
        using var content = new FormUrlEncodedContent(form);
        using var response = await _http.PostAsync(address, content, cancellationToken).ConfigureAwait(false);
        var text = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
        if (!response.IsSuccessStatusCode)
        {
            var detail = ErrorDetail(text);
            throw new McpOAuthException("The provider refused the token request (HTTP " + (int)response.StatusCode + ")" + (detail.Length > 0 ? ": " + detail : "."));
        }
        using var document = Parse(text);
        var root = document.RootElement;
        var access = root.TryGetProperty("access_token", out var token) && token.ValueKind == JsonValueKind.String ? token.GetString() ?? "" : "";
        if (access.Length == 0) throw new McpOAuthException("The provider answered without an access token.");
        var type = root.TryGetProperty("token_type", out var kind) && kind.ValueKind == JsonValueKind.String ? kind.GetString() ?? "Bearer" : "Bearer";
        var refresh = root.TryGetProperty("refresh_token", out var renew) && renew.ValueKind == JsonValueKind.String ? renew.GetString() : null;
        var scope = root.TryGetProperty("scope", out var granted) && granted.ValueKind == JsonValueKind.String ? granted.GetString() ?? "" : string.Join(' ', request.Scopes);
        DateTimeOffset? expires = root.TryGetProperty("expires_in", out var seconds) && seconds.TryGetInt32(out var value) && value > 0
            ? DateTimeOffset.UtcNow.AddSeconds(value)
            : null;
        return new McpOAuthTokens(access, type, string.IsNullOrEmpty(refresh) ? null : refresh, expires, scope) { TokenEndpoint = endpoint };
    }

    private static JsonDocument Parse(string text)
    {
        try { return JsonDocument.Parse(text); }
        catch (JsonException) { throw new McpOAuthException("The provider answered with something that is not a token response."); }
    }

    /// <summary>The provider's own error code and description, when it sent them.</summary>
    private static string ErrorDetail(string text)
    {
        try
        {
            using var document = JsonDocument.Parse(text);
            var root = document.RootElement;
            var code = root.TryGetProperty("error", out var error) && error.ValueKind == JsonValueKind.String ? error.GetString() : null;
            var description = root.TryGetProperty("error_description", out var more) && more.ValueKind == JsonValueKind.String ? more.GetString() : null;
            return string.Join(": ", new[] { code, description }.Where(part => !string.IsNullOrWhiteSpace(part)));
        }
        catch (JsonException) { return ""; }
    }

    private static string Escape(string value) => Uri.EscapeDataString(value);

    /// <summary>A fresh PKCE verifier: 32 random bytes, base64url, which is 43 characters and inside the 43 to 128 the specification allows.</summary>
    internal static string PkceVerifier() => Base64Url(RandomNumberGenerator.GetBytes(32));

    internal static string PkceChallenge(string verifier) => Base64Url(SHA256.HashData(Encoding.ASCII.GetBytes(verifier)));

    private static string Base64Url(byte[] bytes) => Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');

    /// <summary>
    /// The redirect receiver: one connection on 127.0.0.1 at a port the operating system picks, answered with a short page telling the
    /// person to go back to T-Rex. A raw socket is used rather than an HTTP listener because a listener needs a URL reservation on
    /// Windows that an installed application cannot make for itself.
    /// </summary>
    internal sealed class LoopbackListener : IDisposable
    {
        private readonly TcpListener _listener;
        private LoopbackListener(TcpListener listener) => _listener = listener;

        public Uri RedirectUri { get; private set; } = null!;

        public static LoopbackListener Start()
        {
            var listener = new TcpListener(IPAddress.Loopback, 0);
            listener.Start(1);
            var port = ((IPEndPoint)listener.LocalEndpoint).Port;
            return new LoopbackListener(listener) { RedirectUri = new Uri("http://127.0.0.1:" + port + "/callback") };
        }

        /// <summary>Waits for the redirect and returns the authorization code. Requests without our state are ignored until the timeout.</summary>
        public async Task<string> WaitForCallbackAsync(string state, CancellationToken cancellationToken)
        {
            while (true)
            {
                using var client = await _listener.AcceptTcpClientAsync(cancellationToken).ConfigureAwait(false);
                var code = await ReadAsync(client, state, cancellationToken).ConfigureAwait(false);
                if (code is not null) return code;
            }
        }

        private static async Task<string?> ReadAsync(TcpClient client, string state, CancellationToken cancellationToken)
        {
            using var stream = client.GetStream();
            using var reader = new StreamReader(stream, Encoding.ASCII, false, 1024, leaveOpen: true);
            var requestLine = await reader.ReadLineAsync(cancellationToken).ConfigureAwait(false);
            if (requestLine is null) return null;
            var parts = requestLine.Split(' ');
            if (parts.Length < 2 || !parts[0].Equals("GET", StringComparison.OrdinalIgnoreCase)) return await RefuseAsync(stream, "That was not a sign-in redirect.", cancellationToken).ConfigureAwait(false);
            var target = parts[1];
            var query = target.Contains('?') ? target[(target.IndexOf('?') + 1)..] : "";
            var values = ParseQuery(query);
            if (!values.TryGetValue("state", out var returned) || returned != state)
                return await RefuseAsync(stream, "This sign-in answer was not for the attempt T-Rex started.", cancellationToken).ConfigureAwait(false);
            if (values.TryGetValue("error", out var error))
                return await RefuseAsync(stream, "The provider refused the sign-in: " + error + (values.TryGetValue("error_description", out var why) ? " (" + why + ")" : ""), cancellationToken).ConfigureAwait(false);
            if (!values.TryGetValue("code", out var code) || code.Length == 0)
                return await RefuseAsync(stream, "The provider sent no authorization code.", cancellationToken).ConfigureAwait(false);
            await RespondAsync(stream, "Connected to T-Rex", "You can close this tab and go back to T-Rex.", cancellationToken).ConfigureAwait(false);
            return code;
        }

        private static async Task<string?> RefuseAsync(NetworkStream stream, string message, CancellationToken cancellationToken)
        {
            await RespondAsync(stream, "T-Rex could not finish this sign-in", message, cancellationToken).ConfigureAwait(false);
            return null;
        }

        private static async Task RespondAsync(NetworkStream stream, string title, string message, CancellationToken cancellationToken)
        {
            var body = "<!doctype html><html><head><meta charset=\"utf-8\"><title>" + WebUtility.HtmlEncode(title) + "</title></head>" +
                       "<body style=\"font-family:system-ui;margin:3rem auto;max-width:34rem;line-height:1.5\"><h1 style=\"font-size:1.25rem\">" +
                       WebUtility.HtmlEncode(title) + "</h1><p>" + WebUtility.HtmlEncode(message) + "</p></body></html>";
            var bytes = Encoding.UTF8.GetBytes(body);
            var head = "HTTP/1.1 200 OK\r\nContent-Type: text/html; charset=utf-8\r\nContent-Length: " + bytes.Length + "\r\nConnection: close\r\n\r\n";
            await stream.WriteAsync(Encoding.ASCII.GetBytes(head), cancellationToken).ConfigureAwait(false);
            await stream.WriteAsync(bytes, cancellationToken).ConfigureAwait(false);
            await stream.FlushAsync(cancellationToken).ConfigureAwait(false);
        }

        private static Dictionary<string, string> ParseQuery(string query)
        {
            var values = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (var pair in query.Split('&', StringSplitOptions.RemoveEmptyEntries))
            {
                var at = pair.IndexOf('=');
                var name = at < 0 ? pair : pair[..at];
                var value = at < 0 ? "" : pair[(at + 1)..];
                values[Uri.UnescapeDataString(name.Replace('+', ' '))] = Uri.UnescapeDataString(value.Replace('+', ' '));
            }
            return values;
        }

        public void Dispose()
        {
            try { _listener.Stop(); } catch (SocketException) { }
        }
    }
}

/// <summary>
/// Where a connected server's OAuth material lives: the access token under the same name the rest of T-Rex reads it from, and the parts
/// needed to renew it under names of their own. Everything goes to the operating system's secure store, never to the settings file.
/// </summary>
public static class McpOAuthStore
{
    public const string AccessToken = "MCP_ACCESS_TOKEN";
    public const string RefreshToken = "MCP_OAUTH_REFRESH_TOKEN";
    public const string ClientId = "MCP_OAUTH_CLIENT_ID";
    public const string ClientSecret = "MCP_OAUTH_CLIENT_SECRET";
    public const string TokenEndpoint = "MCP_OAUTH_TOKEN_ENDPOINT";
    public const string Scopes = "MCP_OAUTH_SCOPES";
    public const string ExpiresAt = "MCP_OAUTH_EXPIRES_AT";

    public static void Save(ISecureStore store, string skillId, McpOAuthTokens tokens, McpOAuthRequest request, string tokenEndpoint)
    {
        store.Set(Skills.SkillManager.SecretKey(skillId, AccessToken), tokens.AccessToken);
        if (tokens.RefreshToken is { Length: > 0 } refresh) store.Set(Skills.SkillManager.SecretKey(skillId, RefreshToken), refresh);
        if (request.ClientId.Length > 0) store.Set(Skills.SkillManager.SecretKey(skillId, ClientId), request.ClientId);
        if (request.ClientSecret.Length > 0) store.Set(Skills.SkillManager.SecretKey(skillId, ClientSecret), request.ClientSecret);
        if (tokenEndpoint.Length > 0) store.Set(Skills.SkillManager.SecretKey(skillId, TokenEndpoint), tokenEndpoint);
        if (tokens.Scope.Length > 0) store.Set(Skills.SkillManager.SecretKey(skillId, Scopes), tokens.Scope);
        if (tokens.ExpiresAt is { } at) store.Set(Skills.SkillManager.SecretKey(skillId, ExpiresAt), at.ToString("O"));
    }

    /// <summary>The request needed to renew a token, rebuilt from what was stored when the server was connected.</summary>
    public static McpOAuthRequest? RenewalRequest(ISecureStore store, string skillId, string serverUrl)
    {
        var clientId = store.Get(Skills.SkillManager.SecretKey(skillId, ClientId));
        var endpoint = store.Get(Skills.SkillManager.SecretKey(skillId, TokenEndpoint));
        if (string.IsNullOrEmpty(clientId) || string.IsNullOrEmpty(endpoint)) return null;
        return new McpOAuthRequest
        {
            ServerUrl = serverUrl,
            ClientId = clientId,
            ClientSecret = store.Get(Skills.SkillManager.SecretKey(skillId, ClientSecret)) ?? "",
            Scopes = (store.Get(Skills.SkillManager.SecretKey(skillId, Scopes)) ?? "").Split(' ', StringSplitOptions.RemoveEmptyEntries),
            TokenEndpoint = endpoint,
        };
    }

    public static string? RefreshTokenOf(ISecureStore store, string skillId) =>
        store.Get(Skills.SkillManager.SecretKey(skillId, RefreshToken));

    public static bool Expired(ISecureStore store, string skillId, DateTimeOffset now) =>
        store.Get(Skills.SkillManager.SecretKey(skillId, ExpiresAt)) is { } text &&
        DateTimeOffset.TryParse(text, null, System.Globalization.DateTimeStyles.RoundtripKind, out var at) && now >= at.AddMinutes(-1);
}
