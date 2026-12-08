using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;

namespace Trex.Desktop.Ui;

/// <summary>Dictation settings shared by the engine and the dictation bar.</summary>
public static class DictationOptions
{
    /// <summary>Spoken language: "auto" (Whisper detects it), "en" or "ar".</summary>
    public static volatile string Language = "auto";

    /// <summary>Folder that holds the Whisper model (%LOCALAPPDATA%\Trex\runtimes\whisper). Set at startup.</summary>
    public static string ModelFolder { get; set; } = Path.Combine(Path.GetTempPath(), "trex-whisper");

    public static readonly IReadOnlyList<(string Code, string Label)> Languages = [("auto", "Auto"), ("en", "English"), ("ar", "Arabic")];

    public static string Next(string current)
    {
        var index = 0;
        for (var i = 0; i < Languages.Count; i++) if (Languages[i].Code == current) index = i;
        return Languages[(index + 1) % Languages.Count].Code;
    }

    public static string LabelOf(string code) => Languages.FirstOrDefault(item => item.Code == code).Label ?? "Auto";
}

/// <summary>16 kHz, 16-bit, mono PCM: the one audio format speech recognition gets. Pure code, no platform calls.</summary>
public static class WavAudio
{
    public const int SampleRate = 16000;

    public static byte[] ToWav(short[] pcm, int rate = SampleRate)
    {
        using var stream = new MemoryStream(44 + pcm.Length * 2);
        using var writer = new BinaryWriter(stream, Encoding.ASCII, leaveOpen: true);
        writer.Write("RIFF"u8); writer.Write(36 + pcm.Length * 2); writer.Write("WAVE"u8);
        writer.Write("fmt "u8); writer.Write(16); writer.Write((short)1); writer.Write((short)1); writer.Write(rate); writer.Write(rate * 2); writer.Write((short)2); writer.Write((short)16);
        writer.Write("data"u8); writer.Write(pcm.Length * 2);
        foreach (var sample in pcm) writer.Write(sample);
        writer.Flush();
        return stream.ToArray();
    }

    /// <summary>Reads a PCM WAV file (8 or 16 bit are not converted here: 16-bit only) and reports its rate and channel count.</summary>
    public static short[] ReadWav(byte[] bytes, out int rate, out int channels)
    {
        rate = SampleRate; channels = 1;
        if (bytes.Length < 12 || Encoding.ASCII.GetString(bytes, 0, 4) != "RIFF") return [];
        var position = 12;
        while (position + 8 <= bytes.Length)
        {
            var id = Encoding.ASCII.GetString(bytes, position, 4);
            var size = BitConverter.ToInt32(bytes, position + 4);
            var body = position + 8;
            if (id == "fmt " && body + 16 <= bytes.Length) { channels = BitConverter.ToInt16(bytes, body + 2); rate = BitConverter.ToInt32(bytes, body + 4); }
            else if (id == "data")
            {
                // A recorder that was stopped abruptly may leave a data size of 0 or too large: use what is there.
                var length = size <= 0 || body + size > bytes.Length ? bytes.Length - body : size;
                var samples = new short[length / 2];
                Buffer.BlockCopy(bytes, body, samples, 0, samples.Length * 2);
                return samples;
            }
            position = body + size + (size & 1);
        }
        return [];
    }

    /// <summary>Mixes to mono and resamples (linear) to 16 kHz when the source is anything else.</summary>
    public static short[] ToMono16k(short[] pcm, int rate, int channels)
    {
        channels = Math.Max(1, channels);
        var frames = pcm.Length / channels;
        var mono = new float[frames];
        for (var i = 0; i < frames; i++)
        {
            var sum = 0;
            for (var c = 0; c < channels; c++) sum += pcm[i * channels + c];
            mono[i] = sum / (float)channels;
        }
        if (rate == SampleRate || rate <= 0) return mono.Select(value => (short)Math.Clamp(value, short.MinValue, short.MaxValue)).ToArray();
        var outLength = (int)((long)frames * SampleRate / rate);
        var result = new short[outLength];
        for (var i = 0; i < outLength; i++)
        {
            var source = i * (double)rate / SampleRate;
            var index = (int)source;
            var next = Math.Min(index + 1, frames - 1);
            var fraction = (float)(source - index);
            result[i] = (short)Math.Clamp(mono[Math.Min(index, frames - 1)] * (1 - fraction) + mono[next] * fraction, short.MinValue, short.MaxValue);
        }
        return result;
    }

