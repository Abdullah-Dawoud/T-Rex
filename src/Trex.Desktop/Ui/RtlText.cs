using System.Runtime.CompilerServices;
using Avalonia.Controls;
using Avalonia.Media;

namespace Trex.Desktop.Ui;

/// <summary>
/// Arabic and Hebrew text reads right to left, in larger type with more line height. A text block whose letters are mostly right-to-left
/// gets right-to-left flow (so the sentence, its punctuation and any embedded English or numbers sit in natural order), a font that has
/// good Arabic shapes, and about 10% more size and 1.8x line height. Everything else is left exactly as it was.
/// </summary>
public static class RtlText
{
    private static readonly ConditionalWeakTable<TextBlock, object> Original = new();
    private static readonly FontFamily ArabicFont = new("Segoe UI, Tahoma, Noto Naskh Arabic, Arial");

    public static bool IsRtl(string? text)
    {
        int rtl = 0, other = 0;
        foreach (var letter in text ?? "")
        {
            if (!char.IsLetter(letter)) continue;
            if (letter is >= '֐' and <= 'ࣿ' or >= 'יִ' and <= '﷿' or >= 'ﹰ' and <= 'ﻼ') rtl++; else other++;
        }
        return rtl > 0 && rtl >= other;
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
