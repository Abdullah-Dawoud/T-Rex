using System.Diagnostics;
using System.Globalization;

namespace Trex.Desktop.Ui;

/// <summary>One dictation session: speech in, text out. Windows dictation is heard by the browser's speech service; the other recognizers are local.</summary>
public interface IDictation : IDisposable
{
    /// <summary>Microphone level 0 to 1, a few times a second. Raised on a background thread.</summary>
    event Action<double>? Level;
    /// <summary>Words recognised so far in the current phrase, before they are final. Raised on a background thread.</summary>
    event Action<string>? Partial;
    /// <summary>A finished phrase to add to the text. Raised on a background thread.</summary>
    event Action<string>? Final;
    event Action<string>? Failed;
    bool Paused { get; }
    void Start();
    void Pause();
    void Resume();
    /// <summary>Ends the recording. Any phrase still being recognised is delivered through <see cref="Final"/> first.</summary>
    Task StopAsync();
    /// <summary>Ends the recording and drops everything that was not delivered.</summary>
    void Cancel();
}

public static class DictationFactory
{
    /// <summary>
    /// Windows uses the built-in Windows speech recognizer (offline, live level and partial words).
    /// macOS and Linux record with FFmpeg and transcribe with a whisper.cpp binary and model the person installed, when both are there;
    /// otherwise the reason is returned so the button can explain exactly what is missing.
    /// </summary>
    /// <summary>Test seam: replaces the recognizer so the strip, pause and finish steps can be driven without a microphone.</summary>
    internal static Func<CultureInfo, (IDictation? Dictation, string Problem)>? Override { get; set; }

    [System.Runtime.InteropServices.DllImport("winmm.dll")] private static extern uint waveInGetNumDevs();

    /// <summary>
    /// True when this computer has no audio input at all (Windows: no capture device is listed). The microphone button is then left out of the
    /// composer instead of failing when pressed; it returns by itself once a microphone is plugged in. Elsewhere T-Rex cannot tell cheaply, so
    /// the button stays and explains the problem when pressed.
    /// </summary>
    internal static bool NoMicrophone
    {
        get
        {
            if (Override is not null || !OperatingSystem.IsWindows()) return false;
            try { if (waveInGetNumDevs() == 0) return true; }
            catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException) { return false; }
            // A microphone but nothing to understand it: no Windows recognizer for either language. The button would only say so when
            // pressed, so it is left out. The recognizers are asked once; a speech pack installed later shows up at the next start.
            return false;
        }
    }

    public static (IDictation? Dictation, string Problem) Create(CultureInfo culture)
    {
        if (Override is { } custom) return custom(culture);
        try
        {
            if (OperatingSystem.IsWindows() && DictationHelp.WindowsPrivacyProblem() is { Length: > 0 } privacy) return (null, privacy);
            // Every system: the browser's own speech recognition (Edge or Chrome). The old Windows desktop recognizer wrote wrong words and has no Arabic.
            var (browser, browserProblem) = BrowserDictation.TryCreate(culture);
            if (browser is not null) return (browser, "");
            if (OperatingSystem.IsWindows()) return (null, browserProblem);
            // macOS and Linux without Edge or Chrome: FFmpeg and a whisper.cpp the person already installed themselves.
            var (cli, cliProblem) = FfmpegWhisperDictation.TryCreate();
            return cli is not null ? (cli, "") : (null, cliProblem);
        }
        // Any failure becomes a message the user can read; the button never fails silently.
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            return (null, DictationHelp.Explain(ex));
        }
    }
}

/// <summary>Plain-language reasons for dictation problems, with the Windows setting that fixes each one.</summary>
public static class DictationHelp
{
    public const string SoundSettings = "Open Windows Settings > System > Sound > Input and choose your microphone (speak and watch the bar move).";