    /// <summary>
    /// Cuts the quiet audio before and after the speech (keeping a short pad) and returns an empty array when nothing was said.
    /// Recognizers invent words from silence and noise, so "nothing" must stay "nothing".
    /// </summary>
    public static short[] TrimSilence(short[] pcm, int rate = SampleRate, int padMs = 200, double minimumSpeechSeconds = 0.25)
    {
        var frame = rate / 50; // 20 ms
        var count = pcm.Length / frame;
        if (count == 0) return [];
        var levels = new double[count];
        for (var f = 0; f < count; f++)
        {
            double sum = 0;
            for (var i = 0; i < frame; i++) { var value = pcm[f * frame + i] / 32768.0; sum += value * value; }
            levels[f] = Math.Sqrt(sum / frame);
        }
        var loud = levels.OrderByDescending(level => level).Take(Math.Max(1, count / 10)).Average();
        // Speech sits well above the room: a fraction of the loud frames, never below an absolute floor (about -46 dBFS).
        var threshold = Math.Max(0.005, loud * 0.12);
        int first = -1, last = -1, speechFrames = 0;
        for (var f = 0; f < count; f++)
            if (levels[f] >= threshold) { if (first < 0) first = f; last = f; speechFrames++; }
        if (first < 0 || speechFrames * frame < minimumSpeechSeconds * rate || loud < 0.01) return [];
        var pad = padMs * rate / 1000;
        var start = Math.Max(0, first * frame - pad);
        var end = Math.Min(pcm.Length, (last + 1) * frame + pad);
        return pcm[start..end];
    }

    /// <summary>Brings the peak to about 90 % of full scale (at most 8 times louder) so a quiet microphone is still heard.</summary>
    public static short[] Normalize(short[] pcm)
    {
        var peak = pcm.Length == 0 ? 0 : pcm.Max(sample => Math.Abs((int)sample));
        if (peak < 200) return pcm;
        var gain = Math.Min(8.0, 0.9 * short.MaxValue / peak);
        if (gain <= 1.05) return pcm;
        return pcm.Select(sample => (short)Math.Clamp(sample * gain, short.MinValue, short.MaxValue)).ToArray();
    }
}

/// <summary>Records microphone audio as 16 kHz mono PCM.</summary>
internal interface IPcmRecorder : IDisposable
{
    event Action<double>? Level;
    bool Paused { get; }
    void Start();
    void Pause();
    void Resume();
    /// <summary>Stops recording and returns everything captured (16 kHz, mono, 16-bit).</summary>
    Task<short[]> StopAsync();
    void Cancel();
}

/// <summary>Windows: the multimedia waveIn API recorded directly at 16 kHz mono. No COM, no extra program, nothing to install.</summary>
internal sealed class WaveInRecorder : IPcmRecorder
{
    private const uint WaveMapper = 0xFFFFFFFF, WhdrDone = 1;
    private const int BufferCount = 6, BufferBytes = 3200; // 6 x 100 ms
    private const int HeaderSize = 48;

    [StructLayout(LayoutKind.Sequential)]
    private struct WaveFormat { public ushort Tag, Channels; public uint SamplesPerSec, AvgBytesPerSec; public ushort BlockAlign, BitsPerSample, Size; }

    [StructLayout(LayoutKind.Sequential)]
    private struct WaveHeader { public IntPtr Data; public uint BufferLength, BytesRecorded; public IntPtr User; public uint Flags, Loops; public IntPtr Next, Reserved; }

    [DllImport("winmm.dll")] private static extern uint waveInOpen(out IntPtr handle, uint device, ref WaveFormat format, IntPtr callback, IntPtr instance, uint flags);
    [DllImport("winmm.dll")] private static extern uint waveInPrepareHeader(IntPtr handle, IntPtr header, uint size);
    [DllImport("winmm.dll")] private static extern uint waveInUnprepareHeader(IntPtr handle, IntPtr header, uint size);
    [DllImport("winmm.dll")] private static extern uint waveInAddBuffer(IntPtr handle, IntPtr header, uint size);
    [DllImport("winmm.dll")] private static extern uint waveInStart(IntPtr handle);
    [DllImport("winmm.dll")] private static extern uint waveInStop(IntPtr handle);
    [DllImport("winmm.dll")] private static extern uint waveInReset(IntPtr handle);
    [DllImport("winmm.dll")] private static extern uint waveInClose(IntPtr handle);

