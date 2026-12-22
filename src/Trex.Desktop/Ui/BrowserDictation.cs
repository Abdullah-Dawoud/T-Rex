using System.Diagnostics;
using System.Globalization;
using System.Net;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;

namespace Trex.Desktop.Ui;

/// <summary>
/// Dictation through the browser's own speech recognition (Edge or Chrome, the Web Speech API). T-Rex serves a tiny page on this computer only
/// (127.0.0.1, a random path nobody else can guess), opens it in a small app window of the browser, and the page sends the words back. The
/// recording bar stays in T-Rex's own message box. Nothing is installed, downloaded or configured, there is no key, and it covers Arabic and
/// English where Windows' own recognizers do not. The browser's speech service hears the audio, so it needs the internet.
/// </summary>
internal sealed class BrowserDictation : IDictation
{
    // A fixed port, so the browser asks for the microphone once for this address and remembers the answer. A taken port falls to the next one.
    private static string AllowedMarker => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Trex", "dictation-mic-allowed");

    private const int FirstPort = 47321, PortCount = 10;
    private readonly string _token = Convert.ToHexString(RandomNumberGenerator.GetBytes(8)).ToLowerInvariant();
    private readonly string _browser, _language;
    private readonly TaskCompletionSource _done = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private HttpListener? _http;
    private Process? _process;

    /// <summary>The listening window's own browser profile: separate from the person's browsing, with the microphone allowed for this page.</summary>
    private static string Profile => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Trex", "dictation-browser");
    private volatile string _command = "";
    private volatile bool _cancelled, _disposed, _connected;

    public event Action<double>? Level;
    public event Action<string>? Partial;
    public event Action<string>? Final;
    public event Action<string>? Failed;
    public bool Paused { get; private set; }

    /// <summary>Test seam: receives the page address instead of a browser being started.</summary>
    internal static Action<string>? OpenWindow { get; set; }

    internal static BrowserDictation ForTest(string language) => new("", language);

    private BrowserDictation(string browser, string language) { _browser = browser; _language = language; }

    /// <summary>The browser that can listen, or the reason there is none. Edge ships with Windows 10 and 11.</summary>
    public static (IDictation? Dictation, string Problem) TryCreate(CultureInfo culture)
    {
        var browser = FindBrowser();
        if (browser is null) return (null, "Dictation needs Microsoft Edge or Google Chrome. Install one, or type the message.");
        return (new BrowserDictation(browser, SpokenLanguage(culture)), "");
    }

    /// <summary>Edge or Chrome: the two whose speech recognition works without a key. Chromium alone has none, so it is not used.</summary>
    internal static string? FindBrowser()
    {
        var candidates = new List<string>();
        if (OperatingSystem.IsWindows())
        {
            var roots = new[] { Environment.GetEnvironmentVariable("ProgramFiles(x86)"), Environment.GetEnvironmentVariable("ProgramFiles"), Environment.GetEnvironmentVariable("LocalAppData") };
            foreach (var relative in new[] { @"Microsoft\Edge\Application\msedge.exe", @"Google\Chrome\Application\chrome.exe" })
                candidates.AddRange(roots.Where(root => !string.IsNullOrEmpty(root)).Select(root => Path.Combine(root!, relative)));
        }
        else if (OperatingSystem.IsMacOS())
        {
            candidates.Add("/Applications/Microsoft Edge.app/Contents/MacOS/Microsoft Edge");
            candidates.Add("/Applications/Google Chrome.app/Contents/MacOS/Google Chrome");
        }
        else
        {
            foreach (var folder in new[] { "/usr/bin", "/usr/local/bin", "/opt/google/chrome", "/opt/microsoft/msedge" })
                foreach (var name in new[] { "microsoft-edge", "microsoft-edge-stable", "msedge", "google-chrome", "google-chrome-stable", "chrome" })
                    candidates.Add(Path.Combine(folder, name));
        }
        return candidates.FirstOrDefault(File.Exists);
    }

    [DllImport("user32.dll")] private static extern int GetKeyboardLayoutList(int size, IntPtr[]? list);