    /// <summary>The message shown when the microphone is turned off for desktop apps in Windows privacy settings; empty when it is allowed.</summary>
    public static string WindowsPrivacyProblem()
    {
        if (!OperatingSystem.IsWindows()) return "";
#pragma warning disable CA1416
        try
        {
            foreach (var hive in new[] { Microsoft.Win32.Registry.CurrentUser, Microsoft.Win32.Registry.LocalMachine })
            {
                using var key = hive.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\CapabilityAccessManager\ConsentStore\microphone")
                    ?? hive.OpenSubKey(@"SOFTWARE\Microsoft\Windows\CurrentVersion\CapabilityAccessManager\ConsentStore\microphone");
                if (key?.GetValue("Value") is string value && value.Equals("Deny", StringComparison.OrdinalIgnoreCase))
                    return "Windows blocks microphone access. Open Settings > Privacy & security > Microphone, turn on \"Microphone access\" and \"Let desktop apps access your microphone\", then try again.";
            }
        }
        catch (Exception ex) when (ex is System.Security.SecurityException or UnauthorizedAccessException or IOException) { }
#pragma warning restore CA1416
        return "";
    }

    /// <summary>Turns any startup failure into one readable sentence.</summary>
    public static string Explain(Exception ex) => ex switch
    {
        InvalidOperationException when ex.Message.Contains("No Windows speech recognizer", StringComparison.OrdinalIgnoreCase) => ex.Message,
        InvalidOperationException when ex.Message.Contains("audio", StringComparison.OrdinalIgnoreCase) || ex.Message.Contains("device", StringComparison.OrdinalIgnoreCase)
            => "No microphone was found or it is in use by another program. Plug one in or close the other program. " + SoundSettings,
        System.Runtime.InteropServices.COMException => "Windows speech recognition could not start (" + ex.Message.Trim() + "). " + SoundSettings,
        FileNotFoundException or TypeInitializationException => "The Windows speech component is missing from this installation: " + ex.Message,
        UnauthorizedAccessException => "Windows denied microphone access. Open Settings > Privacy & security > Microphone and allow desktop apps.",
        _ => "Dictation could not start: " + ex.Message + " " + SoundSettings,
    };
}

/// <summary>Windows: System.Speech with the dictation grammar. Pause stops recognition; resume continues into the same text.</summary>
internal sealed class WindowsDictation : IDictation
{
#pragma warning disable CA1416 // guarded by DictationFactory (Windows only)
    private readonly System.Speech.Recognition.SpeechRecognitionEngine _engine;
    private bool _running, _cancelled, _disposed;

    public event Action<double>? Level;
    public event Action<string>? Partial;
    public event Action<string>? Final;
    public event Action<string>? Failed;
    public bool Paused { get; private set; }

    public WindowsDictation(string language, CultureInfo culture)
    {
        // The language the user chose, and nothing else: a recognizer for another language would hear the words as noise.
        var recognizers = System.Speech.Recognition.SpeechRecognitionEngine.InstalledRecognizers();
        var info = recognizers.FirstOrDefault(item => item.Culture.TwoLetterISOLanguageName.Equals(language, StringComparison.OrdinalIgnoreCase))
            ?? throw new InvalidOperationException("No Windows speech recognizer is installed for " + (language == "ar" ? "Arabic" : "English")
                + ". Add the language in Windows Settings > Time & language > Speech, or use the T-Rex speech model.");
        _engine = new System.Speech.Recognition.SpeechRecognitionEngine(info);
        _engine.LoadGrammar(new System.Speech.Recognition.DictationGrammar());
        _engine.SetInputToDefaultAudioDevice();
        _engine.AudioLevelUpdated += (_, e) => { if (e.AudioLevel > 0) _heardSound = true; Level?.Invoke(Math.Clamp(e.AudioLevel / 100.0, 0, 1)); };
        _engine.SpeechHypothesized += (_, e) => Partial?.Invoke(e.Result.Text);
        _engine.SpeechRecognized += (_, e) => { if (!_cancelled && e.Result.Text.Length > 0) Final?.Invoke(e.Result.Text); };
        _engine.RecognizeCompleted += (_, e) => { if (e.Error is { } error && !_cancelled) Failed?.Invoke(error.Message); };
    }

    private volatile bool _heardSound;

    /// <summary>
    /// True when Windows itself has a speech recognizer for this language. That recognizer is free, already installed and needs no model,
    /// but it only exists for the languages whose speech pack is installed, so the caller asks before choosing it.
    /// </summary>
    public static bool CanRecognize(string language)
    {
        if (!OperatingSystem.IsWindows() || language is not ("ar" or "en")) return false;
#pragma warning disable CA1416 // guarded above
        try
        {
            return System.Speech.Recognition.SpeechRecognitionEngine.InstalledRecognizers()
                .Any(item => item.Culture.TwoLetterISOLanguageName.Equals(language, StringComparison.OrdinalIgnoreCase));
        }
        catch (Exception ex) when (ex is not OutOfMemoryException) { return false; }
#pragma warning restore CA1416
    }

