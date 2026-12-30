using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;

namespace Trex.Desktop.Ui;

/// <summary>
/// A table that always fits: columns share the width they are given and their words wrap. Where the columns would be too narrow to read,
/// each row becomes a card of its own. Nothing in it scrolls sideways, and a long table opens in place.
/// </summary>
internal sealed class FitTable : Decorator
{
    private const int RowsShown = 12;
    private readonly IReadOnlyList<string[]> _rows;
    private readonly Func<string, bool, SelectableTextBlock> _cell;
    private readonly int _columns;
    private readonly double[] _least;
    private readonly bool _rtl;
    private Control? _table, _cards;
    private bool _all;

    /// <param name="cell">Makes the text of one cell; the flag says it is a heading.</param>
    public FitTable(IReadOnlyList<string[]> rows, bool rtl, Func<string, bool, SelectableTextBlock> cell)
    {
        _rows = rows; _cell = cell; _rtl = rtl;
        _columns = rows.Max(row => row.Length);
        _least = new double[_columns];
        for (var column = 0; column < _columns; column++)
            _least[column] = Math.Clamp(rows.Max(row => column < row.Length ? LongestWord(row[column]) : 0) * 7.4 + 26, 58, 170);
        AutomationProperties.SetName(this, "Table");
    }

    /// <summary>The narrowest this can be and still read as columns.</summary>
    public double LeastWidth => _least.Sum();
    public bool ShowsCards => Child is not null && ReferenceEquals(Child, _cards);

    private static int LongestWord(string text) => text.Replace("**", "").Replace("`", "").Split(' ', '/', '-').Max(word => word.Length);

    protected override Size MeasureOverride(Size available)
    {
        var cards = double.IsFinite(available.Width) && _columns > 1 && LeastWidth > available.Width;
        var wanted = cards ? _cards ??= Cards() : _table ??= Table();
        if (!ReferenceEquals(Child, wanted)) Child = wanted;
        return base.MeasureOverride(available);
    }

    private IEnumerable<string[]> Body => _all || _rows.Count - 1 <= RowsShown + 3 ? _rows.Skip(1) : _rows.Skip(1).Take(RowsShown);
    private int Hidden => _rows.Count - 1 - Body.Count();

    private Control? More()
    {
        if (Hidden == 0) return null;
        var more = Kit.Button($"Show all {_rows.Count - 1} rows", () => { _all = true; _table = _cards = null; InvalidateMeasure(); }, "link");
        more.HorizontalAlignment = HorizontalAlignment.Left;
        return more;
    }

    private Control Table()
    {
        var panel = new Columns(_least) { FlowDirection = _rtl ? FlowDirection.RightToLeft : FlowDirection.LeftToRight };
        var body = Body.ToArray();
        var numbers = Enumerable.Range(0, _columns).Select(column => column > 0 && body.Length > 0 && body.All(row => column >= row.Length || row[column].Length == 0 || IsNumber(row[column]))).ToArray();
        void Add(string[] row, bool heading, bool last)
        {
            for (var column = 0; column < _columns; column++)
            {
                var text = _cell(column < row.Length ? row[column] : "", heading);
                if (numbers[column]) text.TextAlignment = TextAlignment.End;
                var box = new Border { Child = text, Padding = new Thickness(12, 8), BorderThickness = new Thickness(0, 0, 0, last ? 0 : 1) };
                box.Res(Border.BorderBrushProperty, "BorderBrush");
                if (heading) box.Res(Border.BackgroundProperty, "Surface2Brush");
                panel.Children.Add(box);
            }
        }
        Add(_rows[0], true, body.Length == 0);
        for (var index = 0; index < body.Length; index++) Add(body[index], false, index == body.Length - 1);
        var frame = new Border { Child = panel, CornerRadius = new CornerRadius(10), BorderThickness = new Thickness(1), ClipToBounds = true,
            HorizontalAlignment = _rtl ? HorizontalAlignment.Right : HorizontalAlignment.Left };
        frame.Res(Border.BorderBrushProperty, "BorderBrush");
        return More() is { } more ? Kit.Column(4, frame, more) : frame;
    }

