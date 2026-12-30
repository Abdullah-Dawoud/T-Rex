using System.Text.RegularExpressions;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Controls.Primitives;
using Avalonia.Layout;
using Avalonia.Media;

namespace Trex.Desktop.Ui;

/// <summary>
/// An agent's answer. Paragraphs, lists, quotes, notes, code, pictures and tables each get the shape that reads best, and a few fenced
/// blocks (see <see cref="AnswerVisuals"/>) become figures. Everything fits the width it is given: nothing scrolls sideways. A selection
/// runs across all of it. An Arabic or Hebrew answer reads right to left; code always reads left to right.
/// </summary>
public static partial class Markdown
{
    [GeneratedRegex(@"\[([^\]]+)\]\(([^)\s]+)\)|(?<![\w/(])(https?://[^\s<>()`*]+[^\s<>()`*.,;:!?])")]
    private static partial Regex Link();

    [GeneratedRegex(@"(\*\*[^*]+\*\*|`[^`]+`|~~[^~]+~~|(?<![\w*])\*[^*\s][^*]*\*(?![\w*]))")]
    private static partial Regex Inline();

    [GeneratedRegex(@"^(?<indent>\s*)(?:(?<bullet>[-*+])|(?<number>\d{1,4})[.)])\s+(?:\[(?<box>[ xX])\]\s+)?(?<text>.*)$")]
    private static partial Regex Item();

    [GeneratedRegex(@"^\s*\|?\s*:?-{3,}:?\s*(?:\|\s*:?-{3,}:?\s*)+\|?\s*$")]
    private static partial Regex TableDivider();

    [GeneratedRegex(@"^\s*(?:-{3,}|\*{3,}|_{3,})\s*$")]
    private static partial Regex Rule();

    [GeneratedRegex(@"^\s*!\[(?<alt>[^\]]*)\]\(<?(?<path>[^)>]+)>?\)\s*$")]
    private static partial Regex Picture();

    [GeneratedRegex(@"^\[!(?<kind>NOTE|TIP|IMPORTANT|WARNING|CAUTION)\]\s*", RegexOptions.IgnoreCase)]
    private static partial Regex Note();

    [GeneratedRegex(@"<summary>(?<title>.*?)</summary>", RegexOptions.IgnoreCase)]
    private static partial Regex Summary();

    [GeneratedRegex(@"\\([\\`*_{}\[\]()#+.!>~-])")]
    private static partial Regex Escape();

    [GeneratedRegex(@"```.*?(?:```|$)|`[^`]*`|\]\([^)]*\)|https?://\S+", RegexOptions.Singleline)]
    private static partial Regex NotProse();

    [GeneratedRegex(@"<br\s*/?>", RegexOptions.IgnoreCase)]
    private static partial Regex LineBreak();

    private static readonly FontFamily Mono = FontFamily.Parse("Cascadia Mono,Consolas,Menlo,monospace");

    internal static bool IsListItem(string line) => Item().IsMatch(line);

    public static bool ReadsRightToLeft(string text) => RtlText.IsRtlProse(NotProse().Replace(text, " "));