    private IntPtr _handle;
    private readonly IntPtr[] _headers = new IntPtr[BufferCount];
    private readonly IntPtr[] _buffers = new IntPtr[BufferCount];
    private readonly List<short> _samples = [];
    private readonly object _gate = new();
    private Thread? _thread;
    private volatile bool _running, _paused, _disposed;

    public event Action<double>? Level;
    public bool Paused => _paused;

    public void Start()
    {
        if (!OperatingSystem.IsWindows()) throw new PlatformNotSupportedException("waveIn is Windows only.");
        var format = new WaveFormat { Tag = 1, Channels = 1, SamplesPerSec = 16000, AvgBytesPerSec = 32000, BlockAlign = 2, BitsPerSample = 16, Size = 0 };
        var result = waveInOpen(out _handle, WaveMapper, ref format, IntPtr.Zero, IntPtr.Zero, 0);
        if (result != 0) throw new InvalidOperationException($"No microphone (audio device) could be opened (error {result}). It may be missing, disabled in Windows privacy settings, or used by another program.");
        for (var i = 0; i < BufferCount; i++)
        {
            _buffers[i] = Marshal.AllocHGlobal(BufferBytes);
            _headers[i] = Marshal.AllocHGlobal(HeaderSize);
            Marshal.StructureToPtr(new WaveHeader { Data = _buffers[i], BufferLength = BufferBytes }, _headers[i], false);
            waveInPrepareHeader(_handle, _headers[i], HeaderSize);
            waveInAddBuffer(_handle, _headers[i], HeaderSize);
        }
        _running = true;
        if (waveInStart(_handle) != 0) { Release(); throw new InvalidOperationException("The microphone (audio device) did not start."); }
        _thread = new Thread(Pump) { IsBackground = true, Name = "T-Rex microphone" };
        _thread.Start();
    }

    private void Pump()
    {
        while (_running)
        {
            Drain(requeue: true);
            Thread.Sleep(20);
        }
    }

    private void Drain(bool requeue)
    {
        for (var i = 0; i < BufferCount; i++)
        {
            if (_headers[i] == IntPtr.Zero) continue;
            var header = Marshal.PtrToStructure<WaveHeader>(_headers[i]);
            if ((header.Flags & WhdrDone) == 0) continue;
            var bytes = (int)header.BytesRecorded;
            if (bytes > 0)
            {
                var chunk = new short[bytes / 2];
                Marshal.Copy(_buffers[i], chunk, 0, chunk.Length);
                if (!_paused) lock (_gate) _samples.AddRange(chunk);
                double sum = 0;
                foreach (var sample in chunk) { var value = sample / 32768.0; sum += value * value; }
                Level?.Invoke(_paused ? 0 : Math.Clamp(Math.Sqrt(sum / Math.Max(1, chunk.Length)) * 6, 0, 1));
            }
            if (requeue && _running) waveInAddBuffer(_handle, _headers[i], HeaderSize);
            else
            {
                // Mark it consumed so a final drain does not read it twice.
                var cleared = header; cleared.Flags &= ~WhdrDone; cleared.BytesRecorded = 0;
                Marshal.StructureToPtr(cleared, _headers[i], false);
            }
        }
    }

    public void Pause() => _paused = true;
    public void Resume() => _paused = false;

    public Task<short[]> StopAsync() => Task.Run(() =>
    {
        Finish();
        lock (_gate) return _samples.ToArray();
    });

    public void Cancel() { Finish(); lock (_gate) _samples.Clear(); }

    private void Finish()
    {
        if (!_running && _handle == IntPtr.Zero) return;
        _running = false;
        _thread?.Join(1000);
        if (_handle != IntPtr.Zero)
        {
            waveInStop(_handle);
            waveInReset(_handle); // returns the buffer being filled, marked done
            Drain(requeue: false);
        }
        Release();
    }

