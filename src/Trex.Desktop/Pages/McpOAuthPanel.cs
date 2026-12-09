using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Media;
using Trex.Core.Connections;
using Trex.Core.Skills;
using Trex.Desktop.Ui;

namespace Trex.Desktop.Pages;

/// <summary>
/// Connecting a hosted MCP server that signs people in rather than taking a pasted key: the person types their own client id (and the
/// secret when the provider issues one), T-Rex opens the provider's consent page in the browser, and the token that comes back is stored
/// in the operating system's secure store under the name the rest of T-Rex already reads a hosted server's token from. No client id of
/// T-Rex's is involved, and nothing is connected when the person does not finish signing in.
/// </summary>
public sealed class McpOAuthPanel(MainWindow window)
{
    private Workspace Workspace => window.Workspace;

    /// <summary>What the panel starts from: the server, its name, the scopes its documentation asks for, and its endpoints when known.</summary>
    public sealed record Seed(string Name, string ServerUrl, string Description, IReadOnlyList<string> Scopes)
    {
        public string RegistrationUrl { get; init; } = "";
        public string AuthorizationEndpoint { get; init; } = "";
        public string TokenEndpoint { get; init; } = "";
        public string ScopeSeparator { get; init; } = " ";

        public static Seed From(SkillManifest manifest) => new(
            manifest.Name,
            manifest.Mcp?.Url ?? "",
            manifest.Description,
            manifest.Auth?.OAuth?.Scopes ?? [])
        {
            RegistrationUrl = manifest.Auth?.OAuth?.RegistrationUrl ?? "",
            AuthorizationEndpoint = manifest.Auth?.OAuth?.AuthorizationEndpoint ?? "",
            TokenEndpoint = manifest.Auth?.OAuth?.TokenEndpoint ?? "",
            ScopeSeparator = string.IsNullOrEmpty(manifest.Auth?.OAuth?.ScopeSeparator) ? " " : manifest.Auth!.OAuth!.ScopeSeparator,
        };
    }

    /// <summary>The tokens, and the request that produced them, so the caller can store what is needed to renew them.</summary>
    public sealed record Outcome(McpOAuthTokens Tokens, McpOAuthRequest Request);

    /// <summary>Adds a hosted server and connects it in one step. Returns the installed tool, or null when nothing was added.</summary>
    public async Task<InstalledSkill?> AddAsync(Seed seed)
    {
        if (await AuthorizeAsync(seed) is not { } outcome) return null;
        try
        {
            var installed = Workspace.Core.Skills.AddRemoteMcpServer(seed.Name, seed.ServerUrl, outcome.Tokens.AccessToken, seed.Description);
            McpOAuthStore.Save(Workspace.Core.Platform.SecureStore, installed.Id, outcome.Tokens, outcome.Request, outcome.Tokens.TokenEndpoint);
            Workspace.NotifyConnectionsChanged();
            // Nothing renews a token yet, so the message says what is stored and not what will happen to it.
            window.Toast(seed.Name + " connected",
                "Signed in. The token is stored in " + Workspace.Core.Platform.SecureStore.Mechanism + "." +
                (outcome.Tokens.HasRefreshToken ? " A refresh token is stored beside it." : ""),
                ToastKind.Success);
            return installed;
        }
        catch (SkillException ex)
        {
            await window.Dialogs.MessageAsync("The tool was not added", "Nothing was added to your tools.\n\n" + ex.Message);
            return null;
        }
    }

