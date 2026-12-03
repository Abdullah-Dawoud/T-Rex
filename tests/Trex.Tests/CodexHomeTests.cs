using Trex.Core.Agents;

namespace Trex.Tests;

/// <summary>P3: Codex's sign-in, sign-in check and runs share one CODEX_HOME, so the check never reads a different home than the sign-in wrote.</summary>
public sealed class CodexHomeTests
{
    [Fact]
    public async Task Codex_sign_in_check_and_run_use_the_same_CODEX_HOME()
    {
        using var box = new Sandbox("codex-home-parity");
        string[] names = ["CODEX_HOME", "FAKE_ENV_MARK", "FAKE_ENV_LOG"];
        var saved = names.ToDictionary(name => name, Environment.GetEnvironmentVariable);
        var home = Path.Combine(box.Root, "codex-home");
        try
        {
            Environment.SetEnvironmentVariable("CODEX_HOME", home);
            Environment.SetEnvironmentVariable("FAKE_ENV_MARK", "mark-codex-home");
            Environment.SetEnvironmentVariable("FAKE_ENV_LOG", Path.Combine(box.Root, "env.log"));
            var core = box.Core();
            var adapter = Assert.IsType<CodexAdapter>(core.Registry.Get("codex"));
            var detection = core.Registry.DetectionForRun("codex");
            Assert.Equal(AuthState.SignedIn, (await adapter.CheckAuthAsync(detection, default)).State);
            await OneClickSignIn.RunAsync(core.Runner, detection.Path!, OneClickSignIn.BackgroundArguments("codex")!, box.Project, _ => { }, _ => Task.FromResult(false),
                TimeSpan.FromSeconds(20), default, adapter.AgentEnvironment());
            await adapter.RunAsync(detection, new AgentInvocation { Prompt = "Hello", WorkingDirectory = box.Project, Timeout = TimeSpan.FromSeconds(20) }, default);

            var lines = File.ReadAllLines(Path.Combine(box.Root, "env.log")).Select(line => line.Split('|')).Where(fields => fields[^1] == "mark-codex-home").ToList();
            Assert.Equal(["login status", "login", "run"], lines.Select(fields => fields[0]));
            Assert.All(lines, fields => Assert.Equal(home, fields[^2]));
        }
        finally
        {
            foreach (var (name, value) in saved) Environment.SetEnvironmentVariable(name, value);
        }
    }
}
