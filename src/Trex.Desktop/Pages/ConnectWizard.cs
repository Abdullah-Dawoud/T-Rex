using Trex.Core.Agents;
using Trex.Core.Connections;
using Trex.Core.Downloads;
using Trex.Core.Runtime;
using Trex.Core.Skills;
using Trex.Core.Teams;
using Trex.Desktop.Ui;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;

namespace Trex.Desktop.Pages;

/// <summary>
/// One-click connection for reviewed MCP tools and the Autodesk bridge. T-Rex
/// shows what will run and what it may do, then does every step it safely can:
/// check prerequisites, install and configure, store the key, hand the tool to
/// the agents that support it, and test it with the MCP handshake. Node.js and
/// uv are installed from their official downloads when missing, reviewed npm and
/// PyPI packages are installed at their pinned version, and the Autodesk AI
/// Bridge is installed from the prebuilt package of this T-Rex release. Every
/// system change is shown first and needs a click. No JSON editing, no commands
/// to copy.
/// </summary>
public sealed class ConnectWizard(MainWindow window)
{
    private Workspace Workspace => window.Workspace;

    /// <summary>
    /// The actions under a failed step: exactly one primary, the next thing the sentence asks the person to do, and the
    /// rest secondary. A row of equally weighted options does not tell anyone what to do next.
    /// </summary>
    internal static Control[] FailureActions(Control primary, params Control[] rest)
    {
        primary.Classes.Remove("subtle");
        if (!primary.Classes.Contains("primary")) primary.Classes.Add("primary");
        foreach (var action in rest)
        {
            action.Classes.Remove("primary");
            if (!action.Classes.Contains("subtle")) action.Classes.Add("subtle");
        }
        return [primary, .. rest];
    }

    private sealed class Step
    {
        public required string Title { get; init; }
        public TextBlock Status { get; } = Kit.Text("", "caption");
        public ContentControl Glyph { get; } = new();
        public StackPanel Actions { get; } = new() { Orientation = Avalonia.Layout.Orientation.Horizontal, Spacing = 6 };

        public void Set(bool? ok, string text, params Control[] actions)
        {
            Glyph.Content = ok switch { true => Kit.Icon(Icons.Check, 16, "SuccessBrush"), false => Kit.Icon(Icons.Close, 16, "DangerBrush"), _ => Kit.Icon(Icons.Dot, 16, "Text3Brush") };
            Status.Text = text;
            Actions.Children.Clear();
            foreach (var action in actions) Actions.Children.Add(action);
        }

        public Control View()
        {
            Status.TextWrapping = TextWrapping.Wrap;
            var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*"), ColumnSpacing = 10 };
            grid.Children.Add(Glyph);
            var right = Kit.Column(2, Kit.Text(Title, "body"), Status, Actions);
            Grid.SetColumn(right, 1);
            grid.Children.Add(right);
            Set(null, "Waiting");
            AutomationProperties.SetName(grid, Title);
            return grid;
        }
    }

    /// <summary>Connects a catalog MCP tool. Returns true when it ends installed and the test passed.</summary>
    public async Task<bool> RunAsync(string skillId)
    {
        if (skillId == AutodeskBridge.SkillId) return await BridgeAsync();
        // Either catalog: a server may live in the MCP catalog and still be the one this connection points at.
        var manifest = Installed(skillId)?.Manifest ?? Workspace.Core.Skills.ManifestOf(skillId);
        if (manifest is null) { await window.Dialogs.MessageAsync("Not found", "T-Rex has no reviewed connection with this name."); return false; }
        if (manifest.Kind != SkillKind.Mcp) { await window.Page<SkillsPage>("skills").InstallByIdAsync(skillId); return Installed(skillId) is not null; }
        return await RunManifestAsync(manifest);
    }

