using Trex.Core.Agents;
using Trex.Core.Connections;
using Trex.Core.Orchestration;
using Trex.Core.Sessions;
using System.Text.Json;

namespace Trex.Tests;

public sealed class WorkspaceMcpScopeTests
{
    [Fact]
    public async Task Antigravity_workspace_repair_requires_consent_and_preserves_other_servers()
    {
        var root = Directory.CreateTempSubdirectory("trex-binding-");
        try
        {
            var path = Path.Combine(root.FullName, ".agents", "mcp_config.json");
            Assert.Equal(AntigravityWorkspaceBinding.Missing, WorkspaceMcpTransport.CheckAntigravityBinding(root.FullName));
            await WorkspaceMcpTransport.ConfigureAntigravityAsync(root.FullName, default);
            Assert.Equal(AntigravityWorkspaceBinding.Ready, WorkspaceMcpTransport.CheckAntigravityBinding(root.FullName));

            var configuration = System.Text.Json.Nodes.JsonNode.Parse(await File.ReadAllTextAsync(path))!;
            var servers = configuration["mcpServers"]!;
            servers["unrelated"] = System.Text.Json.Nodes.JsonNode.Parse("""{"command":"example","args":["keep"]}""");
            var relay = servers["trex_workspace"]!;
            var original = relay["command"]!.GetValue<string>();
            relay["command"] = Path.Combine(root.FullName, "previous", "T-Rex.exe");
            var stale = configuration.ToJsonString();
            await File.WriteAllTextAsync(path, stale);

            // A previous portable relay is only recognised for a packaged T-Rex executable. On Linux and macOS the test host runs under
            // the dotnet muxer, whose relay command carries an extra assembly argument, so there is no stale-relay case to repair.
            if (Path.GetFileNameWithoutExtension(Environment.ProcessPath ?? "").Equals("dotnet", StringComparison.OrdinalIgnoreCase)) return;
            Assert.Equal(AntigravityWorkspaceBinding.StaleRelay, WorkspaceMcpTransport.CheckAntigravityBinding(root.FullName));
            await Assert.ThrowsAsync<IOException>(() => WorkspaceMcpTransport.ConfigureAntigravityAsync(root.FullName, default));
            Assert.Equal(stale, await File.ReadAllTextAsync(path));
            await WorkspaceMcpTransport.ConfigureAntigravityAsync(root.FullName, default, repairStaleRelay: true);
            var repaired = System.Text.Json.Nodes.JsonNode.Parse(await File.ReadAllTextAsync(path))!["mcpServers"]!;
            Assert.Equal(original, repaired["trex_workspace"]!["command"]!.GetValue<string>());
            Assert.Equal("keep", repaired["unrelated"]!["args"]![0]!.GetValue<string>());
            Assert.Equal(AntigravityWorkspaceBinding.Ready, WorkspaceMcpTransport.CheckAntigravityBinding(root.FullName));
            var contents = await File.ReadAllTextAsync(path);
            await WorkspaceMcpTransport.ConfigureAntigravityAsync(root.FullName, default);
            Assert.Equal(contents, await File.ReadAllTextAsync(path));
        }
        finally { root.Delete(recursive: true); }
    }

    [Theory]
    [InlineData("../outside.txt")]
    [InlineData("folder/../../outside.txt")]
    [InlineData(".agents/mcp_config.json")]
    [InlineData("folder\\.git\\config")]
    [InlineData("report.txt:stream")]
    [InlineData("folder//report.txt")]
    public void Workspace_mcp_denies_paths_outside_visible_scope(string relative)
    {
        Assert.Throws<UnauthorizedAccessException>(() =>
            RequestEngine.ResolveWorkspaceMcpPath(Path.GetTempPath(), relative));
    }

    [Fact]
    public void Workspace_mcp_resolves_a_new_regular_output_without_creating_it()
    {
        var root = Directory.CreateTempSubdirectory("trex-mcp-scope-");
        try
        {
            var expected = Path.Combine(root.FullName, "report.txt");
            Assert.Equal(expected, RequestEngine.ResolveWorkspaceMcpPath(root.FullName, "report.txt"));
            Assert.False(File.Exists(expected));
        }
        finally { root.Delete(); }
    }

    [Fact]
    public void Workspace_mcp_is_an_extra_for_antigravity_and_never_a_permission_bypass()
    {
        var arguments = AntigravityAdapter.BuildArguments(new()
        {
            Prompt = "", WorkingDirectory = Path.GetTempPath(), WorkspaceMcpOnly = true,
            AllowWrites = false, AllowCommands = false, AllowNetwork = false,
        }, "output.log");

        // agy keeps its own agent and tools: no restricting custom agent and no forced terminal sandbox.
        Assert.DoesNotContain("--agent", arguments);
        Assert.DoesNotContain("--sandbox", arguments);
        Assert.DoesNotContain("--dangerously-skip-permissions", arguments);
        Assert.Contains("write_file(*)", arguments[arguments.IndexOf("--settings") + 1]);
    }

