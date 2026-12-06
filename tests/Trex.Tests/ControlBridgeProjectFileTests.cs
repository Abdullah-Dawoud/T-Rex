using System.IO.Pipes;
using System.Text;
using System.Text.Json;
using Trex.Core.Connections;

namespace Trex.Tests;

/// <summary>
/// Work order item 36: the control bridge token was copied into opencode.json and .agents/mcp_config.json inside the project, so the
/// secret that protects the local control pipe became project content. The token now lives in a file under T-Rex's data folder and
/// the project entry names that file; the relay reads it from there.
/// </summary>
public sealed class ControlBridgeProjectFileTests
{
    [Fact]
    public async Task After_enabling_the_control_integration_the_project_tree_holds_no_token_and_the_bridge_still_authenticates()
    {
        var root = Path.Combine(Path.GetTempPath(), "trex-control-token-" + Guid.NewGuid().ToString("N"));
        var project = Path.Combine(root, "project");
        var data = Path.Combine(root, "data", "control");
        Directory.CreateDirectory(project);
        try
        {
            await using var bridge = new TrexControlBridge([
                new ControlTool("tools_list", "List tools.", new { }, [], (_, _) => Task.FromResult<object?>(new { ok = true })),
            ]);
            var spec = bridge.Spec;
            var token = spec.SecretEnvironment["TREX_CONTROL_TOKEN"];

            Assert.True(ControlBridgeConfig.EnsureOpenCode(project, spec, data));
            Assert.True(ControlBridgeConfig.EnsureAntigravity(project, spec, data));
            foreach (var file in Directory.EnumerateFiles(project, "*", SearchOption.AllDirectories))
                Assert.DoesNotContain(token, File.ReadAllText(file), StringComparison.Ordinal);

            var opencode = JsonDocument.Parse(File.ReadAllText(Path.Combine(project, "opencode.json"))).RootElement.GetProperty("mcp").GetProperty("trex_control").GetProperty("environment");
            var antigravity = JsonDocument.Parse(File.ReadAllText(Path.Combine(project, ".agents", "mcp_config.json"))).RootElement.GetProperty("mcpServers").GetProperty("trex_control").GetProperty("env");
            Assert.False(opencode.TryGetProperty("TREX_CONTROL_TOKEN", out _));
            Assert.False(antigravity.TryGetProperty("TREX_CONTROL_TOKEN", out _));
            var tokenFile = opencode.GetProperty("TREX_CONTROL_TOKEN_FILE").GetString()!;
            Assert.StartsWith(Path.GetFullPath(data), tokenFile, StringComparison.OrdinalIgnoreCase);
            Assert.Equal(spec.SecretEnvironment["TREX_CONTROL_PIPE"], opencode.GetProperty("TREX_CONTROL_PIPE").GetString());

            // The relay's token, read from the named file, is accepted by the bridge.
            var relayToken = TrexControlBridge.TokenFromFile(tokenFile);
            Assert.Equal(token, relayToken);
            using var client = new NamedPipeClientStream(".", spec.SecretEnvironment["TREX_CONTROL_PIPE"], PipeDirection.InOut, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
            await client.ConnectAsync(5000);
            using var reader = new StreamReader(client, Encoding.UTF8, leaveOpen: true);
            using var writer = new StreamWriter(client, new UTF8Encoding(false), leaveOpen: true) { NewLine = "\n" };
            await writer.WriteLineAsync(relayToken); await writer.FlushAsync();
            await writer.WriteLineAsync(JsonSerializer.Serialize(new { jsonrpc = "2.0", id = 1, method = "tools/list" })); await writer.FlushAsync();
            var line = await reader.ReadLineAsync().WaitAsync(TimeSpan.FromSeconds(10));
            Assert.Equal("tools_list", JsonDocument.Parse(line!).RootElement.GetProperty("result").GetProperty("tools")[0].GetProperty("name").GetString());
        }
        finally { Directory.Delete(root, true); }
    }

    [Fact]
    public void A_token_folder_inside_the_project_is_refused()
    {
        var project = Path.Combine(Path.GetTempPath(), "trex-control-inside-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(project);
        try
        {
            var spec = new Trex.Core.Agents.McpServerSpec("trex_control", "C:/T-Rex/T-Rex.exe", ["--trex-control-relay"],
                new Dictionary<string, string> { ["TREX_CONTROL_PIPE"] = "tc-" + Guid.NewGuid().ToString("N"), ["TREX_CONTROL_TOKEN"] = new string('A', 64) });
            Assert.False(ControlBridgeConfig.EnsureOpenCode(project, spec, Path.Combine(project, ".trex")));
            Assert.False(File.Exists(Path.Combine(project, "opencode.json")));
            Assert.Empty(Directory.EnumerateFileSystemEntries(project));
        }
        finally { Directory.Delete(project, true); }
    }
}
