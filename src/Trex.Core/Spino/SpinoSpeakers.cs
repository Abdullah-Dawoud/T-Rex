using System.Diagnostics;
using System.Net;
using System.Net.Http.Headers;
using System.Security;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using Trex.Core.Platform;

namespace Trex.Core.Spino;

/// <summary>A company that turns text into speech, and what its API needs.</summary>
public sealed record SpinoSpeakerKind(string Id, string Name, string KeyPage, string DefaultVoice, string DefaultModel, bool NeedsRegion, bool NeedsBaseUrl, string VoiceHelp);

/// <summary>
/// One voice service the person added in Spino's settings: which company, which voice, and whether it's on. The key is not here: it
/// lives in the operating system's protected store under <see cref="SecretName"/>, so settings files and logs never hold it. Several
/// entries can use the same company (two ElevenLabs keys, say); they are tried in order.
/// </summary>
public sealed class SpinoSpeaker
{
    [JsonPropertyName("id")] public string Id { get; set; } = Guid.NewGuid().ToString("N")[..12];
    [JsonPropertyName("kind")] public string Kind { get; set; } = "elevenlabs";
    [JsonPropertyName("label")] public string Label { get; set; } = "";
    [JsonPropertyName("voice")] public string Voice { get; set; } = "";
    [JsonPropertyName("model")] public string Model { get; set; } = "";
    /// <summary>Azure's region (like "westeurope"), or the base URL of an OpenAI-compatible speech service.</summary>
    [JsonPropertyName("where")] public string Where { get; set; } = "";
    [JsonPropertyName("enabled")] public bool Enabled { get; set; } = true;

    public string SecretName => "spino:speaker:" + Id + ":api-key";
}

/// <summary>Speech made by a voice service, ready to play.</summary>
public sealed record SpinoSpeech(byte[] Audio, string MimeType, string SpeakerId, long Ms);

/// <summary>Why a voice service couldn't speak, and whether the next one should be tried.</summary>
public sealed class SpinoSpeakerException(string message, bool tryNext) : Exception(message)
{
    public bool TryNext { get; } = tryNext;
}

/// <summary>
/// Spino's paid voices. The free voice (Edge's natural Egyptian and English voices) stays the default; the person can add keys for
/// ElevenLabs, OpenAI, Azure Speech, Google Cloud, Deepgram, Cartesia or any OpenAI-compatible speech service, choose a voice for
/// each, turn each on or off and put them in order. When one runs out of credit, refuses its key or fails, Spino moves to the next
/// (if failover is on), and to the free voice when none is left.
/// </summary>
public sealed class SpinoSpeakers(IPlatformService platform, HttpMessageHandler? handler = null)
{
    private readonly HttpClient _http = new(handler ?? new SocketsHttpHandler { PooledConnectionLifetime = TimeSpan.FromMinutes(5) }, disposeHandler: handler is null)
    { Timeout = TimeSpan.FromSeconds(15) };

    public static IReadOnlyList<SpinoSpeakerKind> Kinds { get; } =
    [
        new("elevenlabs", "ElevenLabs", "https://elevenlabs.io/app/settings/api-keys", "21m00Tcm4TlvDq8ikWAM", "eleven_flash_v2_5", false, false,
            "Voice ID from ElevenLabs' Voice Library (Arabic works with the multilingual models)."),
        new("openai", "OpenAI", "https://platform.openai.com/api-keys", "alloy", "gpt-4o-mini-tts", false, false, "alloy, ash, coral, echo, fable, nova, onyx, sage, shimmer…"),
        new("azure", "Azure Speech", "https://portal.azure.com/#create/Microsoft.CognitiveServicesSpeechServices", "ar-EG-SalmaNeural", "", true, false,
            "A voice name like ar-EG-SalmaNeural or ar-EG-ShakirNeural; the region is your resource's (westeurope…)."),
        new("google", "Google Cloud TTS", "https://console.cloud.google.com/apis/credentials", "ar-XA-Chirp3-HD-Achernar", "", false, false, "A voice name like ar-XA-Chirp3-HD-Achernar or en-US-Neural2-F."),
        new("deepgram", "Deepgram Aura", "https://console.deepgram.com", "aura-2-thalia-en", "", false, false, "An Aura model like aura-2-thalia-en (English voices)."),
        new("cartesia", "Cartesia", "https://play.cartesia.ai/keys", "", "sonic-2", false, false, "A voice ID from Cartesia's voice library."),
        new("openai-compatible", "Other (OpenAI-compatible)", "", "", "tts-1", false, true, "Any service with OpenAI's /audio/speech API: give its base URL (…/v1), model and voice."),
    ];