    /// <param name="link">What a link or a named file opens, or null when it may not be opened.</param>
    /// <param name="picture">The picture a path stands for, or null when there is none to show.</param>
    /// <param name="rtl">The direction, when the caller knows it from more text than this.</param>
    public static Control View(string text, double maxWidth = 760, Action<string>? copy = null, Func<string, Action?>? link = null, Func<string, Control?>? picture = null, bool? rtl = null)
    {
        var writer = new Writer(maxWidth, copy, link, picture, rtl ?? ReadsRightToLeft(text));
        writer.Write(text.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n'));
        AnswerSelection.Attach(writer.Panel);
        return writer.Panel;
    }

    private sealed class Writer(double maxWidth, Action<string>? copy, Func<string, Action?>? link, Func<string, Control?>? picture, bool rtl)
    {
        public StackPanel Panel { get; } = new() { Spacing = 12, MaxWidth = maxWidth, HorizontalAlignment = rtl ? HorizontalAlignment.Stretch : HorizontalAlignment.Left };
        private readonly HashSet<string> _files = new(StringComparer.Ordinal);
        private readonly WrapPanel _actions = Kit.Wrap();
        private SelectableTextBlock? _block;

        public void Write(string[] lines)
        {
            for (var index = 0; index < lines.Length; index++)
            {
                var line = lines[index];
                var start = line.TrimStart();
                if (start.StartsWith("```", StringComparison.Ordinal))
                {
                    var language = start.TrimStart('`').Trim().Split(' ')[0].ToLowerInvariant();
                    var source = new List<string>();
                    for (index++; index < lines.Length && !lines[index].TrimStart().StartsWith("```", StringComparison.Ordinal); index++) source.Add(lines[index]);
                    Place(AnswerVisuals.Make(language, source, rtl, Cell) ?? CodeCard(string.Join('\n', source), language));
                }
                else if (line.Contains('|') && index + 1 < lines.Length && TableDivider().IsMatch(lines[index + 1]))
                {
                    var rows = new List<string[]> { Cells(line) };
                    for (index += 2; index < lines.Length && lines[index].Contains('|') && lines[index].Trim().Length > 0; index++) rows.Add(Cells(lines[index]));
                    index--;
                    Place(new FitTable(rows, rtl, Cell));
                }
                else if (Rule().IsMatch(line))
                {
                    var rule = new Border { Height = 1, HorizontalAlignment = HorizontalAlignment.Stretch, Margin = new Thickness(0, 2) };
                    rule.Res(Border.BackgroundProperty, "BorderBrush");
                    Place(rule);
                }
                else if (Item().IsMatch(line))
                {
                    var items = new List<(Match Item, List<string> More)>();
                    for (; index < lines.Length; index++)
                    {
                        if (Item().Match(lines[index]) is { Success: true } item) items.Add((item, []));
                        // A line that goes on under an item belongs to it; an empty line belongs when another item follows.
                        else if (lines[index].Trim().Length > 0 && char.IsWhiteSpace(lines[index][0]) && !lines[index].TrimStart().StartsWith("```", StringComparison.Ordinal)) items[^1].More.Add(lines[index].Trim());
                        else if (lines[index].Trim().Length > 0 || index + 1 >= lines.Length || !Item().IsMatch(lines[index + 1])) break;
                    }
                    index--;
                    Place(List(items));
                }
                else if (start.StartsWith('>'))
                {
                    var quoted = new List<string>();
                    for (; index < lines.Length && lines[index].TrimStart().StartsWith('>'); index++)
                    {
                        var inner = lines[index].TrimStart()[1..];
                        quoted.Add(inner.StartsWith(' ') ? inner[1..] : inner);
                    }
                    index--;
                    Place(Quote(quoted));
                }
                else if (Picture().Match(line) is { Success: true } image)
                {
                    var path = image.Groups["path"].Value.Trim();
                    if (picture?.Invoke(path) is { } shown) Place(shown);
                    else Prose($"[{(image.Groups["alt"].Value is { Length: > 0 } alt ? alt : path)}]({path})");
                }
                else if (start.StartsWith("<details", StringComparison.OrdinalIgnoreCase))
                {
                    var title = "";
                    var body = new List<string>();
                    for (; index < lines.Length; index++)
                    {
                        var part = lines[index];
                        if (Summary().Match(part) is { Success: true } match) { title = match.Groups["title"].Value.Replace("**", ""); part = Summary().Replace(part, ""); }
                        var end = part.Contains("</details>", StringComparison.OrdinalIgnoreCase);
                        part = part.Replace("<details>", "", StringComparison.OrdinalIgnoreCase).Replace("</details>", "", StringComparison.OrdinalIgnoreCase);
                        if (part.Trim().Length > 0 || body.Count > 0) body.Add(part);
                        if (end) break;
                    }
                    Place(Disclosure.Create(Kit.Text(title.Length > 0 ? title : "More", "subtitle"), Inner(body), title.Length > 0 ? title : "more"));
                }
                else Prose(line);
            }
            EndBlock();
            if (Panel.Children.Count == 0) Panel.Children.Add(Block());
            if (_actions.Children.Count > 0) Panel.Children.Add(_actions);
        }

        private void Prose(string line)
        {
            // Agents write <br> for a line break; alone on its line it is an empty line.
            if (LineBreak().Replace(line, "").Trim().Length == 0) line = "";
            if (_block is null && line.Trim().Length == 0 && Panel.Children.Count > 0) return;
            var heading = line.TrimStart();
            var level = heading.TakeWhile(ch => ch == '#').Count();
            var isHeading = level is > 0 and <= 6 && heading.Length > level && heading[level] == ' ';
            if (_block is null) { _block = Block(); Panel.Children.Add(_block); }
            else _block.Inlines!.Add(new Run("\n"));
            if (isHeading) _block.Inlines!.Add(Run(heading[(level + 1)..].Replace("**", ""), true, false, level == 1 ? 21 : level == 2 ? 18.5 : 16));
            else
            {
                Inlines(_block, line);
                if (rtl && line.Trim().Length > 0) _block.Inlines!.Add(new Run("\u200F"));
            }
        }

        private void Place(Control control) { EndBlock(); Panel.Children.Add(control); }

        // A block that ends before a list, a table or a card keeps no empty line at its foot: the spacing between blocks is the gap.
        private void EndBlock()
        {
            while (_block?.Inlines is { Count: > 0 } inlines && inlines[^1] is Run { Text: "\n" or "" }) inlines.RemoveAt(inlines.Count - 1);
            if (_block is { Inlines.Count: 0 }) Panel.Children.Remove(_block);
            _block = null;
        }

        private SelectableTextBlock Block()
        {
            var made = Kit.Selectable("", "body");
            made.LineSpacing = 4;
            made.MaxWidth = maxWidth;
            if (rtl) RtlText.Force(made);
            return made;
        }

        private SelectableTextBlock Cell(string text, bool heading)
        {
            var cell = Kit.Selectable("", "body");
            if (rtl) RtlText.Force(cell, 14.5); else cell.FontSize = 13.5;
            Inlines(cell, text, heading);
            return cell;
        }

        private Control List(IReadOnlyList<(Match Item, List<string> More)> items)
        {
            var list = new StackPanel { Spacing = 6 };
            if (rtl) list.FlowDirection = FlowDirection.RightToLeft;
            var steps = new List<int> { 0 };
            // Numbers of one list share a width, so the words after them stand in one line.
            var digits = items.Max(entry => entry.Item.Groups["number"].Length);
            foreach (var (item, more) in items)
            {
                var indent = item.Groups["indent"].Value.Replace("\t", "    ").Length;
                while (steps.Count > 1 && steps[^1] > indent) steps.RemoveAt(steps.Count - 1);
                if (indent > steps[^1] + 1) steps.Add(indent);
                var text = Block();
                Inlines(text, item.Groups["text"].Value);
                foreach (var line in more) { text.Inlines!.Add(new Run("\n")); Inlines(text, line); }
                if (rtl) text.Inlines!.Add(new Run("\u200F"));
                AnswerSelection.SetLead(text, new string(' ', (steps.Count - 1) * 2) + (item.Groups["box"].Success ? item.Groups["box"].Value.Trim().Length > 0 ? "[x] " : "[ ] " : item.Groups["number"].Success ? item.Groups["number"].Value + ". " : "- "));
                Control marker;
                if (item.Groups["box"].Success)
                {
                    var done = item.Groups["box"].Value.Trim().Length > 0;
                    marker = new Border { Width = 16, Height = 16, CornerRadius = new CornerRadius(5), BorderThickness = new Thickness(done ? 0 : 1.5), Margin = new Thickness(0, rtl ? 6 : 3, 0, 0),
                        VerticalAlignment = VerticalAlignment.Top, Child = done ? Kit.Icon(Icons.Check, 11, "AccentTextBrush") : null }
                        .Res(Border.BorderBrushProperty, "Text3Brush");
                    if (done) marker.Res(Border.BackgroundProperty, "AccentBrush");
                    AutomationProperties.SetName(marker, done ? "Done" : "Open");
                }
                else
                {
                    // Not selectable text: a copy takes the sign from the block it stands before.
                    var sign = new TextBlock { Text = item.Groups["number"].Success ? item.Groups["number"].Value + "." : steps.Count > 1 ? "◦" : "•" };
                    sign.Classes.Add("body");
                    sign.Res(TextBlock.ForegroundProperty, "Text2Brush");
                    if (rtl) RtlText.Force(sign);
                    if (item.Groups["number"].Success) sign.MinWidth = 8 + digits * 9;
                    marker = sign;
                }
                var row = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*"), ColumnSpacing = 9, Margin = new Thickness((steps.Count - 1) * 20, 0, 0, 0), Children = { marker, text } };
                Grid.SetColumn(text, 1);
                list.Children.Add(row);
            }
            return list;
        }

        private Control Quote(List<string> lines)
        {
            var kind = lines.Count > 0 && Note().Match(lines[0].TrimStart()) is { Success: true } match ? match.Groups["kind"].Value.ToUpperInvariant() : "";
            if (kind.Length == 0)
            {
                var bar = new Border { Child = Inner(lines), BorderThickness = new Thickness(3, 0, 0, 0), Padding = new Thickness(14, 2, 0, 2) };
                if (rtl) bar.FlowDirection = FlowDirection.RightToLeft;
                return bar.Res(Border.BorderBrushProperty, "BorderBrush");
            }
            lines[0] = Note().Replace(lines[0].TrimStart(), "");
            if (lines[0].Length == 0) lines.RemoveAt(0);
            var (icon, tone) = kind switch
            {
                "TIP" => (Icons.Check, Tone.Success), "IMPORTANT" => (Icons.Star, Tone.Info), "WARNING" => (Icons.Alert, Tone.Warning),
                "CAUTION" => (Icons.Alert, Tone.Danger), _ => (Icons.Info, Tone.Info),
            };
            var keys = Kit.ToneKeys(tone);
            var sign = Kit.Icon(icon, 17, keys.Foreground);
            sign.VerticalAlignment = VerticalAlignment.Top;
            sign.Margin = new Thickness(0, rtl ? 6 : 2, 0, 0);
            var body = Inner(lines);
            var row = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*"), ColumnSpacing = 11, Children = { sign, body } };
            Grid.SetColumn(body, 1);
            if (rtl) row.FlowDirection = FlowDirection.RightToLeft;
            var card = new Border { Child = row, CornerRadius = new CornerRadius(10), Padding = new Thickness(14, 11) };
            card.Res(Border.BackgroundProperty, keys.Background);
            AutomationProperties.SetName(card, kind[..1] + kind[1..].ToLowerInvariant());
            return card;
        }

        private Control Inner(IEnumerable<string> lines)
        {
            var inner = new Writer(maxWidth, copy, link, picture, rtl);
            inner.Write([.. lines]);
            return inner.Panel;
        }

        private void Inlines(SelectableTextBlock block, string line, bool heading = false)
        {
            var links = new List<(int Start, int End, Action Open)>();
            var inlines = block.Inlines!;
            int Written() => inlines.Text?.Length ?? 0;
            var at = 0;
            foreach (Match match in Link().Matches(line))
            {
                Styled(line[at..match.Index]);
                at = match.Index + match.Length;
                var bare = match.Groups[3].Success;
                var target = bare ? match.Groups[3].Value : match.Groups[2].Value;
                var label = bare ? target : match.Groups[1].Value;
                if (link?.Invoke(target) is not { } open) { Styled(label); continue; }
                var start = Written();
                var run = new Run(label.Replace("**", "").Replace("`", "")) { TextDecorations = Avalonia.Media.TextDecorations.Underline };
                run.Bind(TextElement.ForegroundProperty, run.GetResourceObservable("AccentBrush"));
                inlines.Add(run);
                links.Add((start, start + run.Text!.Length, open));
                if (!target.StartsWith("http", StringComparison.OrdinalIgnoreCase)) FileButton(label, target, open);
            }
            Styled(line[at..]);
            if (links.Count > 0) LinkClicks.Add(block, links);

            void Styled(string part)
            {
                foreach (var piece in Inline().Split(part))
                {
                    if (piece.Length == 0) continue;
                    if (piece.Length > 4 && piece.StartsWith("**", StringComparison.Ordinal) && piece.EndsWith("**", StringComparison.Ordinal)) inlines.Add(Run(piece[2..^2], true, false, null));
                    else if (piece.Length > 4 && piece.StartsWith("~~", StringComparison.Ordinal) && piece.EndsWith("~~", StringComparison.Ordinal))
                        inlines.Add(new Run(piece[2..^2]) { TextDecorations = Avalonia.Media.TextDecorations.Strikethrough });
                    else if (piece.Length > 2 && piece[0] == '`' && piece[^1] == '`')
                    {
                        var code = piece[1..^1];
                        inlines.Add(Run(code, heading, true, null));
                        if (link?.Invoke(code) is { } open) FileButton(code, code, open);
                    }
                    else if (piece.Length > 2 && piece[0] == '*' && piece[^1] == '*') inlines.Add(new Run(piece[1..^1]) { FontStyle = FontStyle.Italic });
                    else inlines.Add(Run(Escape().Replace(LineBreak().Replace(piece, "\n"), "$1"), heading, false, null));
                }
            }
        }

        private void FileButton(string label, string target, Action open)
        {
            if (_files.Add(target)) _actions.Children.Add(Kit.Button(label, open, "link"));
        }

        /// <summary>Code on its own surface, left to right, wrapped to the width, with its copy button. A long piece opens in place.</summary>
        private Control CodeCard(string value, string language)
        {
            const int most = 24;
            var lines = value.Split('\n');
            var code = Kit.Selectable("", "body");
            code.FlowDirection = FlowDirection.LeftToRight;
            code.TextWrapping = TextWrapping.Wrap;
            void Fill(int count)
            {
                code.Inlines!.Clear();
                if (language is not ("diff" or "patch")) { code.Inlines.Add(Run(string.Join('\n', lines.Take(count)), false, true, 13)); return; }
                for (var index = 0; index < count && index < lines.Length; index++)
                {
                    var run = Run((index == 0 ? "" : "\n") + lines[index], false, true, 13);
                    var key = lines[index].StartsWith('+') ? "SuccessBrush" : lines[index].StartsWith('-') ? "DangerBrush" : lines[index].StartsWith("@@", StringComparison.Ordinal) ? "Text3Brush" : "";
                    if (key.Length > 0) run.Bind(TextElement.ForegroundProperty, run.GetResourceObservable(key));
                    code.Inlines.Add(run);
                }
            }
            Fill(lines.Length > most + 6 ? most : lines.Length);
            var body = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto"), FlowDirection = FlowDirection.LeftToRight, Children = { code } };
            if (copy is not null)
            {
                var button = Kit.IconButton(Icons.Copy, "Copy code", () => copy(value));
                button.VerticalAlignment = VerticalAlignment.Top;
                Grid.SetColumn(button, 1);
                body.Children.Add(button);
            }
            var whole = Kit.Column(4, body);
            if (lines.Length > most + 6)
            {
                Button more = null!;
                more = Kit.Button($"Show all {lines.Length} lines", () => { Fill(lines.Length); whole.Children.Remove(more); }, "link");
                more.HorizontalAlignment = HorizontalAlignment.Left;
                whole.Children.Add(more);
            }
            var card = new Border { Child = whole, Padding = new Thickness(14, 10, 8, 10), CornerRadius = new CornerRadius(10), MaxWidth = maxWidth, HorizontalAlignment = HorizontalAlignment.Stretch };
            card.Res(Border.BackgroundProperty, "Surface2Brush");
            return card;
        }
    }

    private static Run Run(string value, bool bold, bool mono, double? size)
    {
        var run = new Run(value);
        if (bold) run.FontWeight = FontWeight.SemiBold;
        if (mono) run.FontFamily = Mono;
        if (size is { } fontSize) run.FontSize = fontSize;
        return run;
    }

    private static string[] Cells(string line)
    {
        var row = line.Trim();
        if (row.StartsWith('|')) row = row[1..];
        if (row.EndsWith('|')) row = row[..^1];
        return row.Replace("\\|", "\u0001").Split('|').Select(cell => cell.Replace('\u0001', '|').Trim()).ToArray();
    }
}

/// <summary>Links inside text a person can still select: a click opens one, a drag selects it.</summary>
internal static class LinkClicks
{
    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<SelectableTextBlock, List<(int Start, int End, Action Open)>> Known = new();

    public static void Add(SelectableTextBlock block, IEnumerable<(int Start, int End, Action Open)> links)
    {
        if (Known.TryGetValue(block, out var list)) { list.AddRange(links); return; }
        Known.Add(block, list = [.. links]);
        Action? At(Avalonia.Input.PointerEventArgs args)
        {
            var hit = block.TextLayout.HitTestPoint(args.GetPosition(block));
            return hit.IsInside ? list.FirstOrDefault(item => hit.TextPosition >= item.Start && hit.TextPosition < item.End).Open : null;
        }
        block.PointerMoved += (_, args) => block.Cursor = At(args) is null ? null : new Avalonia.Input.Cursor(Avalonia.Input.StandardCursorType.Hand);
        block.AddHandler(Avalonia.Input.InputElement.PointerReleasedEvent, (_, args) =>
        {
            if (args.InitialPressMouseButton == Avalonia.Input.MouseButton.Left && string.IsNullOrEmpty(block.SelectedText)) At(args)?.Invoke();
        }, Avalonia.Interactivity.RoutingStrategies.Bubble, handledEventsToo: true);
    }
}
