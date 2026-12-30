using System.Runtime.CompilerServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;

namespace Trex.Desktop.Ui;

/// <summary>
/// Arabic and Hebrew text reads right to left, in larger type with more line height. A text block that reads right to left (<see cref="IsRtl"/>)
/// gets right-to-left flow (so the sentence, its punctuation and any embedded English or numbers sit in natural order), a font that has
/// good Arabic shapes, and about 10% more size and 1.8x line height. Everything else is left exactly as it was.
/// </summary>
public static class RtlText
{
    private static readonly ConditionalWeakTable<TextBlock, object> Original = new();
    private static readonly FontFamily ArabicFont = new("Segoe UI, Tahoma, Noto Naskh Arabic, Arial");

    /// <summary>
    /// Right to left when the text starts in Arabic or Hebrew, or when these make up at least a third of its letters: a message that begins
    /// with a program's name and goes on in Arabic is an Arabic message.
    /// </summary>
    public static bool IsRtl(string? text)
    {
        var (rtl, other, first) = Letters(text);
        return rtl > 0 && (first || rtl * 2 >= other);
    }

    private static (int Rtl, int Other, bool StartsRtl) Letters(string? text)
    {
        int rtl = 0, other = 0;
        var first = false;
        foreach (var letter in text ?? "")
        {
            if (!char.IsLetter(letter)) continue;
            if (IsRtlLetter(letter)) { first |= rtl + other == 0; rtl++; } else other++;
        }
        return (rtl, other, first);
    }

    /// <summary>
    /// Every text box in the app is written in the direction of its own text. In a left-to-right box Arabic mixed with English put the caret
    /// before the words being typed, and a space moved it somewhere else. An empty box goes back to the direction of the page.
    /// </summary>
    public static void FollowTyping() => TextBox.TextProperty.Changed.AddClassHandler<TextBox>((box, _) => Follow(box));

    private static void Follow(TextBox box)
    {
        if (box.PasswordChar != default) return;
        var (rtl, other, first) = Letters(box.Text);
        if (rtl + other == 0)
        {
            if (string.IsNullOrEmpty(box.Text)) box.ClearValue(Control.FlowDirectionProperty);
            return;
        }
        // A message still being written turns with its first Arabic letters, also after an English name, and a long English name in the
        // middle never turns it back.
        var wanted = rtl > 0 && (first || rtl * 6 >= other) ? FlowDirection.RightToLeft : FlowDirection.LeftToRight;
        if (box.FlowDirection != wanted) box.FlowDirection = wanted;
    }

    /// <summary>
    /// For a whole answer: right to left when Arabic or Hebrew makes up at least a third of its letters. Technical Arabic is full of English
    /// names, so counting for a majority put such answers in the wrong direction.
    /// </summary>
    public static bool IsRtlProse(string? text)
    {
        var (rtl, other, _) = Letters(text);
        return rtl > 0 && rtl * 2 >= other;
    }

    private static bool IsRtlLetter(char letter) => letter is >= '\u0590' and <= '\u08FF' or >= '\uFB1D' and <= '\uFDFF' or >= '\uFE70' and <= '\uFEFC';

    /// <summary>
    /// A line that ends in a Latin word and a full stop ("... lion.glb.") was laid out with the stop on the wrong side of the word. The
    /// invisible right-to-left mark after it settles where the line ends. Lines that already end in an Arabic letter are left alone.
    /// </summary>
    public static string Settle(string text) => string.Join('\n', text.Split('\n').Select(line =>
        line.Length == 0 || IsRtlLetter(line[^1]) || line[^1] == '\u200F' ? line : line + '\u200F'));

    /// <summary>Gives a block right-to-left flow and Arabic type, for text built from runs (which has no <c>Text</c> to follow).</summary>
    public static void Force(TextBlock block, double size = 15.5)
    {
        block.FlowDirection = FlowDirection.RightToLeft;
        block.FontFamily = ArabicFont;
        block.FontSize = size;
        block.LineHeight = Math.Round(size * 1.75);
    }

    /// <summary>Applies the rule now and again whenever the block's text changes.</summary>
    public static T Attach<T>(T block) where T : TextBlock
    {
        Apply(block);
        block.PropertyChanged += (_, e) => { if (e.Property == TextBlock.TextProperty) Apply(block); };
        block.AttachedToVisualTree += (_, _) => Apply(block);
        return block;
    }

    private sealed record Saved(double FontSize, double LineHeight, FontFamily Family);

    private static void Apply(TextBlock block)
    {
        var rtl = IsRtl(block.Text);
        var applied = Original.TryGetValue(block, out var saved);
        if (rtl && !applied)
        {
            Original.Add(block, new Saved(block.FontSize, block.LineHeight, block.FontFamily));
            block.FlowDirection = FlowDirection.RightToLeft;
            block.FontFamily = ArabicFont;
            block.FontSize = Math.Round(block.FontSize * 1.1, 1);
            block.LineHeight = block.FontSize * 1.8;
        }
        else if (!rtl && applied && saved is Saved original)
        {
            Original.Remove(block);
            block.ClearValue(Control.FlowDirectionProperty);
            block.FontSize = original.FontSize; block.LineHeight = original.LineHeight; block.FontFamily = original.Family;
        }
    }
}