    public static SpinoSpeakerKind? Kind(string id) => Kinds.FirstOrDefault(kind => kind.Id == id);

    public string? Key(SpinoSpeaker speaker) => platform.SecureStore.Get(speaker.SecretName) is { Length: > 0 } key ? key : null;

    public bool SaveKey(SpinoSpeaker speaker, string key) =>
        string.IsNullOrWhiteSpace(key) ? platform.SecureStore.Delete(speaker.SecretName) : platform.SecureStore.Set(speaker.SecretName, key.Trim());

    public void Forget(SpinoSpeaker speaker) => platform.SecureStore.Delete(speaker.SecretName);

    /// <summary>
    /// Speaks with the first speaker that works, starting from the active one. With <paramref name="failover"/> off, only the active one
    /// is tried. Null means none could, and the caller uses the free voice.
    /// </summary>
    public async Task<SpinoSpeech?> SpeakAsync(IReadOnlyList<SpinoSpeaker> speakers, string activeId, bool failover, string text, bool arabic,
        Action<SpinoSpeaker, string>? failed, CancellationToken cancellationToken)
    {
        var usable = speakers.Where(s => s.Enabled && Kind(s.Kind) is not null).ToList();
        var start = Math.Max(0, usable.FindIndex(s => s.Id == activeId));
        var order = usable.Skip(start).Concat(usable.Take(start)).ToList();
        if (!failover) order = order.Take(1).ToList();
        foreach (var speaker in order)
        {
            try { return await SpeakWithAsync(speaker, text, arabic, cancellationToken).ConfigureAwait(false); }
            catch (SpinoSpeakerException ex)
            {
                failed?.Invoke(speaker, ex.Message);
                if (!ex.TryNext) return null;
            }
        }
        return null;
    }

