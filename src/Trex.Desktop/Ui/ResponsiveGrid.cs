using Avalonia;
using Avalonia.Controls;

namespace Trex.Desktop.Ui;

/// <summary>
/// A wrapping card grid: as many columns as fit at <see cref="MinCellWidth"/>, cells share the width equally, and every card in a row
/// gets the row's height, so a footer pinned to the bottom of each card lines up. A child marked with <see cref="SpanProperty"/>
/// takes a whole row (an opened detail card, a notice, a "show more" button). The window narrows from many columns to two to one with no overflow.
/// </summary>
public sealed class ResponsiveGrid : Panel
{
    public static readonly AttachedProperty<bool> SpanProperty = AvaloniaProperty.RegisterAttached<ResponsiveGrid, Control, bool>("Span");
    public static bool GetSpan(Control control) => control.GetValue(SpanProperty);
    public static void SetSpan(Control control, bool value) => control.SetValue(SpanProperty, value);

    public double MinCellWidth { get; set; } = 300;
    public double Gap { get; set; } = 12;

    static ResponsiveGrid()
    {
        AffectsParentMeasure<ResponsiveGrid>(SpanProperty);
        AffectsMeasure<ResponsiveGrid>(SpanProperty);
    }

    /// <summary>Number of columns for a given width. Public so tests can check the reflow.</summary>
    public int ColumnsFor(double width) => Math.Max(1, (int)Math.Floor((width + Gap) / (MinCellWidth + Gap)));

    private List<List<Control>> Rows(int columns)
    {
        var rows = new List<List<Control>>();
        List<Control>? current = null;
        foreach (var child in Children)
        {
            if (!child.IsVisible) continue;
            if (GetSpan(child)) { rows.Add([child]); current = null; continue; }
            if (current is null || current.Count == columns) { current = []; rows.Add(current); }
            current.Add(child);
        }
        return rows;
    }

    protected override Size MeasureOverride(Size availableSize)
    {
        var width = double.IsInfinity(availableSize.Width) ? MinCellWidth : availableSize.Width;
        var columns = ColumnsFor(width);
        var cell = (width - (columns - 1) * Gap) / columns;
        var total = 0.0;
        foreach (var row in Rows(columns))
        {
            var spanning = row.Count == 1 && GetSpan(row[0]);
            var rowHeight = 0.0;
            foreach (var child in row)
            {
                child.Measure(new Size(spanning ? width : cell, double.PositiveInfinity));
                rowHeight = Math.Max(rowHeight, child.DesiredSize.Height);
            }
            total += rowHeight + Gap;
        }
        return new Size(width, Math.Max(0, total - Gap));
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        var columns = ColumnsFor(finalSize.Width);
        var cell = (finalSize.Width - (columns - 1) * Gap) / columns;
        var y = 0.0;
        foreach (var row in Rows(columns))
        {
            var spanning = row.Count == 1 && GetSpan(row[0]);
            var rowHeight = row.Max(child => child.DesiredSize.Height);
            for (var i = 0; i < row.Count; i++)
            {
                if (spanning) { row[i].Arrange(new Rect(0, y, finalSize.Width, rowHeight)); continue; }
                // Whole pixels, with the last column ending exactly at the right edge, so rounding never pushes a card out.
                var left = Math.Round(i * (cell + Gap)); var right = Math.Round((i + 1) * (cell + Gap) - Gap);
                row[i].Arrange(new Rect(left, y, right - left, rowHeight));
            }
            y += rowHeight + Gap;
        }
        return new Size(finalSize.Width, Math.Max(0, y - Gap));
    }
}