    /// <summary>
    /// Connects one MCP tool from its manifest. The MCP catalog hands over a prepared manifest (a server that cannot start without a folder
    /// gets the project the person has open), so adding a server and connecting it stay one action.
    /// </summary>
    public async Task<bool> RunManifestAsync(SkillManifest manifest)
    {
        var skillId = manifest.Id;

        // 1. Review: source, package, what gets installed where, permissions, network, account, affected agents.
        var skills = Workspace.Core.Skills;
        var enabled = Workspace.Settings.EnabledAgents.Select(Workspace.Core.Registry.Get).OfType<IAgentAdapter>().Select(adapter => adapter.Name).ToList();
        var package = Package(manifest);
        var runs = manifest.Mcp?.Transport == "http" ? "Hosted service at " + manifest.Mcp.Url + ". Nothing is installed on this computer."
            : package is not null ? $"{package.Spec} from {(package.Kind == "npm" ? "the npm registry" : "PyPI")}, installed at this pinned version into {Redactor.ForReading(Workspace.Core.Packages.Location(manifest.Id))}. Started only while an agent uses it; removed when you disconnect."
            : $"{manifest.Mcp?.Command} {string.Join(' ', manifest.Mcp?.Args ?? [])} (on this computer, started only while an agent uses it)";
        var missing = skills.MissingTools(manifest);
        var secretFields = new List<(string Name, TextBox Box)>();
        // Finding 24: what the tool does is the point of this card, so it is its own paragraph above everything else.
        // Provenance is kept whole but folded into one quiet line under the settings: a person checks it once, and the
        // thing they opened this dialog to do should not sit below ten grey rows.
        var description = new Border { Child = Wrapped(manifest.Description, "body"), Margin = new Thickness(0, 0, 0, 10) };
        // What an install can reach is visible without opening anything: the reach rows and the safety line sit on the
        // card itself, under the description. How to use it, and where it comes from, stay folded.
        var reach = Kit.Column(8,
            Fact("May do", manifest.Permissions.Count == 0 ? "Nothing beyond reading what agents pass to it." : string.Join(", ", manifest.Permissions.Select(SkillText.Permission))),
            Fact("Network", manifest.Permissions.Contains(SkillPermission.Network) ? "Uses the internet or pages you open." : "Works on this computer only."),
            Fact("Safety", ToolCatalogPresentation.For(manifest).Trust + " Local tools run with your permissions; the private install folder is not a sandbox. Testing a connection with an AI may use that AI's quota."));
        reach.Children.Insert(0, Fact("Size", Trex.Core.Integrations.ToolFits.For(manifest, Workspace.Core.Computer).Line));
        var facts = Kit.Column(8,
            Fact("Source", $"{manifest.Author}, {SkillText.Trust(manifest.Trust)}, licence {manifest.License}. {manifest.Homepage}"),
            Fact("Version", manifest.Version),
            Fact("Installs", runs),
            Fact("Usage", ToolCatalogPresentation.For(manifest).Quota),
            Fact("Account", manifest.Auth switch { { Type: SkillAuthType.ApiKey } auth => auth.Label + ". Kept in " + Workspace.Core.Platform.SecureStore.Mechanism + ".", { Type: SkillAuthType.CliLogin } auth => auth.Label, _ => "None needed." }),
            Fact("Agents", enabled.Count > 0 ? "T-Rex makes this tool available to " + string.Join(", ", enabled) + ". " + manifest.CompatibilityNote : "Enable an agent to use this tool. " + manifest.CompatibilityNote));
        var settings = Kit.Column(8);
        var review = Kit.Column(8,
            description,
            manifest.Trust == SkillTrust.Community ? Kit.Badge("Community tool: its risky permissions start as 'Ask each time'.", Tone.Warning, Icons.Alert) : null,
            reach,
            missing.Count > 0 ? Fact("Also installs", string.Join(" ", missing.Select(tool => DependencyInstaller.CanInstall(tool.Id)
                ? Workspace.Core.Dependencies.Describe(tool.Id)
                : tool.Label + " is also needed. T-Rex cannot install it, so it opens the official page; come back here once it is installed."))) : null,
            settings);
        // Every setting the server declares is asked for here, so a server with more than one (a site address, a user, a token) is still one action.
        foreach (var name in manifest.Mcp?.SecretEnv ?? [])
        {
            if (skills.HasSecret(skillId, name)) continue;
            var label = manifest.Mcp!.SecretLabels.GetValueOrDefault(name, name);
            var note = Trex.Core.Platform.SecureStoreWording.FieldNote(Workspace.Core.Platform.SecureStore.IsOsProtected);
            // A server that asks for several values says where each one comes from, so no field is a bare box.
            if (manifest.Mcp!.SecretNotes.TryGetValue(name, out var perField) && perField.Length > 0) note = perField;
            if (manifest.Auth is { } declared && declared.Secret == name)
            {
                if (declared.Label.Length > 0) label = declared.Label;
                if (declared.Note.Length > 0 && !manifest.Mcp!.SecretNotes.ContainsKey(name)) note = declared.Note;
            }
            var box = new TextBox { PasswordChar = '•', PlaceholderText = FieldPrompt(label), MinWidth = 300 };
            AutomationProperties.SetName(box, label);
            settings.Children.Add(Kit.SettingRow(label, note, box));
            secretFields.Add((name, box));
        }
        if (secretFields.Count > 0)
        {
            if (!Workspace.Core.Platform.SecureStore.IsOsProtected)
                settings.Children.Add(Kit.Badge("No system keyring: these are kept in a private, unencrypted file.", Tone.Warning, Icons.Alert));
            // The page where the value is made turns a bare box into a guided one, so it is a button of its own weight
            // rather than the quietest thing on the dialog.
            if (manifest.Auth is { } withSetup && withSetup.SetupUrl.Length > 0)
                settings.Children.Add(Kit.Button("Where to get it", () => Open(withSetup.SetupUrl), "", Icons.External,
                    "Opens the page where this value is made, in your browser."));
        }
        review.Children.Add(new Expander
        {
            Header = Kit.Text(Origin(manifest), "small"),
            Content = facts,
            HorizontalAlignment = HorizontalAlignment.Stretch,
        });
        var installedAlready = Installed(skillId) is not null && (package is null || Workspace.Core.Packages.Installed(skillId)?.Version == package.Version);
        if (await window.Dialogs.ShowAsync($"Connect {manifest.Name}?", new ScrollViewer { Content = review, MaxHeight = 420 }, [installedAlready ? "Test and connect" : "Install and connect", "Cancel"]) != 0) return false;
        var written = new List<string>();
        foreach (var (name, box) in secretFields)
            if (!string.IsNullOrWhiteSpace(box.Text)) { skills.SetSecret(manifest.Id, name, box.Text.Trim()); written.Add(name); }
        // Every setting the server declares is checked, not only the account key: a server that needs an address and a token has to say which
        // one is missing here, rather than send the person to a test that fails in the server's own words about a setting they cannot see.
        var stillNeeded = (manifest.Mcp?.SecretEnv ?? []).Where(name => !skills.HasSecret(manifest.Id, name))
            .Select(name => manifest.Mcp!.SecretLabels.GetValueOrDefault(name, name)).ToArray();
        if (stillNeeded.Length > 0)
        {
            await window.Dialogs.MessageAsync(manifest.Name, stillNeeded.Length == 1
                ? stillNeeded[0] + " is still needed before this can be tested."
                : string.Join(", ", stillNeeded) + " are still needed before this can be tested.");
            return false;
        }
        var keyValue = manifest.Auth is { Type: SkillAuthType.ApiKey } primary
            ? secretFields.FirstOrDefault(field => field.Name == primary.Secret).Box?.Text?.Trim() ?? "" : "";
        var connected = await ShowStepsAsync(manifest, keyValue, enabled, update: false);
        // The review dialog's cancel stores nothing, and neither does a connection that never installed: a token typed for a server the person
        // did not end up with is removed, rather than kept against a promise the dialog made.
        if (!connected && Installed(manifest.Id) is null)
            foreach (var name in written) skills.ForgetSecret(manifest.Id, name);
        return connected;
    }

