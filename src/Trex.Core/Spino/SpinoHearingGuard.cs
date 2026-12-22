using System.Globalization;
using System.Text;
using System.Text.Json;

namespace Trex.Core.Spino;

/// <summary>
/// Keeps Spino from acting on words nobody said. Whisper, given noise, a breath or the end of Spino's own voice, writes plausible
/// sentences: subtitle credits, thank-yous, the same word over and over, or a command it has seen before. Each heard sentence passes
/// these checks before it can do anything:
/// <list type="number">
/// <item>Whisper's own confidence, per segment: a segment it thinks is probably not speech (no_speech_prob), that it wasn't sure of
/// (avg_logprob) or that repeats itself (compression_ratio) is dropped.</item>
/// <item>Known hallucinations (subtitle credits, "thanks for watching", "اشتركوا في القناة"...) and noise patterns (one word or one letter
/// repeated, no letters at all).</item>
/// <item>Too many words for the sound: more text than anyone says in that time.</item>
/// <item>Spino's own voice: a sentence that matches what Spino said in the last seconds is its echo from the speakers.</item>
/// <item>Repeats: the same sentence again within a few seconds is the same sound heard twice, not a new request.</item>
/// </list>
/// Everything dropped is logged with the reason, so a wrong drop can be seen and tuned.
/// </summary>
public sealed class SpinoHearingGuard
{
    public static TimeSpan RepeatWindow { get; } = TimeSpan.FromSeconds(10);
    public static TimeSpan EchoWindow { get; } = TimeSpan.FromSeconds(25);

    private readonly List<(DateTime At, string Words)> _spoken = [];
    private (DateTime At, string Words) _lastHeard = (DateTime.MinValue, "");
    private readonly object _gate = new();

    public Func<DateTime> Now { get; set; } = () => DateTime.UtcNow;

    // What Whisper writes over silence and noise: subtitle credits, channel endings, thank-yous. Matched as the whole sentence, or as a
    // part for the credits that never appear in a real request.
    private static readonly string[] Whole =
    [
        "you", "thank you", "thanks", "thank you very much", "thanks for watching", "thank you for watching", "bye", "bye bye",
        "so", "uh", "um", "hmm", "mm", "oh", "ah", "music", "applause", "laughter", "silence", "the end",
        "شكرا", "شكرا لكم", "شكرا للمشاهدة", "شكرا على المشاهدة", "شكرا لمشاهدتكم", "مع السلامة", "السلام عليكم ورحمة الله وبركاته",
        "سبحان الله", "موسيقى", "الحمد لله", "ام", "اممم",
    ];

    private static readonly string[] Parts =
    [
        "subtitles by", "subscribe", "like and subscribe", "amara.org", "translated by", "captions by", "www.", ".com/",
        "نانسي قنقر", "ترجمة", "اشتركوا", "اشترك في القناة", "لا تنسوا الاشتراك", "تابعونا", "شاهدوا المزيد", "قناة",
    ];

    /// <summary>
    /// The text Whisper's verbose answer holds after its unsure segments are dropped, and why it was all dropped when it was.
    /// </summary>
    public static (string Text, string Rejected) FromWhisper(JsonElement root, double seconds)
    {
        var text = root.TryGetProperty("text", out var t) && t.ValueKind == JsonValueKind.String ? (t.GetString() ?? "").Trim() : "";
        if (root.TryGetProperty("segments", out var segments) && segments.ValueKind == JsonValueKind.Array && segments.GetArrayLength() > 0)
        {
            var kept = new StringBuilder();
            var reasons = new List<string>();
            foreach (var segment in segments.EnumerateArray())
            {
                var part = segment.TryGetProperty("text", out var p) && p.ValueKind == JsonValueKind.String ? (p.GetString() ?? "").Trim() : "";
                if (part.Length == 0) continue;
                var noSpeech = Number(segment, "no_speech_prob", 0);
                var logprob = Number(segment, "avg_logprob", 0);
                var compression = Number(segment, "compression_ratio", 1);
                var reason = SegmentProblem(noSpeech, logprob, compression);
                if (reason.Length > 0) { reasons.Add(reason); continue; }
                if (kept.Length > 0) kept.Append(' ');
                kept.Append(part);
            }
            if (kept.Length == 0) return ("", reasons.Count > 0 ? string.Join(", ", reasons.Distinct()) : "empty");
            text = kept.ToString();
        }
        if (text.Length == 0) return ("", "empty");
        var noise = LooksLikeNoise(text, seconds);
        return noise.Length > 0 ? ("", noise) : (text, "");
    }