    public void Start()
    {
        _running = true;
        _engine.RecognizeAsync(System.Speech.Recognition.RecognizeMode.Multiple);
        // A muted, wrong or blocked microphone raises no error: it just delivers silence. Say so after a few seconds.
        _ = Task.Delay(4000).ContinueWith(_ =>
        {
            if (_running && !_heardSound && !Paused && !_cancelled && !_disposed)
                Failed?.Invoke("T-Rex hears no sound from the microphone. " + DictationHelp.SoundSettings + " Also check that the microphone is not muted and that Windows Privacy > Microphone is on.");
        }, TaskScheduler.Default);
    }

    public void Pause()
    {
        if (!_running || Paused) return;
        Paused = true;
        _engine.RecognizeAsyncStop();
    }

    public void Resume()
    {
        if (!_running || !Paused) return;
        Paused = false;
        _engine.RecognizeAsync(System.Speech.Recognition.RecognizeMode.Multiple);
    }

    public Task StopAsync()
    {
        if (!_running) return Task.CompletedTask;
        _running = false;
        // RecognizeAsyncStop finishes the phrase in progress and raises SpeechRecognized for it before completing.
        var done = new TaskCompletionSource();
        void Completed(object? sender, System.Speech.Recognition.RecognizeCompletedEventArgs e) { _engine.RecognizeCompleted -= Completed; done.TrySetResult(); }
        _engine.RecognizeCompleted += Completed;
        if (Paused) { done.TrySetResult(); return done.Task; }
        _engine.RecognizeAsyncStop();
        return Task.WhenAny(done.Task, Task.Delay(3000));
    }

    public void Cancel()
    {
        _cancelled = true; _running = false;
        try { _engine.RecognizeAsyncCancel(); } catch (InvalidOperationException) { }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        Cancel();
        _engine.Dispose();
    }
#pragma warning restore CA1416
}

/// <summary>macOS and Linux: FFmpeg records 16 kHz mono audio; a local whisper.cpp transcribes it when recording stops. No live words, no upload.</summary>
internal sealed class FfmpegWhisperDictation : IDictation
{
    private readonly string _ffmpeg, _whisper, _model;
    private readonly string _folder = Path.Combine(Path.GetTempPath(), "trex-dictation-" + Guid.NewGuid().ToString("N"));
    private Process? _recorder;
    private int _segment;
    private readonly List<string> _segments = [];
    private bool _cancelled;

    public event Action<double>? Level;
    public event Action<string>? Partial;
    public event Action<string>? Final;
    public event Action<string>? Failed;
    public bool Paused { get; private set; }

    private FfmpegWhisperDictation(string ffmpeg, string whisper, string model) { _ffmpeg = ffmpeg; _whisper = whisper; _model = model; }

    public static (IDictation? Dictation, string Problem) TryCreate()
    {
        var ffmpeg = Find("ffmpeg");
        if (ffmpeg is null) return (null, "Dictation needs FFmpeg to record the microphone. Install it (winget install ffmpeg on Windows, brew install ffmpeg on macOS, or your package manager), then try again.");
        var whisper = Find("whisper-cli") ?? Find("whisper-cpp") ?? Find("main-whisper") ?? Find("whisper") ?? Environment.GetEnvironmentVariable("TREX_WHISPER_BIN");
        if (whisper is null || !File.Exists(whisper) && Find(whisper) is null)
            return (null, "Dictation needs whisper.cpp for offline transcription. Install it (brew install whisper-cpp, or a release build of whisper.cpp on Windows) and put a model such as ggml-base.en.bin in %LOCALAPPDATA%\\Trex\\whisper (Windows) or ~/.cache/whisper.");
        var model = Environment.GetEnvironmentVariable("TREX_WHISPER_MODEL");
        if (string.IsNullOrWhiteSpace(model) || !File.Exists(model))
        {
            var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            var local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            model = new[] { "ggml-small-q5_1.bin", "ggml-base.en.bin", "ggml-base.bin", "ggml-small.en.bin", "ggml-small.bin", "ggml-tiny.en.bin" }
                .SelectMany(name => new[] { Path.Combine(home, ".cache", "whisper", name), Path.Combine(home, ".local", "share", "whisper", name), Path.Combine(home, "whisper", name),
                    Path.Combine(local, "Trex", "whisper", name) })
                .FirstOrDefault(File.Exists);
        }
        if (model is null) return (null, "Dictation needs a whisper model file. Download ggml-base.en.bin to ~/.cache/whisper/ or set TREX_WHISPER_MODEL to its path.");
        string? device = null;
        if (OperatingSystem.IsWindows())
        {
            device = FirstDirectShowMicrophone(ffmpeg);
            if (device is null) return (null, "FFmpeg lists no microphone. Plug one in and allow Windows Privacy > Microphone for desktop apps. " + DictationHelp.SoundSettings);
        }
        return (new FfmpegWhisperDictation(ffmpeg, whisper, model) { _device = device }, "");
    }

