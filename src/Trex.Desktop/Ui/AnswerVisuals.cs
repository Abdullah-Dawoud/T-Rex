using System.Globalization;
using System.Text.RegularExpressions;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Shapes;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Styling;

namespace Trex.Desktop.Ui;

/// <summary>
/// Figures an agent can put in an answer by writing a fenced block of plain lines. They are drawn with the app's own controls, so they are
/// as light as text, follow the theme and fit any width; read as text, in a file or another program, the same lines still make sense.
/// <code>
/// ```stats   value tiles        label | value | note
/// ```steps   a course of work   done, now, next or failed | title | detail
/// ```chart   bar, line or share title on the first line, then label | number
/// ```cards   options side by side  # title | tag, then lines; + for a strength, - for a weakness
/// </code>
/// A block that cannot be read this way is shown as it was written.
/// </summary>
internal static partial class AnswerVisuals
{
    [GeneratedRegex(@"[-−]?\d[\d,]*(?:\.\d+)?")]
    private static partial Regex Number();

    [GeneratedRegex(@"^\s*(?<form>bar|line|share)s?\s*(?::\s*(?<title>.*))?$", RegexOptions.IgnoreCase)]
    private static partial Regex ChartHead();

    // One order for both themes, checked for colour-blind readers. Every part also carries its name and number in words.
    private static readonly string[] Dark = ["#338ced", "#e76624", "#00a888", "#d28e05", "#e24d8b", "#0aac23"];
    private static readonly string[] Light = ["#257de0", "#f47230", "#00b894", "#f2a600", "#ee7fac", "#008a17"];

    private static IBrush Colour(int index) =>
        new SolidColorBrush(Color.Parse((Application.Current?.ActualThemeVariant == ThemeVariant.Light ? Light : Dark)[index]));

    private static string[] Parts(string line) => line.Trim().Trim('|').Split('|').Select(part => part.Trim()).ToArray();

    public static Control? Make(string language, IReadOnlyList<string> source, bool rtl, Func<string, bool, SelectableTextBlock> cell)
    {
        var lines = source.Where(line => line.Trim().Length > 0).ToList();
        if (lines.Count == 0) return null;
        var made = language switch
        {
            "stats" => Stats(lines, cell),
            "steps" => Steps(lines, cell),
            "chart" => Chart(lines, cell),
            "cards" => Cards(lines, cell),
            _ => null,
        };
        if (made is not null && rtl) made.FlowDirection = FlowDirection.RightToLeft;
        return made;
    }

    private static Border Tile(Control child)
    {
        var tile = new Border { Child = child, CornerRadius = new CornerRadius(12), Padding = new Thickness(15, 12), VerticalAlignment = VerticalAlignment.Stretch };
        tile.Res(Border.BackgroundProperty, "Surface2Brush");
        return tile;
    }

    private static SelectableTextBlock Quiet(this SelectableTextBlock text) { text.Res(TextBlock.ForegroundProperty, "Text2Brush"); return text; }

    private static Control? Stats(List<string> lines, Func<string, bool, SelectableTextBlock> cell)
    {
        var rows = lines.Select(Parts).Where(row => row.Length >= 2).Take(12).ToList();
        if (rows.Count == 0) return null;
        var grid = new ResponsiveGrid { MinCellWidth = 160, Gap = 10 };
        foreach (var row in rows)
        {
            var value = cell(row[1], true);
            value.FontSize = 23;
            value.LineHeight = double.NaN;
            var text = Kit.Column(3, cell(row[0], false).Quiet(), value, row.Length > 2 && row[2].Length > 0 ? cell(row[2], false).Quiet() : null);
            grid.Children.Add(Tile(text));
        }
        AutomationProperties.SetName(grid, "Key figures");
        return grid;
    }

