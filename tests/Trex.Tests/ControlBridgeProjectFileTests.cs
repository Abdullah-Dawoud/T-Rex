using System.IO.Pipes;
using System.Text;
using System.Text.Json;
using Trex.Core.Connections;
using Trex.Core.Sessions;

namespace Trex.Tests;

/// <summary>
/// Work order item 36: the control bridge token was copied into opencode.json and .agents/mcp_config.json inside the project, so the
/// secret that protects the local control pipe became project content. The token now lives in a file under T-Rex's data folder.
/// The OpenCode entry has since moved out of the project as well: OpenCode is pointed at a file in T-Rex's own folder
/// (OPENCODE_CONFIG), so nothing of T-Rex's is written into a person's project at all.
/// </summary>
public sealed class ControlBridgeProjectFileTests
{
    [Fact]
    public async Task The_project_holds_nothing_of_t_rex_and_the_bridge_still_authenticates()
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

            var configFile = ControlBridgeConfig.OpenCodeConfig(project, spec, data);

            Assert.NotNull(configFile);
            // The person's project is untouched: no entry, no token, no file of T-Rex's at all.
            Assert.Empty(Directory.EnumerateFileSystemEntries(project));
            Assert.False(configFile!.StartsWith(Path.GetFullPath(project) + Path.DirectorySeparatorChar, StringComparison.Ordinal));

            var entry = JsonDocument.Parse(File.ReadAllText(configFile)).RootElement.GetProperty("mcp").GetProperty("trex_control");
            // The shape OpenCode 1 reads. OpenCode 2 normalises it into "mcp"."servers"."<name>" with "disabled": false.
            Assert.True(entry.GetProperty("enabled").GetBoolean());
            var environment = entry.GetProperty("environment");
            Assert.False(environment.TryGetProperty("TREX_CONTROL_TOKEN", out _));
            var tokenFile = environment.GetProperty("TREX_CONTROL_TOKEN_FILE").GetString()!;
            Assert.StartsWith(Path.GetFullPath(data), tokenFile, StringComparison.OrdinalIgnoreCase);
            Assert.Equal(spec.SecretEnvironment["TREX_CONTROL_PIPE"], environment.GetProperty("TREX_CONTROL_PIPE").GetString());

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
            Assert.Null(ControlBridgeConfig.OpenCodeConfig(project, spec, Path.Combine(project, ".trex")));
            Assert.Empty(Directory.EnumerateFileSystemEntries(project));
        }
        finally { Directory.Delete(project, true); }
    }

    [Fact]
    public void The_entry_earlier_versions_wrote_into_a_project_is_removed_and_every_other_byte_stays()
    {
        var project = Path.Combine(Path.GetTempPath(), "trex-control-leftover-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Path.Combine(project, ".agents"));
        try
        {
            // The person's own formatting: four spaces, their key order, their trailing newline.
            var before = "{\n    \"theme\": \"dark\",\n    \"mcp\": {\n        \"mine\": { \"type\": \"local\", \"command\": [\"x\"] },\n"
                + "        \"trex_control\": { \"type\": \"local\", \"command\": [\"dotnet\", \"T-Rex.dll\", \"--trex-control-relay\"], \"enabled\": true }\n"
                + "    },\n    \"autoupdate\": false\n}\n";
            var expected = "{\n    \"theme\": \"dark\",\n    \"mcp\": {\n        \"mine\": { \"type\": \"local\", \"command\": [\"x\"] }\n"
                + "    },\n    \"autoupdate\": false\n}\n";
            File.WriteAllText(Path.Combine(project, "opencode.json"), before);
            File.WriteAllText(Path.Combine(project, ".agents", "mcp_config.json"), """
            { "mcpServers": { "trex_control": { "command": "T-Rex.exe", "args": ["--trex-control-relay"] } } }
            """);

            var changed = ControlBridgeConfig.RemoveProjectEntries(project);

            Assert.Equal(2, changed.Count);
            // Exactly T-Rex's entry left the file, and one comma with it. Everything else is the person's own bytes.
            Assert.Equal(expected, File.ReadAllText(Path.Combine(project, "opencode.json")));
            // That file held nothing but T-Rex's entry, so it is deleted rather than left empty.
            Assert.False(File.Exists(Path.Combine(project, ".agents", "mcp_config.json")));
            // No temp file is left beside their file.
            Assert.Empty(Directory.EnumerateFiles(project, "*.trex-*", SearchOption.AllDirectories));
        }
        finally { Directory.Delete(project, true); }
    }

    [Fact]
    public void The_entry_is_removed_wherever_it_sits_in_the_object()
    {
        var project = Path.Combine(Path.GetTempPath(), "trex-control-first-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(project);
        try
        {
            File.WriteAllText(Path.Combine(project, "opencode.json"),
                "{\n  \"mcp\": {\n    \"trex_control\": { \"type\": \"local\", \"enabled\": true },\n    \"mine\": { \"type\": \"local\" }\n  }\n}\n");
            Assert.Single(ControlBridgeConfig.RemoveProjectEntries(project));
            Assert.Equal("{\n  \"mcp\": {\n    \"mine\": { \"type\": \"local\" }\n  }\n}\n", File.ReadAllText(Path.Combine(project, "opencode.json")));
        }
        finally { Directory.Delete(project, true); }
    }

    [Fact]
    public void A_file_that_held_only_the_entry_is_deleted_and_a_file_t_rex_cannot_read_is_left_alone()
    {
        var project = Path.Combine(Path.GetTempPath(), "trex-control-empty-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(project);
        try
        {
            File.WriteAllText(Path.Combine(project, "opencode.json"), """
            { "mcp": { "trex_control": { "type": "local", "command": ["dotnet", "T-Rex.dll", "--trex-control-relay"], "enabled": true } } }
            """);
            Assert.Single(ControlBridgeConfig.RemoveProjectEntries(project));
            Assert.False(File.Exists(Path.Combine(project, "opencode.json")));

            // A file with comments cannot be read safely, so it is never rewritten.
            File.WriteAllText(Path.Combine(project, "opencode.json"), "{ /* the person's comment */ \"mcp\": {} }");
            Assert.Empty(ControlBridgeConfig.RemoveProjectEntries(project));
            Assert.True(File.Exists(Path.Combine(project, "opencode.json")));
        }
        finally { Directory.Delete(project, true); }
    }

    [Fact]
    public void T_rex_own_wiring_is_told_apart_from_the_persons_files()
    {
        Assert.True(ArtifactDelivery.IsTrexWiring("opencode.json"));
        Assert.True(ArtifactDelivery.IsTrexWiring(".agents/mcp_config.json"));
        Assert.True(ArtifactDelivery.IsTrexWiring(".agents\\mcp_config.json"));
        Assert.False(ArtifactDelivery.IsTrexWiring("notes/opencode.json"));
        Assert.False(ArtifactDelivery.IsTrexWiring("src/app.py"));
        Assert.False(ArtifactDelivery.IsTrexWiring(".agents/notes.md"));
    }

    [Fact]
    public void The_agent_is_pointed_at_the_configuration_file_t_rex_wrote()
    {
        var spec = new Trex.Core.Agents.McpServerSpec("trex_control", "dotnet", ["T-Rex.dll", "--trex-control-relay"],
            new Dictionary<string, string>()) { ConfigFile = "/data/control/opencode-abc.json" };
        Assert.Equal("/data/control/opencode-abc.json", Trex.Core.Agents.OpenCodeAdapter.ConfigFrom([spec]));
        Assert.Null(Trex.Core.Agents.OpenCodeAdapter.ConfigFrom([]));
    }
}