    /// <summary>Why a segment isn't trusted, or "" when it is. Thresholds follow Whisper's own defaults for "no speech" and repetition.</summary>
    public static string SegmentProblem(double noSpeech, double averageLogprob, double compression)
    {
        if (noSpeech > 0.6 && averageLogprob < -0.5) return "no speech";
        if (noSpeech > 0.8) return "no speech";
        if (averageLogprob < -0.9) return "unsure";
        if (compression > 2.4) return "repeating";
        return "";
    }

    /// <summary>Why a sentence is noise rather than speech, or "" when it reads like something a person said.</summary>
    public static string LooksLikeNoise(string text, double seconds)
    {
        var clean = Normalize(text);
        if (clean.Length == 0) return "empty";
        if (Whole.Any(phrase => clean == Normalize(phrase))) return "known filler";
        if (Parts.Any(part => clean.Contains(Normalize(part), StringComparison.Ordinal))) return "subtitle text";
        var words = clean.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (words.Length >= 3 && words.Distinct(StringComparer.Ordinal).Count() == 1) return "one word repeated";
        if (words.Length >= 6 && words.Distinct(StringComparer.Ordinal).Count() <= words.Length / 3) return "words repeated";
        var letters = clean.Where(char.IsLetter).ToList();
        if (letters.Count == 0) return "no letters";
        if (letters.Count >= 4 && letters.Distinct().Count() == 1) return "one letter repeated";
        // People say at most about 4 words or 25 letters a second; more text than that for the sound is invented.
        // The sound includes a little silence before and after, so the limits are generous: only text far beyond the sound is dropped.
        if (seconds > 0 && (words.Length > Math.Max(6, seconds * 5 + 2) || letters.Count > Math.Max(40, seconds * 30 + 10))) return "too many words for the sound";
        return "";
    }

    /// <summary>Remember what Spino says, so its echo from the speakers is recognised.</summary>
    public void Spoke(string text)
    {
        var words = Normalize(text);
        if (words.Length == 0) return;
        lock (_gate)
        {
            _spoken.Add((Now(), words));
            _spoken.RemoveAll(item => Now() - item.At > EchoWindow);
        }
    }

    /// <summary>
    /// The last checks, for a sentence that already passed <see cref="FromWhisper"/>: Spino's own voice, and the same sentence heard
    /// twice. "" lets it through and remembers it.
    /// </summary>
    public string Check(string text)
    {
        var words = Normalize(text);
        if (words.Length == 0) return "empty";
        var now = Now();
        lock (_gate)
        {
            _spoken.RemoveAll(item => now - item.At > EchoWindow);
            if (_spoken.Any(item => IsEcho(words, item.Words))) return "Spino's own voice";
            if (now - _lastHeard.At < RepeatWindow && Overlap(words, _lastHeard.Words) >= 0.8) return "heard twice";
            _lastHeard = (now, words);
        }
        return "";
    }

    private string _talkOver = "";
    private DateTime _talkOverSince;

    /// <summary>
    /// Whether what the microphone picked up while Spino speaks is the person talking over it, so Spino stops. Noise and Spino's own voice
    /// heard back never are: the words must be real words (two letters or more), not Spino's own, and either a few of them or a couple
    /// that keep coming for a moment. A final phrase (<paramref name="final"/>) needs a little less, since the recogniser settled on it.
    /// </summary>
    public bool IsTalkingOver(string text, bool final = false)
    {
        var words = Normalize(text).Split(' ', StringSplitOptions.RemoveEmptyEntries).Where(word => word.Length >= 2).ToArray();
        var now = Now();
        lock (_gate)
        {
            if (words.Length == 0) { _talkOver = ""; return false; }
            var joined = string.Join(' ', words);
            if (_spoken.Any(item => now - item.At <= EchoWindow && IsEcho(joined, item.Words))) return false;
            var letters = words.Sum(word => word.Length);
            if (final) return words.Length >= 2 && letters >= 5;
            if (words.Length >= 3 && letters >= 8) return true;
            // A couple of words: only once they have kept coming for a moment (a short burst of noise is gone by then).
            if (_talkOver.Length == 0 || !joined.StartsWith(_talkOver.Split(' ')[0], StringComparison.Ordinal)) { _talkOver = joined; _talkOverSince = now; return false; }
            _talkOver = joined;
            return words.Length >= 2 && letters >= 5 && now - _talkOverSince >= TimeSpan.FromMilliseconds(450);
        }
    }

    /// <summary>Whether <paramref name="text"/> is Spino's own recent speech heard back (changes nothing, unlike <see cref="Check"/>).</summary>
    public bool IsOwnVoice(string text)
    {
        var words = Normalize(text);
        if (words.Length == 0) return true;
        var now = Now();
        lock (_gate) return _spoken.Any(item => now - item.At <= EchoWindow && IsEcho(words, item.Words));
    }