    private static Control? Steps(List<string> lines, Func<string, bool, SelectableTextBlock> cell)
    {
        var rows = lines.Select(Parts).Select(row => row.Length > 1 && State(row[0]) is { } state ? (State: state, Title: row[1], Detail: row.Length > 2 ? row[2] : "")
            : (State: "next", Title: row[0], Detail: row.Length > 1 ? row[1] : "")).ToList();
        var list = new StackPanel();
        for (var index = 0; index < rows.Count; index++)
        {
            var (state, title, detail) = rows[index];
            var (icon, key, name) = state switch
            {
                "done" => (Icons.Check, "SuccessBrush", "Done"), "now" => (Icons.Play, "AccentBrush", "Now"),
                "failed" => (Icons.Close, "DangerBrush", "Did not work"), _ => ("", "Text3Brush", "Next"),
            };
            var dot = new Border { Width = 22, Height = 22, CornerRadius = new CornerRadius(11), BorderThickness = new Thickness(1.5), Child = icon.Length > 0 ? Kit.Icon(icon, 11, key) : null };
            dot.Res(Border.BorderBrushProperty, key);
            AutomationProperties.SetName(dot, name);
            var line = new Border { Width = 1.5, HorizontalAlignment = HorizontalAlignment.Center, IsVisible = index < rows.Count - 1 };
            line.Res(Border.BackgroundProperty, "BorderStrongBrush");
            var rail = new Grid { RowDefinitions = new RowDefinitions("Auto,*"), Children = { dot, line } };
            Grid.SetRow(line, 1);
            var words = Kit.Column(2, cell(title, true), detail.Length > 0 ? cell(detail, false).Quiet() : null);
            words.Margin = new Thickness(0, 1, 0, index < rows.Count - 1 ? 16 : 0);
            var row = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*"), ColumnSpacing = 12, Children = { rail, words } };
            Grid.SetColumn(words, 1);
            list.Children.Add(row);
        }
        AutomationProperties.SetName(list, "Steps");
        return list;

        static string? State(string word) => word.ToLowerInvariant() switch
        {
            "done" or "x" or "✓" or "✅" => "done", "now" or "doing" or "current" or "running" => "now",
            "next" or "todo" or "later" or "" => "next", "failed" or "error" or "blocked" => "failed", _ => null,
        };
    }

    private static Control? Cards(List<string> lines, Func<string, bool, SelectableTextBlock> cell)
    {
        var grid = new ResponsiveGrid { MinCellWidth = 230, Gap = 10 };
        StackPanel? card = null;
        foreach (var line in lines)
        {
            var text = line.Trim();
            if (text.StartsWith('#'))
            {
                var head = Parts(text.TrimStart('#'));
                card = Kit.Column(7, cell(head[0], true));
                if (head.Length > 1 && head[1].Length > 0) { var tag = Kit.Badge(head[1], Tone.Accent, ""); tag.HorizontalAlignment = HorizontalAlignment.Left; card.Children.Add(tag); }
                grid.Children.Add(Tile(card));
                continue;
            }
            if (card is null) return null;
            var good = text.StartsWith("+ ", StringComparison.Ordinal);
            var bad = text.StartsWith("- ", StringComparison.Ordinal);
            if (!good && !bad) { card.Children.Add(cell(text, false).Quiet()); continue; }
            var sign = Kit.Icon(good ? Icons.Check : Icons.Close, 13, good ? "SuccessBrush" : "DangerBrush");
            sign.VerticalAlignment = VerticalAlignment.Top;
            sign.Margin = new Thickness(0, 4, 0, 0);
            AutomationProperties.SetName(sign, good ? "Strength" : "Weakness");
            var words = cell(text[2..], false);
            var row = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*"), ColumnSpacing = 8, Children = { sign, words } };
            Grid.SetColumn(words, 1);
            card.Children.Add(row);
        }
        AutomationProperties.SetName(grid, "Options");
        return grid.Children.Count == 0 ? null : grid;
    }

