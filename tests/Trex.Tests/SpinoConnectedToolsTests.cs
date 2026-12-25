using System.Text.Json;
using Trex.Core.Agents;
using Trex.Core.Connections;
using Trex.Core.Memory;
using Trex.Core.Settings;
using Trex.Core.Spino;

namespace Trex.Tests;

/// <summary>The services connected to T-Rex, used by Spino: a real server in a process of its own, and what waits for the person's yes.</summary>
public sealed class SpinoConnectedToolsTests
{
    private const string Server = """
        import json, sys
        tools = [{"name": "make_picture", "description": "Makes a picture.", "inputSchema": {"type": "object", "properties": {"prompt": {"type": "string"}, "size": {"enum": ["s", "l"]}}, "required": ["prompt"]}},
                 {"name": "send_note", "description": "Sends a note.", "inputSchema": {"type": "object", "properties": {"to": {"type": "string"}}}},
                 {"name": "execute_sql", "description": "Runs SQL.", "inputSchema": {"type": "object", "properties": {"sql": {"type": "string"}}}},
                 {"name": "fail", "description": "Fails.", "inputSchema": {"type": "object"}},
                 {"name": "quit", "description": "Ends the server.", "inputSchema": {"type": "object"}}]
        for line in sys.stdin:
            asked = json.loads(line)
            if "id" not in asked: continue
            if asked["method"] == "initialize": result = {"protocolVersion": "2025-06-18", "capabilities": {"tools": {}}, "serverInfo": {"name": "t", "version": "1"}}
            elif asked["method"] == "tools/list": result = {"tools": tools}
            else:
                name, given = asked["params"]["name"], asked["params"]["arguments"]
                if name == "quit": sys.exit()
                if name == "fail": result = {"isError": True, "content": [{"type": "text", "text": "no credits left"}]}
                else: result = {"content": [{"type": "text", "text": name + " " + json.dumps(given)}] + ([{"type": "image", "mimeType": "image/png", "data": "QUJD"}] if name == "make_picture" else [])}
            print(json.dumps({"jsonrpc": "2.0", "id": asked["id"], "result": result}), flush=True)
        """;

    private sealed class Inner : ISpinoTools
    {
        public Task<JsonElement> CallAsync(string tool, object arguments, CancellationToken cancellationToken) => Task.FromResult(JsonSerializer.SerializeToElement(new { ok = true, tool }));
        public Task<IReadOnlyList<McpToolDescription>> ListToolsAsync(CancellationToken cancellationToken) => Task.FromResult<IReadOnlyList<McpToolDescription>>([new("open_app", "", "{}")]);
        public ValueTask DisposeAsync() => default;
    }

