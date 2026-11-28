using System.Text.RegularExpressions;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Media;

namespace Trex.Desktop.Ui;

/// <summary>
/// One read-only selection scope per answer. Paragraphs and code share the same
/// text layout, so native pointer selection can cross every visual line.
/// Link actions are resolved by the caller against its navigation policy.
/// </summary>
public static partial class Markdown
{
    [GeneratedRegex(@"\[([^\]]+)\]\(([^)\s]+)\)")]
    private static partial Regex Link();

    [GeneratedRegex(@"(\*\*[^*]+\*\*|`[^`]+`)")]
    private static partial Regex Inline();

    [GeneratedRegex(@"^(\s*)[-*+]\s+")]
    private static partial Regex Bullet();

    [GeneratedRegex(@"^\s*\|?\s*:?-{3,}:?\s*(?:\|\s*:?-{3,}:?\s*)+\|?\s*$")]
    private static partial Regex TableDivider();

    [GeneratedRegex(@"\\([\\`*_{}\[\]()#+.!>~-])")]
    private static partial Regex Escape();

    public static Control View(string text, double maxWidth = 760, Action<string>? copy = null, Func<string, Action?>? link = null)
    {
        var block = Kit.Selectable("", "body");
        var controls = new StackPanel { Spacing = 12, MaxWidth = maxWidth, Children = { block } };
        var actions = Kit.Wrap();
        var targets = new HashSet<string>(StringComparer.Ordinal);
        var source = new List<string>();
        var snippets = 0;
        block.LineSpacing = 4;
        block.MaxWidth = maxWidth;
        var lines = text.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n');
        var code = false;
        for (var index = 0; index < lines.Length; index++)
        {
            var line = lines[index];
            if (line.TrimStart().StartsWith("```", StringComparison.Ordinal))
            {
                if (code) FinishSnippet();
                code = !code;
                continue;
            }
            if (!code && TableDivider().IsMatch(line)) continue;
            if (block.Inlines!.Count > 0) Add("\n");
            if (code) { source.Add(line); Add(line, mono: true); continue; }
            var heading = line.TrimStart();
            var level = heading.TakeWhile(ch => ch == '#').Count();
            if (level is > 0 and <= 6 && heading.Length > level && heading[level] == ' ')
            {
                Add(heading[(level + 1)..], bold: true, size: level <= 2 ? 20 : 16);
                continue;
            }
            line = Bullet().Replace(line, "$1• ");
            foreach (var part in Inline().Split(Link().Replace(line, match =>
            {
                AddTarget(match.Groups[1].Value, match.Groups[2].Value);
                return match.Groups[1].Value;
            })))
            {
                if (part.Length == 0) continue;
                if (part.StartsWith("**", StringComparison.Ordinal) && part.EndsWith("**", StringComparison.Ordinal) && part.Length > 4)
                    Add(part[2..^2], bold: true);
                else if (part.StartsWith('`') && part.EndsWith('`') && part.Length > 2)
                {
                    Add(part[1..^1], mono: true);
                    AddTarget(part[1..^1], part[1..^1]);
                }
                else Add(Escape().Replace(part, "$1"), mono: line.TrimStart().StartsWith('|'));
            }
        }
        if (code) FinishSnippet();
        if (actions.Children.Count > 0) controls.Children.Add(actions);
        return controls;

        void AddTarget(string label, string target)
        {
            if (targets.Contains(target) || link?.Invoke(target) is not { } open) return;
            targets.Add(target);
            actions.Children.Add(Kit.Button(label, open, "link"));
        }

        void FinishSnippet()
        {
            if (copy is not null && source.Count > 0)
            {
                var value = string.Join('\n', source);
                var number = ++snippets;
                actions.Children.Add(Kit.Button($"Copy code {number}", () => copy(value), "link"));
            }
            source.Clear();
        }

        void Add(string value, bool bold = false, bool mono = false, double? size = null)
        {
            var run = new Run(value);
            if (bold) run.FontWeight = FontWeight.SemiBold;
            if (mono) run.FontFamily = FontFamily.Parse("Cascadia Mono,Consolas,Menlo,monospace");
            if (size is { } fontSize) run.FontSize = fontSize;
            block.Inlines!.Add(run);
        }
    }
}
