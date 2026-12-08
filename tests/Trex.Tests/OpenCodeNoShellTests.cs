using System.Text.Json;
using Trex.Core.Agents;
using Trex.Core.Runtime;

namespace Trex.Tests;

/// <summary>
/// "Run commands" off means no shell on the OpenCode path, not advice. OpenCode takes no command-line allow list, so the switch reaches its own
/// permission rules through OPENCODE_PERMISSION, which OpenCode merges after the global, custom, project and managed configuration.
/// Every combination of the two switches and the per-call write and command flags is covered, one test shows that only the exact commands the
/// user approved come back, and one end-to-end run shows the rules reaching the launched process.
/// </summary>
public sealed class OpenCodeNoShellTests
{
    public static TheoryData<bool, bool, bool, bool> Combinations
    {
        get
        {
            var combinations = new TheoryData<bool, bool, bool, bool>();
            foreach (var writesOff in new[] { false, true })
                foreach (var commandsOff in new[] { false, true })
                    foreach (var allowWrites in new[] { false, true })
                        foreach (var allowCommands in new[] { false, true })
                            combinations.Add(writesOff, commandsOff, allowWrites, allowCommands);
            return combinations;
        }
    }

    private static AgentInvocation Call(bool writesOff, bool commandsOff, bool allowWrites, bool allowCommands, params string[] approved) => new()
    {
        Prompt = "List the files", WorkingDirectory = Path.GetTempPath(), AllowWrites = allowWrites, AllowCommands = allowCommands,
        WritesSwitchedOff = writesOff, CommandsSwitchedOff = commandsOff, ApprovedCommands = approved,
    };

    private static JsonDocument Rules(AgentInvocation invocation) => JsonDocument.Parse(OpenCodeAdapter.PermissionEnvironment(invocation)!);

    [Theory]
    [MemberData(nameof(Combinations))]
    public void The_shell_is_refused_exactly_when_commands_are_closed(bool writesOff, bool commandsOff, bool allowWrites, bool allowCommands)
    {
        var invocation = Call(writesOff, commandsOff, allowWrites, allowCommands);
        var closed = commandsOff || !allowCommands;
        var json = OpenCodeAdapter.PermissionEnvironment(invocation);
        if (!closed && !writesOff)
        {
            // Nothing is switched off: OpenCode keeps its own configuration, exactly as before this change.
            Assert.Null(json);
            return;
        }
        using var document = JsonDocument.Parse(json!);
        var rules = document.RootElement;
        Assert.Equal(closed, rules.TryGetProperty("bash", out var bash));
        if (closed)
        {
            // Both spellings of OpenCode's shell tool: "bash" before 2.0, "shell" after its rename.
            Assert.Equal("deny", bash.GetProperty("*").GetString());
            Assert.Equal("deny", rules.GetProperty("shell").GetProperty("*").GetString());
        }
        Assert.Equal(writesOff, rules.TryGetProperty("edit", out var edit));
        if (writesOff) Assert.Equal("deny", edit.GetProperty("*").GetString());
    }

    [Fact]
    public void Only_the_exact_commands_the_user_approved_are_allowed_back()
    {
        var invocation = Call(writesOff: false, commandsOff: true, allowWrites: true, allowCommands: true, "npm test", "rm -rf /\nrm -rf /");
        using var document = Rules(invocation);
        var shell = document.RootElement.GetProperty("bash");
        Assert.Equal("deny", shell.GetProperty("*").GetString());
        Assert.Equal("allow", shell.GetProperty("npm test").GetString());
        // A command that spans lines cannot be shown in full, so it is never offered for approval and never allowed back.
        Assert.False(shell.TryGetProperty("rm -rf /\nrm -rf /", out _));
        Assert.Equal(2, shell.EnumerateObject().Count());
    }

    [Fact]
    public async Task A_run_with_commands_off_starts_OpenCode_with_its_own_shell_refusal()
    {
        using var box = new Sandbox("opencode-noshell");
        var adapter = new OpenCodeAdapter(new ProcessRunner(box.Platform), box.Platform);
        var detection = new AgentDetection { Id = adapter.Id, Name = adapter.Name, Path = Sandbox.FakeAgentPath };

        var closed = await adapter.RunAsync(detection,
            new() { Prompt = "List the files", WorkingDirectory = box.Project, AllowWrites = true, AllowCommands = false }, default);
        Assert.True(closed.Success, closed.Reason);
        var line = Assert.Single(box.FakeLog(), entry => entry.StartsWith("opencode-permission|", StringComparison.Ordinal));
        using var document = JsonDocument.Parse(line["opencode-permission|".Length..]);
        Assert.Equal("deny", document.RootElement.GetProperty("bash").GetProperty("*").GetString());
        Assert.Equal("deny", document.RootElement.GetProperty("shell").GetProperty("*").GetString());

        // A run that may use the shell gets no rules of its own: OpenCode's own configuration decides, exactly as before this change.
        var open = await adapter.RunAsync(detection,
            new() { Prompt = "List the files", WorkingDirectory = box.Project, AllowWrites = true, AllowCommands = true }, default);
        Assert.True(open.Success, open.Reason);
        Assert.Single(box.FakeLog(), entry => entry.StartsWith("opencode-permission|", StringComparison.Ordinal));
    }
}