    [Fact]
    public async Task Patch_rejects_stale_and_ambiguous_edits_without_changing_the_file()
    {
        var root = Directory.CreateTempSubdirectory("trex-mcp-patch-");
        var path = Path.Combine(root.FullName, "résumé notes.txt");
        try
        {
            var first = await WorkspaceMcpFiles.CreateAsync(path, "alpha\nalpha", () => { }, default);
            using var ambiguous = JsonDocument.Parse("""[{"old_text":"alpha","new_text":"beta"}]""");
            await Assert.ThrowsAsync<IOException>(() => WorkspaceMcpFiles.PatchAsync(path, first, ambiguous.RootElement, () => { }, default));
            using var exact = JsonDocument.Parse("""[{"old_text":"alpha\nalpha","new_text":"beta"}]""");
            var second = await WorkspaceMcpFiles.PatchAsync(path, first, exact.RootElement, () => { }, default);
            Assert.NotEqual(first, second);
            await Assert.ThrowsAsync<IOException>(() => WorkspaceMcpFiles.PatchAsync(path, first, exact.RootElement, () => { }, default));
            Assert.Equal("beta", await File.ReadAllTextAsync(path));
            Assert.Single(root.EnumerateFiles());
        }
        finally
        {
            File.Delete(path);
            root.Delete();
        }
    }

    [Fact]
    public async Task Cancelled_creation_leaves_no_destination()
    {
        var root = Directory.CreateTempSubdirectory("trex-mcp-cancel-");
        try
        {
            using var cancellation = new CancellationTokenSource();
            var path = Path.Combine(root.FullName, "new.txt");
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
                WorkspaceMcpFiles.CreateAsync(path, "value", cancellation.Cancel, cancellation.Token));
            Assert.Empty(root.EnumerateFiles());
        }
        finally { root.Delete(); }
    }

    [Fact]
    public void Output_evidence_uses_the_latest_host_receipt_for_the_same_task()
    {
        var path = Path.Combine(Path.GetTempPath(), "source.txt");
        var completed = new RuntimeEvent
        {
            Kind = RuntimeEventKind.FileChanged, NativeType = "workspace_mcp_removed", State = "Completed",
            Source = RuntimeEventSource.Trex, TaskId = "current", Path = path,
        };
        var evidence = RequestEngine.WorkspaceMcpOutputEvidence([completed,
            completed with { NativeType = "workspace_mcp_written", Source = RuntimeEventSource.Provider },
            completed with { NativeType = "workspace_mcp_written", TaskId = "other" }], "current");
        Assert.False(evidence[path]);

        var restored = RequestEngine.WorkspaceMcpOutputEvidence([completed,
            completed with { NativeType = "workspace_mcp_written" }], "current");
        Assert.True(restored[path]);
    }

    [Fact]
    public async Task Streaming_copy_and_chunks_handle_binary_files_above_the_old_limit()
    {
        var root = Directory.CreateTempSubdirectory("trex-mcp-stream-");
        var source = Path.Combine(root.FullName, "payload [检查].bin");
        var destination = Path.Combine(root.FullName, "copy.bin");
        const long length = 34L * 1024 * 1024;
        try
        {
            await using (var file = File.Create(source))
            {
                file.SetLength(length);
                file.Position = length - 2;
                await file.WriteAsync(new byte[] { 129, 251 });
            }
            var chunk = JsonSerializer.SerializeToElement(await WorkspaceMcpFiles.ReadChunkAsync(source, length - 2, 4, null, default));
            Assert.Equal("gfs=", chunk.GetProperty("data").GetString());
            Assert.True(chunk.GetProperty("endOfFile").GetBoolean());
            await Assert.ThrowsAsync<IOException>(() => WorkspaceMcpFiles.ReadChunkAsync(source, 0, 2, "stale", default));
            var hash = await WorkspaceMcpFiles.HashAsync(source, default, length);
            using (var stop = new CancellationTokenSource())
            {
                await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
                    WorkspaceMcpFiles.CopyAsync(source, destination, hash, () => { }, stop.Token, length, _ => stop.Cancel()));
                Assert.False(File.Exists(destination));
                Assert.Single(root.EnumerateFiles());
            }
            Assert.Equal(hash, await WorkspaceMcpFiles.CopyAsync(source, destination, hash, () => { }, default, length));
            Assert.Equal(hash, await WorkspaceMcpFiles.HashAsync(destination, default, length));
        }
        finally
        {
            File.Delete(source);
            File.Delete(destination);
            root.Delete();
        }
    }

    [Fact]
    public void Scripts_use_a_typed_runtime_and_literal_arguments()
    {
        var script = Path.Combine(Path.GetTempPath(), "run [检查].ps1");
        const string literal = "literal with spaces & []";
        var args = WorkspaceMcpScripts.Arguments("powershell", script, [literal]);
        Assert.Equal(new[] { "-NoLogo", "-NoProfile", "-NonInteractive", "-File", script, literal }, args);
        Assert.Throws<ArgumentException>(() => WorkspaceMcpScripts.Arguments("node", script, [literal]));
    }

    [Fact]
    public void Codex_model_rejection_requires_a_provider_code()
    {
        Assert.True(CodexAdapter.IsRejectedModel("model_not_found", null));
        Assert.True(CodexAdapter.IsRejectedModel(null, """HTTP 400 body: {\"code\":\"model_not_found\"}"""));
        Assert.False(CodexAdapter.IsRejectedModel(null, "A tool mentioned model_not_found."));
    }
}
