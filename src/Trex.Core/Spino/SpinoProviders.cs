using System.Collections.Concurrent;
using System.Net.Http.Headers;
using System.Text.Json;
using Trex.Core.Agents;
using Trex.Core.Platform;

namespace Trex.Core.Spino;

/// <summary>A service Spino can talk to directly: an OpenAI-compatible endpoint for speech to text and/or a tool-calling model.</summary>
public sealed record SpinoProvider(string Id, string Name, string BaseUrl, bool NeedsKey, string SpeechModel, string ChatModel, string KeyPage)
{
    public bool HasSpeech => SpeechModel.Length > 0;
}

/// <summary>Where Spino's model or speech requests go, with the key read at call time (never kept in settings).</summary>
public sealed record SpinoEndpoint(string ProviderId, string Name, string BaseUrl, string Model, string? ApiKey);

/// <summary>
/// Spino's providers. Every one speaks the OpenAI API (chat completions with tools, and audio transcriptions where listed), so one
/// client covers them all; any provider set up in T-Rex (Settings.Providers) works too. Keys are kept in the operating system's
/// secure store under the same name T-Rex uses, so a key entered once serves both.
/// </summary>
public static class SpinoProviders
{
    public static IReadOnlyList<SpinoProvider> Presets { get; } =
    [
        new("groq", "Groq (fastest, free key)", "https://api.groq.com/openai/v1", true, "whisper-large-v3-turbo", "openai/gpt-oss-120b", "https://console.groq.com/keys"),
        new("openai", "OpenAI", "https://api.openai.com/v1", true, "gpt-4o-mini-transcribe", "gpt-4.1-mini", "https://platform.openai.com/api-keys"),
        new("gemini", "Google Gemini", "https://generativelanguage.googleapis.com/v1beta/openai", true, "", "gemini-2.5-flash", "https://aistudio.google.com/apikey"),
        new("anthropic", "Anthropic Claude", "https://api.anthropic.com/v1", true, "", "claude-haiku-4-5", "https://console.anthropic.com/settings/keys"),
        new("openrouter", "OpenRouter (many models)", "https://openrouter.ai/api/v1", true, "", "openai/gpt-oss-120b", "https://openrouter.ai/keys"),
        new("deepseek", "DeepSeek", "https://api.deepseek.com/v1", true, "", "deepseek-chat", "https://platform.deepseek.com/api_keys"),
        new("ollama-local", "Ollama on this computer", "http://127.0.0.1:11434/v1", false, "", "qwen3:4b", "https://ollama.com"),
        new("lmstudio-local", "LM Studio on this computer", "http://127.0.0.1:1234/v1", false, "", "", "https://lmstudio.ai"),
    ];

    /// <summary>Spino's presets followed by any other provider set up in T-Rex.</summary>
    public static IReadOnlyList<SpinoProvider> All(IEnumerable<ProviderProfile>? trexProviders) =>
        Presets.Concat((trexProviders ?? []).Where(profile => Presets.All(preset => preset.Id != profile.Id))
            .Select(profile => new SpinoProvider(profile.Id, profile.Name, profile.BaseUrl.TrimEnd('/'), profile.NeedsKey, "", "", profile.Homepage))).ToList();

    public static SpinoProvider? Find(string id, IEnumerable<ProviderProfile>? trexProviders) =>
        All(trexProviders).FirstOrDefault(provider => string.Equals(provider.Id, id, StringComparison.OrdinalIgnoreCase));

    public static string? Key(IPlatformService platform, string providerId) =>
        platform.SecureStore.Get(ProviderService.SecretKey(providerId)) is { Length: > 0 } key ? key : null;

    public static bool SaveKey(IPlatformService platform, string providerId, string key) =>
        string.IsNullOrWhiteSpace(key) ? platform.SecureStore.Delete(ProviderService.SecretKey(providerId))
            : platform.SecureStore.Set(ProviderService.SecretKey(providerId), key.Trim());

    /// <summary>The endpoint to call, or null when the provider is unknown or needs a key that isn't saved.</summary>
    public static SpinoEndpoint? Endpoint(IPlatformService platform, IEnumerable<ProviderProfile>? trexProviders, string providerId, string model, bool speech)
    {
        if (Find(providerId, trexProviders) is not { } provider) return null;
        var key = Key(platform, provider.Id);
        if (provider.NeedsKey && key is null) return null;
        var chosen = model.Trim().Length > 0 ? model.Trim() : speech ? provider.SpeechModel : provider.ChatModel;
        if (chosen.Length == 0 || !ProviderService.IsValidBaseUrl(provider.BaseUrl, ProviderService.IsLoopbackEndpoint(provider.BaseUrl))) return null;
        return new SpinoEndpoint(provider.Id, provider.Name, provider.BaseUrl.TrimEnd('/'), chosen, key);
    }

    private static readonly ConcurrentDictionary<string, IReadOnlyList<string>> ListedModels = new(StringComparer.OrdinalIgnoreCase);
    private static readonly HttpClient Lister = new() { Timeout = TimeSpan.FromSeconds(8) };

    /// <summary>The chat models a provider lists (its /models), remembered for the session. Speech and embedding models are left out.</summary>
    public static async Task<IReadOnlyList<string>> ModelsAsync(IPlatformService platform, SpinoProvider provider, CancellationToken cancellationToken)
    {
        if (ListedModels.TryGetValue(provider.Id, out var known)) return known;
        using var request = new HttpRequestMessage(HttpMethod.Get, provider.BaseUrl.TrimEnd('/') + "/models");
        if (Key(platform, provider.Id) is { } key)
        {
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", key);
            if (provider.Id == "anthropic") { request.Headers.Add("x-api-key", key); request.Headers.Add("anthropic-version", "2023-06-01"); }
        }
        using var response = await Lister.SendAsync(request, cancellationToken).ConfigureAwait(false);
        response.EnsureSuccessStatusCode();
        using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false));
        var list = ReadModels(document.RootElement);
        ListedModels[provider.Id] = list;
        return list;
    }

    /// <summary>The ids in an OpenAI-style model list, chat models only, sorted.</summary>
    public static IReadOnlyList<string> ReadModels(JsonElement root)
    {
        var items = root.ValueKind == JsonValueKind.Array ? root : root.TryGetProperty("data", out var data) ? data : root.TryGetProperty("models", out var models) ? models : default;
        if (items.ValueKind != JsonValueKind.Array) return [];
        var ids = new List<string>();
        foreach (var item in items.EnumerateArray())
        {
            var id = item.ValueKind == JsonValueKind.String ? item.GetString()
                : item.TryGetProperty("id", out var i) ? i.GetString() : item.TryGetProperty("name", out var n) ? n.GetString() : null;
            if (string.IsNullOrWhiteSpace(id)) continue;
            id = id.StartsWith("models/", StringComparison.Ordinal) ? id[7..] : id;
            var lower = id.ToLowerInvariant();
            if (lower.Contains("whisper") || lower.Contains("embed") || lower.Contains("tts") || lower.Contains("transcribe") || lower.Contains("guard")
                || lower.Contains("moderation") || lower.Contains("image") || lower.Contains("dall-e") || lower.Contains("audio")) continue;
            ids.Add(id);
        }
        return ids.Distinct(StringComparer.Ordinal).Order(StringComparer.OrdinalIgnoreCase).ToList();
    }
}