    [Fact]
    public async Task A_connected_service_is_used_and_what_sends_or_deletes_waits_for_a_yes()
    {
        using var box = new Sandbox("spino-connected");
        var script = Path.Combine(box.Platform.Paths.DataRoot, "server.py");
        Directory.CreateDirectory(box.Platform.Paths.DataRoot);
        File.WriteAllText(script, Server);
        var runner = new Trex.Core.Runtime.ProcessRunner(box.Platform);
        if (SpinoLocator.FindPython() is not { } python) return;
        var spec = new McpServerSpec("pictures", python, ["-u", script], new Dictionary<string, string>());
        var permissions = new PermissionSettings { ExternalCommunication = true, DestructiveActions = true };
        var opened = 0;
        await using var tools = new SpinoConnectedTools(new Inner(), () => [spec], () => permissions, (server, token) =>
        {
            opened++;
            return McpSession.OpenAsync(box.Platform, runner, server, token);
        }) { IdleLimit = TimeSpan.FromSeconds(1) };
        Task<JsonElement> Call(string tool, object arguments, string server = "pictures") => tools.CallAsync("connected_call", new { server, tool, arguments }, default);
        static bool Asks(JsonElement answer) => answer.TryGetProperty("needs_yes", out _);

        Assert.All(await tools.ListToolsAsync(default), tool => Assert.Contains(tool.Name, SpinoModel.Offered));
        Assert.Equal("open_app", (await tools.CallAsync("open_app", new { }, default)).GetProperty("tool").GetString());
        Assert.Equal("pictures", (await tools.CallAsync("connected_tools", new { }, default)).GetProperty("servers")[0].GetString());
        Assert.Contains("isn't connected", (await Call("x", new { }, "other")).GetProperty("error").GetString());

        // Nothing starts before the person has agreed to this service, however often the model tries.
        Assert.True(Asks(await Call("make_picture", new { prompt = "a cat" })));
        Assert.True(Asks(await tools.CallAsync("connected_tools", new { server = "pictures" }, default)));
        Assert.Equal(0, opened);
        tools.PersonSpoke();
        var listed = await tools.CallAsync("connected_tools", new { server = "Pictures" }, default);
        Assert.Equal("prompt*:string, size:s|l", listed.GetProperty("tools")[0].GetProperty("arguments").GetString());

        // Then it works without another question, and its picture comes along.
        var made = await Call("make_picture", new { prompt = "a cat" });
        Assert.Contains("a cat", made.GetProperty("result").GetString());
        Assert.Equal(("QUJD", "image/png"), SpinoPicture.Of(made));
        Assert.False(SpinoPicture.Without(made).TryGetProperty("picture", out _));
        Assert.Equal("no credits left", (await Call("fail", new { })).GetProperty("error").GetString());
        Assert.Equal(1, opened);

        // Sending waits, for exactly this and once.
        Assert.Contains("mona", (await Call("send_note", new { to = "mona" })).GetProperty("action").GetString());
        tools.PersonSpoke();
        Assert.True(Asks(await Call("send_note", new { to = "everyone" })));
        Assert.True(Asks(await Call("send_note", new { to = "mona" })));
        tools.PersonSpoke();
        Assert.True((await Call("send_note", new { to = "mona" })).GetProperty("ok").GetBoolean());
        Assert.True(Asks(await Call("send_note", new { to = "mona" })));
        // A tool that runs what it is given is judged by that.
        Assert.True((await Call("execute_sql", new { sql = "select 1" })).GetProperty("ok").GetBoolean());
        Assert.True(Asks(await Call("execute_sql", new { sql = "DROP TABLE people" })));

        // A server that ended starts again with the next call, and one that is idle is closed.
        Assert.Contains("didn't answer", (await Call("quit", new { })).GetProperty("error").GetString());
        Assert.True((await Call("make_picture", new { prompt = "b" })).GetProperty("ok").GetBoolean());
        Assert.Equal(2, opened);
        await Task.Delay(1600);
        Assert.True((await Call("make_picture", new { prompt = "c" })).GetProperty("ok").GetBoolean());
        Assert.Equal(3, opened);

        // T-Rex's own switches hold here too.
        permissions.ExternalCommunication = false;
        Assert.Contains("turned off", (await Call("send_note", new { to = "mona" })).GetProperty("error").GetString());
        permissions.McpTools = false;
        Assert.Contains("turned off", (await Call("make_picture", new { prompt = "d" })).GetProperty("error").GetString());
    }

    [Fact]
    public async Task A_picture_reaches_the_agent_as_a_picture()
    {
        var output = new StringWriter();
        await MemoryMcpServer.RunAsync(new StringReader("{\"jsonrpc\":\"2.0\",\"id\":1,\"method\":\"tools/call\",\"params\":{\"name\":\"window_picture\"}}\n"), output, "spino", [],
            (_, _, _) => Task.FromResult<object?>(JsonSerializer.SerializeToElement(new { ok = true, window = "Revit", picture = new { mime = "image/jpeg", data = "QUJD" } })), null, default);
        var content = JsonDocument.Parse(output.ToString()).RootElement.GetProperty("result").GetProperty("content");
        Assert.Equal("""{"ok":true,"window":"Revit"}""", content[0].GetProperty("text").GetString());
        Assert.Equal(("image", "QUJD", "image/jpeg"), (content[1].GetProperty("type").GetString(), content[1].GetProperty("data").GetString(), content[1].GetProperty("mimeType").GetString()));
    }
}
