using System.Collections.Concurrent;
using System.Diagnostics;
using System.Globalization;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;

namespace Trex.Desktop.Ui;

/// <summary>
/// Spino's ears and voice, in one browser window that stays open while Spino is on.
///
/// Listening uses the browser's own speech recognition (Edge or Chrome: Egyptian Arabic and English, words appear while you speak, free,
/// no key). Speaking uses the browser's speech voices, which in Edge include natural Egyptian voices (Salma, Shakir). The window runs in
/// its own browser profile under T-Rex's data folder, off screen, so it never mixes with the person's own browsing, it can speak
/// without a click, and the microphone is allowed for this one local page only. The page talks to T-Rex through 127.0.0.1 on a random
/// path; nothing else can reach it. The browser's speech service hears the audio, so listening needs the internet.
/// </summary>
public sealed class SpinoVoice : IDisposable
{
    private const int FirstPort = 47361, PortCount = 10;
    private static readonly JsonSerializerOptions Json = new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };
    private readonly string _token = Convert.ToHexString(RandomNumberGenerator.GetBytes(12)).ToLowerInvariant();
    private readonly ConcurrentQueue<string> _commands = new();
    private readonly SemaphoreSlim _signal = new(0);
    private readonly string _profile;
    private HttpListener? _http;
    private Process? _browser;
    private volatile bool _disposed, _ready;
    private DateTime _lastSeen = DateTime.MinValue;

    /// <summary>Microphone level 0 to 1 while listening. Background thread.</summary>
    public event Action<double>? Level;
    /// <summary>Words heard so far. Background thread.</summary>
    public event Action<string>? Partial;
    /// <summary>What the person said, once they stop. Background thread.</summary>
    public event Action<string>? Heard;
    /// <summary>The same phrase with how sure the browser was (0 when it doesn't say) and how loud it was at its loudest (0..1). Background thread.</summary>
    public event Action<SpinoPhrase>? Phrase;
    /// <summary>Listening ended without words. Background thread.</summary>
    public event Action? NothingHeard;
    /// <summary>Spino started (true) or stopped (false) speaking. Background thread.</summary>
    public event Action<bool>? Speaking;
    /// <summary>A plain-language problem. Background thread.</summary>
    public event Action<string>? Failed;
    /// <summary>The page is up and listening for commands. Background thread.</summary>
    public event Action? Ready;
    /// <summary>The speaking voices this browser has (name and language), after <see cref="ListVoices"/>. Background thread.</summary>
    public event Action<IReadOnlyList<SpinoVoiceInfo>>? Voices;

    /// <summary>The voice to speak with, by name; empty picks a natural voice for the language of each answer.</summary>
    public string VoiceName { get; set; } = "";

    /// <summary>
    /// The language the browser listens in. The browser hears one language at a time, so Spino's "auto" listens in Egyptian Arabic,
    /// which also writes the English words people mix in; the fast Whisper engine needs no choice at all.
    /// </summary>
    public string Language { get; set; }

    /// <summary>The browser listening language for Spino's language setting ("auto", "ar" or "en").</summary>
    public static string BrowserLanguage(string setting) => Trex.Core.Spino.SpinoLanguages.Culture(setting);

    /// <summary>Test seam: receives the page address instead of a browser being started.</summary>
    internal static Action<string>? OpenWindow { get; set; }

    public SpinoVoice(string profileFolder, string? language = null)
    {
        _profile = profileFolder;
        Language = language ?? "ar-EG";
    }

    public bool IsReady => _ready && DateTime.UtcNow - _lastSeen < TimeSpan.FromSeconds(30);

    /// <summary>The page address, once started.</summary>
    public string? Address => _http?.Prefixes.FirstOrDefault();

    /// <summary>Opens the local page and the browser window. Throws with a readable message when there is no Edge or Chrome.</summary>
    public void Start()
    {
        for (var i = 0; i < PortCount && _http is null; i++)
        {
            var listener = new HttpListener();
            listener.Prefixes.Add($"http://127.0.0.1:{FirstPort + i}/{_token}/");
            try { listener.Start(); _http = listener; }
            catch (Exception ex) when (ex is HttpListenerException or InvalidOperationException) { listener.Close(); }
        }
        if (_http is null) throw new InvalidOperationException("Spino could not open a local port for its voice.");
        _ = Task.Run(ServeAsync);
        var url = _http.Prefixes.First();
        if (OpenWindow is { } open) { open(url); return; }
        Launch();
        BrowserWindowKeeper.KeepTitled(WindowTitle, () => _disposed, () => _launchedAt);
        _ = Task.Run(WatchAsync);
    }

    private DateTime _launchedAt;
    private int _reopening;

    /// <summary>Raised when the voice window had to be opened again (it was closed) and is ready: whoever was listening listens again.</summary>
    public event Action? Reopened;

    private void Launch()
    {
        var browser = BrowserDictation.FindBrowser() ?? throw new InvalidOperationException("Spino's voice needs Microsoft Edge or Google Chrome.");
        Directory.CreateDirectory(_profile);
        var info = new ProcessStartInfo(browser) { UseShellExecute = false };
        foreach (var argument in BrowserArguments(_http!.Prefixes.First(), _profile)) info.ArgumentList.Add(argument);
        _launchedAt = DateTime.UtcNow;
        _browser = Process.Start(info);
    }

    /// <summary>
    /// The voice lives in a hidden browser window. If that window goes (closed from Alt+Tab, or the browser stopped), it is opened again at
    /// once, so the voice chat never stays broken.
    /// </summary>
    private async Task WatchAsync()
    {
        while (!_disposed)
        {
            await Task.Delay(2000).ConfigureAwait(false);
            if (_disposed || DateTime.UtcNow - _launchedAt < TimeSpan.FromSeconds(15) || DateTime.UtcNow - _lastSeen < TimeSpan.FromSeconds(7)) continue;
            try
            {
                try { if (_browser is { HasExited: false }) _browser.Kill(entireProcessTree: true); } catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception) { }
                _ready = false;
                Interlocked.Exchange(ref _reopening, 1);
                Launch();
            }
            catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception or IOException)
            {
                Failed?.Invoke("Spino's voice window couldn't open again: " + ex.Message);
                _launchedAt = DateTime.UtcNow;
            }
        }
    }

    /// <summary>
    /// A separate browser profile (so these switches apply and nothing mixes with the person's browsing), off screen, allowed to speak
    /// without a click, and with the microphone allowed for this local page without a prompt.
    /// </summary>
    internal static IReadOnlyList<string> BrowserArguments(string url, string profile) =>
    [
        "--app=" + url,
        "--user-data-dir=" + profile,
        "--no-first-run", "--no-default-browser-check", "--disable-sync", "--disable-extensions",
        "--autoplay-policy=no-user-gesture-required",
        "--use-fake-ui-for-media-stream",
        "--window-position=-32000,-32000", "--window-size=320,140",
        "--disable-features=CalculateNativeWinOcclusion,Translate",
        "--disable-background-timer-throttling", "--disable-renderer-backgrounding", "--disable-backgrounding-occluded-windows",
    ];

    /// <summary>Listens for one sentence, or (continuous) keeps listening until <see cref="StopListening"/>.</summary>
    /// <param name="duplex">Keep listening while Spino speaks (barge-in): what is heard of its own voice is dropped by the app.</param>
    public void Listen(bool continuous = false, bool duplex = false) => Send(new { op = "listen", lang = Language, continuous, duplex });
    public void StopListening() => Send(new { op = "stop" });

    /// <summary>Speaks the text. With <paramref name="queue"/> it follows what is already being said (a streamed answer, sentence by sentence).</summary>
    public void Say(string text, bool arabic, bool queue = false)
    {
        if (!string.IsNullOrWhiteSpace(text)) Send(new { op = "say", text, lang = arabic ? "ar-EG" : "en-US", queue, voice = VoiceName });
    }

    /// <summary>
    /// Plays speech a paid voice service made (MP3 bytes). It queues with <see cref="Say"/>'s speech and raises <see cref="Speaking"/>
    /// the same way, so barge-in and the follow-up timer work whichever voice speaks.
    /// </summary>
    public void Play(byte[] audio, string mimeType, bool queue = false)
    {
        if (audio.Length > 0) Send(new { op = "play", data = Convert.ToBase64String(audio), mime = mimeType, queue });
    }

    public void Hush() => Send(new { op = "hush" });
    public void ListVoices() => Send(new { op = "voices" });

    /// <summary>A short rising tone: Spino heard its name or the shortcut and is listening.</summary>
    public void Chime() => Send(new { op = "chime" });

    private void Send(object command)
    {
        _commands.Enqueue(JsonSerializer.Serialize(command, Json));
        _signal.Release();
    }

    private async Task ServeAsync()
    {
        while (_http is { IsListening: true } http)
        {
            HttpListenerContext context;
            try { context = await http.GetContextAsync().ConfigureAwait(false); }
            catch (Exception ex) when (ex is HttpListenerException or ObjectDisposedException or InvalidOperationException) { return; }
            _ = Task.Run(async () =>
            {
                try { await HandleAsync(context).ConfigureAwait(false); }
                catch (Exception ex) when (ex is not OutOfMemoryException) { try { context.Response.Abort(); } catch (Exception inner) when (inner is not OutOfMemoryException) { } }
            });
        }
    }

    internal async Task HandleAsync(HttpListenerContext context)
    {
        _lastSeen = DateTime.UtcNow;
        var action = context.Request.Url?.AbsolutePath.TrimEnd('/').Split('/').LastOrDefault() ?? "";
        if (action == _token || action.Length == 0) { Reply(context, Page, "text/html; charset=utf-8"); return; }
        var body = "";
        if (context.Request.HasEntityBody)
        {
            using var reader = new StreamReader(context.Request.InputStream, Encoding.UTF8);
            body = (await reader.ReadToEndAsync().ConfigureAwait(false)).Trim();
        }
        switch (action)
        {
            case "w": Reply(context, await NextCommandsAsync().ConfigureAwait(false), "application/json; charset=utf-8"); return;
            case "r":
                _ready = true;
                Ready?.Invoke();
                if (Interlocked.Exchange(ref _reopening, 0) == 1) Reopened?.Invoke();
                break;
            case "h": break;
            case "l": if (double.TryParse(body, NumberStyles.Float, CultureInfo.InvariantCulture, out var level)) Level?.Invoke(Math.Clamp(level, 0, 1)); break;
            case "p": if (body.Length > 0) Partial?.Invoke(body); break;
            case "f":
                if (ReadPhrase(body) is { Text.Length: > 0 } phrase) { Heard?.Invoke(phrase.Text); Phrase?.Invoke(phrase); }
                else NothingHeard?.Invoke();
                break;
            case "n": NothingHeard?.Invoke(); break;
            case "s": Speaking?.Invoke(body == "1"); break;
            case "e": Failed?.Invoke(Explain(body)); break;
            case "v":
                try
                {
                    if (JsonSerializer.Deserialize<List<SpinoVoiceInfo>>(body, Json) is { } voices) Voices?.Invoke(voices);
                }
                catch (JsonException) { }
                break;
        }
        Reply(context, "", "text/plain; charset=utf-8");
    }

    /// <summary>Waits up to 20 seconds for commands (long polling), so a command reaches the page the moment it is sent.</summary>
    private async Task<string> NextCommandsAsync()
    {
        if (_commands.IsEmpty)
        {
            try { await _signal.WaitAsync(TimeSpan.FromSeconds(20)).ConfigureAwait(false); }
            catch (ObjectDisposedException) { return "[]"; }
        }
        var batch = new List<string>();
        while (_commands.TryDequeue(out var command)) batch.Add(command);
        while (_signal.CurrentCount > 0 && _signal.Wait(0)) { }
        return "[" + string.Join(",", batch) + "]";
    }

    /// <summary>A finished phrase from the page: {"t": text, "c": confidence, "m": loudest level}, or plain text from older pages.</summary>
    internal static SpinoPhrase? ReadPhrase(string body)
    {
        if (!body.StartsWith('{')) return body.Length > 0 ? new SpinoPhrase(body, 0, 1) : null;
        try
        {
            using var document = JsonDocument.Parse(body);
            var root = document.RootElement;
            var text = root.TryGetProperty("t", out var t) && t.ValueKind == JsonValueKind.String ? (t.GetString() ?? "").Trim() : "";
            var confidence = root.TryGetProperty("c", out var c) && c.ValueKind == JsonValueKind.Number ? Math.Clamp(c.GetDouble(), 0, 1) : 0;
            var loudest = root.TryGetProperty("m", out var m) && m.ValueKind == JsonValueKind.Number ? Math.Clamp(m.GetDouble(), 0, 1) : 1;
            return new SpinoPhrase(text, confidence, loudest);
        }
        catch (JsonException) { return null; }
    }

    internal static string Explain(string code) => code switch
    {
        "not-allowed" or "service-not-allowed" => "The microphone isn't allowed. Check Windows Settings > Privacy > Microphone.",
        "audio-capture" => "Spino found no microphone.",
        "network" => "Spino's speech service can't be reached. Listening needs the internet.",
        "unsupported" => "This browser can't listen. Install Microsoft Edge.",
        "language-not-supported" => "The browser can't listen in this language.",
        _ => "Listening stopped: " + code,
    };

    private static void Reply(HttpListenerContext context, string text, string type)
    {
        var bytes = Encoding.UTF8.GetBytes(text);
        context.Response.ContentType = type;
        context.Response.Headers["Cache-Control"] = "no-store";
        context.Response.ContentLength64 = bytes.Length;
        context.Response.OutputStream.Write(bytes, 0, bytes.Length);
        context.Response.Close();
    }

    private string Page => PageHtml.Replace("__TOKEN__", _token).Replace("<title>Spino</title>", "<title>" + WindowTitle + "</title>");

    /// <summary>The voice window's own title, so the app finds and hides its window whichever browser process owns it.</summary>
    internal string WindowTitle => "Spino voice " + _token[..8];

    // One utterance per Listen, or continuous listening that pauses while Spino speaks. Answers can be queued sentence by sentence.
    private const string PageHtml = """
        <!doctype html><html><head><meta charset="utf-8"><title>Spino</title>
        <style>body{font:14px Segoe UI,sans-serif;background:#0f1117;color:#e8eaed;margin:0;padding:16px}</style></head>
        <body>Spino's voice. This window can stay closed off screen.
        <script>
        const base = "/__TOKEN__/";
        const post = (k, v) => fetch(base + k, {method: "POST", body: v ?? ""}).catch(() => {});
        const SR = window.SpeechRecognition || window.webkitSpeechRecognition;
        let rec = null, listening = false, heard = false, analyser = null, buffer = null, stream = null, audio = null, meter = null, loudest = 0;
        // The microphone is open only while Spino listens: when listening stops, it is released and Windows shows it unused.
        function openMic() {
          if (stream) return;
          navigator.mediaDevices.getUserMedia({audio: {echoCancellation: true, noiseSuppression: true, autoGainControl: true}}).then(s => {
            if (!keep && !listening) { s.getTracks().forEach(t => t.stop()); return; }
            stream = s; audio = new AudioContext(); analyser = audio.createAnalyser(); buffer = new Uint8Array(analyser.fftSize);
            audio.createMediaStreamSource(s).connect(analyser);
            meter = setInterval(() => { if (!listening) return; analyser.getByteTimeDomainData(buffer); let m = 0; for (const v of buffer) m = Math.max(m, Math.abs(v - 128)); const level = Math.min(1, m / 64); loudest = Math.max(loudest, level); post("l", String(level)); }, 90);
          }).catch(e => post("e", e && e.name === "NotAllowedError" ? "not-allowed" : "audio-capture"));
        }
        function closeMic() {
          if (meter) { clearInterval(meter); meter = null; }
          if (stream) { stream.getTracks().forEach(t => t.stop()); stream = null; }
          if (audio) { try { audio.close(); } catch (x) {} audio = null; }
        }
        function voiceFor(lang, wanted) {
          const all = speechSynthesis.getVoices();
          if (wanted) { const named = all.find(v => v.name === wanted); if (named) return named; }
          const l = lang.toLowerCase(), family = l.split("-")[0];
          const exact = all.filter(v => v.lang.toLowerCase() === l), near = all.filter(v => v.lang.toLowerCase().startsWith(family));
          const natural = list => list.find(v => /natural|online|neural/i.test(v.name));
          return natural(exact) || exact[0] || natural(near) || near[0] || null;
        }
        speechSynthesis.getVoices(); speechSynthesis.onvoiceschanged = () => speechSynthesis.getVoices();
        let talking = 0, keep = false, keepLang = "ar-EG";
        function say(text, lang, queue, wanted) {
          if (!queue) { stopClips(); speechSynthesis.cancel(); talking = 0; }
          const u = new SpeechSynthesisUtterance(text); u.lang = lang; u.rate = 1.12;
          const v = voiceFor(lang, wanted); if (v) u.voice = v;
          u.onstart = () => { if (talking++ === 0) post("s", "1"); pause(); };
          const done = () => { if (--talking <= 0) { talking = 0; post("s", "0"); resume(); } };
          u.onend = done; u.onerror = done;
          speechSynthesis.speak(u);
        }
        // Speech from a paid voice service arrives as audio; it shares the queue and the "talking" count with the browser's own voice.
        const clips = []; let clip = null;
        function play(data, mime, queue) {
          if (!queue) { stopClips(); speechSynthesis.cancel(); talking = 0; }
          clips.push("data:" + mime + ";base64," + data);
          if (!clip) nextClip();
        }
        function nextClip() {
          const src = clips.shift(); if (!src) { clip = null; return; }
          const a = new Audio(src); clip = a; let started = false, ended = false;
          a.onplay = () => { if (started) return; started = true; if (talking++ === 0) post("s", "1"); pause(); };
          const done = () => { if (ended) return; ended = true; if (started && --talking <= 0) { talking = 0; post("s", "0"); resume(); } if (clip === a) { clip = null; nextClip(); } };
          a.onended = done; a.onerror = done;
          a.play().catch(done);
        }
        function stopClips() { clips.length = 0; if (clip) { const a = clip; clip = null; try { a.onended = a.onerror = null; a.pause(); } catch (x) {} } }
        let tones = null;
        function chime() {
          try {
            tones = tones || new AudioContext();
            const now = tones.currentTime, gain = tones.createGain();
            gain.connect(tones.destination); gain.gain.setValueAtTime(0.0001, now);
            gain.gain.exponentialRampToValueAtTime(0.18, now + 0.02); gain.gain.exponentialRampToValueAtTime(0.0001, now + 0.28);
            [660, 990].forEach((f, i) => { const o = tones.createOscillator(); o.type = "sine"; o.frequency.value = f; o.connect(gain); o.start(now + i * 0.09); o.stop(now + 0.28); });
          } catch (x) {}
        }
        // While Spino speaks, the browser's recognizer is paused so it doesn't hear Spino's own voice, unless barge-in is on: then it
        // keeps listening, so the person can talk over Spino, and the app drops what it hears of Spino's own words.
        let duplex = false;
        function pause() { if (duplex) return; if (rec && listening) { try { rec.abort(); } catch (x) {} } }
        // After Spino speaks, a short pause first, so the room's echo of its last words isn't heard as the person.
        function resume() { if (keep && !listening) setTimeout(() => { if (keep && !listening && talking === 0) start(keepLang, true); }, 600); }
        function listen(lang, continuous) {
          keep = !!continuous; keepLang = lang;
          if (!continuous) speechSynthesis.cancel();
          start(lang, continuous);
        }
        function start(lang, continuous) {
          if (!SR) { post("e", "unsupported"); return; }
          if (listening) return;
          openMic();
          rec = new SR(); rec.lang = lang; rec.continuous = !!continuous; rec.interimResults = true; rec.maxAlternatives = 1;
          heard = false; listening = true; loudest = 0;
          rec.onresult = e => {
            let interim = "", final = "", sure = 0;
            for (let i = e.resultIndex; i < e.results.length; i++) { const r = e.results[i]; if (r.isFinal) { final += r[0].transcript; sure = Math.max(sure, r[0].confidence || 0); } else interim += r[0].transcript; }
            if (final) { heard = true; post("f", JSON.stringify({t: final.trim(), c: sure, m: stream ? loudest : 1})); loudest = 0; } else if (interim) post("p", interim.trim());
          };
          rec.onerror = e => { if (e.error !== "no-speech" && e.error !== "aborted") post("e", e.error); };
          rec.onend = () => { listening = false; if (keep) { if (talking === 0 || duplex) setTimeout(() => { if (keep && !listening && (talking === 0 || duplex)) start(keepLang, true); }, 120); } else { closeMic(); if (!heard) post("n", ""); } };
          try { rec.start(); } catch (x) { listening = false; post("e", String(x)); }
        }
        let lost = 0;
        async function loop() {
          for (;;) {
            try {
              const commands = await (await fetch(base + "w", {cache: "no-store"})).json();
              for (const c of commands) {
                if (c.op === "listen") { duplex = !!c.duplex; listen(c.lang, c.continuous); }
                else if (c.op === "stop") { keep = false; if (rec && listening) { try { rec.abort(); } catch (x) {} } closeMic(); }
                else if (c.op === "say") say(c.text, c.lang, c.queue, c.voice);
                else if (c.op === "play") play(c.data, c.mime, c.queue);
                else if (c.op === "hush") { stopClips(); speechSynthesis.cancel(); if (talking) { talking = 0; post("s", "0"); resume(); } }
                else if (c.op === "chime") chime();
                else if (c.op === "voices") post("v", JSON.stringify(speechSynthesis.getVoices().map(v => ({name: v.name, lang: v.lang}))));
                else if (c.op === "quit") { keep = false; closeMic(); speechSynthesis.cancel(); window.close(); return; }
              }
              lost = 0;
            } catch (x) {
              // T-Rex has gone (closed at once, or it stopped): this window goes too, instead of staying behind unseen.
              lost = lost || Date.now();
              if (Date.now() - lost > 20000) { keep = false; closeMic(); speechSynthesis.cancel(); window.close(); return; }
              await new Promise(r => setTimeout(r, 700));
            }
          }
        }
        post("r", ""); loop();
        // A sign of life every two seconds: when the window is gone (closed from Alt+Tab, the browser ended), the app opens it again.
        setInterval(() => post("h", ""), 2000);
        </script></body></html>
        """;

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        Send(new { op = "quit" });
        _ = Task.Delay(600).ContinueWith(_ =>
        {
            try { _http?.Close(); } catch (Exception ex) when (ex is ObjectDisposedException or HttpListenerException) { }
            try { if (_browser is { HasExited: false }) _browser.Kill(entireProcessTree: true); } catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception) { }
        }, TaskScheduler.Default);
    }
}

/// <summary>A voice the browser can speak with.</summary>
public sealed record SpinoVoiceInfo(
    [property: System.Text.Json.Serialization.JsonPropertyName("name")] string Name,
    [property: System.Text.Json.Serialization.JsonPropertyName("lang")] string Lang);

/// <summary>A phrase the browser heard: its words, how sure it was (0 when it doesn't say) and how loud it was at its loudest (0..1).</summary>
public sealed record SpinoPhrase(string Text, double Confidence, double Loudest);
