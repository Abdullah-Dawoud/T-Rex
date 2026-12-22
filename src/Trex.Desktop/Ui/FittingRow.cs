using Avalonia;
using Avalonia.Controls;

namespace Trex.Desktop.Ui;

/// <summary>
/// A row of tabs that never runs under what stands beside it. The active tab always has its full place; the others keep their order and the
/// last ones step aside when the row is too narrow. Whatever steps aside must also be reachable somewhere else, such as a menu.
/// </summary>
internal sealed class FittingRow : Panel
{
    private readonly HashSet<Control> _shown = [];

    /// <summary>Where a child that stepped aside is put: outside the row, which clips it. A button keeps its minimum size, so a zero-size place still draws it.</summary>
    private const double Outside = -10000;

    public FittingRow() => ClipToBounds = true;

    public double Spacing { get; set; } = 2;

    protected override Size MeasureOverride(Size available)
    {
        foreach (var child in Children) child.Measure(Size.Infinity);
        _shown.Clear();
        double width = 0, height = 0;
        foreach (var child in Children.OrderBy(child => child.Classes.Contains("active") ? 0 : 1).ToArray())
        {
            var next = width + (width > 0 ? Spacing : 0) + child.DesiredSize.Width;
            if (_shown.Count > 0 && next > available.Width) break;
            _shown.Add(child);
            width = next;
            height = Math.Max(height, child.DesiredSize.Height);
        }
        return new Size(Math.Min(width, available.Width), height);
    }

    protected override Size ArrangeOverride(Size final)
    {
        double x = 0;
        foreach (var child in Children)
        {
            var shown = _shown.Contains(child);
            Avalonia.Input.KeyboardNavigation.SetIsTabStop(child, shown);
            if (!shown) { child.Arrange(new Rect(Outside, 0, child.DesiredSize.Width, final.Height)); continue; }
            var width = Math.Min(child.DesiredSize.Width, Math.Max(0, final.Width - x));
            child.Arrange(new Rect(x, 0, width, final.Height));
            x += child.DesiredSize.Width + Spacing;
        }
        return final;
    }
}
