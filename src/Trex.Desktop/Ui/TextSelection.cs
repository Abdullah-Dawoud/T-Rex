using Avalonia.Controls;

namespace Trex.Desktop.Ui;

/// <summary>Standard clipboard actions for read-only output, paths and errors.</summary>
public static class TextSelection
{
    public static T Enable<T>(T block) where T : SelectableTextBlock
    {
        var copy = new MenuItem { Header = "Copy", InputGesture = Kit.Gesture(Avalonia.Input.Key.C) };
        copy.Click += (_, _) => block.Copy();
        var all = new MenuItem { Header = "Select all", InputGesture = Kit.Gesture(Avalonia.Input.Key.A) };
        all.Click += (_, _) => block.SelectAll();
        var menu = new ContextMenu { Items = { copy, all } };
        menu.Opening += (_, _) => copy.IsEnabled = !string.IsNullOrEmpty(block.SelectedText);
        block.ContextMenu = menu;
        return block;
    }
}