    /// <summary>Installs the newer pinned version of a connected tool, then tests it.</summary>
    public async Task<bool> UpdateAsync(string skillId)
    {
        var manifest = Workspace.Core.Skills.ManifestOf(skillId);
        if (manifest is null || Installed(skillId) is not { } installed) return false;
        var from = Workspace.Core.Packages.Installed(skillId)?.Version ?? installed.Manifest.Version;
        var package = Package(manifest);
        var text = Wrapped($"{manifest.Name} {from} is installed. T-Rex installs {manifest.Version}"
            + (package is not null ? $" ({package.Spec}) into {Redactor.ForReading(Workspace.Core.Packages.Location(skillId))}" : "")
            + ". The current version stays until the new one is installed; if that fails nothing changes. Your key and settings are kept.", "body");
        if (await window.Dialogs.ShowAsync($"Update {manifest.Name}?", text, ["Update", "Cancel"]) != 0) return false;
        var agents = Workspace.Settings.EnabledAgents.Select(Workspace.Core.Registry.Get).OfType<IAgentAdapter>().Select(adapter => adapter.Name).ToList();
        return await ShowStepsAsync(manifest, "", agents, update: true);
    }

    /// <summary>
    /// Installs a runtime T-Rex can install itself (Node.js, uv) after showing where it comes from, then
    /// continues with the connection that needed it.
    /// </summary>
    internal const string SafeModeInstallText = "T-Rex is in safe mode, which installs nothing. Restart normally (Settings > Performance > Restart normally), then install again.";

    public async Task<bool> InstallDependencyAsync(string toolId, string? thenConnect)
    {
        if (Workspace.Core.SafeMode)
        {
            // Like the other refusals here, say why: safe mode installs nothing until T-Rex restarts normally.
            window.Toast("Install unavailable", SafeModeInstallText, ToastKind.Info);
            return false;
        }
        var tool = SkillManager.Tool(toolId);
        if (!DependencyInstaller.CanInstall(toolId))
        {
            Open(tool.InstallUrl);
            return false;
        }
        var then = thenConnect is { Length: > 0 } ? Workspace.Core.Skills.ManifestOf(thenConnect) : null;
        if (await Workspace.Core.Dependencies.FindUsableExistingAsync(toolId, CancellationToken.None) is { } existing)
        {
            window.Toast(tool.Label, $"Using the verified installation in {Redactor.ForReading(existing)}.", ToastKind.Success);
            Workspace.NotifyConnectionsChanged();
            return then is null || Installed(then.Id) is not null || await RunAsync(then.Id);
        }
        var body = Kit.Column(8,
            Wrapped(Workspace.Core.Dependencies.Describe(toolId), "body"),
            Wrapped(then is not null ? $"Then T-Rex continues with {then.Name}." : "", "small"));
        if (await window.Dialogs.ShowAsync($"Install {tool.Label}?", body, ["Install", "Cancel"]) != 0) return false;
        var step = new Step { Title = "Install " + tool.Label };
        var ok = false;
        using var install = new CancellationTokenSource();
        var work = RunDependencyAsync(toolId, step, value => ok = value, install.Token);
        // Finding 25: this dialog offered Close while the install was still running, so its only control read like a
        // way out of a state the person was in and did nothing. The installer already takes a token, so the button is
        // now a real stop: it cancels the install and the wizard says what happened.
        var answered = await window.Dialogs.ShowAsync("Installing " + tool.Label, Kit.Column(12, step.View()), ["Stop"]);
        if (answered == 0) install.Cancel();
        await work;
        Workspace.NotifyConnectionsChanged();
        if (ok && then is not null && Installed(then.Id) is null) return await RunAsync(then.Id);
        return ok;
    }

    private async Task RunDependencyAsync(string toolId, Step step, Action<bool> done, CancellationToken cancel = default)
    {
        var tool = SkillManager.Tool(toolId);
        var progress = new Progress<string>(text => step.Set(null, text + "..."));
        step.Set(null, "Starting...");
        try
        {
            var folder = await Task.Run(() => Workspace.Core.Dependencies.InstallAsync(toolId, progress, cancel), cancel);
            step.Set(true, $"{tool.Label} is available in {Redactor.ForReading(folder)}. Close this window to continue.");
            done(true);
        }
        catch (OperationCanceledException)
        {
            step.Set(false, "Installation cancelled. Nothing was changed.");
            done(false);
            if (cancel.IsCancellationRequested) window.Toast("Install cancelled", $"{tool.Label} was not installed. Nothing was changed.", ToastKind.Info);
        }
        catch (Exception ex) when (ex is InstallFailedException or ChecksumMismatchException or HttpRequestException or IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            step.Set(false, "Not installed: " + Redactor.Redact(ex.Message) + " Nothing was changed.",
                Kit.Button("Try again", () => _ = RunDependencyAsync(toolId, step, done), "subtle", Icons.Refresh),
                Kit.Button("Official download", () => Open(tool.InstallUrl), "subtle", Icons.External));
            done(false);
        }
    }

    private async Task<bool> ShowStepsAsync(SkillManifest manifest, string keyValue, List<string> enabled, bool update)
    {
        var prerequisites = new Step { Title = "Check what it needs" };
        var install = new Step { Title = update ? "Install version " + manifest.Version : "Install and configure" };
        var secret = new Step { Title = "Store settings securely" };
        var connect = new Step { Title = "Connect to T-Rex and your agents" };
        var test = new Step { Title = "Test the connection" };
        var agentTest = new Step { Title = "Test with an agent" };
        var steps = new[] { prerequisites, install, secret, connect, test, agentTest };
        var panel = Kit.Column(12, steps.Select(step => (Control?)step.View()).ToArray());
        var result = false;
        var work = RunStepsAsync(manifest, keyValue, prerequisites, install, secret, connect, test, enabled, update)
            .ContinueWith(async task => task is { IsCompletedSuccessfully: true, Result: true } && await AgentStepAsync(manifest.Id, agentTest), TaskScheduler.FromCurrentSynchronizationContext()).Unwrap()
            .ContinueWith(task =>
            {
                result = task is { IsCompletedSuccessfully: true, Result: true };
                Workspace.NotifyConnectionsChanged();
                window.Toast(manifest.Name, result ? "Connected and tested with an agent." : "Connection needs attention. Open its card to retry or see what is missing.",
                    result ? ToastKind.Success : ToastKind.Info);
            }, TaskScheduler.FromCurrentSynchronizationContext());
        await window.Dialogs.ShowAsync($"{(update ? "Updating" : "Connecting")} {manifest.Name}", new ScrollViewer { Content = panel, MaxHeight = 460 }, ["Close"]);
        if (!work.IsCompleted) window.Toast($"Connecting {manifest.Name}", "T-Rex finishes the steps in the background.", ToastKind.Info);
        else if (result) window.Toast($"{manifest.Name} is ready", "Agents use it automatically when a request needs it.", ToastKind.Success);
        Workspace.NotifyConnectionsChanged();
        return work.IsCompleted && result;
    }

