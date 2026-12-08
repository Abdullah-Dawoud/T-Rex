namespace Trex.Core.Sessions;

/// <summary>
/// Bounds a block of context without losing what matters most: the start of the block (what was asked first) and its end (where the
/// work stands now) survive, and only the middle is dropped, with a marker in its place. The result never exceeds the given length,
/// and a cut never splits a surrogate pair.
/// </summary>
public static class PromptClip
{
    /// <summary>Stands in for the text dropped between the start and the end.</summary>
    public const string Omitted = "\n[... omitted ...]\n";

    /// <summary>
    /// <paramref name="text"/> unchanged when it fits, otherwise its start and its end joined by <see cref="Omitted"/>.
    /// <paramref name="startShare"/> is the percentage of the room the start gets.
    /// </summary>
    public static string HeadAndTail(string text, int maximum, int startShare = 60)
    {
        if (string.IsNullOrEmpty(text) || maximum <= 0) return "";
        if (text.Length <= maximum) return text;
        var room = maximum - Omitted.Length;
        if (room < 2) return text[..Cut(text, maximum)];
        var start = Math.Clamp(room * Math.Clamp(startShare, 10, 90) / 100, 1, room - 1);
        var headEnd = Cut(text, start);
        var tailStart = Start(text, text.Length - (room - start));
        if (headEnd >= tailStart) return text[..Cut(text, maximum)];
        // A line boundary within reach keeps either side from starting or ending on half a line.
        var back = Math.Min(headEnd, 400);
        if (back > 0 && text.LastIndexOf('\n', headEnd - 1, back) is var lineEnd && lineEnd >= 0) headEnd = lineEnd + 1;
        var ahead = Math.Min(400, text.Length - tailStart);
        if (ahead > 0 && text.IndexOf('\n', tailStart, ahead) is var lineStart && lineStart >= 0 && lineStart + 1 < text.Length) tailStart = lineStart + 1;
        if (headEnd >= tailStart) return text[..Cut(text, maximum)];
        return text[..headEnd] + Omitted + text[tailStart..];
    }

    /// <summary>The index that keeps <paramref name="length"/> characters, never ending inside a surrogate pair.</summary>
    private static int Cut(string text, int length)
    {
        if (length >= text.Length) return text.Length;
        if (length <= 0) return 0;
        return char.IsHighSurrogate(text[length - 1]) ? length - 1 : length;
    }

    /// <summary>The index of the first kept character, never starting inside a surrogate pair.</summary>
    private static int Start(string text, int index)
    {
        if (index <= 0) return 0;
        if (index >= text.Length) return text.Length;
        return char.IsLowSurrogate(text[index]) ? index + 1 : index;
    }
}
