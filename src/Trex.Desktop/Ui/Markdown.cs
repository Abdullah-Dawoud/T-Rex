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
/// An agent's answer. A left-to-right answer keeps its paragraphs and code in one text block, so a selection can cross every line of it.
/// A right-to-left answer (Arabic, Hebrew) reads right to left, and its code sits in left-to-right blocks of its own, because one text
/// layout has one direction. Tables are real tables in both. Link actions are resolved by the caller against its navigation policy.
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

    [GeneratedRegex(@"```.*?(?:```|$)|`[^`]*`|\]\([^)]*\)|https?://\S+", RegexOptions.Singleline)]
    private static partial Regex NotProse();

    [GeneratedRegex(@"<br\s*/?>", RegexOptions.IgnoreCase)]
    private static partial Regex LineBreak();

    private static readonly FontFamily Mono = FontFamily.Parse("Cascadia Mono,Consolas,Menlo,monospace");

    public static Control View(string text, double maxWidth = 760, Action<string>? copy = null, Func<string, Action?>? link = null)
    {
        var rtl = RtlText.IsRtlProse(NotProse().Replace(text, " "));
        var controls = new StackPanel { Spacing = 12, MaxWidth = maxWidth };
        if (rtl) controls.HorizontalAlignment = HorizontalAlignment.Stretch;
        var actions = Kit.Wrap();
        var targets = new HashSet<string>(StringComparer.Ordinal);
        var source = new List<string>();
        var snippets = 0;
        SelectableTextBlock? block = null;
        var lines = text.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n');
        var code = false;
        for (var index = 0; index < lines.Length; index++)
        {
            var line = lines[index];
            if (line.TrimStart().StartsWith("```", StringComparison.Ordinal))
            {
                if (code) FinishSnippet();
                else if (rtl) EndBlock();
                code = !code;
                continue;
            }
            if (code) { source.Add(line); if (!rtl) { NewLine(); Add(line, mono: true); } continue; }
            if (line.Contains('|') && index + 1 < lines.Length && TableDivider().IsMatch(lines[index + 1]))
            {
                var rows = new List<string[]> { Cells(line) };
                for (index += 2; index < lines.Length && lines[index].Contains('|') && lines[index].Trim().Length > 0; index++) rows.Add(Cells(lines[index]));
                index--;
                EndBlock();
                controls.Children.Add(Table(rows));
                continue;
            }
            // Agents write <br> for a line break; alone on its line it is an empty line.
            if (LineBreak().Replace(line, "").Trim().Length == 0) line = "";
            if (block is null && line.Trim().Length == 0 && controls.Children.Count > 0) continue;
            NewLine();
            var heading = line.TrimStart();
            var level = heading.TakeWhile(ch => ch == '#').Count();
            if (level is > 0 and <= 6 && heading.Length > level && heading[level] == ' ')
            {
                Add(heading[(level + 1)..].Replace("**", ""), bold: true, size: level <= 2 ? 20 : 16);
                continue;
            }
            Inlines(Bullet().Replace(line, "$1• "), Add);
            if (rtl && line.Trim().Length > 0) Add("\u200F");
        }
        if (code) FinishSnippet();
        EndBlock();
        if (controls.Children.Count == 0) controls.Children.Add(Block());
        if (actions.Children.Count > 0) controls.Children.Add(actions);
        return controls;

        SelectableTextBlock Block()
        {
            var made = Kit.Selectable("", "body");
            made.LineSpacing = 4;
            made.MaxWidth = maxWidth;
            if (rtl) RtlText.Force(made);
            return made;
        }

        void NewLine()
        {
            if (block is null) { block = Block(); controls.Children.Add(block); }
            else Add("\n");
        }

        // A block that ends before a table or a code card keeps no empty line at its foot: the spacing between blocks is the gap.
        void EndBlock()
        {
            while (block?.Inlines is { Count: > 0 } inlines && inlines[^1] is Run { Text: "\n" or "" }) inlines.RemoveAt(inlines.Count - 1);
            if (block is { Inlines.Count: 0 }) controls.Children.Remove(block);
            block = null;
        }

        void Inlines(string line, Action<string, bool, bool, double?> add)
        {
            foreach (var part in Inline().Split(Link().Replace(line, match =>
            {
                AddTarget(match.Groups[1].Value, match.Groups[2].Value);
                return match.Groups[1].Value;
            })))
            {
                if (part.Length == 0) continue;
                if (part.StartsWith("**", StringComparison.Ordinal) && part.EndsWith("**", StringComparison.Ordinal) && part.Length > 4)
                    add(part[2..^2], true, false, null);
                else if (part.StartsWith('`') && part.EndsWith('`') && part.Length > 2)
                {
                    add(part[1..^1], false, true, null);
                    AddTarget(part[1..^1], part[1..^1]);
                }
                else add(Escape().Replace(LineBreak().Replace(part, "\n"), "$1"), false, false, null);
            }
        }

        void AddTarget(string label, string target)
        {
            if (targets.Contains(target) || link?.Invoke(target) is not { } open) return;
            targets.Add(target);
            actions.Children.Add(Kit.Button(label, open, "link"));
        }

        void FinishSnippet()
        {
            var value = string.Join('\n', source);
            source.Clear();
            if (rtl) { controls.Children.Add(CodeCard(value, maxWidth, copy)); return; }
            if (copy is null || value.Length == 0) return;
            var number = ++snippets;
            actions.Children.Add(Kit.Button($"Copy code {number}", () => copy(value), "link"));
        }

        void Add(string value, bool bold = false, bool mono = false, double? size = null) => block!.Inlines!.Add(Run(value, bold, mono, size));

        Control Table(List<string[]> rows)
        {
            var columns = rows.Max(row => row.Length);
            var grid = new Grid { FlowDirection = rtl ? FlowDirection.RightToLeft : FlowDirection.LeftToRight };
            for (var column = 0; column < columns; column++) grid.ColumnDefinitions.Add(new ColumnDefinition(GridLength.Auto));
            for (var row = 0; row < rows.Count; row++)
            {
                grid.RowDefinitions.Add(new RowDefinition(GridLength.Auto));
                for (var column = 0; column < columns; column++)
                {
                    var cell = Kit.Selectable("", "body");
                    cell.MaxWidth = 340;
                    if (rtl) RtlText.Force(cell, 14.5);
                    else cell.FontSize = 13.5;
                    var header = row == 0;
                    Inlines(column < rows[row].Length ? rows[row][column] : "", (value, bold, mono, size) => cell.Inlines!.Add(Run(value, bold || header, mono, size)));
                    var box = new Border { Child = cell, Padding = new Thickness(12, 7), BorderThickness = new Thickness(0, 0, 0, row == rows.Count - 1 ? 0 : 1) };
                    box.Res(Border.BorderBrushProperty, "BorderBrush");
                    if (header) box.Res(Border.BackgroundProperty, "Surface2Brush");
                    Grid.SetRow(box, row); Grid.SetColumn(box, column);
                    grid.Children.Add(box);
                }
            }
            var frame = new Border { Child = new ScrollViewer { Content = grid, HorizontalScrollBarVisibility = ScrollBarVisibility.Auto, VerticalScrollBarVisibility = ScrollBarVisibility.Disabled },
                CornerRadius = new CornerRadius(10), BorderThickness = new Thickness(1), ClipToBounds = true, HorizontalAlignment = rtl ? HorizontalAlignment.Right : HorizontalAlignment.Left };
            frame.Res(Border.BorderBrushProperty, "BorderBrush");
            AutomationProperties.SetName(frame, "Table");
            return frame;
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
        return row.Split('|').Select(cell => cell.Trim()).ToArray();
    }

    /// <summary>Code on its own surface, left to right, with its copy button.</summary>
    private static Control CodeCard(string value, double maxWidth, Action<string>? copy)
    {
        var code = Kit.Selectable("", "body");
        code.Inlines!.Add(Run(value, false, true, 13));
        code.FlowDirection = FlowDirection.LeftToRight;
        code.TextWrapping = TextWrapping.NoWrap;
        var scroll = new ScrollViewer { Content = code, HorizontalScrollBarVisibility = ScrollBarVisibility.Auto, VerticalScrollBarVisibility = ScrollBarVisibility.Disabled };
        var body = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto"), FlowDirection = FlowDirection.LeftToRight, Children = { scroll } };
        if (copy is not null)
        {
            var button = Kit.IconButton(Icons.Copy, "Copy code", () => copy(value));
            button.VerticalAlignment = VerticalAlignment.Top;
            Grid.SetColumn(button, 1);
            body.Children.Add(button);
        }
        var card = new Border { Child = body, Padding = new Thickness(14, 10, 8, 10), CornerRadius = new CornerRadius(10), MaxWidth = maxWidth };
        card.Res(Border.BackgroundProperty, "Surface2Brush");
        return card;
    }
}