    /// <summary>Runs on the UI thread; long work awaits background tasks, so the dialog stays responsive.</summary>
    private async Task<bool> RunStepsAsync(SkillManifest manifest, string keyValue, Step prerequisites, Step install, Step secret, Step connect, Step test, List<string> agents, bool update)
    {
        var skills = Workspace.Core.Skills;
        var package = Package(manifest);
        var installed = Installed(manifest.Id);
        var missingTools = skills.MissingTools(manifest).ToArray();
        var needsPackage = package is not null && Workspace.Core.Packages.Installed(manifest.Id)?.Version != package.Version;
        DownloadGroup? group = null;
        DownloadManager.ExternalDownloadOperation? job = null;
        var token = CancellationToken.None;
        var setupFinished = false;
        if (needsPackage || missingTools.Any(tool => DependencyInstaller.CanInstall(tool.Id)))
        {
            var id = "mcp-setup-" + Guid.NewGuid().ToString("N");
            group = new(id, manifest.Name, "Tool setup", IsOwner: true);
            job = Workspace.Core.Downloads.RegisterExternalOperation(id, manifest.Name, group.Purpose, manifest.Author,
                new Uri(package?.Kind == "pypi" ? "https://pypi.org/" : "https://registry.npmjs.org/"), manifest.License, Workspace.Core.Platform.Paths.Temp, group: group);
            token = job.CancellationToken;
        }

        try
        {
        // Prerequisites: runtimes T-Rex installs itself; anything else opens its official download.
        foreach (var tool in missingTools)
        {
            if (!DependencyInstaller.CanInstall(tool.Id))
            {
                prerequisites.Set(false, $"Needs {tool.Label}, which T-Rex cannot install itself. Install it from the official page, then press Check again.",
                    FailureActions(Kit.Button("Get " + tool.Label, () => Open(tool.InstallUrl), "primary", Icons.External),
                        Kit.Button("Check again", () => _ = RunStepsAsync(manifest, keyValue, prerequisites, install, secret, connect, test, agents, update), "subtle", Icons.Refresh)));
                return false;
            }
            prerequisites.Set(null, $"Installing {tool.Label} (official download, checksum verified)...");
            try
            {
                job?.ReportProgress("Installing " + tool.Label);
                var progress = new Progress<string>(text => prerequisites.Set(null, $"{tool.Label}: {text}..."));
                await Task.Run(() => Workspace.Core.Dependencies.InstallAsync(tool.Id, progress, token, group));
            }
            catch (Exception ex) when (ex is InstallFailedException or ChecksumMismatchException or HttpRequestException or IOException or UnauthorizedAccessException or InvalidOperationException)
            {
                prerequisites.Set(false, $"{tool.Label} was not installed: {Redactor.Redact(ex.Message)} Nothing was changed.",
                    FailureActions(Kit.Button("Try again", () => _ = RunStepsAsync(manifest, keyValue, prerequisites, install, secret, connect, test, agents, update), "primary", Icons.Refresh),
                        Kit.Button("Official download", () => Open(tool.InstallUrl), "subtle", Icons.External)));
                return false;
            }
        }
        prerequisites.Set(true, manifest.RequiredTools.Count == 0 ? "Nothing else needed." : string.Join(", ", manifest.RequiredTools.Select(tool => SkillManager.Tool(tool).Label)) + " ready.");

        // Install: the pinned package into T-Rex's folder, then the connection entry. A failure undoes both.
        var packageInstalled = false;
        if (package is not null && needsPackage)
        {
            install.Set(null, $"Installing {package.Spec}...");
            try
            {
                var progress = new Progress<string>(text => install.Set(null, text + "..."));
                job?.ReportProgress("Installing " + manifest.Name);
                await Task.Run(() => Workspace.Core.Packages.InstallAsync(manifest.Id, package, progress, token, manifest.Name, group));
                packageInstalled = true;
            }
            catch (Exception ex) when (ex is InstallFailedException or IOException or UnauthorizedAccessException or InvalidOperationException)
            {
                install.Set(false, "Not installed: " + Redactor.Redact(ex.Message) + (installed is null ? " Nothing was left behind." : " The previous version is unchanged."),
                    Kit.Button("Try again", () => _ = RunStepsAsync(manifest, keyValue, prerequisites, install, secret, connect, test, agents, update), "primary", Icons.Refresh));
                return false;
            }
        }
        if (installed is null || update || installed.Manifest.Version != manifest.Version)
        {
            job?.ReportActivation("Registering the integration in T-Rex");
            install.Set(null, "Adding the connection...");
            try
            {
                var choices = installed?.PermissionChoices ?? manifest.Permissions.ToDictionary(permission => permission, _ => PermissionChoice.AskEachTime);
                installed = await skills.InstallAsync(manifest, choices, null, token);
            }
            catch (Exception ex) when (ex is SkillException or IOException or UnauthorizedAccessException or HttpRequestException)
            {
                if (packageInstalled && Installed(manifest.Id) is null) Workspace.Core.Packages.Remove(manifest.Id);
                install.Set(false, "Not installed: " + ex.Message, Kit.Button("Try again", () => _ = RunStepsAsync(manifest, keyValue, prerequisites, install, secret, connect, test, agents, update), "subtle", Icons.Refresh));
                return false;
            }
        }
        if (!installed.Enabled) skills.SetEnabled(installed.Id, true);
        install.Set(true, package is not null ? $"Installed {package.Spec}." : manifest.Mcp?.Transport == "http" ? "Nothing to install (hosted service)." : $"Installed {manifest.Name} {manifest.Version}.");
        setupFinished = true;
        }
        catch (OperationCanceledException)
        {
            install.Set(false, "Installation cancelled.");
            return false;
        }
        finally
        {
            if (setupFinished) job?.Complete(installed: true);
            else if (token.IsCancellationRequested) job?.Cancelled();
            else job?.Fail("Setup did not finish. Open Tools to retry.");
        }

        if (manifest.Auth is { OAuth: not null } && manifest.Mcp is { Transport: "http" } && !skills.HasAccountKey(installed.Id, manifest))
        {
            // A hosted server that signs people in: the token takes the place of the pasted key, under the same secret name, so the
            // connection test and the agents read it exactly as they read a key.
            secret.Set(null, "Waiting for sign-in...");
            if (await new McpOAuthPanel(window).AuthorizeAsync(McpOAuthPanel.Seed.From(manifest)) is not { } signedIn)
            {
                secret.Set(false, "Sign-in was not finished, so this server is not connected. Sign in to try again.",
                    FailureActions(Kit.Button("Sign in", () => { window.Dialogs.Close(-1); _ = window.Page<SkillsPage>("skills").ShowByIdAsync(manifest.Id); }, "primary", Icons.External)));
                connect.Set(null, "Waiting for sign-in.");
                test.Set(null, "Waiting for sign-in.");
                return false;
            }
            skills.SetSecret(installed.Id, SkillManager.AccountSecretName(manifest.Auth), signedIn.Tokens.AccessToken);
            McpOAuthStore.Save(Workspace.Core.Platform.SecureStore, installed.Id, signedIn.Tokens, signedIn.Request, signedIn.Tokens.TokenEndpoint);
            secret.Set(true, "Signed in. The token is stored in " + Workspace.Core.Platform.SecureStore.Mechanism + ".");
        }
        else if (manifest.Auth is { Type: SkillAuthType.ApiKey } auth)
        {
            if (keyValue.Length > 0) skills.SetSecret(installed.Id, auth.Secret, keyValue);
            if (skills.HasAccountKey(installed.Id, manifest)) secret.Set(true, "Key stored in " + Workspace.Core.Platform.SecureStore.Mechanism + ".");
            else
            {
                secret.Set(false, auth.Label + " is still needed. Add it, then test again.", Kit.Button("Add key", () => { window.Dialogs.Close(-1); _ = window.Page<SkillsPage>("skills").ShowByIdAsync(manifest.Id); }, "primary", Icons.Lock));
                connect.Set(null, "Waiting for the key.");
                test.Set(null, "Waiting for the key.");
                return false;
            }
        }
        else if (manifest.Auth is { Type: SkillAuthType.CliLogin } login)
        {
            secret.Set(null, "Checking sign-in...");
            var verified = await Workspace.Core.CliConnections.VerifyAsync(manifest, CancellationToken.None);
            if (!verified.Ok)
            {
                var command = Workspace.Core.CliConnections.LoginCommand(manifest);
                if (command.Path is null)
                {
                    secret.Set(false, "Sign-in needs a program that is not on this computer. Open the setup guide, install it, then try again.",
                        FailureActions(Kit.Button("Setup guide", () => Open(login.SetupUrl), "subtle", Icons.External),
                            Kit.Button("Try again", () => _ = RunStepsAsync(manifest, keyValue, prerequisites, install, secret, connect, test, agents, update), "subtle", Icons.Refresh)));
                    return false;
                }
                var folder = Workspace.Project?.Path ?? Workspace.Core.Platform.Paths.DataRoot;
                var signedIn = await ConnectionFlow.RunAsync(
                    () => (Workspace.Ui?.RunInPanelTerminal(command.Path, command.Arguments, folder) ?? false) || Workspace.Core.Platform.RunInTerminal(command.Path, command.Arguments, folder),
                    async token => (await Workspace.Core.CliConnections.VerifyAsync(manifest, token)).Ok,
                    state => secret.Set(null, state switch
                    {
                        ConnectionFlowState.Connecting => "Opening sign-in...",
                        ConnectionFlowState.WaitingForSignIn => "Waiting for sign-in. Complete it in the terminal or browser; T-Rex checks automatically.",
                        ConnectionFlowState.Connected => "Sign-in verified.",
                        _ => "Sign-in could not be verified. Check the terminal or open the setup guide.",
                    }), CancellationToken.None);
                if (!signedIn)
                {
                    secret.Set(false, "Sign-in still needed. T-Rex has not connected this service.",
                        FailureActions(Kit.Button("Try sign-in again", () => _ = RunStepsAsync(manifest, keyValue, prerequisites, install, secret, connect, test, agents, update), "subtle", Icons.Refresh),
                            Kit.Button("Setup guide", () => Open(login.SetupUrl), "subtle", Icons.External)));
                    return false;
                }
            }
            secret.Set(true, "Sign-in verified.");
            Workspace.NotifyConnectionsChanged();
        }
        else secret.Set(true, "No settings needed.");

        connect.Set(true, agents.Count > 0
            ? "T-Rex hands it to " + string.Join(" and ", agents) + " whenever a request needs it. Nothing is written into their own settings."
            : "Installed. Enable an agent to use it.",
            agents.Count > 0 ? [] : [Kit.Button("Open AI Team", () => { window.Dialogs.Close(-1); window.Navigate("agents"); }, "subtle", Icons.Agent)]);

        if (skills.SpecFor(skills.Installed().First(skill => skill.Id == installed.Id)) is not { } spec)
        {
            test.Set(false, "T-Rex could not build the connection because a setting is missing.");
            return false;
        }
        test.Set(null, "Starting it and asking for its tools...");
        var probe = await Task.Run(() => Workspace.Core.McpProbe.TestAsync(spec, CancellationToken.None));
        RecordHandshake(installed, spec, probe);
        test.Set(probe.Ok, probe.Ok ? probe.Message : probe.Message, probe.Ok ? [] : [Kit.Button("Test again", () => _ = RetestAsync(manifest.Id, test), "subtle", Icons.Refresh)]);
        return probe.Ok;
    }

