using System.Diagnostics;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using Microsoft.ML.OnnxRuntime;
using Microsoft.ML.OnnxRuntime.Tensors;

namespace Trex.Core.Spino;

/// <summary>
/// Silero VAD (MIT, snakers4/silero-vad, shipped inside Trex.Core): the chance that a 32 ms frame of 16 kHz audio holds speech.
/// It runs on the CPU in well under a millisecond a frame, and tells speech from noise, music and keyboard taps far better than a
/// loudness threshold, so Spino knows when the person started and stopped talking without a button.
/// </summary>
public sealed class SileroVad : IDisposable
{
    public const int SampleRate = 16000;
    public const int FrameSamples = 512;
    private const int ContextSamples = 64;

    private readonly InferenceSession _session;
    private float[] _state = new float[2 * 1 * 128];
    private readonly float[] _context = new float[ContextSamples];
    private readonly float[] _input = new float[ContextSamples + FrameSamples];

    public SileroVad()
    {
        using var stream = typeof(SileroVad).Assembly.GetManifestResourceStream("Trex.Core.Spino.silero_vad.onnx")
            ?? throw new InvalidOperationException("The voice detector model is missing from this build.");
        using var copy = new MemoryStream();
        stream.CopyTo(copy);
        var options = new SessionOptions { InterOpNumThreads = 1, IntraOpNumThreads = 1 };
        _session = new InferenceSession(copy.ToArray(), options);
    }

    public void Reset()
    {
        Array.Clear(_state);
        Array.Clear(_context);
    }

    /// <summary>Speech probability for one frame of <see cref="FrameSamples"/> samples in -1..1.</summary>
    public float Probability(ReadOnlySpan<float> frame)
    {
        if (frame.Length != FrameSamples) throw new ArgumentException($"A frame is {FrameSamples} samples.", nameof(frame));
        _context.CopyTo(_input, 0);
        frame.CopyTo(_input.AsSpan(ContextSamples));
        var inputs = new List<NamedOnnxValue>
        {
            NamedOnnxValue.CreateFromTensor("input", new DenseTensor<float>(_input, [1, _input.Length])),
            NamedOnnxValue.CreateFromTensor("state", new DenseTensor<float>(_state, [2, 1, 128])),
            NamedOnnxValue.CreateFromTensor("sr", new DenseTensor<long>(new[] { (long)SampleRate }, [])),
        };
        using var results = _session.Run(inputs);
        var probability = results.First(result => result.Name == "output").AsTensor<float>().GetValue(0);
        _state = results.First(result => result.Name == "stateN").AsTensor<float>().ToArray();
        _input.AsSpan(_input.Length - ContextSamples).CopyTo(_context);
        return probability;
    }

    public static float[] ToFloats(ReadOnlySpan<short> pcm)
    {
        var floats = new float[pcm.Length];
        for (var i = 0; i < pcm.Length; i++) floats[i] = pcm[i] / 32768f;
        return floats;
    }

    public void Dispose() => _session.Dispose();
}

/// <summary>What one frame did to the utterance being listened to.</summary>
public enum SpeechEvent { None, Started, Ended, TooShort }

/// <summary>
/// Turns per-frame speech probabilities into utterances: start after clear speech, end after a pause, keep a short lead-in so the
/// first syllable isn't cut. Two checks keep noise out: the voice detector has to be sure for a moment, and the sound has to stand
/// clearly above the room's own noise (a fan, an air conditioner), which the segmenter learns while nobody speaks. While Spino is
/// talking, starting needs even clearer and longer speech, so its own voice from the speakers doesn't count as the person.
/// </summary>
public sealed class SpeechSegmenter
{
    private readonly Queue<short[]> _lead = new();
    private readonly List<short> _audio = [];
    private int _speechFrames, _silentFrames, _voicedFrames;
    private double _voicedLevel;