    private void Release()
    {
        if (_handle != IntPtr.Zero)
        {
            for (var i = 0; i < BufferCount; i++) if (_headers[i] != IntPtr.Zero) waveInUnprepareHeader(_handle, _headers[i], HeaderSize);
            waveInClose(_handle);
            _handle = IntPtr.Zero;
        }
        for (var i = 0; i < BufferCount; i++)
        {
            if (_headers[i] != IntPtr.Zero) { Marshal.FreeHGlobal(_headers[i]); _headers[i] = IntPtr.Zero; }
            if (_buffers[i] != IntPtr.Zero) { Marshal.FreeHGlobal(_buffers[i]); _buffers[i] = IntPtr.Zero; }
        }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        Finish();
    }
}

/// <summary>macOS and Linux: FFmpeg records 16 kHz mono WAV (avfoundation or pulse). Pause ends a part; Stop joins the parts.</summary>
internal sealed class FfmpegRecorder : IPcmRecorder
{
    private readonly string _ffmpeg;
    private readonly string _folder = Path.Combine(Path.GetTempPath(), "trex-mic-" + Guid.NewGuid().ToString("N"));
    private readonly List<string> _parts = [];
    private Process? _process;
    private volatile bool _paused;

    public FfmpegRecorder(string ffmpeg) => _ffmpeg = ffmpeg;

    public event Action<double>? Level;
    public bool Paused => _paused;

    public static string? Locate() => FfmpegWhisperDictation.FindProgram("ffmpeg");

    public void Start() { Directory.CreateDirectory(_folder); StartPart(); }

    private void StartPart()
    {
        var file = Path.Combine(_folder, $"part{_parts.Count}.wav");
        _parts.Add(file);
        var input = OperatingSystem.IsMacOS() ? new[] { "-f", "avfoundation", "-i", ":default" } : new[] { "-f", "pulse", "-i", "default" };
        var info = new ProcessStartInfo(_ffmpeg) { RedirectStandardInput = true, RedirectStandardError = true, RedirectStandardOutput = true, UseShellExecute = false, CreateNoWindow = true };
        foreach (var argument in new[] { "-hide_banner", "-loglevel", "error", "-y" }.Concat(input).Concat(["-ac", "1", "-ar", "16000", "-c:a", "pcm_s16le", file])) info.ArgumentList.Add(argument);
        _process = Process.Start(info) ?? throw new InvalidOperationException("FFmpeg could not start the microphone (audio device).");
        var started = _process;
        _ = Task.Run(async () =>
        {
            var phase = 0.0;
            while (!started.HasExited) { phase += 0.7; Level?.Invoke(0.35 + 0.25 * Math.Sin(phase)); await Task.Delay(120).ConfigureAwait(false); }
        });
    }

    private async Task EndPartAsync()
    {
        if (_process is not { } process) return;
        _process = null;
        try
        {
            if (!process.HasExited) { await process.StandardInput.WriteAsync("q").ConfigureAwait(false); await process.StandardInput.FlushAsync().ConfigureAwait(false); }
            if (!process.WaitForExit(4000)) process.Kill(true);
        }
        catch (Exception ex) when (ex is IOException or InvalidOperationException) { }
        finally { process.Dispose(); }
    }

    public void Pause() { if (_paused) return; _paused = true; _ = EndPartAsync(); }
    public void Resume() { if (!_paused) return; _paused = false; StartPart(); }

    public async Task<short[]> StopAsync()
    {
        await EndPartAsync().ConfigureAwait(false);
        var all = new List<short>();
        foreach (var file in _parts.Where(File.Exists))
        {
            var samples = WavAudio.ReadWav(await File.ReadAllBytesAsync(file).ConfigureAwait(false), out var rate, out var channels);
            all.AddRange(WavAudio.ToMono16k(samples, rate, channels));
        }
        Cleanup();
        return all.ToArray();
    }

    public void Cancel() { _ = EndPartAsync().ContinueWith(_ => Cleanup(), TaskScheduler.Default); }
    private void Cleanup() { try { if (Directory.Exists(_folder)) Directory.Delete(_folder, true); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { } }
    public void Dispose() => Cancel();
}

/// <summary>Local Whisper (whisper.cpp through Whisper.net): the multilingual base model, downloaded once, English and Arabic.</summary>
internal static class WhisperEngine
{
    public const string ModelFile = "ggml-base.bin";
    private const string ModelUrl = "https://huggingface.co/ggerganov/whisper.cpp/resolve/main/ggml-base.bin";
    private const long MinimumModelBytes = 100_000_000; // the real file is about 142 MB
    /// <summary>
    /// SHA-256 of the published ggml-base.bin, checked by downloading the published file (147,951,465 bytes) and hashing it. The file is loaded into
    /// native code, so a file that does not match is never loaded and never kept.
    /// </summary>
    internal const string ModelSha256 = "60ed5bc3dd14eea856493d334349b405782ddcaf0028d4b5df4088345fba2efe";
    private static readonly object Gate = new();
    private static Whisper.net.WhisperFactory? _factory;
    private static string _factoryPath = "";

