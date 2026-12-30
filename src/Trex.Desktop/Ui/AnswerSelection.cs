using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using Avalonia.VisualTree;

namespace Trex.Desktop.Ui;

/// <summary>
/// One selection across everything an answer is made of. Text, lists, tables and code stand in blocks of their own; a drag that starts in
/// one goes on through the next, Ctrl+A takes the whole answer, and a copy holds all of it in reading order.
/// </summary>
internal static class AnswerSelection
{
    /// <summary>What stands before a block as a drawn sign, such as a list number, so a copy has it too.</summary>
    private static readonly AttachedProperty<string> LeadProperty = AvaloniaProperty.RegisterAttached<SelectableTextBlock, string>("Lead", typeof(AnswerSelection), "");
    public static void SetLead(SelectableTextBlock block, string lead) => block.SetValue(LeadProperty, lead);

    public static void Attach(Panel root)
    {
        SelectableTextBlock? from = null;
        var start = 0;
        root.AddHandler(InputElement.PointerPressedEvent, (_, args) =>
        {
            if (!args.GetCurrentPoint(root).Properties.IsLeftButtonPressed) return;
            from = (args.Source as Visual)?.FindAncestorOfType<SelectableTextBlock>(includeSelf: true);
            foreach (var block in Blocks(root)) if (!ReferenceEquals(block, from)) block.ClearSelection();
        }, RoutingStrategies.Tunnel);
        root.AddHandler(InputElement.PointerPressedEvent, (_, _) => start = from?.SelectionStart ?? 0, RoutingStrategies.Bubble, handledEventsToo: true);
        root.AddHandler(InputElement.PointerMovedEvent, (_, args) =>
        {
            if (from is null || !args.GetCurrentPoint(root).Properties.IsLeftButtonPressed) return;
            var blocks = Blocks(root);
            var first = blocks.IndexOf(from);
            var last = Under(blocks, root, args.GetPosition(root), first);
            if (first < 0 || last == first) { foreach (var block in blocks) if (!ReferenceEquals(block, from) && block.SelectedText.Length > 0) block.ClearSelection(); return; }
            for (var index = 0; index < blocks.Count; index++)
            {
                var block = blocks[index];
                if (index == first) { block.SelectionStart = start; block.SelectionEnd = last > first ? Length(block) : 0; }
                else if (index == last)
                {
                    var at = Math.Clamp(block.TextLayout.HitTestPoint(args.GetPosition(block)).TextPosition, 0, Length(block));
                    block.SelectionStart = last > first ? 0 : at;
                    block.SelectionEnd = last > first ? at : Length(block);
                }
                else if (index > Math.Min(first, last) && index < Math.Max(first, last)) block.SelectAll();
                else block.ClearSelection();
            }
        }, RoutingStrategies.Bubble, handledEventsToo: true);
        root.AddHandler(InputElement.PointerReleasedEvent, (_, _) => from = null, RoutingStrategies.Bubble, handledEventsToo: true);
        root.AddHandler(InputElement.KeyDownEvent, (_, args) =>
        {
            // The same keys the blocks themselves take on this system.
            if (args.Source is not SelectableTextBlock || root.GetPlatformSettings()?.HotkeyConfiguration.SelectAll.Any(keys => keys.Matches(args)) != true) return;
            foreach (var block in Blocks(root)) block.SelectAll();
            args.Handled = true;
        }, RoutingStrategies.Tunnel);
        root.AddHandler(SelectableTextBlock.CopyingToClipboardEvent, (_, args) =>
        {
            if (Selected(root) is not { } text) return;
            args.Handled = true;
            _ = TopLevel.GetTopLevel(root)?.Clipboard?.SetTextAsync(text);
        });
        root.AddHandler(InputElement.LostFocusEvent, (_, args) => Avalonia.Threading.Dispatcher.UIThread.Post(() =>
        {
            if (root.IsKeyboardFocusWithin || (args.Source as Control)?.ContextMenu?.IsOpen == true) return;
            foreach (var block in Blocks(root)) block.ClearSelection();
        }));
    }

    /// <summary>The selected text when it spans more than one block, or null when one block holds it all and copies it itself.</summary>
    internal static string? Selected(Panel root)
    {
        var blocks = Blocks(root).Where(block => block.SelectedText is { Length: > 0 }).ToList();
        if (blocks.Count < 2) return null;
        var text = new System.Text.StringBuilder();
        double? top = null;
        Visual? part = null;
        foreach (var block in blocks)
        {
            var at = block.TranslatePoint(default, root)?.Y ?? 0;
            var within = block.GetSelfAndVisualAncestors().First(item => ReferenceEquals(item.GetVisualParent(), root));
            // Cells of one row stay on one line, so a table can be pasted into a sheet. An empty line stands between the parts of an answer.
            if (top is { } before) text.Append(!ReferenceEquals(part, within) ? "\n\n" : Math.Abs(at - before) < 2 ? "\t" : "\n");
            if (Math.Min(block.SelectionStart, block.SelectionEnd) == 0) text.Append(block.GetValue(LeadProperty));
            text.Append(block.SelectedText);
            (top, part) = (at, within);
        }
        return text.ToString();
    }

    internal static List<SelectableTextBlock> Blocks(Visual root) => root.GetVisualDescendants().OfType<SelectableTextBlock>()
        .Where(block => block.IsEffectivelyVisible && block.FindAncestorOfType<Button>() is null).ToList();

    private static int Length(SelectableTextBlock block) => (block.Inlines is { Count: > 0 } inlines ? inlines.Text : block.Text)?.Length ?? 0;

    private static int Under(List<SelectableTextBlock> blocks, Visual root, Point point, int fallback)
    {
        var best = fallback;
        for (var index = 0; index < blocks.Count; index++)
        {
            if (blocks[index].TranslatePoint(default, root) is not { } at) continue;
            var box = new Rect(at, blocks[index].Bounds.Size);
            if (box.Contains(point)) return index;
            if (index > fallback && box.Top <= point.Y || index < fallback && box.Bottom >= point.Y && best >= fallback) best = index;
        }
        return best;
    }
}