    public float StartProbability { get; set; } = 0.6f;
    public float EndProbability { get; set; } = 0.35f;
    public int StartFrames { get; set; } = 4;           // ~128 ms of clear speech starts an utterance
    public int EndOfSpeechMs { get; set; } = 500;
    public int LeadInFrames { get; set; } = 8;          // ~256 ms kept from before the speech that started it
    public int MinSpeechMs { get; set; } = 350;
    public int MaxSpeechMs { get; set; } = 15000;
    /// <summary>Speech has to be this many times louder than the room's noise (2.5 is about 8 dB).</summary>
    public double LevelOverNoise { get; set; } = 2.5;
    /// <summary>The quietest sound that can count as speech (RMS of a frame, 0..1); about -50 dBFS.</summary>
    public double MinLevel { get; set; } = 0.003;
    /// <summary>Set while Spino speaks: interrupting it needs clear speech for ~0.3 s.</summary>
    public bool Strict { get; set; }

    /// <summary>The room's noise level (RMS 0..1), learned from frames without speech.</summary>
    public double NoiseFloor { get; private set; } = 0.002;

    public bool InSpeech { get; private set; }

    /// <summary>The finished utterance after <see cref="SpeechEvent.Ended"/>.</summary>
    public short[] Utterance { get; private set; } = [];

    private static int FramesFor(int ms) => Math.Max(1, ms * SileroVad.SampleRate / 1000 / SileroVad.FrameSamples);

    public static double Level(ReadOnlySpan<short> frame)
    {
        if (frame.Length == 0) return 0;
        double sum = 0;
        foreach (var sample in frame) sum += (double)sample * sample;
        return Math.Sqrt(sum / frame.Length) / 32768.0;
    }

    private double Gate => Math.Max(MinLevel, NoiseFloor * LevelOverNoise);

    public SpeechEvent Feed(short[] frame, float probability)
    {
        var level = Level(frame);
        if (!InSpeech)
        {
            // Learn the room: quiet frames that aren't speech move the floor slowly (a fan that starts is learned in a few seconds).
            if (probability < 0.3f) NoiseFloor = NoiseFloor * 0.97 + level * 0.03;
            _lead.Enqueue(frame);
            var needed = Strict ? Math.Max(StartFrames, 10) : StartFrames;
            while (_lead.Count > LeadInFrames + needed) _lead.Dequeue();
            var threshold = Strict ? Math.Max(StartProbability, 0.85f) : StartProbability;
            var loud = level >= (Strict ? Gate * 1.6 : Gate);
            _speechFrames = probability >= threshold && loud ? _speechFrames + 1 : 0;
            if (_speechFrames < needed) return SpeechEvent.None;
            InSpeech = true;
            _silentFrames = 0;
            _voicedFrames = 0;
            _voicedLevel = 0;
            _audio.Clear();
            foreach (var lead in _lead) _audio.AddRange(lead);
            _voicedFrames = needed;
            _voicedLevel = level * needed;
            _lead.Clear();
            return SpeechEvent.Started;
        }
        _audio.AddRange(frame);
        var voiced = probability >= EndProbability && level >= Gate * 0.6;
        if (voiced) { _voicedFrames++; _voicedLevel += level; }
        _silentFrames = voiced ? 0 : _silentFrames + 1;
        var tooLong = _audio.Count >= MaxSpeechMs * SileroVad.SampleRate / 1000;
        if (_silentFrames < FramesFor(EndOfSpeechMs) && !tooLong) return SpeechEvent.None;
        InSpeech = false;
        _speechFrames = 0;
        Utterance = _audio.ToArray();
        _audio.Clear();
        var voicedMs = _voicedFrames * SileroVad.FrameSamples * 1000 / SileroVad.SampleRate;
        var average = _voicedFrames == 0 ? 0 : _voicedLevel / _voicedFrames;
        // A cough, a door, a burst of noise: too short, or not really above the room.
        return voicedMs < MinSpeechMs || average < Gate ? SpeechEvent.TooShort : SpeechEvent.Ended;
    }

    /// <summary>The speech heard so far in the utterance still going on (empty between utterances).</summary>
    public short[] SoFar() => InSpeech ? _audio.ToArray() : [];

    public void Reset()
    {
        InSpeech = false;
        _speechFrames = _silentFrames = _voicedFrames = 0;
        _voicedLevel = 0;
        _audio.Clear();
        _lead.Clear();
    }
}