    /// <summary>The agent T-Rex tests a connection with: the leader when it can use connected tools, else the first enabled one that can.</summary>
    private Trex.Core.Agents.IAgentAdapter? TestAgent(string skillId)
    {
        if (Installed(skillId) is not { } skill) return null;
        var (usable, _) = AgentToolSupport.Split(Workspace.Core.Registry, Workspace.Settings.EnabledAgents, skill.Manifest);
        return usable.FirstOrDefault(adapter => adapter.Id == Workspace.Settings.Leader) ?? usable.FirstOrDefault();
    }

    /// <summary>
    /// The last step of every connection: a real agent receives the connection and calls one read-only tool.
    /// Only this makes a connection "Connected".
    /// </summary>
    private async Task<bool> AgentStepAsync(string skillId, Step step, string? agentId = null)
    {
        var agent = agentId is null ? TestAgent(skillId) : Workspace.Core.Registry.Get(agentId);
        if (agent is null)
        {
            step.Set(false, "Enable an agent, then test again.",
                Kit.Button("Open AI Team", () => { window.Dialogs.Close(-1); window.Navigate("agents"); }, "primary", Icons.Agent));
            return false;
        }
        step.Set(null, $"{agent.Name} gets this connection and calls one tool that only reads (about a minute)...");
        var check = await Task.Run(() => Workspace.Core.ConnectionTester.TestAsync(skillId, agent.Id, CancellationToken.None, confirmCall: Workspace.ConfirmConnectionTestCallAsync));
        step.Set(check.Ok, check.Ok ? check.Message + " Ready." : check.Message, check.Ok ? [] : [Kit.Button("Test again", () => _ = AgentStepAsync(skillId, step, agent.Id), "subtle", Icons.Refresh)]);
        Workspace.NotifyConnectionsChanged();
        return check.Ok;
    }

