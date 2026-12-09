using Avalonia.Controls;
using Avalonia.Layout;

namespace Trex.Desktop.Ui;

/// <summary>Retains explicit expansion choices when a page rebuilds its controls.</summary>
internal sealed class SectionExpansion
{
    private readonly HashSet<string> _expanded = new(StringComparer.Ordinal);

    public Expander Build(string key, string title, Control content)
    {
        var section = new Expander { Header = title, Content = content, IsExpanded = _expanded.Contains(key),
            HorizontalAlignment = HorizontalAlignment.Stretch };
        section.PropertyChanged += (_, change) =>
        {
            if (change.Property != Expander.IsExpandedProperty) return;
            if (section.IsExpanded)
            {
                _expanded.Add(key);
                // Opening a section near the bottom of a page leaves its content below the fold, which reads as a section with
                // nothing in it. Bring the header up so what it opened onto is on screen.
                section.BringIntoView();
            }
            else _expanded.Remove(key);
        };
        return section;
    }
}