/// <summary>What was heard, in which language, and how long the service took. <see cref="Rejected"/> says why it was thrown away.</summary>
public sealed record SpinoHeard(string Text, string Language, long Ms, string Rejected = "");

/// <summary>
/// Speech to text over the OpenAI audio API (Groq's whisper-large-v3-turbo by default: about 200 times faster than real time, Egyptian
/// Arabic and English, and sentences that mix both). No prompt is sent: a prompt with sample sentences is what makes Whisper "hear"
/// those sentences in a fan's noise. Each segment's own confidence decides whether it was speech at all (see <see cref="SpinoHearingGuard"/>).
/// </summary>
public sealed class SpinoWhisper(SpinoEndpoint endpoint, HttpMessageHandler? handler = null)
{
    private readonly HttpClient _http = new(handler ?? new SocketsHttpHandler { PooledConnectionLifetime = TimeSpan.FromMinutes(5) }, disposeHandler: handler is null)
    { Timeout = TimeSpan.FromSeconds(20) };

    public SpinoEndpoint Endpoint { get; } = endpoint;

    public async Task<SpinoHeard> TranscribeAsync(short[] pcm16k, string language, CancellationToken cancellationToken)
    {
        var clock = Stopwatch.StartNew();
        using var form = new MultipartFormDataContent();
        var audio = new ByteArrayContent(Wav(pcm16k));
        audio.Headers.ContentType = new MediaTypeHeaderValue("audio/wav");
        form.Add(audio, "file", "speech.wav");
        form.Add(new StringContent(Endpoint.Model), "model");
        form.Add(new StringContent("verbose_json"), "response_format");
        form.Add(new StringContent("0"), "temperature");
        if (SpinoLanguages.Whisper(language) is { } told) form.Add(new StringContent(told), "language");
        using var request = new HttpRequestMessage(HttpMethod.Post, Endpoint.BaseUrl + "/audio/transcriptions") { Content = form };
        if (Endpoint.ApiKey is { Length: > 0 } key) request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", key);
        using var response = await _http.SendAsync(request, cancellationToken).ConfigureAwait(false);
        var body = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
        if (!response.IsSuccessStatusCode)
            throw new HttpRequestException($"{Endpoint.Name} speech answered {(int)response.StatusCode}: {(body.Length > 200 ? body[..200] : body)}");
        using var document = JsonDocument.Parse(body);
        var root = document.RootElement;
        var detected = root.TryGetProperty("language", out var l) && l.ValueKind == JsonValueKind.String ? l.GetString() ?? "" : "";
        var seconds = pcm16k.Length / (double)SileroVad.SampleRate;
        var (text, rejected) = SpinoHearingGuard.FromWhisper(root, seconds);
        return new SpinoHeard(text, NormalizeLanguage(detected, text), clock.ElapsedMilliseconds, rejected);
    }

    /// <summary>"arabic" / "ar" / text in Arabic letters to "ar"; otherwise "en".</summary>
    public static string NormalizeLanguage(string detected, string text) =>
        detected.StartsWith("ar", StringComparison.OrdinalIgnoreCase) || SpinoEngine.IsArabic(text) ? "ar" : "en";

    public static bool IsNoise(string text) => SpinoHearingGuard.LooksLikeNoise(text, seconds: 0).Length > 0;

    public static byte[] Wav(ReadOnlySpan<short> pcm, int sampleRate = SileroVad.SampleRate)
    {
        using var stream = new MemoryStream(44 + pcm.Length * 2);
        using var writer = new BinaryWriter(stream, Encoding.ASCII, leaveOpen: true);
        writer.Write("RIFF"u8);
        writer.Write(36 + pcm.Length * 2);
        writer.Write("WAVEfmt "u8);
        writer.Write(16);
        writer.Write((short)1);
        writer.Write((short)1);
        writer.Write(sampleRate);
        writer.Write(sampleRate * 2);
        writer.Write((short)2);
        writer.Write((short)16);
        writer.Write("data"u8);
        writer.Write(pcm.Length * 2);
        foreach (var sample in pcm) writer.Write(sample);
        writer.Flush();
        return stream.ToArray();
    }
}