    public async Task<SpinoSpeech> SpeakWithAsync(SpinoSpeaker speaker, string text, bool arabic, CancellationToken cancellationToken)
    {
        var kind = Kind(speaker.Kind) ?? throw new SpinoSpeakerException("Unknown voice service.", true);
        var key = Key(speaker) ?? throw new SpinoSpeakerException(kind.Name + " has no key saved.", true);
        var voice = speaker.Voice.Trim().Length > 0 ? speaker.Voice.Trim() : kind.DefaultVoice;
        var model = speaker.Model.Trim().Length > 0 ? speaker.Model.Trim() : kind.DefaultModel;
        var clock = Stopwatch.StartNew();
        using var request = Build(speaker.Kind, key, voice, model, speaker.Where.Trim(), text, arabic);
        HttpResponseMessage response;
        try { response = await _http.SendAsync(request, cancellationToken).ConfigureAwait(false); }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException && !cancellationToken.IsCancellationRequested)
        { throw new SpinoSpeakerException(kind.Name + " can't be reached: " + ex.Message, true); }
        using (response)
        {
            var bytes = await response.Content.ReadAsByteArrayAsync(cancellationToken).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode)
            {
                var body = Encoding.UTF8.GetString(bytes);
                var message = $"{kind.Name} answered {(int)response.StatusCode}: {Short(body)}";
                // Out of credit, a refused key, too many requests or a server fault: the next service may still work.
                throw new SpinoSpeakerException(message, true);
            }
            if (speaker.Kind == "google")
            {
                using var document = JsonDocument.Parse(bytes);
                var audio = document.RootElement.TryGetProperty("audioContent", out var content) ? Convert.FromBase64String(content.GetString() ?? "") : [];
                if (audio.Length == 0) throw new SpinoSpeakerException("Google Cloud TTS sent no audio.", true);
                return new SpinoSpeech(audio, "audio/mpeg", speaker.Id, clock.ElapsedMilliseconds);
            }
            if (bytes.Length == 0) throw new SpinoSpeakerException(kind.Name + " sent no audio.", true);
            return new SpinoSpeech(bytes, "audio/mpeg", speaker.Id, clock.ElapsedMilliseconds);
        }
    }

    /// <summary>The request each service documents for one short piece of speech, as MP3.</summary>
    internal static HttpRequestMessage Build(string kind, string key, string voice, string model, string where, string text, bool arabic)
    {
        HttpRequestMessage Json(string url, JsonObject body)
        {
            var request = new HttpRequestMessage(HttpMethod.Post, url) { Content = new StringContent(body.ToJsonString(), Encoding.UTF8, "application/json") };
            request.Headers.Accept.ParseAdd("audio/mpeg");
            return request;
        }
        switch (kind)
        {
            case "elevenlabs":
            {
                var request = Json($"https://api.elevenlabs.io/v1/text-to-speech/{Uri.EscapeDataString(voice)}?output_format=mp3_44100_128",
                    new JsonObject { ["text"] = text, ["model_id"] = model });
                request.Headers.Add("xi-api-key", key);
                return request;
            }
            case "openai":
            case "openai-compatible":
            {
                var baseUrl = kind == "openai" ? "https://api.openai.com/v1" : where.TrimEnd('/');
                if (!Uri.TryCreate(baseUrl, UriKind.Absolute, out var uri) || uri.Scheme != Uri.UriSchemeHttps && !uri.IsLoopback)
                    throw new SpinoSpeakerException("The voice service needs an https address.", true);
                var request = Json(baseUrl + "/audio/speech", new JsonObject { ["model"] = model, ["voice"] = voice, ["input"] = text, ["response_format"] = "mp3" });
                request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", key);
                return request;
            }
            case "azure":
            {
                var region = where.Length > 0 ? where : "westeurope";
                if (!System.Text.RegularExpressions.Regex.IsMatch(region, "^[a-z0-9]{2,30}$")) throw new SpinoSpeakerException("Azure's region looks like westeurope.", true);
                var language = voice.Length >= 5 ? voice[..5] : arabic ? "ar-EG" : "en-US";
                var ssml = $"<speak version='1.0' xml:lang='{language}'><voice name='{SecurityElement.Escape(voice)}'>{SecurityElement.Escape(text)}</voice></speak>";
                var request = new HttpRequestMessage(HttpMethod.Post, $"https://{region}.tts.speech.microsoft.com/cognitiveservices/v1")
                { Content = new StringContent(ssml, Encoding.UTF8, "application/ssml+xml") };
                request.Content.Headers.ContentType = new MediaTypeHeaderValue("application/ssml+xml");
                request.Headers.Add("Ocp-Apim-Subscription-Key", key);
                request.Headers.Add("X-Microsoft-OutputFormat", "audio-24khz-48kbitrate-mono-mp3");
                request.Headers.UserAgent.ParseAdd("Trex-Spino");
                return request;
            }
            case "google":
            {
                var languageCode = voice.Split('-') is { Length: >= 2 } parts ? parts[0] + "-" + parts[1] : arabic ? "ar-XA" : "en-US";
                var request = new HttpRequestMessage(HttpMethod.Post, "https://texttospeech.googleapis.com/v1/text:synthesize")
                {
                    Content = new StringContent(new JsonObject
                    {
                        ["input"] = new JsonObject { ["text"] = text },
                        ["voice"] = new JsonObject { ["languageCode"] = languageCode, ["name"] = voice },
                        ["audioConfig"] = new JsonObject { ["audioEncoding"] = "MP3" },
                    }.ToJsonString(), Encoding.UTF8, "application/json"),
                };
                request.Headers.Add("X-Goog-Api-Key", key);
                return request;
            }
            case "deepgram":
            {
                var request = Json($"https://api.deepgram.com/v1/speak?model={Uri.EscapeDataString(voice)}&encoding=mp3", new JsonObject { ["text"] = text });
                request.Headers.Authorization = new AuthenticationHeaderValue("Token", key);
                return request;
            }
            case "cartesia":
            {
                var request = Json("https://api.cartesia.ai/tts/bytes", new JsonObject
                {
                    ["model_id"] = model,
                    ["transcript"] = text,
                    ["voice"] = new JsonObject { ["mode"] = "id", ["id"] = voice },
                    ["output_format"] = new JsonObject { ["container"] = "mp3", ["sample_rate"] = 44100, ["bit_rate"] = 128000 },
                    ["language"] = arabic ? "ar" : "en",
                });
                request.Headers.Add("X-API-Key", key);
                request.Headers.Add("Cartesia-Version", "2025-04-16");
                return request;
            }
            default: throw new SpinoSpeakerException("Unknown voice service.", true);
        }
    }

    private static string Short(string body)
    {
        body = body.Replace('\n', ' ').Trim();
        return body.Length > 160 ? body[..160] + "…" : body;
    }
}
