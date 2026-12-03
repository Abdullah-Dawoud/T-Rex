using Trex.Core.Agents;
using Trex.Core.Platform;

namespace Trex.Tests;

/// <summary>P3: Claude Code's sign-in, sign-in check and runs use one environment, so the sign-in is saved where it is read.</summary>
public sealed class ClaudeSignInEnvironmentTests
{
    private static readonly string[] Variables = ["CLAUDE_CONFIG_DIR", "XDG_CONFIG_HOME", "HTTPS_PROXY", "FAKE_ENV_MARK", "FAKE_ENV_LOG", "CLAUDE_CODE_OAUTH_TOKEN", "ANTHROPIC_API_KEY"];

    private static async Task<List<string[]>> ThreePathsAsync(Sandbox box, Func<ClaudeCodeAdapter, IDictionary<string, string?>?> signInEnvironment)
    {
        var core = box.Core();
        var adapter = Assert.IsType<ClaudeCodeAdapter>(core.Registry.Get("claude-code"));
        var detection = core.Registry.DetectionForRun("claude-code");
        await adapter.CheckAuthAsync(detection, default);
        await OneClickSignIn.RunAsync(core.Runner, detection.Path!, ["auth", "login"], box.Project, _ => { }, _ => Task.FromResult(false),
            TimeSpan.FromSeconds(20), default, signInEnvironment(adapter));
        await adapter.RunAsync(detection, new AgentInvocation { Prompt = "Hello", WorkingDirectory = box.Project, Timeout = TimeSpan.FromSeconds(20) }, default);
        return File.ReadAllLines(Environment.GetEnvironmentVariable("FAKE_ENV_LOG")!).Select(line => line.Split('|')).Where(fields => fields[^1] == "mark-claude-env").ToList();
    }

    private static Dictionary<string, string?> Set(Sandbox box)
    {
        var saved = Variables.ToDictionary(name => name, Environment.GetEnvironmentVariable);
        Environment.SetEnvironmentVariable("CLAUDE_CONFIG_DIR", Path.Combine(box.Root, "claude-config"));
        Environment.SetEnvironmentVariable("XDG_CONFIG_HOME", Path.Combine(box.Root, "xdg"));
        Environment.SetEnvironmentVariable("HTTPS_PROXY", "http://127.0.0.1:9");
        Environment.SetEnvironmentVariable("FAKE_ENV_MARK", "mark-claude-env");
        Environment.SetEnvironmentVariable("FAKE_ENV_LOG", Path.Combine(box.Root, "env.log"));
        Environment.SetEnvironmentVariable("CLAUDE_CODE_OAUTH_TOKEN", null);
        Environment.SetEnvironmentVariable("ANTHROPIC_API_KEY", null);
        return saved;
    }

    private static void Restore(Dictionary<string, string?> saved)
    {
        foreach (var (name, value) in saved) Environment.SetEnvironmentVariable(name, value);
    }

    [Fact]
    public async Task Sign_in_check_and_run_see_the_same_config_location_variables()
    {
        using var box = new Sandbox("claude-env-parity");
        var saved = Set(box);
        try
        {
            var lines = await ThreePathsAsync(box, adapter => adapter.AgentEnvironment());
            Assert.Equal(["auth status", "auth login", "run"], lines.Select(fields => fields[0]));
            var expected = new[] { Path.Combine(box.Root, "claude-config"), Path.Combine(box.Root, "xdg"), "http://127.0.0.1:9", "" };
            foreach (var fields in lines) Assert.Equal(expected, fields[1..5]);
        }
        finally { Restore(saved); }
    }

    [Fact]
    public async Task Diagnostic_the_default_allowlist_drops_the_config_location_so_a_sign_in_without_the_agent_environment_would_save_elsewhere()
    {
        using var box = new Sandbox("claude-env-allowlist");
        var saved = Set(box);
        try
        {
            // Without the agent environment (the code before this change) the sign-in process gets ChildEnvironments.Default: no
            // CLAUDE_CONFIG_DIR and not even FAKE_ENV_LOG, so it leaves no line at all.
            var lines = await ThreePathsAsync(box, _ => null);
            Assert.Equal(["auth status", "run"], lines.Select(fields => fields[0]));
        }
        finally { Restore(saved); }
    }

    [Fact]
    public async Task A_saved_long_lived_token_reaches_every_Claude_process_only_through_the_secure_store_and_is_never_logged()
    {
        using var box = new Sandbox("claude-env-token");
        var saved = Set(box);
        var token = "sk-ant-oat01-" + new string('T', 60);
        try
        {
            var core = box.Core();
            var adapter = Assert.IsType<ClaudeCodeAdapter>(core.Registry.Get("claude-code"));
            Assert.True(adapter.SaveOAuthToken(token));
            Assert.Equal(token, core.Platform.SecureStore.Get(ClaudeCodeAdapter.OAuthTokenKey));
            var lines = await ThreePathsAsync(box, item => item.AgentEnvironment());
            Assert.All(lines, fields => Assert.Equal("token", fields[4]));
            // Not in settings, logs or the fake's own log.
            foreach (var file in Directory.EnumerateFiles(box.Root, "*", SearchOption.AllDirectories).Where(file => !file.Contains("secure", StringComparison.OrdinalIgnoreCase)))
                Assert.DoesNotContain(token, File.ReadAllText(file));
            Assert.True(adapter.SaveOAuthToken(""));
            Assert.Null(core.Platform.SecureStore.Get(ClaudeCodeAdapter.OAuthTokenKey));
        }
        finally { Restore(saved); }
    }

    [Fact]
    public void An_API_key_in_the_environment_is_named_as_the_sign_in_source_with_a_warning()
    {
        var withKey = new Dictionary<string, string?> { ["ANTHROPIC_API_KEY"] = "sk-ant-api03-x" };
        Assert.Contains("ANTHROPIC_API_KEY", ClaudeCodeAdapter.CredentialSource(withKey, OsKind.Windows, "C:/Users/u"));
        Assert.Contains("instead of your signed-in account", ClaudeCodeAdapter.ApiKeyWarning(withKey));
        Assert.Equal("", ClaudeCodeAdapter.ApiKeyWarning(new Dictionary<string, string?>()));
        Assert.Equal(Path.Combine("D:/claude", ".credentials.json"),
            ClaudeCodeAdapter.CredentialSource(new Dictionary<string, string?> { ["CLAUDE_CONFIG_DIR"] = "D:/claude" }, OsKind.Windows, "C:/Users/u"));
        Assert.StartsWith("the macOS Keychain", ClaudeCodeAdapter.CredentialSource(new Dictionary<string, string?>(), OsKind.MacOS, "/Users/u"));
    }
}