    private static Control? Chart(List<string> lines, Func<string, bool, SelectableTextBlock> cell)
    {
        if (ChartHead().Match(lines[0]) is not { Success: true } head) return null;
        var points = new List<(string Label, double Value, string Shown)>();
        foreach (var row in lines.Skip(1).Select(Parts))
        {
            if (row.Length < 2 || Number().Match(row[1]) is not { Success: true } number
                || !double.TryParse(number.Value.Replace(",", "").Replace('−', '-'), NumberStyles.Float, CultureInfo.InvariantCulture, out var value)) return null;
            points.Add((row[0], value, row[1]));
        }
        if (points.Count == 0) return null;
        var form = head.Groups["form"].Value.ToLowerInvariant();
        Control? figure = form switch
        {
            "share" => points.Any(point => point.Value < 0) || points.Sum(point => point.Value) <= 0 ? null : Share(points, cell),
            "line" when points.Count > 2 => Line(points, cell),
            _ => points.Any(point => point.Value < 0) ? null : Bars(points, cell),
        };
        if (figure is null) return null;
        var title = head.Groups["title"].Value.Trim();
        AutomationProperties.SetName(figure, title.Length > 0 ? title : "Chart");
        return Tile(Kit.Column(12, title.Length > 0 ? cell(title, true) : null, figure));
    }

    /// <summary>Amounts side by side: the name, the bar and the number on one row, so nothing has to be looked up.</summary>
    private static Control Bars(List<(string Label, double Value, string Shown)> points, Func<string, bool, SelectableTextBlock> cell)
    {
        var most = points.Max(point => point.Value);
        var list = Kit.Column(9);
        foreach (var (label, value, shown) in points.Take(40))
        {
            var share = most <= 0 ? 0 : value / most;
            var bar = new Border { Height = 12, CornerRadius = new CornerRadius(0, 4, 4, 0), Background = Colour(0), MinWidth = value > 0 ? 2 : 0, VerticalAlignment = VerticalAlignment.Center };
            var track = new Grid { ColumnDefinitions = [new(Math.Max(share, 0.0001), GridUnitType.Star), new(Math.Max(1 - share, 0.0001), GridUnitType.Star)], Children = { bar } };
            var number = cell(shown, false);
            number.TextAlignment = TextAlignment.End;
            number.MinWidth = 44;
            var row = new Grid { ColumnDefinitions = new ColumnDefinitions("3*,6*,Auto"), ColumnSpacing = 12, Background = Brushes.Transparent, Children = { cell(label, false).Quiet(), track, number } };
            Grid.SetColumn(track, 1); Grid.SetColumn(number, 2);
            ToolTip.SetTip(row, label + ": " + shown);
            list.Children.Add(row);
        }
        return list;
    }

    /// <summary>Parts of a whole. After five the small ones are one part, "Other".</summary>
    private static Control Share(List<(string Label, double Value, string Shown)> points, Func<string, bool, SelectableTextBlock> cell)
    {
        var total = points.Sum(point => point.Value);
        var parts = points.Where(point => point.Value > 0).ToList();
        if (parts.Count > Dark.Length) parts = [.. parts.Take(Dark.Length - 1), ("Other", parts.Skip(Dark.Length - 1).Sum(point => point.Value), "")];
        var bar = new Grid { Height = 18, ColumnSpacing = 2 };
        var names = new WrapPanel { ItemSpacing = 18, LineSpacing = 6 };
        for (var index = 0; index < parts.Count; index++)
        {
            var (label, value, shown) = parts[index];
            var percent = (value / total).ToString("P0", CultureInfo.InvariantCulture).Replace(" ", "");
            bar.ColumnDefinitions.Add(new ColumnDefinition(value, GridUnitType.Star));
            var piece = new Border { Background = Colour(index), CornerRadius = new CornerRadius(index == 0 ? 4 : 0, index == parts.Count - 1 ? 4 : 0, index == parts.Count - 1 ? 4 : 0, index == 0 ? 4 : 0) };
            ToolTip.SetTip(piece, $"{label}: {(shown.Length > 0 ? shown + ", " : "")}{percent}");
            Grid.SetColumn(piece, index);
            bar.Children.Add(piece);
            var key = new Border { Width = 10, Height = 10, CornerRadius = new CornerRadius(3), Background = Colour(index), VerticalAlignment = VerticalAlignment.Center };
            names.Children.Add(Kit.Row(7, key, cell($"{label} · {percent}", false)));
        }
        return Kit.Column(12, bar, names);
    }