    /// <summary>"Test with agent" from a connection card: pick the agent, then run the agent test.</summary>
    public async Task<bool> TestWithAgentAsync(string skillId)
    {
        if (Installed(skillId) is not { } skill) return false;
        var (usable, _) = AgentToolSupport.Split(Workspace.Core.Registry, Workspace.Settings.EnabledAgents, skill.Manifest);
        var step = new Step { Title = "Test with an agent" };
        var chosen = TestAgent(skillId)?.Id;
        var choice = Kit.Combo(usable.Select(adapter => (adapter.Id, adapter.Name)), chosen ?? "", id => chosen = id, 220);
        AutomationProperties.SetName(choice, "Agent for the test");
        var intro = Wrapped($"The agent receives only {skill.Manifest.Name}, in an empty folder, with no file changes and no commands, and calls one tool that only reads.", "small");
        var ok = false;
        var body = Kit.Column(12, intro, usable.Count > 0 ? choice : null, step.View());
        if (usable.Count == 0) step.Set(false, "Enable an agent to test this connection.", Kit.Button("Open AI Team", () => { window.Dialogs.Close(-1); window.Navigate("agents"); }, "primary", Icons.Agent));
        else step.Set(null, "Not tested yet.", Kit.Button("Test", () => _ = Run(), "primary", Icons.Play));
        async Task Run() => ok = await AgentStepAsync(skillId, step, chosen);
        await window.Dialogs.ShowAsync($"Test {skill.Manifest.Name} with an agent", body, ["Close"]);
        Workspace.NotifyConnectionsChanged();
        return ok;
    }

    private async Task RetestAsync(string skillId, Step test)
    {
        if (Installed(skillId) is not { } skill || Workspace.Core.Skills.SpecFor(skill) is not { } spec) return;
        test.Set(null, "Testing...");
        var probe = await Task.Run(() => Workspace.Core.McpProbe.TestAsync(spec, CancellationToken.None));
        RecordHandshake(skill, spec, probe);
        test.Set(probe.Ok, probe.Message, probe.Ok ? [] : [Kit.Button("Test again", () => _ = RetestAsync(skillId, test), "subtle", Icons.Refresh)]);
    }

    private void RecordHandshake(InstalledSkill skill, Trex.Core.Agents.McpServerSpec spec, McpProbeResult probe)
    {
        Workspace.Core.ConnectionChecks.RecordHandshake(new() { SkillId = skill.Id, Agent = "T-Rex MCP handshake", Ok = probe.Ok,
            Message = probe.Message, Configuration = ConnectionTester.Configuration(skill, spec) });
        Workspace.NotifyConnectionsChanged();
    }

    /// <summary>The pinned npm or PyPI package of a local catalog server, or null (hosted, or a command T-Rex does not manage).</summary>
    private static PackageRef? Package(SkillManifest manifest) =>
        manifest.Mcp is { Transport: not "http" } mcp ? PackageRef.Parse(mcp.Command, mcp.Args) : null;

