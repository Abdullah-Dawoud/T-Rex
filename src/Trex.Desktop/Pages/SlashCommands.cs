using System.Text.RegularExpressions;
using Trex.Desktop.Ui;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;

namespace Trex.Desktop.Pages;

/// <summary>One entry of the slash menu: a built-in command or a loaded skill.</summary>
public sealed record SlashEntry(string Command, string Description, string Kind, string? SkillId = null)
{
    public bool IsSkill => SkillId is not null;
}

/// <summary>Parsing and matching for the "/" menu. Pure text logic, so it is tested without a window.</summary>
public static class SlashCommands
{
    public static readonly IReadOnlyList<SlashEntry> BuiltIn =
    [
        new("/compact", "Compress this conversation's context into a summary", "command"),
        new("/context", "Open the context window breakdown", "command"),
        new("/clear", "Start a new conversation", "command"),
        new("/plan", "Switch to Plan mode (optionally followed by what to plan)", "command"),
        new("/status", "Show what the current request is doing", "command"),
        new("/full-access", "Turn Full Access on or off for this project", "command"),
    ];

    /// <summary>True while the user is still typing the command word: starts with "/" and has no space or newline yet.</summary>
    public static bool IsOpen(string? text) => !string.IsNullOrEmpty(text) && text[0] == '/' && text.IndexOfAny([' ', '\n', '\r', '\t']) < 0;

    /// <summary>The command word for a skill: lower-case letters, digits and dashes.</summary>
    public static string SkillCommand(string name) => "/" + Regex.Replace(name.Trim().ToLowerInvariant(), @"[^a-z0-9]+", "-", RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(100)).Trim('-');

    public static IReadOnlyList<SlashEntry> Match(string? text, IEnumerable<SlashEntry> skills)
    {
        if (!IsOpen(text)) return [];
        var all = BuiltIn.Concat(skills.Where(skill => skill.Command.Length > 1)
            .GroupBy(skill => skill.Command, StringComparer.Ordinal).Select(group => group.First()));
        var prefix = text!.ToLowerInvariant();
        return all.Where(entry => entry.Command.StartsWith(prefix, StringComparison.Ordinal))
            .Concat(all.Where(entry => !entry.Command.StartsWith(prefix, StringComparison.Ordinal) && entry.Command.Contains(prefix[1..], StringComparison.Ordinal) && prefix.Length > 1))
            .ToList();
    }

    /// <summary>Splits "/plan build a site" into the entry and "build a site". Null when the first word is not a known command.</summary>
    public static (SlashEntry Entry, string Arguments)? Parse(string? text, IEnumerable<SlashEntry> skills)
    {
        if (string.IsNullOrWhiteSpace(text) || text.TrimStart()[0] != '/') return null;
        var trimmed = text.Trim();
        var split = trimmed.IndexOfAny([' ', '\n', '\r', '\t']);
        var word = (split < 0 ? trimmed : trimmed[..split]).ToLowerInvariant();
        var entry = BuiltIn.Concat(skills).FirstOrDefault(item => item.Command == word);
        return entry is null ? null : (entry, split < 0 ? "" : trimmed[(split + 1)..].Trim());
    }
}

/// <summary>The menu itself: sits above the composer, follows the arrow keys, and picks with Enter, Tab or a click.</summary>
public sealed class SlashPalette : Border
{
    private readonly StackPanel _rows = Kit.Column(0);
    private IReadOnlyList<SlashEntry> _items = [];
    private int _index;

    public event Action<SlashEntry>? Picked;

    public SlashPalette()
    {
        Classes.Add("panel");
        IsVisible = false;
        Padding = new Thickness(4);
        MaxHeight = 280;
        Child = new ScrollViewer { Content = _rows, HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled };
        Avalonia.Automation.AutomationProperties.SetName(this, "Slash commands");
    }

    public SlashEntry? Current => IsVisible && _index >= 0 && _index < _items.Count ? _items[_index] : null;

    public void Update(string? text, IEnumerable<SlashEntry> skills)
    {
        _items = SlashCommands.Match(text, skills);
        _index = 0;
        IsVisible = _items.Count > 0;
        Rebuild();
    }

    public void Close() { _items = []; IsVisible = false; }

    public void Move(int step)
    {
        if (_items.Count == 0) return;
        _index = (_index + step + _items.Count) % _items.Count;
        Rebuild();
    }

    private void Rebuild()
    {
        _rows.Children.Clear();
        for (var i = 0; i < _items.Count; i++)
        {
            var entry = _items[i];
            var row = new Grid { ColumnDefinitions = new ColumnDefinitions("150,*"), ColumnSpacing = 10, Margin = new Thickness(2) };
            var name = Kit.Text(entry.Command, "small");
            name.FontWeight = FontWeight.SemiBold;
            row.Children.Add(name);
            var description = Kit.Text(entry.IsSkill ? "Skill · " + entry.Description : entry.Description, "caption", "Text3Brush");
            description.TextTrimming = TextTrimming.CharacterEllipsis;
            Grid.SetColumn(description, 1);
            row.Children.Add(description);
            var frame = new Border { Child = row, Padding = new Thickness(8, 5), CornerRadius = new CornerRadius(6), Cursor = new Cursor(StandardCursorType.Hand) };
            if (i == _index) frame.Res(Border.BackgroundProperty, "Surface2Brush");
            frame.PointerPressed += (_, _) => Picked?.Invoke(entry);
            _rows.Children.Add(frame);
        }
    }
}