    private static Control Line(List<(string Label, double Value, string Shown)> points, Func<string, bool, SelectableTextBlock> cell)
    {
        var plot = new Plot(points.Select(point => point.Value).ToArray(), Colour(0)) { Height = 150 };
        plot.PointerMoved += (_, args) =>
        {
            var index = plot.Point(args.GetPosition(plot).X);
            ToolTip.SetTip(plot, points[index].Label + ": " + points[index].Shown);
            plot.Marked = index;
        };
        plot.PointerExited += (_, _) => plot.Marked = -1;
        // The first, the last and the highest say it in words; every other point answers to the pointer.
        var top = points.MaxBy(point => point.Value);
        var first = cell($"{points[0].Label}: {points[0].Shown}", false).Quiet();
        var last = cell($"{points[^1].Label}: {points[^1].Shown}", false).Quiet();
        last.TextAlignment = TextAlignment.End;
        var ends = new Grid { ColumnDefinitions = new ColumnDefinitions("*,*"), Children = { first, last } };
        Grid.SetColumn(last, 1);
        return Kit.Column(8, top.Label == points[0].Label || top.Label == points[^1].Label ? null : cell($"Highest · {top.Label}: {top.Shown}", false).Quiet(), plot, ends);
    }

    private sealed class Plot(double[] values, IBrush colour) : Control
    {
        private int _marked = -1;
        public int Marked { get => _marked; set { if (_marked == value) return; _marked = value; InvalidateVisual(); } }
        public int Point(double x) => Bounds.Width <= 16 ? 0 : Math.Clamp((int)Math.Round((x - 8) / (Bounds.Width - 16) * (values.Length - 1)), 0, values.Length - 1);

        public override void Render(DrawingContext context)
        {
            var size = Bounds.Size;
            context.FillRectangle(Brushes.Transparent, new Rect(size));
            double low = Math.Min(0, values.Min()), high = values.Max();
            // Values far from zero show their course instead of a flat line.
            if (low == 0 && values.Min() > high * .6) low = values.Min() - (high - values.Min()) * .25;
            if (high <= low) high = low + 1;
            Point At(int index) => new(8 + (size.Width - 16) * index / (values.Length - 1), 8 + (size.Height - 16) * (1 - (values[index] - low) / (high - low)));
            var faint = new Pen(this.TryFindResource("BorderBrush", ActualThemeVariant, out var brush) && brush is IBrush found ? found : Brushes.Gray);
            foreach (var part in new[] { 0, .5, 1 }) context.DrawLine(faint, new Point(8, 8 + (size.Height - 16) * part), new Point(size.Width - 8, 8 + (size.Height - 16) * part));
            var shape = new StreamGeometry();
            using (var draw = shape.Open())
            {
                draw.BeginFigure(At(0), false);
                for (var index = 1; index < values.Length; index++) draw.LineTo(At(index));
                draw.EndFigure(false);
            }
            context.DrawGeometry(null, new Pen(colour, 2, lineCap: PenLineCap.Round, lineJoin: PenLineJoin.Round), shape);
            if (values.Length <= 14) for (var index = 0; index < values.Length; index++) context.DrawEllipse(colour, null, At(index), 4, 4);
            if (_marked < 0) return;
            var at = At(_marked);
            context.DrawLine(faint, new Point(at.X, 0), new Point(at.X, size.Height));
            context.DrawEllipse(colour, null, at, 6, 6);
        }
    }
}
