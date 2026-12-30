using System.Text.RegularExpressions;

namespace Trex.Core.Connections;

/// <summary>
/// Orders texts by how well they answer a need said in a few words. Words count by their stem ("compressing", "compression"), by near synonyms
/// ("photo", "image") and by how rare they are. What answers the whole need comes before what repeats one word of it.
/// </summary>
internal static partial class NeedMatcher
{
    /// <summary>The words of one entry with the weight of the best place each stands in.</summary>
    internal static Dictionary<string, double> Read(params (string Text, double Weight)[] fields)
    {
        var words = new Dictionary<string, double>(StringComparer.Ordinal);
        foreach (var (text, weight) in fields)
            foreach (var word in Words(text))
                if (!words.TryGetValue(word, out var known) || known < weight) words[word] = weight;
        return words;
    }

    /// <summary>Each word of the need with the other words that mean the same.</summary>
    internal static IReadOnlyList<IReadOnlyList<string>> Terms(string need) => Words(need).Where(word => !Common.Contains(word)).Distinct()
        .Select(word => (IReadOnlyList<string>)[word, .. Same.Where(group => group.Contains(word)).SelectMany(group => group).Where(other => other != word).Distinct()]).ToList();

    internal static double[] Score(IReadOnlyList<Dictionary<string, double>> entries, IReadOnlyList<IReadOnlyList<string>> terms)
    {
        var score = new double[entries.Count];
        var hits = new double[terms.Count, entries.Count];
        var rare = new double[terms.Count];
        for (var term = 0; term < terms.Count; term++)
        {
            var count = 0;
            for (var entry = 0; entry < entries.Count; entry++)
            {
                double best = 0;
                for (var word = 0; word < terms[term].Count; word++)
                    if (entries[entry].TryGetValue(terms[term][word], out var weight)) best = Math.Max(best, word == 0 ? weight : weight * 0.8);
                hits[term, entry] = best;
                if (best > 0) count++;
            }
            rare[term] = Math.Log(1 + (entries.Count + 1d) / (1 + count));
        }
        var all = rare.Sum();
        for (var entry = 0; entry < entries.Count; entry++)
        {
            double sum = 0, part = 0;
            for (var term = 0; term < terms.Count; term++)
                if (hits[term, entry] > 0) { sum += rare[term] * hits[term, entry]; part += rare[term] * Math.Min(1, 0.3 + hits[term, entry] / 2); }
            // Less than about a third of the need is a word in common, not an answer.
            if (part >= all * 0.35) score[entry] = sum * Math.Pow(part / all, 1.5);
        }
        return score;
    }

    private static IEnumerable<string> Words(string text)
    {
        foreach (Match match in Word().Matches(text))
        {
            var word = match.Value.ToLowerInvariant();
            if (word.Length > 1) yield return Stem(word);
            // "OCRmyPDF" and "ScreenToGif" are also the words inside them.
            var inner = Inner().Matches(match.Value);
            if (inner.Count > 1) foreach (Match piece in inner) if (piece.Length > 2) yield return Stem(piece.Value.ToLowerInvariant());
        }
    }

    internal static string Stem(string word)
    {
        if (word.Length <= 3 || !char.IsAsciiLetter(word[^1])) return word;
        if (word.EndsWith("ies", StringComparison.Ordinal) && word.Length > 4) word = word[..^3] + "y";
        else if (word.EndsWith("sses", StringComparison.Ordinal) || word.EndsWith("xes", StringComparison.Ordinal) || word.EndsWith("ches", StringComparison.Ordinal) || word.EndsWith("shes", StringComparison.Ordinal)) word = word[..^2];
        else if (word[^1] == 's' && word[^2] is not ('s' or 'u' or 'i')) word = word[..^1];
        foreach (var ending in Endings)
            if (word.Length - ending.Length >= 4 && word.EndsWith(ending, StringComparison.Ordinal))
            {
                word = word[..^ending.Length];
                if (word.Length > 4 && word[^1] == word[^2] && word[^1] is not ('s' or 'l')) word = word[..^1];
                break;
            }
        return word.Length > 4 && word[^1] == 'e' ? word[..^1] : word;
    }

    private static readonly string[] Endings = ["ing", "ion", "er", "or", "ed"];

    private static HashSet<string> Set(string words) => Words(words).ToHashSet(StringComparer.Ordinal);

    private static readonly HashSet<string> Common = Set("the and for from with that this into out how what use using need want make get tool tools skill skills program app "
        + "an of to in on is it or as by my me do can something some any please agent file files work be are between two all entire whole new up at look several");

    private static readonly HashSet<string>[] Same = new[]
    {
        "photo image picture", "remove delete erase strip", "transcript transcribe transcription", "cut trim", "compress shrink reduce optimise optimize", "create generate build",
        "docx word", "slides slideshow presentation powerpoint pptx", "excel xlsx spreadsheet", "website site webpage web", "phone mobile smartphone", "speech voice", "chart graph plot",
        "diagram flowchart", "login auth authentication", "virus malware antivirus", "vulnerability vulnerabilities security pentest", "encrypt encryption", "translate translation translator",
        "directions route routing navigation", "geocode geocoding", "email mail", "invoice billing invoicing", "todo task tasks", "duplicate dupes dedupe", "recover undelete recovery",
        "decompile decompiler disassemble disassembler", "database db", "pcb circuit schematic", "resume cv", "font typeface", "record capture", "upscale upscaler enlarge superresolution",
        "vocals stems", "noise denoise", "music song", "subtitles captions srt", "ocr handwriting", "scrape crawl scraper crawler", "ssh sftp", "convert converter conversion", "video movie footage",
        "read extract", "website webpage page", "merge join combine", "resize scale", "bulk batch", "monitor watch track", "game gamedev", "house home building", "free gratis", "send post", "desktop windows",
        "sign signature esign", "backup restore", "symbolically symbolic", "math mathematics", "paper papers academic", "install installer setup",
    }.Select(Set).ToArray();

    [GeneratedRegex(@"[\p{L}\p{N}]+")]
    private static partial Regex Word();

    [GeneratedRegex(@"\p{Lu}+(?!\p{Ll})|\p{Lu}?\p{Ll}+|\p{N}+")]
    private static partial Regex Inner();
}