    /// <summary>
    /// The language to listen for, without asking anyone: Arabic when an Arabic keyboard is installed (that person writes Arabic), else the
    /// language Windows is shown in. A browser must be given one language; this is the one the person's own setup points at.
    /// </summary>
    internal static string SpokenLanguage(CultureInfo culture)
    {
        try
        {
            if (OperatingSystem.IsWindows())
            {
                var layouts = new IntPtr[32];
                var count = GetKeyboardLayoutList(layouts.Length, layouts);
                for (var i = 0; i < count; i++) if ((layouts[i].ToInt64() & 0x3FF) == 0x01) return "ar-EG";
            }
        }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException) { }
        return culture.TwoLetterISOLanguageName == "ar" ? "ar-EG" : culture.Name.Length > 0 ? culture.Name : "en-US";
    }

    public void Start()
    {
        for (var i = 0; i < PortCount && _http is null; i++)
        {
            var listener = new HttpListener();
            listener.Prefixes.Add($"http://127.0.0.1:{FirstPort + i}/{_token}/");
            try { listener.Start(); _http = listener; }
            catch (Exception ex) when (ex is HttpListenerException or InvalidOperationException) { listener.Close(); }
        }
        if (_http is null) throw new InvalidOperationException("T-Rex could not open a local port for the listening page.");
        _ = Task.Run(ServeAsync);
        var url = _http.Prefixes.First();
        // A window of its own, in a browser profile of its own that allows the microphone for this one local page without asking, so the
        // person never sees it: it opens off screen, with no taskbar button, and is kept there (the browser may try to restore it).
        if (OpenWindow is { } open) open(url);
        else
        {
            Directory.CreateDirectory(Profile);
            var info = new ProcessStartInfo(_browser) { UseShellExecute = false };
            foreach (var argument in SpinoVoice.BrowserArguments(url, Profile)) info.ArgumentList.Add(argument);
            BrowserWindowKeeper.Keep(_process = Process.Start(info));
        }
        // The page never loaded: the browser is missing its speech support or was blocked. Say so instead of waiting forever.
        _ = Task.Delay(25000).ContinueWith(_ =>
        {
            if (!_connected && !_disposed && !_cancelled) Failed?.Invoke("The browser did not start listening. Allow the microphone for the small T-Rex window it opened, or type the message.");
        }, TaskScheduler.Default);
    }

    private async Task ServeAsync()
    {
        while (_http is { IsListening: true } http)
        {
            HttpListenerContext context;
            try { context = await http.GetContextAsync().ConfigureAwait(false); }
            catch (Exception ex) when (ex is HttpListenerException or ObjectDisposedException or InvalidOperationException) { return; }
            try { Handle(context); }
            catch (Exception ex) when (ex is not OutOfMemoryException) { try { context.Response.Abort(); } catch (Exception inner) when (inner is not OutOfMemoryException) { } }
        }
    }

    private void Handle(HttpListenerContext context)
    {
        _connected = true;
        var action = context.Request.Url?.AbsolutePath.TrimEnd('/').Split('/').LastOrDefault() ?? "";
        string reply = "";
        if (action == _token || action.Length == 0) { Reply(context, Page(), "text/html; charset=utf-8"); return; }
        var body = "";
        if (context.Request.HasEntityBody)
        {
            using var reader = new StreamReader(context.Request.InputStream, Encoding.UTF8);
            body = reader.ReadToEnd();
        }
        switch (action)
        {
            case "c": reply = _command; break;
            case "l": if (double.TryParse(body, NumberStyles.Float, CultureInfo.InvariantCulture, out var level)) Level?.Invoke(Math.Clamp(level, 0, 1)); break;
            case "p": if (!_cancelled && !Paused && body.Trim().Length > 0) Partial?.Invoke(body.Trim()); break;
            case "f": if (!_cancelled && body.Trim().Length > 0) Final?.Invoke(body.Trim()); break;
            case "e":
                // The microphone was refused: forget that it was ever allowed, so the next try shows the window and the prompt again.
                if (body.Trim() is "not-allowed" or "service-not-allowed") try { File.Delete(AllowedMarker); } catch (IOException) { } catch (UnauthorizedAccessException) { }
                if (!_cancelled && !_disposed) Failed?.Invoke(Explain(body.Trim())); break;
            case "g": try { Directory.CreateDirectory(Path.GetDirectoryName(AllowedMarker)!); File.WriteAllText(AllowedMarker, "1"); } catch (IOException) { } catch (UnauthorizedAccessException) { } break;
            case "d": _done.TrySetResult(); break;
        }
        Reply(context, reply, "text/plain; charset=utf-8");
    }

    private static string Explain(string code) => code switch
    {
        "not-allowed" or "service-not-allowed" => "The browser did not allow the microphone. Click Allow in the small T-Rex window, or in the browser's site settings for 127.0.0.1.",
        "audio-capture" => "The browser found no microphone to listen with.",
        "network" => "The browser's speech service could not be reached. Dictation needs the internet.",
        "unsupported" => "This browser has no speech recognition. Use Microsoft Edge or Google Chrome.",
        _ => "The browser's speech recognition stopped: " + code,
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

    private string Page() => PageHtml.Replace("__TOKEN__", _token).Replace("__LANG__", _language);

    private const string PageHtml = """
        <!doctype html><html><head><meta charset="utf-8"><title>T-Rex dictation</title>
        <style>body{font:15px Segoe UI,sans-serif;background:#16181d;color:#e8eaed;margin:0;padding:18px;text-align:center}
        #dot{display:inline-block;width:10px;height:10px;border-radius:5px;background:#e5484d;margin-right:8px}#t{margin-top:10px;opacity:.7;font-size:13px}</style></head>
        <body><div><span id="dot"></span><span id="s">Listening...</span></div><div id="t">Speak. Press Done in T-Rex when you finish.</div>
        <script>
        const base = "/__TOKEN__/";
        const send = (k, v) => fetch(base + k, {method: "POST", body: v}).catch(() => {});
        const SR = window.SpeechRecognition || window.webkitSpeechRecognition;
        let rec = null, stopping = false, paused = false, finished = false;
        function finish() { if (finished) return; finished = true; send("d", "").finally(() => { document.getElementById("s").textContent = "Done"; document.getElementById("t").textContent = "You can close this window."; window.close(); }); }
        if (!SR) { send("e", "unsupported"); finish(); }
        else {
          rec = new SR(); rec.lang = "__LANG__"; rec.continuous = true; rec.interimResults = true;
          rec.onresult = e => {
            let interim = "";
            for (let i = e.resultIndex; i < e.results.length; i++) {
              const r = e.results[i];
              if (r.isFinal) send("f", r[0].transcript); else interim += r[0].transcript;
            }
            send("p", interim);
          };
          rec.onerror = e => { if (e.error !== "no-speech" && e.error !== "aborted") send("e", e.error); };
          rec.onend = () => { if (stopping) finish(); else if (!paused) { try { rec.start(); } catch (x) {} } };
          try { rec.start(); } catch (x) { send("e", String(x)); }
          setInterval(() => fetch(base + "c").then(r => r.text()).then(c => {
            if (c === "stop" && !stopping) { stopping = true; try { rec.stop(); } catch (x) { finish(); } setTimeout(finish, 3000); }
            else if (c === "pause" && !paused) { paused = true; try { rec.stop(); } catch (x) {} }
            else if (c === "resume" && paused) { paused = false; try { rec.start(); } catch (x) {} }
          }).catch(() => {}), 250);
          navigator.mediaDevices.getUserMedia({audio: true}).then(s => {
            send("g", "");
            const c = new AudioContext(), a = c.createAnalyser(), d = new Uint8Array(a.fftSize);
            c.createMediaStreamSource(s).connect(a);
            setInterval(() => { a.getByteTimeDomainData(d); let m = 0; for (const v of d) m = Math.max(m, Math.abs(v - 128)); send("l", String(Math.min(1, m / 64))); }, 120);
          }).catch(() => {});
        }
        </script></body></html>
        """;

    public void Pause() { Paused = true; _command = "pause"; }
    public void Resume() { Paused = false; _command = "resume"; }

    public async Task StopAsync()
    {
        _command = "stop";
        await Task.WhenAny(_done.Task, Task.Delay(5000)).ConfigureAwait(false);
        Close();
    }

    public void Cancel()
    {
        _cancelled = true;
        _command = "stop";
        _ = Task.Delay(800).ContinueWith(_ => Close(), TaskScheduler.Default);
    }

    public void Dispose() { _disposed = true; _command = "stop"; _ = Task.Delay(800).ContinueWith(_ => Close(), TaskScheduler.Default); }

    private void Close()
    {
        try { _http?.Close(); } catch (Exception ex) when (ex is ObjectDisposedException or HttpListenerException) { }
        // The page closes its own window when it finishes; a window that didn't is closed with the browser it belongs to, so the
        // microphone is released.
        var process = _process;
        _process = null;
        if (process is not null)
            _ = Task.Delay(1500).ContinueWith(_ =>
            {
                try { if (!process.HasExited) process.Kill(entireProcessTree: true); }
                catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception) { }
                process.Dispose();
            }, TaskScheduler.Default);
    }
}