    /// <summary>
    /// Revit and AutoCAD through the Autodesk AI Bridge. T-Rex finds the programs, installs the prebuilt
    /// bridge (host, Revit add-in per year, AutoCAD plug-in) for the current user after the user presses
    /// Install, connects it, tests the host, and shows each program's state.
    /// </summary>
    public async Task<bool> BridgeAsync()
    {
        var installer = Workspace.Core.AutodeskBridge;
        var detect = new Step { Title = "1. Find Revit and AutoCAD" };
        var bridge = new Step { Title = "2. Install the Autodesk AI Bridge" };
        var connect = new Step { Title = "3. Configure the connection" };
        var test = new Step { Title = "4. Test the bridge" };
        var agentTest = new Step { Title = "5. Test with an agent" };
        var programs = Kit.Column(6);
        var panel = Kit.Column(12, detect.View(), bridge.View(), connect.View(), test.View(), agentTest.View(), Kit.Divider(), Kit.Text("Programs", "subtitle"), programs);
        var result = false;
        var bridgeReady = false;
        using var monitorCancellation = new CancellationTokenSource();
        var probeLock = new SemaphoreSlim(1, 1);
        var monitoring = false;
        var runningDuringInstall = new HashSet<string>();

        void ShowPrograms(IReadOnlySet<string>? connected, IReadOnlySet<string>? documents = null)
        {
            programs.Children.Clear();
            var status = installer.Status(connected, documents);
            if (status.Products.Count == 0) programs.Children.Add(Wrapped("No Revit or AutoCAD found.", "small"));
            foreach (var product in status.Products)
            {
                var row = Kit.Row(8,
                    Kit.Icon(product.Connected == true ? Icons.Check : product.Installed ? Icons.Check : Icons.Dot, 14, product.Connected == true ? "SuccessBrush" : product.Installed ? "Text2Brush" : "Text3Brush"),
                    Kit.Text(product.Product.Name, "body"),
                    Kit.Text(product.Detail, "caption"),
                    product.Product.Supported && product.Installed && !product.Running
                        ? Kit.Button("Open application", () => Workspace.Core.Platform.OpenPath(Path.Combine(product.Product.InstallPath,
                            product.Product.Product == "revit" ? "Revit.exe" : "acad.exe")), "link", Icons.External)
                        : null);
                AutomationProperties.SetName(row, product.Product.Name + ": " + product.Detail);
                programs.Children.Add(row);
            }
        }

        void Detect()
        {
            var found = installer.Detect();
            detect.Set(found.Count > 0, found.Count > 0
                ? "Found " + string.Join(", ", found.Select(product => product.Name + (product.Supported ? "" : " (not supported)"))) + "."
                : "Neither Revit nor AutoCAD was found. You can still install the bridge; it is used once one of them is installed. The team also works with exported PDF, CSV or IFC files.");
            ShowPrograms(null);
        }

        async Task InstallAsync()
        {
            bridge.Set(null, "Checking the package...");
            runningDuringInstall = installer.Status().Products.Where(item => item.Running).Select(item => item.Product.Product).ToHashSet();
            BridgePackageSource source;
            try { source = await installer.ResolveSourceAsync(CancellationToken.None); }
            catch (Exception ex) when (ex is InstallFailedException or HttpRequestException or IOException or TaskCanceledException)
            {
                bridge.Set(false, "The bridge package could not be found: " + Redactor.Redact(ex.Message), Kit.Button("Try again", () => _ = InstallAsync(), "primary", Icons.Refresh));
                return;
            }
            var progress = new Progress<string>(text => bridge.Set(null, text + "..."));
            try
            {
                var version = await Task.Run(() => installer.InstallAsync(source, progress, CancellationToken.None));
                bridge.Set(true, $"Installed version {version} for your user from {source.Description}{(source.Sha256 is null ? "" : " (checksum verified)")}.",
                    Kit.Button("Uninstall", () => _ = UninstallAsync(), "subtle", Icons.Close));
            }
            catch (Exception ex) when (ex is InstallFailedException or ChecksumMismatchException or HttpRequestException or IOException or UnauthorizedAccessException or System.Text.Json.JsonException or InvalidDataException)
            {
                bridge.Set(false, "Not installed: " + Redactor.Redact(ex.Message) + " Every change was undone.", Kit.Button("Try again", () => _ = InstallAsync(), "primary", Icons.Refresh));
                ShowPrograms(null);
                return;
            }
            await ConnectAndTestAsync();
        }

        async Task UninstallAsync()
        {
            Workspace.Core.Skills.Remove(AutodeskBridge.SkillId);
            var remaining = await Task.Run(installer.Uninstall);
            var (complete, message) = UninstallSummary(remaining);
            bridge.Set(complete ? null : false, message, complete ? InstallButton() : Kit.Button("Remove again", () => _ = UninstallAsync(), "primary", Icons.Refresh));
            connect.Set(null, "Waiting for the bridge.");
            test.Set(null, "Waiting for the bridge.");
            ShowPrograms(null);
            Workspace.NotifyConnectionsChanged();
        }

        Button InstallButton() => Kit.Button("Install", () => _ = InstallAsync(), "primary", Icons.Download);

        async Task ConnectAndTestAsync()
        {
            connect.Set(null, "Connecting...");
            InstalledSkill? skill;
            try { skill = Installed(AutodeskBridge.SkillId) ?? Workspace.Core.Teams.ConnectAutodeskBridge(); }
            catch (SkillException ex) { connect.Set(false, ex.Message); return; }
            if (monitorCancellation.IsCancellationRequested) return;
            if (skill is null) { connect.Set(false, "The bridge host is missing. Install the bridge again."); return; }
            connect.Set(true, "Configured automatically. T-Rex provides it to enabled agents when a request needs Revit or AutoCAD; every use asks you first.");
            Workspace.NotifyConnectionsChanged();
            await TestBridgeAsync(skill);
            if (!bridgeReady && !monitoring && !monitorCancellation.IsCancellationRequested)
            {
                monitoring = true;
                _ = MonitorAsync(skill);
            }
        }

        async Task MonitorAsync(InstalledSkill skill)
        {
            try
            {
                while (!bridgeReady && !monitorCancellation.IsCancellationRequested)
                {
                    await Task.Delay(TimeSpan.FromSeconds(4), monitorCancellation.Token);
                    await TestBridgeAsync(skill);
                }
            }
            catch (OperationCanceledException) { }
            finally { monitoring = false; }
        }

        async Task TestBridgeAsync(InstalledSkill skill)
        {
            if (monitorCancellation.IsCancellationRequested || !await probeLock.WaitAsync(0)) return;
            try
            {
            if (Workspace.Core.Skills.SpecFor(skill) is not { } spec) { test.Set(false, "The bridge connection is incomplete."); return; }
            test.Set(null, "Checking for an open application and document...");
            var probe = await Task.Run(() => Workspace.Core.McpProbe.TestAsync(spec, monitorCancellation.Token, TimeSpan.FromSeconds(45), "autodesk_list_instances", TimeSpan.FromSeconds(6)));
            if (monitorCancellation.IsCancellationRequested) return;
            var connected = probe.Ok ? AutodeskBridgeInstaller.ConnectedProducts(probe.ToolOutput) : null;
            var documents = probe.Ok ? AutodeskBridgeInstaller.DocumentProducts(probe.ToolOutput) : null;
            bridgeReady = probe.Ok && connected is { Count: > 0 } && documents is { Count: > 0 };
            var restart = installer.Status(connected, documents).Products.Any(item => item.Running && item.Connected != true && runningDuringInstall.Contains(item.Product.Product));
            test.Set(bridgeReady, probe.Ok
                ? probe.Message + (connected!.Count > 0 ? documents!.Count > 0 ? " Application and document ready." : " Application connected; open a document. T-Rex will detect it automatically." : restart ? " Close and reopen the application to load the new plug-in. T-Rex will detect it automatically." : " Open Revit or AutoCAD. T-Rex will detect it automatically.")
                : probe.Message, Kit.Button("Test again", () => _ = TestBridgeAsync(skill), "subtle", Icons.Refresh));
            ShowPrograms(connected, documents);
            // The host answering is not enough: an agent must receive the bridge and call its read-only tool.
            result = bridgeReady && await AgentStepAsync(skill.Id, agentTest);
            if (probe.Ok && (connected is not { Count: > 0 } || documents is not { Count: > 0 })) agentTest.Set(false, connected is not { Count: > 0 }
                ? restart ? "Restart the application to load the newly installed plug-in. T-Rex is watching for it." : "Open Revit or AutoCAD. T-Rex is watching for it."
                : "Open a document. T-Rex is watching for it.");
            }
            catch (OperationCanceledException) when (monitorCancellation.IsCancellationRequested) { }
            finally { probeLock.Release(); }
        }

        Detect();
        var status = installer.Status();
        if (Workspace.Core.Platform.Os != Trex.Core.Platform.OsKind.Windows)
            bridge.Set(false, "Revit and AutoCAD run on Windows only.");
        else if (!status.HostInstalled)
        {
            // Shown before anything changes; the Install button is the confirmation.
            var targets = new List<string> { Redactor.ForReading(installer.Root) + " (host)" };
            foreach (var product in installer.Detect().Where(item => item.Supported))
                targets.Add(product.Product == "revit" ? Redactor.ForReading(installer.RevitManifest(product.Year)) : Redactor.ForReading(installer.AutoCadBundle));
            bridge.Set(null, $"Not installed. Install downloads the prebuilt Autodesk AI Bridge (MIT licence) from the T-Rex {Trex.Core.TrexInfo.Version} release on GitHub, checks its SHA-256, "
                + "and installs it for your user only (no administrator rights, nothing to compile). It writes: " + string.Join("; ", targets.Distinct())
                + ". It needs no account and no internet after installing: the host talks to Revit and AutoCAD on this computer through a private pipe.", InstallButton());
            connect.Set(null, "Automatic after installing.");
            test.Set(null, "Automatic after installing.");
        }
        else
        {
            bridge.Set(true, $"Installed{(status.Version.Length > 0 ? " (version " + status.Version + ")" : "")} for your user.",
                Kit.Button("Reinstall", () => _ = InstallAsync(), "subtle", Icons.Refresh),
                Kit.Button("Uninstall", () => _ = UninstallAsync(), "subtle", Icons.Close));
            _ = ConnectAndTestAsync();
        }
        await window.Dialogs.ShowAsync("Autodesk AI Bridge", new ScrollViewer { Content = panel, MaxHeight = 520 }, ["Close"], maxWidth: 640);
        monitorCancellation.Cancel();
        Workspace.NotifyConnectionsChanged();
        return result;
    }