    public static string ModelPath()
    {
        var custom = Environment.GetEnvironmentVariable("TREX_WHISPER_MODEL");
        return !string.IsNullOrWhiteSpace(custom) && File.Exists(custom) ? custom : Path.Combine(DictationOptions.ModelFolder, ModelFile);
    }

    public static bool ModelReady() { try { return new FileInfo(ModelPath()) is { Exists: true } info && info.Length >= MinimumModelBytes; } catch (IOException) { return false; } }

    /// <summary>The SHA-256 of a file, lower case, computed in one pass.</summary>
    internal static string Sha256Of(string path)
    {
        using var stream = File.OpenRead(path);
        return Convert.ToHexString(SHA256.HashData(stream)).ToLowerInvariant();
    }

    /// <summary>
    /// Why a model file cannot be loaded, or empty when it matches the pinned hash. A user's own model (<c>TREX_WHISPER_MODEL</c>) is their choice
    /// and is not checked; the downloaded one must match the published hash before native code reads it.
    /// </summary>
    internal static string ModelProblem(string path)
    {
        if (!path.Equals(Path.Combine(DictationOptions.ModelFolder, ModelFile), StringComparison.Ordinal)) return "";
        if (!File.Exists(path)) return "";
        var actual = Sha256Of(path);
        return actual.Equals(ModelSha256, StringComparison.OrdinalIgnoreCase) ? ""
            : $"The speech model file does not match its published SHA-256 (expected {ModelSha256}, found {actual}).";
    }

    /// <summary>Downloads the model on first use. Returns an empty string when it is ready, otherwise a message to show.</summary>
    public static async Task<string> EnsureModelAsync(IProgress<double>? progress, CancellationToken cancellationToken)
    {
        if (ModelReady()) return "";
        try
        {
            Directory.CreateDirectory(DictationOptions.ModelFolder);
            var target = Path.Combine(DictationOptions.ModelFolder, ModelFile);
            var partial = target + ".part";
            using var client = new HttpClient { Timeout = TimeSpan.FromMinutes(20) };
            client.DefaultRequestHeaders.UserAgent.ParseAdd("T-Rex-dictation");
            using var response = await client.GetAsync(ModelUrl, HttpCompletionOption.ResponseHeadersRead, cancellationToken).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode) return $"The speech model could not be downloaded (HTTP {(int)response.StatusCode}). Check the internet connection and try again.";
            var total = response.Content.Headers.ContentLength ?? 0;
            await using (var input = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false))
            await using (var output = File.Create(partial))
            {
                var buffer = new byte[81920]; long done = 0; int read;
                while ((read = await input.ReadAsync(buffer, cancellationToken).ConfigureAwait(false)) > 0)
                {
                    await output.WriteAsync(buffer.AsMemory(0, read), cancellationToken).ConfigureAwait(false);
                    done += read;
                    if (total > 0) progress?.Report(done / (double)total);
                }
            }
            if (new FileInfo(partial).Length < MinimumModelBytes) { File.Delete(partial); return "The speech model download was incomplete. Try again."; }
            // The file goes into native code, so it is checked against the pinned hash before it is kept: a mismatch deletes it and names both hashes.
            var actual = Sha256Of(partial);
            if (!actual.Equals(ModelSha256, StringComparison.OrdinalIgnoreCase))
            {
                File.Delete(partial);
                Debug.WriteLine($"whisper model hash mismatch: expected {ModelSha256}, found {actual}");
                return $"The speech model did not match its published SHA-256 (expected {ModelSha256}, found {actual}), so it was deleted and not loaded. "
                    + "Check the internet connection or a proxy that may change downloads, then try again.";
            }
            File.Move(partial, target, true);
            return "";
        }
        catch (Exception ex) when (ex is HttpRequestException or IOException or UnauthorizedAccessException or TaskCanceledException or OperationCanceledException)
        {
            return "The speech model could not be downloaded: " + ex.Message;
        }
    }

    /// <summary>Loads the model and the native runtime once. Throws when the runtime cannot load on this system.</summary>
    public static void Load()
    {
        lock (Gate)
        {
            var path = ModelPath();
            if (_factory is not null && _factoryPath == path) return;
            if (ModelProblem(path) is { Length: > 0 } problem) throw new InvalidOperationException(problem + " Delete it to download the published model again.");
            _factory?.Dispose();
            _factory = Whisper.net.WhisperFactory.FromPath(path);
            _factoryPath = path;
        }
    }

    /// <summary>Transcribes 16 kHz mono audio. The caller has trimmed the silence.</summary>
    public static async Task<string> TranscribeAsync(short[] pcm, string language, CancellationToken cancellationToken)
    {
        Load();
        Whisper.net.WhisperFactory factory;
        lock (Gate) factory = _factory!;
        await using var processor = factory.CreateBuilder().WithLanguage(language is "en" or "ar" ? language : "auto").Build();
        using var stream = new MemoryStream(WavAudio.ToWav(pcm));
        var text = new StringBuilder();
        await foreach (var segment in processor.ProcessAsync(stream, cancellationToken).ConfigureAwait(false))
        {
            var piece = segment.Text.Trim();
            // Markers such as [BLANK_AUDIO] or (music) are not speech.
            if (piece.Length == 0 || piece.StartsWith('[') && piece.EndsWith(']') || piece.StartsWith('(') && piece.EndsWith(')')) continue;
            if (text.Length > 0) text.Append(' ');
            text.Append(piece);
        }
        return text.ToString().Trim();
    }
}

