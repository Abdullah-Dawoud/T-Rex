using System.Text.Json;

namespace Trex.Core.Spino;

/// <summary>
/// An OpenCode model whose provider the person set up themselves in OpenCode (an OpenAI-compatible service: its address in their
/// OpenCode settings, its key there or in OpenCode's saved sign-ins) is answered by Spino talking to that same service directly, with
/// the same model and key OpenCode uses. Nothing of OpenCode has to start, so Spino is as quick as the model is, and no OpenCode
/// version, background service or setting changes what Spino's tools can do. The key is read when needed and never stored by Spino.
/// </summary>
public static class SpinoOpenCodeDirect
{
    /// <summary>The npm packages OpenCode uses for services that speak the OpenAI API (chat completions with tools).</summary>
    private static readonly HashSet<string> OpenAiCompatible = new(StringComparer.Ordinal) { "@ai-sdk/openai-compatible", "@ai-sdk/openai" };

    /// <summary>The settings files OpenCode reads for the person (global ones; OPENCODE_CONFIG when set).</summary>
    public static IEnumerable<string> ConfigFiles()
    {
        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        var config = Environment.GetEnvironmentVariable("XDG_CONFIG_HOME") is { Length: > 0 } xdg ? xdg : Path.Combine(home, ".config");
        foreach (var name in new[] { "opencode.jsonc", "opencode.json", "config.json" }) yield return Path.Combine(config, "opencode", name);
        if (Environment.GetEnvironmentVariable("OPENCODE_CONFIG") is { Length: > 0 } custom) yield return custom;
    }

    /// <summary>Where OpenCode keeps the keys the person saved with it.</summary>
    public static string AuthFile()
    {
        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        var data = Environment.GetEnvironmentVariable("XDG_DATA_HOME") is { Length: > 0 } xdg ? xdg : Path.Combine(home, ".local", "share");
        return Path.Combine(data, "opencode", "auth.json");
    }

    /// <summary>
    /// The service behind <paramref name="model"/> ("provider/model id"), or null with the reason when Spino can't talk to it itself
    /// (OpenCode's own models, a provider that isn't OpenAI-compatible, or no key found): OpenCode then runs the request.
    /// </summary>
    public static (SpinoEndpoint? Endpoint, string Why) Resolve(string model, IEnumerable<string>? configFiles = null, string? authFile = null)
    {
        var slash = model.IndexOf('/');
        if (slash <= 0 || slash == model.Length - 1) return (null, "not a provider/model name");
        var providerId = model[..slash];
        var modelKey = model[(slash + 1)..];
        foreach (var file in configFiles ?? ConfigFiles())
        {
            JsonElement entry;
            try
            {
                if (!File.Exists(file)) continue;
                using var document = JsonDocument.Parse(File.ReadAllText(file), new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true });
                if (!document.RootElement.TryGetProperty("provider", out var providers) || providers.ValueKind != JsonValueKind.Object
                    || !providers.TryGetProperty(providerId, out var found) || found.ValueKind != JsonValueKind.Object) continue;
                entry = found.Clone();
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException) { continue; }

            var npm = entry.TryGetProperty("npm", out var n) && n.ValueKind == JsonValueKind.String ? n.GetString() ?? "" : "";
            if (npm.Length > 0 && !OpenAiCompatible.Contains(npm)) return (null, $"provider \"{providerId}\" uses {npm}, which Spino doesn't speak");
            var options = entry.TryGetProperty("options", out var o) && o.ValueKind == JsonValueKind.Object ? o : default;
            var baseUrl = options.ValueKind == JsonValueKind.Object && options.TryGetProperty("baseURL", out var b) && b.ValueKind == JsonValueKind.String
                ? Expand(b.GetString() ?? "") : "";
            if (!Uri.TryCreate(baseUrl, UriKind.Absolute, out var uri) || uri.Scheme is not ("http" or "https"))
                return (null, $"provider \"{providerId}\" has no address in OpenCode's settings");
            var key = options.ValueKind == JsonValueKind.Object && options.TryGetProperty("apiKey", out var k) && k.ValueKind == JsonValueKind.String
                ? Expand(k.GetString() ?? "") : "";
            if (key.Length == 0) key = SavedKey(providerId, authFile ?? AuthFile());
            // The model's own id at the service, when OpenCode's settings give it one.
            var id = modelKey;
            if (entry.TryGetProperty("models", out var models) && models.ValueKind == JsonValueKind.Object && models.TryGetProperty(modelKey, out var m)
                && m.ValueKind == JsonValueKind.Object && m.TryGetProperty("id", out var own) && own.ValueKind == JsonValueKind.String && own.GetString() is { Length: > 0 } ownId)
                id = ownId;
            var name = entry.TryGetProperty("name", out var label) && label.ValueKind == JsonValueKind.String ? label.GetString() ?? providerId : providerId;
            return (new SpinoEndpoint("opencode:" + providerId, name, baseUrl.TrimEnd('/'), id, key.Length > 0 ? key : null), "");
        }
        return (null, $"provider \"{providerId}\" isn't in OpenCode's settings files");
    }

    /// <summary>The key OpenCode saved for a provider ("type": "api").</summary>
    private static string SavedKey(string providerId, string authFile)
    {
        try
        {
            if (!File.Exists(authFile)) return "";
            using var document = JsonDocument.Parse(File.ReadAllText(authFile));
            return document.RootElement.TryGetProperty(providerId, out var saved) && saved.ValueKind == JsonValueKind.Object
                && saved.TryGetProperty("key", out var key) && key.ValueKind == JsonValueKind.String ? key.GetString() ?? "" : "";
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException) { return ""; }
    }

    /// <summary>OpenCode's "{env:NAME}" and "{file:path}" in a setting.</summary>
    private static string Expand(string value) => System.Text.RegularExpressions.Regex.Replace(value, @"\{(env|file):([^}]+)\}", match =>
    {
        var what = match.Groups[2].Value.Trim();
        if (match.Groups[1].Value == "env") return Environment.GetEnvironmentVariable(what) ?? "";
        try
        {
            var path = what.StartsWith('~') ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), what[1..].TrimStart('/', '\\')) : what;
            return File.Exists(path) ? File.ReadAllText(path).Trim() : "";
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return ""; }
    }).Trim();
}
