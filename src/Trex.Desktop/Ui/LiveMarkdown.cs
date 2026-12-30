using Avalonia.Controls;

namespace Trex.Desktop.Ui;

/// <summary>
/// An answer while it is being written, in the same shapes as the finished one. Only the part that is still growing is drawn again, so a
/// long answer costs no more to follow than a short one.
/// </summary>
internal sealed class LiveMarkdown : StackPanel
{
    private readonly List<(string Text, bool Rtl)> _parts = [];

    public LiveMarkdown() => Spacing = 12;

    public Action<string>? Copy { get; init; }
    public Func<string, Action?>? Link { get; set; }
    public Func<string, Control?>? Picture { get; set; }

    private string _text = "";

    public string Text
    {
        get => _text;
        set
        {
            if (_text == value) return;
            _text = value;
            var rtl = Markdown.ReadsRightToLeft(value);
            var parts = value.Length == 0 ? [] : Parts(value);
            var same = 0;
            while (same < parts.Count && same < _parts.Count && _parts[same] == (parts[same], rtl)) same++;
            Children.RemoveRange(same, Children.Count - same);
            _parts.RemoveRange(same, _parts.Count - same);
            foreach (var part in parts.Skip(same))
            {
                Children.Add(Markdown.View(part, copy: Copy, link: Link, picture: Picture, rtl: rtl));
                _parts.Add((part, rtl));
            }
        }
    }

    /// <summary>Cut at empty lines, never inside a fenced block, a list or a folded section.</summary>
    internal static List<string> Parts(string text)
    {
        var parts = new List<string>();
        var part = new List<string>();
        var fence = false;
        var folded = 0;
        var lines = text.Replace("\r\n", "\n").Split('\n');
        for (var index = 0; index < lines.Length; index++)
        {
            var line = lines[index];
            if (line.TrimStart().StartsWith("```", StringComparison.Ordinal)) fence = !fence;
            if (line.Contains("<details", StringComparison.OrdinalIgnoreCase)) folded++;
            if (line.Contains("</details>", StringComparison.OrdinalIgnoreCase)) folded = Math.Max(0, folded - 1);
            var next = index + 1 < lines.Length ? lines[index + 1].TrimStart() : "";
            var last = part.LastOrDefault(item => item.Trim().Length > 0) ?? "";
            var listGoesOn = next.Length > 0 && Markdown.IsListItem(last.TrimStart()) && (next[0] is '-' or '*' or '+' || char.IsDigit(next[0]) || char.IsWhiteSpace(lines[index + 1][0]));
            if (line.Trim().Length > 0 || fence || folded > 0 || listGoesOn) { part.Add(line); continue; }
            if (part.Any(item => item.Trim().Length > 0)) parts.Add(string.Join('\n', part));
            part.Clear();
        }
        if (part.Any(item => item.Trim().Length > 0)) parts.Add(string.Join('\n', part));
        return parts;
    }
}
