using Trex.Core.Runtime;

namespace Trex.Tests;

/// <summary>
/// Work order item 38: command logging masked a secret flag only in the "--token=VALUE" form, so "--token VALUE" with a value that does not
/// look like a token was written to process_start and returned in CommandLine. The declared SecretEnvironmentNames were not used.
/// All values are placeholders that read like ordinary words.
/// </summary>
public sealed class CommandLogMaskingTests
{
    private const string Plain = "correct horse battery staple";

    [Theory]
    [InlineData("--password")]
    [InlineData("--token")]
    [InlineData("--api-key")]
    [InlineData("-secret")]
    [InlineData("--client-secret")]
    public void Both_forms_of_a_secret_flag_keep_the_flag_name_and_mask_the_value(string flag)
    {
        var text = ProcessRunner.DescribeCommand("/usr/bin/tool", [flag, Plain, flag + "=" + Plain, "--model", "small"]);
        Assert.DoesNotContain("horse", text, StringComparison.Ordinal);
        Assert.Contains($"{flag} <redacted>", text, StringComparison.Ordinal);
        Assert.Contains($"{flag}=<redacted>", text, StringComparison.Ordinal);
        Assert.Contains("--model small", text, StringComparison.Ordinal);
    }

    [Fact]
    public void An_ordinary_flag_keeps_its_value()
    {
        Assert.Equal("tool --name everyday", ProcessRunner.DescribeCommand("/usr/bin/tool", ["--name", "everyday"]));
    }

    [Fact]
    public async Task A_real_run_logs_the_flag_and_a_mask_never_the_value_and_honours_secret_environment_names()
    {
        using var sandbox = new Sandbox();
        var logs = Path.Combine(sandbox.Root, "process-log");
        var log = new TrexLog(logs);
        var runner = new ProcessRunner(sandbox.Platform, log);
        var dotnet = Environment.ProcessPath!;
        const string fromEnvironment = "plain-words-from-the-environment";
        var result = await runner.RunAsync(new ProcessRequest
        {
            FileName = dotnet, WorkingDirectory = sandbox.Root, Label = "secret-flag-test",
            Arguments = ["--token", "ordinary looking text", "--password=ordinaryword", "--note", fromEnvironment],
            Environment = new Dictionary<string, string?> { ["MY_SERVICE_KEY"] = fromEnvironment },
            SecretEnvironmentNames = ["MY_SERVICE_KEY"],
            Timeout = TimeSpan.FromSeconds(30),
        });

        var raw = string.Join("\n", Directory.EnumerateFiles(logs).Select(File.ReadAllText));
        Assert.DoesNotContain("ordinary", raw, StringComparison.Ordinal);
        Assert.DoesNotContain(fromEnvironment, raw, StringComparison.Ordinal);
        var events = raw.Split('\n', StringSplitOptions.RemoveEmptyEntries).Select(line => System.Text.Json.JsonDocument.Parse(line).RootElement).ToList();
        var logged = events.Single(line => line.GetProperty("event").GetString() == "process_start").GetProperty("data").GetProperty("command").GetString()!;
        foreach (var text in new[] { logged, result.CommandLine })
        {
            Assert.Contains("--token <redacted>", text, StringComparison.Ordinal);
            // The log writer redacts again and may show its own mask; either way the flag name stays and the value is gone.
            Assert.True(text.Contains("--password=<redacted>", StringComparison.Ordinal) || text.Contains("--password=[REDACTED]", StringComparison.Ordinal), text);
            Assert.DoesNotContain("ordinary", text, StringComparison.Ordinal);
            Assert.DoesNotContain(fromEnvironment, text, StringComparison.Ordinal);
        }
    }
}