    private Control Cards()
    {
        var list = Kit.Column(8);
        list.FlowDirection = _rtl ? FlowDirection.RightToLeft : FlowDirection.LeftToRight;
        foreach (var row in Body)
        {
            var card = Kit.Column(5);
            if (row.Length > 0 && row[0].Length > 0) card.Children.Add(_cell(row[0], true));
            for (var column = 1; column < row.Length; column++)
            {
                if (row[column].Length == 0) continue;
                var name = _cell(column < _rows[0].Length ? _rows[0][column] : "", false);
                name.Res(TextBlock.ForegroundProperty, "Text2Brush");
                var value = _cell(row[column], false);
                var line = new Grid { ColumnDefinitions = new ColumnDefinitions("2*,5*"), ColumnSpacing = 10, Children = { name, value } };
                Grid.SetColumn(value, 1);
                card.Children.Add(line);
            }
            var frame = new Border { Child = card, CornerRadius = new CornerRadius(10), Padding = new Thickness(14, 10) };
            frame.Res(Border.BackgroundProperty, "Surface2Brush");
            list.Children.Add(frame);
        }
        if (More() is { } more) list.Children.Add(more);
        return list;
    }

    internal static bool IsNumber(string text)
    {
        text = text.Trim().Trim('*', '~', '+', '-', '−', '$', '€', '£', '%').Trim();
        return text.Length is > 0 and <= 14 && char.IsDigit(text[0]) && text.Count(char.IsLetter) <= 3;
    }

    /// <summary>Lays cells out row by row. Each column gets what its words need when that fits, and a fair share of the width when it does not.</summary>
    private sealed class Columns(double[] least) : Panel
    {
        private double[] _widths = [], _heights = [];

        protected override Size MeasureOverride(Size available)
        {
            var count = least.Length;
            var natural = new double[count];
            for (var index = 0; index < Children.Count; index++)
            {
                Children[index].Measure(Size.Infinity);
                natural[index % count] = Math.Max(natural[index % count], Children[index].DesiredSize.Width);
            }
            var total = double.IsFinite(available.Width) ? available.Width : natural.Sum();
            _widths = natural.Sum() <= total ? natural : Share(natural, total);
            _heights = new double[(Children.Count + count - 1) / count];
            for (var index = 0; index < Children.Count; index++)
            {
                Children[index].Measure(new Size(_widths[index % count], double.PositiveInfinity));
                _heights[index / count] = Math.Max(_heights[index / count], Children[index].DesiredSize.Height);
            }
            return new Size(_widths.Sum(), _heights.Sum());
        }

        /// <summary>Short columns keep what they need; the long ones share the rest.</summary>
        private double[] Share(double[] natural, double total)
        {
            var widths = new double[natural.Length];
            var open = Enumerable.Range(0, natural.Length).ToList();
            var left = total;
            while (open.Count > 0)
            {
                var fair = left / open.Count;
                var small = open.Where(column => natural[column] <= fair).ToList();
                if (small.Count == 0) break;
                foreach (var column in small) { widths[column] = natural[column]; left -= natural[column]; open.Remove(column); }
            }
            if (open.Count == 0) return widths;
            var spare = Math.Max(0, left - open.Sum(column => least[column]));
            var weight = open.Sum(column => Math.Sqrt(natural[column]));
            foreach (var column in open) widths[column] = Math.Min(least[column], left / open.Count) + spare * Math.Sqrt(natural[column]) / weight;
            return widths;
        }

        protected override Size ArrangeOverride(Size size)
        {
            var count = least.Length;
            double y = 0;
            for (var row = 0; row < _heights.Length; row++)
            {
                double x = 0;
                for (var column = 0; column < count && row * count + column < Children.Count; column++)
                {
                    Children[row * count + column].Arrange(new Rect(x, y, _widths[column], _heights[row]));
                    x += _widths[column];
                }
                y += _heights[row];
            }
            return size;
        }
    }
}