/// <summary>
/// Dictation with local Whisper: the microphone is recorded as 16 kHz mono audio, the silence around the speech is cut, and Whisper writes the text
/// when recording stops. English and Arabic. Nothing is uploaded.
/// </summary>
internal sealed class WhisperDictation : IDictation
{
    private readonly IPcmRecorder _recorder;
    private bool _cancelled;

    public event Action<double>? Level { add => _recorder.Level += value; remove => _recorder.Level -= value; }
    public event Action<string>? Partial;
    public event Action<string>? Final;
    public event Action<string>? Failed;
    public bool Paused => _recorder.Paused;

    private WhisperDictation(IPcmRecorder recorder) => _recorder = recorder;

    /// <summary>Whisper dictation when this system can record and the model and runtime are ready; otherwise the reason.</summary>
    public static (IDictation? Dictation, string Problem) TryCreate()
    {
        IPcmRecorder recorder;
        if (OperatingSystem.IsWindows()) recorder = new WaveInRecorder();
        else if (FfmpegRecorder.Locate() is { } ffmpeg) recorder = new FfmpegRecorder(ffmpeg);
        else return (null, "Dictation needs FFmpeg to record the microphone. Install it (brew install ffmpeg on macOS, or your package manager on Linux), then try again.");
        if (!WhisperEngine.ModelReady()) { recorder.Dispose(); return (null, "The speech model is not downloaded yet."); }
        try { WhisperEngine.Load(); }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            recorder.Dispose();
            return (null, "The speech engine could not start on this system: " + ex.Message);
        }
        return (new WhisperDictation(recorder), "");
    }

    public void Start() => _recorder.Start();
    public void Pause() => _recorder.Pause();
    public void Resume() => _recorder.Resume();

    public async Task StopAsync()
    {
        var samples = await _recorder.StopAsync().ConfigureAwait(false);
        if (_cancelled) return;
        Partial?.Invoke("Transcribing...");
        try
        {
            var speech = WavAudio.Normalize(WavAudio.TrimSilence(samples));
            if (speech.Length == 0)
            {
                Failed?.Invoke("T-Rex heard no speech. Check that the microphone is not muted and speak close to it. " + DictationHelp.SoundSettings);
                return;
            }
            var text = await WhisperEngine.TranscribeAsync(speech, DictationOptions.Language, CancellationToken.None).ConfigureAwait(false);
            if (!_cancelled && text.Length > 0) Final?.Invoke(text);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException) { Failed?.Invoke("Transcription failed: " + ex.Message); }
        finally { Partial?.Invoke(""); }
    }

    public void Cancel() { _cancelled = true; _recorder.Cancel(); }
    public void Dispose() { _cancelled = true; _recorder.Dispose(); }
}