    /// <summary>The share of the shorter sentence's words that are also in the other one.</summary>
    /// <summary>
    /// Whether heard words are Spino's own sentence coming back through the microphone: most of their words are in it, or (speech to
    /// text rarely writes an echo back exactly) most of their letters, word by word, are close to words in it.
    /// </summary>
    public static bool IsEcho(string heard, string spoken)
    {
        if (Overlap(heard, spoken) >= 0.6) return true;
        var words = heard.Split(' ', StringSplitOptions.RemoveEmptyEntries).Where(word => word.Length >= 2).ToArray();
        var said = spoken.Split(' ', StringSplitOptions.RemoveEmptyEntries).Where(word => word.Length >= 2).ToArray();
        if (words.Length == 0 || said.Length == 0) return false;
        var near = words.Count(word => said.Any(other => Close(word, other)));
        return near >= Math.Max(2, (int)Math.Ceiling(words.Length * 0.6));
    }

    /// <summary>Two words that differ by at most one letter in four (a heard "هفتحلك" for a said "بفتحلك").</summary>
    private static bool Close(string a, string b)
    {
        if (a == b) return true;
        if (Math.Abs(a.Length - b.Length) > Math.Max(1, Math.Min(a.Length, b.Length) / 4)) return false;
        var previous = new int[b.Length + 1];
        var current = new int[b.Length + 1];
        for (var j = 0; j <= b.Length; j++) previous[j] = j;
        for (var i = 1; i <= a.Length; i++)
        {
            current[0] = i;
            for (var j = 1; j <= b.Length; j++)
                current[j] = Math.Min(Math.Min(current[j - 1] + 1, previous[j] + 1), previous[j - 1] + (a[i - 1] == b[j - 1] ? 0 : 1));
            (previous, current) = (current, previous);
        }
        return previous[b.Length] <= Math.Max(1, Math.Min(a.Length, b.Length) / 4);
    }

    public static double Overlap(string a, string b)
    {
        var first = a.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        var second = b.Split(' ', StringSplitOptions.RemoveEmptyEntries).ToHashSet(StringComparer.Ordinal);
        if (first.Length == 0 || second.Count == 0) return 0;
        var shorter = Math.Min(first.Distinct(StringComparer.Ordinal).Count(), second.Count);
        var common = first.Distinct(StringComparer.Ordinal).Count(second.Contains);
        return shorter == 0 ? 0 : common / (double)shorter;
    }

    /// <summary>Lower case, no punctuation or Arabic diacritics, one alef and one yaa, single spaces.</summary>
    public static string Normalize(string text)
    {
        var builder = new StringBuilder(text.Length);
        foreach (var raw in text.Normalize(NormalizationForm.FormD))
        {
            var c = char.ToLowerInvariant(raw);
            var category = CharUnicodeInfo.GetUnicodeCategory(c);
            if (category == UnicodeCategory.NonSpacingMark) continue;           // tashkeel and accents
            c = c switch { 'أ' or 'إ' or 'آ' or 'ٱ' => 'ا', 'ى' => 'ي', 'ة' => 'ه', 'ـ' => ' ', _ => c };
            builder.Append(char.IsLetterOrDigit(c) ? c : ' ');
        }
        return string.Join(' ', builder.ToString().Split(' ', StringSplitOptions.RemoveEmptyEntries));
    }

    private static double Number(JsonElement element, string name, double fallback) =>
        element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.Number ? value.GetDouble() : fallback;

    /// <summary>The noise filter's levels, in the order the settings show them.</summary>
    public static IReadOnlyList<string> NoiseFilters { get; } = ["off", "low", "medium", "high"];

    /// <summary>
    /// Why a phrase the browser heard is background noise for the chosen filter, or "": too quiet at its loudest (a fan, a TV in the next
    /// room), or a guess the recognizer itself was unsure of. A recognizer that reports no confidence (0) is judged on loudness only.
    /// </summary>
    public static string PhraseRejected(string filter, double confidence, double loudest)
    {
        var (sure, loud) = filter switch
        {
            "off" => (0.0, 0.0),
            "low" => (0.25, 0.05),
            "high" => (0.55, 0.18),
            _ => (0.4, 0.1),
        };
        if (loudest < loud) return "too quiet (background noise)";
        if (confidence > 0 && confidence < sure) return "the recognizer was unsure";
        return "";
    }

    /// <summary>For Spino's own microphone: how far above the room's noise a voice must be, for the chosen filter.</summary>
    public static double LevelOverNoise(string filter) => filter switch { "off" => 1.2, "low" => 1.8, "high" => 3.5, _ => 2.5 };
}

