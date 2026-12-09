using System.Globalization;
using Trex.Core.Memory;
using Trex.Desktop.Ui;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;

namespace Trex.Desktop.Pages;

/// <summary>
/// "What T-Rex remembers": a short list of plain facts about the person's projects, in their own words, with Add, Edit, Pin and Delete.
/// No hashes, no sources, no jargon. Everything technical lives on the other tab.
/// </summary>
internal sealed class MemoryFactsView
{
    private readonly MainWindow _window;
    private readonly Func<MemoryStore> _store;
    private readonly Func<MemoryGrant> _grant;
    private readonly StackPanel _cards = Kit.Column(8);
    private Button? _addButton;
    internal const string AddPlaceholder = "Add something to remember…";
    internal const string AddNeedsProject = "Open a project to add a memory";
    private readonly TextBox _add = new() { PlaceholderText = AddPlaceholder, MaxLength = 400, AcceptsReturn = false };
    private readonly TextBlock _empty = Kit.Text("", "body");
    private int _revision;
    private List<MemoryRecord> _records = [];
    private IReadOnlyList<MemoryConflict> _conflicts = [];
    private IReadOnlyDictionary<string, string> _states = new Dictionary<string, string>();

    public MemoryFactsView(MainWindow window, Func<MemoryStore> store, Func<MemoryGrant> grant)
    {
        _window = window; _store = store; _grant = grant;
    }

    public const string PinTag = "pinned";

    /// <summary>Where "Review both records" goes: the page opens the pair on the tab that can act on it.</summary>
    public Action? Review { get; set; }

    public Control Build()
    {
        AutomationProperties.SetName(_add, "Add a memory");
        _add.KeyDown += (_, e) => { if (e.Key == Avalonia.Input.Key.Enter) _ = AddAsync(); };
        var add = _addButton = Kit.Button("+ Add Memory", () => _ = AddAsync(), "primary");
        var bar = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto"), ColumnSpacing = 8 };
        bar.Children.Add(_add);
        Grid.SetColumn(add, 1); bar.Children.Add(add);
        _empty.TextWrapping = Avalonia.Media.TextWrapping.Wrap;
        return Kit.Column(12, bar, _empty, _cards);
    }

    /// <summary>Facts a person would recognise: not run logs and not temporary task state.</summary>
    internal static bool IsFact(MemoryRecord record) => record.Kind is not (MemoryKind.AgentActivity or MemoryKind.TaskState) && record.Status is not (MemoryStatus.Superseded or MemoryStatus.Archived or MemoryStatus.Historical);

    internal static string Label(MemoryRecord record) => record.Kind switch
    {
        MemoryKind.DeveloperPreference => "Preference",
        MemoryKind.Decision => "Decision",
        MemoryKind.Terminology => "Name",
        MemoryKind.Workflow => "Result",
        MemoryKind.BusinessRule => "Rule",
        MemoryKind.Architecture => "Project fact",
        _ => "Note",
    };

    /// <summary>
    /// One date form for the whole memory page: the day, the month as a word, and the time of day only where the time is
    /// the point. "12/08/2026" is 8 December here and 12 August to anyone who writes dates day-first, so the month is
    /// never a number.
    /// </summary>
    internal static string Stamp(DateTimeOffset at, bool withTime = false) =>
        at.ToLocalTime().ToString(withTime ? "d MMM yyyy, HH:mm" : "d MMM yyyy", CultureInfo.InvariantCulture);

    internal static string Origin(MemoryRecord record) => record.Source.Type switch
    {
        "user" => "Added by you",
        "session" => "Learned from a run",
        "import" => "From imported history",
        _ => "From your project",
    };