    private InstalledSkill? Installed(string id) => Workspace.Core.Skills.Installed().FirstOrDefault(skill => skill.Id == id);

    private void Open(string url)
    {
        if (SafeLink(url) is { } uri) Workspace.Core.Platform.OpenUrl(uri);
        else window.Toast("Link not opened", NotHttpsText, ToastKind.Info);
    }

    /// <summary>What the uninstall step says, from what is still on disk.</summary>
    internal static (bool Complete, string Message) UninstallSummary(IReadOnlyList<string> remaining) => remaining.Count == 0
        ? (true, "Uninstalled: the host, the Revit add-ins and the AutoCAD plug-in were removed.")
        : (false, "Removal is incomplete. Still present: " + string.Join(", ", remaining) + ". Close Revit and AutoCAD, then remove again.");

    internal const string NotHttpsText = "T-Rex opens only secure https links, and this link is not one. Nothing was opened.";

    /// <summary>The link to open, or null when it is not an absolute https address.</summary>
    internal static Uri? SafeLink(string url) =>
        Uri.TryCreate(url, UriKind.Absolute, out var uri) && uri.Scheme == Uri.UriSchemeHttps ? uri : null;

    private static TextBlock Wrapped(string text, string classes)
    {
        var block = Kit.Text(text, classes);
        block.TextWrapping = TextWrapping.Wrap;
        return block;
    }

    /// <summary>What to do in the field, in two words. The label above it already says what the value is, so the
    /// placeholder says what to do rather than repeating the label back inside an empty box.</summary>
    private static string FieldPrompt(string label)
    {
        var name = label.ToLowerInvariant();
        foreach (var (ending, prompt) in FieldPrompts)
            if (name.EndsWith(ending, StringComparison.Ordinal)) return prompt;
        return "Paste it here";
    }

    private static readonly (string Ending, string Prompt)[] FieldPrompts =
    [
        ("connection string", "Paste the connection string"),
        ("client id", "Paste the client ID"),
        ("client secret", "Paste the secret"),
        ("access token", "Paste the token"),
        ("api token", "Paste the token"),
        ("token", "Paste the token"),
        ("api key", "Paste the key"),
        ("key", "Paste the key"),
        ("password", "Paste the password"),
        ("database", "Paste the database name"),
        ("address", "Paste the address"),
        ("host", "Paste the host"),
        ("email", "Paste the email"),
        ("user", "Paste the user"),
    ];

    /// <summary>The one quiet line over the folded details: open source, which licence, and where it comes from.</summary>
    private static string Origin(SkillManifest manifest)
    {
        var licence = manifest.License.Length > 0 ? "open source, " + manifest.License + " licence" : "open source";
        return manifest.Homepage.Length > 0 ? licence + ", from " + SourceAddress(manifest.Homepage) : licence;
    }

    /// <summary>A homepage as a person reads it: the host and path, without the scheme.</summary>
    private static string SourceAddress(string homepage) =>
        Uri.TryCreate(homepage, UriKind.Absolute, out var uri) ? (uri.Host + uri.AbsolutePath).TrimEnd('/') : homepage;

    private static Control Fact(string label, string value)
    {
        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("110,*"), ColumnSpacing = 10 };
        grid.Children.Add(Kit.Text(label, "small"));
        var text = Wrapped(value, "small");
        Grid.SetColumn(text, 1);
        grid.Children.Add(text);
        return grid;
    }
}
