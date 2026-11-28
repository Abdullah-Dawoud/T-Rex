using Avalonia.Controls;
using Avalonia.LogicalTree;

namespace Trex.Desktop.Ui;

/// <summary>Keeps peer disclosures exclusive without collapsing secondary details inside the selected item.</summary>
public static class InlineDisclosure
{
    public static T OneAtATime<T>(T root) where T : Control
    {
        var peers = root.GetLogicalDescendants().OfType<Expander>()
            .Where(item => !item.GetLogicalAncestors().TakeWhile(parent => parent != root).OfType<Expander>().Any()).ToArray();
        foreach (var expander in peers)
            expander.PropertyChanged += (_, args) =>
            {
                if (args.Property != Expander.IsExpandedProperty || !expander.IsExpanded) return;
                foreach (var peer in peers) if (peer != expander) peer.IsExpanded = false;
            };
        return root;
    }
}
