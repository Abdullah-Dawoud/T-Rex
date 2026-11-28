using System.Diagnostics;
using System.Text.Json;
using Trex.Core.Memory;

namespace Trex.Tests;

public sealed class MemoryProcessTests
{
    private static Process Start(Sandbox box, params string[] args)
    {
        var root = new DirectoryInfo(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, "Trex.slnx"))) root = root.Parent;
        var configuration = AppContext.BaseDirectory.Contains("Release") ? "Release" : "Debug";
        var path = Path.Combine(root!.FullName, "src", "Trex.Cli", "bin", configuration, "net10.0", OperatingSystem.IsWindows() ? "trex.exe" : "trex");
        var sibling = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "Trex.Cli", configuration, "net10.0", OperatingSystem.IsWindows() ? "trex.exe" : "trex"));
        if (File.Exists(sibling)) path = sibling;
        var psi = new ProcessStartInfo(path) { RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false, CreateNoWindow = true };
        psi.Environment["TREX_HOME"] = box.Home;
        foreach (var arg in args) psi.ArgumentList.Add(arg);
        return Process.Start(psi)!;
    }

    [Fact]
    public async Task Stdio_mcp_replies_while_stdin_remains_open_and_uses_standard_field_names()
    {
        using var box = new Sandbox();
        using var process = Start(box, "memory", "mcp", "--project", box.Project);
        try
        {
            await process.StandardInput.WriteLineAsync("{\"jsonrpc\":\"2.0\",\"id\":1,\"method\":\"initialize\",\"params\":{\"protocolVersion\":\"2025-03-26\"}}");
            await process.StandardInput.FlushAsync();
            var line = await process.StandardOutput.ReadLineAsync().WaitAsync(TimeSpan.FromSeconds(8));
            using var hello = JsonDocument.Parse(line!);
            Assert.Equal("2025-03-26", hello.RootElement.GetProperty("result").GetProperty("protocolVersion").GetString());
            await process.StandardInput.WriteLineAsync("{\"jsonrpc\":\"2.0\",\"method\":\"notifications/initialized\"}");
            await process.StandardInput.WriteLineAsync("{\"jsonrpc\":\"2.0\",\"id\":2,\"method\":\"tools/list\"}");
            await process.StandardInput.FlushAsync();
            using var list = JsonDocument.Parse((await process.StandardOutput.ReadLineAsync().WaitAsync(TimeSpan.FromSeconds(8)))!);
            var tools = list.RootElement.GetProperty("result").GetProperty("tools").EnumerateArray().ToList();
            Assert.Contains(tools, t => t.GetProperty("name").GetString() == "memory.search");
            Assert.All(tools, t => Assert.True(t.TryGetProperty("inputSchema", out _)));
            Assert.DoesNotContain(tools, t => t.GetProperty("name").GetString() == "memory.record");
            await process.StandardInput.WriteLineAsync("{\"jsonrpc\":\"2.0\",\"id\":3,\"method\":\"tools/call\",\"params\":{\"name\":\"memory.search\",\"arguments\":{\"query\":\"payment\"}}}");
            await process.StandardInput.FlushAsync();
            using var result = JsonDocument.Parse((await process.StandardOutput.ReadLineAsync().WaitAsync(TimeSpan.FromSeconds(8)))!);
            Assert.False(result.RootElement.GetProperty("result").GetProperty("isError").GetBoolean());
        }
        finally { process.StandardInput.Close(); if (!process.WaitForExit(1000)) process.Kill(entireProcessTree: true); }
    }

    [Fact]
    public async Task Cli_relocation_keeps_existing_identity_without_registering_destination_first()
    {
        using var box = new Sandbox();
        var store = new MemoryStore(Path.Combine(box.Home, "memory", "memory.db"));
        var project = store.Project(box.Project);
        var moved = Path.Combine(box.Root, "moved"); Directory.CreateDirectory(moved);
        using var process = Start(box, "memory", "relocate", "--project", moved, "--id", project.Id);
        await process.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(8));
        Assert.True(process.ExitCode == 0, await process.StandardError.ReadToEndAsync());
        Assert.Equal(project.Id, store.Project(moved).Id);
    }
}