    /// <summary>
    /// Signs in for a server that is already installed and returns the token. The caller decides where the token goes: the connection
    /// wizard stores it under the server's own setting name so the existing connection test uses it unchanged.
    /// </summary>
    public async Task<Outcome?> AuthorizeAsync(Seed seed)
    {
        var name = new TextBox { Text = seed.Name, PlaceholderText = "Name shown in your tools" };
        var url = new TextBox { Text = seed.ServerUrl, PlaceholderText = "https://server.example.com/mcp" };
        var clientId = new TextBox { PlaceholderText = "Client id, only when the provider does not register apps itself" };
        var clientSecret = new TextBox { PlaceholderText = "Client secret, when the provider issues one", PasswordChar = '•' };
        var scopes = new TextBox { Text = string.Join(' ', seed.Scopes), PlaceholderText = "Scopes, space separated" };
        var authorization = new TextBox { Text = seed.AuthorizationEndpoint, PlaceholderText = "Authorization endpoint (only when the server does not advertise it)" };
        var tokenEndpoint = new TextBox { Text = seed.TokenEndpoint, PlaceholderText = "Token endpoint (only when the server does not advertise it)" };
        foreach (var (box, label) in new[]
                 {
                     (name, "Name"), (url, "Server address"), (clientId, "Client id"), (clientSecret, "Client secret"),
                     (scopes, "Scopes"), (authorization, "Authorization endpoint"), (tokenEndpoint, "Token endpoint"),
                 })
            AutomationProperties.SetName(box, label);

        var status = Kit.Text("T-Rex opens your browser when you press Sign in. Nothing is stored until the provider answers.", "small");
        status.TextWrapping = TextWrapping.Wrap;
        var signIn = Kit.Button("Sign in", () => { }, "primary", Icons.External);
        var body = Kit.Column(10,
            Kit.Text(seed.ServerUrl.Length > 0
                ? $"\"{seed.Name}\" signs you in through the provider's own page. Your password stays with the provider."
                : "A hosted server that signs you in through the provider's own page. Your password stays with the provider.", "body"),
            Kit.Text("T-Rex registers itself with the provider when the provider allows it, so there is nothing to paste. Where it does not, the provider issues you a client id and you paste that. T-Rex ships no client id of its own and never sees your password.", "small"),
            seed.RegistrationUrl.Length > 0
                ? Kit.Button("Open the page where the client id is created", () =>
                {
                    if (Uri.TryCreate(seed.RegistrationUrl, UriKind.Absolute, out var page) && page.Scheme == Uri.UriSchemeHttps) Workspace.Core.Platform.OpenUrl(page);
                }, "subtle", Icons.External)
                : null,
            name, url, clientId, clientSecret, scopes,
            new Expander { Header = Kit.Text("The server does not advertise its endpoints", "caption"), Content = Kit.Column(6, authorization, tokenEndpoint), IsExpanded = false },
            status, Kit.Wrap(signIn));
        foreach (var text in body.Children.OfType<TextBlock>()) text.TextWrapping = TextWrapping.Wrap;

        Outcome? outcome = null;
        using var cancel = new CancellationTokenSource();
        var dialog = window.Dialogs.ShowAsync("Connect " + (seed.Name.Length > 0 ? seed.Name : "a hosted server"), new ScrollViewer { Content = body, MaxHeight = 520 }, ["Cancel"], cancelIndex: 0);
        signIn.Click += async (_, _) =>
        {
            var request = new McpOAuthRequest
            {
                ServerUrl = (url.Text ?? "").Trim(),
                ClientId = (clientId.Text ?? "").Trim(),
                ClientSecret = clientSecret.Text ?? "",
                Scopes = (scopes.Text ?? "").Split(' ', StringSplitOptions.RemoveEmptyEntries),
                AuthorizationEndpoint = (authorization.Text ?? "").Trim(),
                TokenEndpoint = (tokenEndpoint.Text ?? "").Trim(),
                ScopeSeparator = seed.ScopeSeparator,
            };
            signIn.IsEnabled = false;
            try
            {
                var flow = new McpOAuthFlow(Workspace.Core.Log);
                var tokens = await flow.AuthorizeAsync(request, uri => { Workspace.Core.Platform.OpenUrl(uri); return true; }, text => status.Text = text, cancel.Token);
                clientSecret.Text = "";
                outcome = new Outcome(tokens, request with
                {
                    ClientId = tokens.ClientId,
                    ClientSecret = tokens.ClientSecret,
                    ClientAuthMethod = tokens.ClientAuthMethod,
                });
                window.Dialogs.Close(0);
            }
            catch (McpOAuthException ex) { status.Text = ex.Message; }
            catch (HttpRequestException ex) { status.Text = "The provider could not be reached: " + Trex.Core.Runtime.Redactor.Redact(ex.Message); }
            catch (TaskCanceledException) { status.Text = "The provider did not answer in time. Nothing was connected."; }
            finally { signIn.IsEnabled = true; }
        };
        await dialog;
        cancel.Cancel();
        if (outcome is not null) window.Activate();
        return outcome;
    }
}