    public async void Reload()
    {
        var revision = ++_revision;
        var grant = _grant();
        // With no project there is nowhere to save, so the input and its button are off and say why; the page's one
        // statement about it is the note at the top.
        var canAdd = grant.ProjectId.Length > 0;
        _add.IsEnabled = canAdd;
        _add.PlaceholderText = canAdd ? AddPlaceholder : AddNeedsProject;
        if (_addButton is not null) _addButton.IsEnabled = canAdd;
        if (!canAdd)
        {
            _cards.Children.Clear();
            _empty.IsVisible = false;
            return;
        }
        try
        {
            var projectRoot = _window.Workspace.Project?.Path ?? "";
            // The tab asks for the two facts it needs to stay honest, instead of being handed one and not the other: a
            // record that disagrees with another record is not the same thing as a record whose source has moved on.
            var facts = await Task.Run(() =>
            {
                var store = _store();
                var records = store.Search(grant with { ReadGlobal = false }, "", 100).Select(hit => hit.Record).Where(IsFact)
                    .OrderByDescending(item => item.Tags.Contains(PinTag)).ThenByDescending(item => item.UpdatedAt).ToList();
                var guard = new MemorySourceGuard(store, grant, projectRoot);
                return (Records: records, Conflicts: store.Conflicts(grant, ""),
                    States: (IReadOnlyDictionary<string, string>)records.ToDictionary(record => record.Id, record => guard.Check(record).State));
            });
            if (revision != _revision) return;
            _records = facts.Records;
            _conflicts = facts.Conflicts;
            _states = facts.States;
            RenderCards();
        }
        catch (Exception ex) when (ex is InvalidOperationException or IOException or UnauthorizedAccessException or Microsoft.Data.Sqlite.SqliteException)
        {
            _empty.Text = "Memory is not available right now: " + Trex.Core.Runtime.Redactor.Redact(ex.Message);
            _empty.IsVisible = true;
        }
    }

    private void RenderCards()
    {
        _cards.Children.Clear();
        _empty.IsVisible = _records.Count == 0;
        _empty.Text = "Nothing yet. As you work, T-Rex notes things like the company, the target format and the main results here. You can also add your own.";
        foreach (var record in _records) _cards.Children.Add(Card(record));
    }

    /// <summary>
    /// The one place a source state becomes a mark, so the two tabs that show records cannot drift into two vocabularies.
    /// </summary>
    internal static Control? SourceStateBadge(string? state) => state switch
    {
        "source-changed" => Kit.Badge("Source changed since saved", Tone.Warning),
        "source-unavailable" => Kit.Badge("Source missing", Tone.Warning),
        _ => null,
    };

    /// <summary>
    /// What a record is, where its text alone does not say. A run's output file is stored as a memory, and a person
    /// offered Pin and Delete on "Latest result: pass1.txt" is owed the sentence that says it is a file name.
    /// </summary>
    internal static string? WhatItIs(MemoryRecord record) => record.Content.StartsWith("Latest result: ", StringComparison.Ordinal)
        ? "The file the last run produced. Deleting this removes the note, not the file."
        : null;

    private Control Card(MemoryRecord record)
    {
        var pinned = record.Tags.Contains(PinTag);
        var text = Kit.Selectable(record.Content, "body");
        text.TextWrapping = Avalonia.Media.TextWrapping.Wrap;
        var marks = new List<Control>();
        var conflict = _conflicts.FirstOrDefault(pair => pair.A.Id == record.Id || pair.B.Id == record.Id);
        if (conflict is not null)
        {
            var other = conflict.A.Id == record.Id ? conflict.B : conflict.A;
            var badge = Kit.Badge("Contradicts another saved record", Tone.Warning);
            ToolTip.SetTip(badge, "Also saved: " + Kit.Excerpt(other.Content, 160));
            marks.Add(badge);
        }
        if (SourceStateBadge(_states.GetValueOrDefault(record.Id)) is { } sourceMark) marks.Add(sourceMark);
        var meta = Kit.Row(8, [pinned ? Kit.Badge("Pinned", Tone.Accent, Icons.Check) : null, .. marks,
            Kit.Badge(Label(record), Tone.Neutral),
            Kit.Text(Origin(record) + " · " + Stamp(record.UpdatedAt), "caption", "Text3Brush")]);
        var edit = Kit.Button("Edit", () => _ = EditAsync(record), "subtle");
        var pin = Kit.Button(pinned ? "Unpin" : "Pin", () => _ = PinAsync(record), "subtle");
        var delete = Kit.Button("Delete", () => _ = DeleteAsync(record), "subtle");
        foreach (var (button, verb) in new[] { (edit, "Edit"), (pin, pinned ? "Unpin" : "Pin"), (delete, "Delete") })
            AutomationProperties.SetName(button, verb + " memory: " + (record.Content.Length > 40 ? record.Content[..40] : record.Content));
        var actions = Kit.Row(4, edit, pin, delete);
        if (conflict is not null) actions.Children.Add(Kit.Button("Review both records", () => Review?.Invoke(), "subtle"));
        var body = Kit.Column(6, text);
        // A saved line a person cannot place is not something they can pin or delete with confidence: the card says what
        // kind of thing it is holding, and the whole stored text stays above it.
        if (WhatItIs(record) is { } what) body.Children.Add(Kit.Text(what, "caption", "Text3Brush"));
        var card = Kit.Card(Kit.Column(6, body, meta, actions), 14);
        AutomationProperties.SetName(card, "Memory: " + record.Content);
        return card;
    }

