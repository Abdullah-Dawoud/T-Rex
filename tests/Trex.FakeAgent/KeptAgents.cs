using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

/// <summary>
/// Agents Spino keeps running, as they behave over their real protocols: Claude Code reading requests line by line ("kept-claude"),
/// Codex's app server ("app-server") and OpenCode 2's server ("serve"). What the request says decides what happens: "wait" goes on until it is interrupted, "busy" is a model
/// that is retried once and then answers, "refused" fails, anything else is answered with the number of the request in this process.
/// </summary>
internal static class KeptAgents
{
    public static int Claude(StreamWriter output)
    {
        var input = new StreamReader(Console.OpenStandardInput(), new UTF8Encoding(false));
        var asked = 0;
        void Line(object message) => output.WriteLine(JsonSerializer.Serialize(message));
        object Result(string text, bool error) => new { type = "result", subtype = error ? "error" : "success", is_error = error, result = text, num_turns = 1, usage = new { input_tokens = 10, output_tokens = 2 } };
        while (input.ReadLine() is { } line)
        {
            using var message = JsonDocument.Parse(line);
            var root = message.RootElement;
            if (root.GetProperty("type").GetString() == "control_request") { Line(Result("", false)); continue; }
            asked++;
            var said = root.GetProperty("message").GetProperty("content").GetString() ?? "";
            Line(new { type = "system", subtype = "init", mcp_servers = new[] { new { name = "spino", status = "connected" } } });
            if (said.Contains("wait", StringComparison.Ordinal)) continue;
            if (said.Contains("refused", StringComparison.Ordinal)) { Line(Result("limit reached", true)); continue; }
            var answer = $"answer {asked} to {said.Length}";
            foreach (var part in new[] { answer[..4], answer[4..] })
                Line(new { type = "stream_event", @event = new { type = "content_block_delta", delta = new { type = "text_delta", text = part } } });
            Line(Result(answer, false));
        }
        return 0;
    }

    /// <summary>Codex as it can be at its worst: the end of a stopped request comes late, and names the request it is about.</summary>
    public static int Codex(StreamWriter output)
    {
        var input = new StreamReader(Console.OpenStandardInput(), new UTF8Encoding(false));
        var asked = 0;
        void Line(object message) => output.WriteLine(JsonSerializer.Serialize(message));
        void Tell(string method, object parameters) => Line(new { jsonrpc = "2.0", method, @params = parameters });
        while (input.ReadLine() is { } line)
        {
            using var message = JsonDocument.Parse(line);
            var root = message.RootElement;
            if (!root.TryGetProperty("id", out var id)) continue;
            void Answer(object result) => Line(new { jsonrpc = "2.0", id = id.GetInt64(), result });
            switch (root.GetProperty("method").GetString())
            {
                case "thread/start":
                    Tell("mcpServer/startupStatus/updated", new { name = "spino", status = "ready" });
                    Answer(new { thread = new { id = "t1" } });
                    break;
                case "turn/start":
                    var turn = "turn" + ++asked;
                    var said = root.GetProperty("params").GetProperty("input")[0].GetProperty("text").GetString() ?? "";
                    if (said.Contains("wait", StringComparison.Ordinal)) Thread.Sleep(500);
                    Answer(new { turn = new { id = turn } });
                    if (said.Contains("wait", StringComparison.Ordinal)) break;
                    var answer = $"answer {asked} to {said.Length}";
                    foreach (var part in new[] { answer[..4], answer[4..] }) Tell("item/agentMessage/delta", new { threadId = "t1", turnId = turn, delta = part });
                    Tell("item/completed", new { threadId = "t1", turnId = turn, item = new { type = "agentMessage", text = answer } });
                    Tell("turn/completed", new { threadId = "t1", turn = new { id = turn } });
                    break;
                case "turn/interrupt":
                    Answer(new { });
                    Thread.Sleep(300);
                    Tell("turn/completed", new { threadId = "t1", turn = new { id = root.GetProperty("params").GetProperty("turnId").GetString() } });
                    break;
                default: Answer(new { }); break;
            }
        }
        return 0;
    }

    public static int OpenCode(string port)
    {
        var password = Environment.GetEnvironmentVariable("OPENCODE_SERVER_PASSWORD") ?? "";
        var expected = "Basic " + Convert.ToBase64String(Encoding.UTF8.GetBytes("opencode:" + password));
        using var listener = new HttpListener();
        listener.Prefixes.Add($"http://127.0.0.1:{port}/");
        listener.Start();
        Console.Out.WriteLine($"server listening on http://127.0.0.1:{port}");
        Console.Out.Flush();
        Stream? events = null;
        var sessions = 0;
        var asked = 0;
        void Event(string type, JsonObject data)
        {
            data["sessionID"] = "ses_" + sessions;
            var bytes = Encoding.UTF8.GetBytes("data: " + new JsonObject { ["type"] = type, ["data"] = data }.ToJsonString() + "\n\n");
            events!.Write(bytes);
            events.Flush();
        }
        while (true)
        {
            var context = listener.GetContext();
            var path = context.Request.Url!.AbsolutePath;
            if (password.Length == 0 || context.Request.Headers["Authorization"] != expected) { context.Response.StatusCode = 401; context.Response.Close(); continue; }
            if (path == "/api/event")
            {
                context.Response.ContentType = "text/event-stream";
                context.Response.SendChunked = true;
                events = context.Response.OutputStream;
                events.Write(Encoding.UTF8.GetBytes("data: {\"type\":\"server.connected\"}\n\n"));
                events.Flush();
                continue;
            }
            var body = new StreamReader(context.Request.InputStream, Encoding.UTF8).ReadToEnd();
            var answer = "{}";
            if (path == "/api/session") answer = new JsonObject { ["data"] = new JsonObject { ["id"] = "ses_" + ++sessions } }.ToJsonString();
            if (path == "/api/mcp") answer = """{"data":[{"name":"spino","status":{"status":"connected"}}]}""";
            context.Response.ContentType = "application/json";
            context.Response.OutputStream.Write(Encoding.UTF8.GetBytes(answer));
            context.Response.Close();
            if (path.EndsWith("/interrupt", StringComparison.Ordinal)) Event("session.execution.interrupted", []);
            if (!path.EndsWith("/prompt", StringComparison.Ordinal)) continue;
            asked++;
            var said = JsonNode.Parse(body)!["text"]!.GetValue<string>();
            if (said.Contains("wait", StringComparison.Ordinal)) continue;
            if (said.Contains("refused", StringComparison.Ordinal)) { Event("session.execution.failed", new JsonObject { ["error"] = new JsonObject { ["message"] = "Free usage limit reached" } }); continue; }
            if (said.Contains("busy", StringComparison.Ordinal)) Event("session.retry.scheduled", new JsonObject { ["error"] = new JsonObject { ["message"] = "Free usage limit reached" } });
            var text = $"answer {asked} in {sessions}";
            Event("session.text.delta", new JsonObject { ["delta"] = text });
            Event("session.text.ended", new JsonObject { ["text"] = text });
            Event("session.step.ended", new JsonObject { ["tokens"] = new JsonObject { ["input"] = 10, ["output"] = 2 } });
            Event("session.execution.succeeded", []);
        }
    }
}