    internal static string? FindProgram(string name) => Find(name);

    /// <summary>
    /// The platform's program lookup, set once at startup. It searches PATH, the user's login-shell PATH (read once, because an app
    /// started from the Dock or a desktop entry gets a minimal PATH) and the documented install locations such as /opt/homebrew/bin,
    /// /usr/local/bin and ~/.local/bin. Null in tests and tools that never set it; the PATH scan below still runs.
    /// </summary>
    internal static Func<string, string?>? Locator { get; set; }

    private static string? Find(string name)
    {
        try { if (Locator?.Invoke(name) is { } located) return located; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or InvalidOperationException) { }
        var suffixes = OperatingSystem.IsWindows() ? new[] { ".exe", ".cmd", "" } : new[] { "" };
        foreach (var directory in (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
            foreach (var suffix in suffixes)
            {
                try { var candidate = Path.Combine(directory, name + suffix); if (File.Exists(candidate)) return candidate; }
                catch (ArgumentException) { }
            }
        return null;
    }

    /// <summary>The first audio capture device FFmpeg lists for DirectShow (the default microphone is normally first). Null when none is listed.</summary>
    internal static string? FirstDirectShowMicrophone(string ffmpeg)
    {
        try
        {
            var info = new ProcessStartInfo(ffmpeg) { RedirectStandardError = true, RedirectStandardOutput = true, UseShellExecute = false, CreateNoWindow = true };
            foreach (var argument in new[] { "-hide_banner", "-list_devices", "true", "-f", "dshow", "-i", "dummy" }) info.ArgumentList.Add(argument);
            using var process = Process.Start(info);
            if (process is null) return null;
            var errors = process.StandardError.ReadToEndAsync();
            if (!process.WaitForExit(8000)) { try { process.Kill(true); } catch (InvalidOperationException) { } }
            return ParseDirectShowMicrophone(DeviceListing(errors));
        }
        catch (Exception ex) when (ex is IOException or InvalidOperationException or System.ComponentModel.Win32Exception) { return null; }
    }

    /// <summary>
    /// FFmpeg's device listing, or empty when the read failed or did not finish in time. A failed read means "no microphone found",
    /// never an unhandled exception (a blocking wait on a faulted task throws AggregateException).
    /// </summary>
    internal static string DeviceListing(Task<string> read)
    {
        try { read.Wait(2000); } catch (AggregateException) { }
        return read.IsCompletedSuccessfully ? read.Result : "";
    }

    /// <summary>Reads FFmpeg's device list ("Name" (audio)) and returns the first audio device name.</summary>
    internal static string? ParseDirectShowMicrophone(string listing)
    {
        foreach (var line in listing.Split('\n'))
        {
            var match = System.Text.RegularExpressions.Regex.Match(line, "\"(?<name>[^\"]+)\"\\s+\\(audio\\)");
            if (match.Success) return match.Groups["name"].Value;
        }
        return null;
    }

    private string[] InputArguments() => OperatingSystem.IsWindows() ? ["-f", "dshow", "-i", "audio=" + (_device ?? "default")]
        : OperatingSystem.IsMacOS() ? ["-f", "avfoundation", "-i", ":default"] : ["-f", "pulse", "-i", "default"];

    private string? _device;

    public void Start()
    {
        CreatePrivateFolder(_folder);
        StartSegment();
    }

    /// <summary>
    /// Recorded audio is private. The folder is created for this account only, so a predictable temp path is never readable by
    /// another account on a shared machine; Windows keeps the user's own ACL instead of a POSIX mode.
    /// </summary>
    internal static void CreatePrivateFolder(string folder)
    {
        Directory.CreateDirectory(folder);
        if (!OperatingSystem.IsWindows())
            File.SetUnixFileMode(folder, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
    }

    /// <summary>Creates a segment file 0600 before the recorder writes to it, so the audio is never briefly world-readable.</summary>
    internal static void CreatePrivateFile(string file)
    {
        using (var stream = new FileStream(file, FileMode.Create, FileAccess.Write, FileShare.ReadWrite)) stream.SetLength(0);
        if (!OperatingSystem.IsWindows()) File.SetUnixFileMode(file, UnixFileMode.UserRead | UnixFileMode.UserWrite);
    }

    private void StartSegment()
    {
        var file = Path.Combine(_folder, $"part{_segment++}.wav");
        CreatePrivateFile(file);
        _segments.Add(file);
        var info = new ProcessStartInfo(_ffmpeg) { RedirectStandardInput = true, RedirectStandardError = true, RedirectStandardOutput = true, UseShellExecute = false, CreateNoWindow = true };
        foreach (var argument in new[] { "-hide_banner", "-loglevel", "error", "-y" }.Concat(InputArguments()).Concat(["-ac", "1", "-ar", "16000", file])) info.ArgumentList.Add(argument);
        _recorder = Process.Start(info) ?? throw new InvalidOperationException("FFmpeg could not start.");
        // FFmpeg does not report a level; a soft pulse shows that recording is on.
        _ = Task.Run(async () =>
        {
            var phase = 0.0;
            while (_recorder is { HasExited: false } && !Paused) { phase += 0.7; Level?.Invoke(0.35 + 0.25 * Math.Sin(phase)); await Task.Delay(120).ConfigureAwait(false); }
        });
    }

    private async Task EndSegmentAsync()
    {
        if (_recorder is not { } recorder) return;
        _recorder = null;
        try
        {
            if (!recorder.HasExited) { await recorder.StandardInput.WriteAsync("q").ConfigureAwait(false); await recorder.StandardInput.FlushAsync().ConfigureAwait(false); }
            if (!recorder.WaitForExit(4000)) recorder.Kill(true);
        }
        catch (Exception ex) when (ex is IOException or InvalidOperationException) { }
        finally { recorder.Dispose(); }
    }

    public void Pause() { if (Paused) return; Paused = true; _ = EndSegmentAsync(); }
    public void Resume() { if (!Paused) return; Paused = false; StartSegment(); }

    public async Task StopAsync()
    {
        await EndSegmentAsync().ConfigureAwait(false);
        if (_cancelled) return;
        Partial?.Invoke("Transcribing...");
        foreach (var file in _segments.Where(File.Exists))
        {
            var text = await TranscribeAsync(file).ConfigureAwait(false);
            if (_cancelled) return;
            if (text.Length > 0) Final?.Invoke(text);
        }
        Partial?.Invoke("");
        Cleanup();
    }

    private async Task<string> TranscribeAsync(string file)
    {
        var info = new ProcessStartInfo(_whisper) { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false, CreateNoWindow = true };
        foreach (var argument in new[] { "-m", _model, "-f", file, "-nt", "-np" }) info.ArgumentList.Add(argument);
        try
        {
            using var process = Process.Start(info) ?? throw new InvalidOperationException("whisper could not start.");
            var output = await process.StandardOutput.ReadToEndAsync().ConfigureAwait(false);
            await process.WaitForExitAsync().ConfigureAwait(false);
            return string.Join(' ', output.Split('\n').Select(line => line.Trim()).Where(line => line.Length > 0 && !line.StartsWith('['))).Trim();
        }
        catch (Exception ex) when (ex is InvalidOperationException or IOException or System.ComponentModel.Win32Exception)
        {
            Failed?.Invoke("Transcription failed: " + ex.Message);
            return "";
        }
    }

    public void Cancel() { _cancelled = true; _ = EndSegmentAsync().ContinueWith(_ => Cleanup(), TaskScheduler.Default); }

    private void Cleanup()
    {
        try { if (Directory.Exists(_folder)) Directory.Delete(_folder, true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
    }

    public void Dispose() { Cancel(); }
}