    private async Task AddAsync()
    {
        var value = (_add.Text ?? "").Trim();
        if (value.Length == 0) return;
        var grant = _grant();
        if (grant.ProjectId.Length == 0) { _window.Toast("Open a project first", "Memories belong to a project.", ToastKind.Info); return; }
        try
        {
            await Task.Run(() => _store().Record(grant, new MemoryRecord { Kind = KindFor(value), Content = value, Scope = MemoryScope.Project, Source = new("user", "statement", "Explicit user statement") }));
            _add.Text = "";
            Reload();
        }
        catch (Exception ex) when (ex is ArgumentException or UnauthorizedAccessException or InvalidOperationException)
        { _window.Toast("Not saved", Trex.Core.Runtime.Redactor.Redact(ex.Message), ToastKind.Error); }
    }

    internal static MemoryKind KindFor(string text) =>
        text.StartsWith("Company", StringComparison.OrdinalIgnoreCase) || text.StartsWith("Brand", StringComparison.OrdinalIgnoreCase) || text.StartsWith("Client", StringComparison.OrdinalIgnoreCase) ? MemoryKind.Terminology
        : text.Contains("prefer", StringComparison.OrdinalIgnoreCase) || text.StartsWith("Target", StringComparison.OrdinalIgnoreCase) || text.StartsWith("Language", StringComparison.OrdinalIgnoreCase) ? MemoryKind.DeveloperPreference
        : text.StartsWith("Decided", StringComparison.OrdinalIgnoreCase) || text.Contains("decision", StringComparison.OrdinalIgnoreCase) ? MemoryKind.Decision
        : MemoryKind.Architecture;

    private async Task EditAsync(MemoryRecord record)
    {
        var box = new TextBox { Text = record.Content, AcceptsReturn = true, MinHeight = 90, MaxLength = 400, TextWrapping = Avalonia.Media.TextWrapping.Wrap, MinWidth = 380 };
        AutomationProperties.SetName(box, "Memory text");
        if (await _window.Dialogs.ShowAsync("Edit memory", box, ["Save", "Cancel"]) != 0) return;
        var value = (box.Text ?? "").Trim();
        if (value.Length == 0 || value == record.Content) return;
        await Replace(record, record with { Content = value, Kind = record.Source.Type == "user" ? KindFor(value) : record.Kind });
    }

    private Task PinAsync(MemoryRecord record) =>
        Replace(record, record with { Tags = record.Tags.Contains(PinTag) ? record.Tags.Where(tag => tag != PinTag).ToArray() : [.. record.Tags, PinTag] });

    private async Task Replace(MemoryRecord old, MemoryRecord replacement)
    {
        var grant = _grant();
        try
        {
            // The edit is the person's own word now, so its source becomes the person.
            await Task.Run(() => _store().Supersede(grant, old.Id, replacement with { Source = old.Source.Type == "user" ? old.Source : new("user", "statement", "Edited by you") }));
            Reload();
        }
        catch (Exception ex) when (ex is ArgumentException or UnauthorizedAccessException or InvalidOperationException)
        { _window.Toast("Could not change this memory", Trex.Core.Runtime.Redactor.Redact(ex.Message), ToastKind.Error); }
    }

    private async Task DeleteAsync(MemoryRecord record)
    {
        if (!await _window.ConfirmAsync("Delete this memory?", "T-Rex will forget: " + record.Content, "Delete", "Keep")) return;
        try { await Task.Run(() => _store().Delete(_grant(), record.Id)); Reload(); }
        catch (Exception ex) when (ex is UnauthorizedAccessException or InvalidOperationException)
        { _window.Toast("Could not delete", Trex.Core.Runtime.Redactor.Redact(ex.Message), ToastKind.Error); }
    }
}
