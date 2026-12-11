using System.Collections.ObjectModel;
using Trex.Core.Agents;
using Trex.Core.Sessions;
using Trex.Desktop.Ui;
using Avalonia.Controls;
using Avalonia.Controls.Templates;
using Avalonia.VisualTree;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Media;
using Trex.Core.Runtime;

namespace Trex.Desktop.Pages;

/// <summary>Retains reading, selection and disclosure state while evidence arrives.</summary>
internal sealed partial class RuntimeDetailsView : UserControl
{
    private readonly ObservableCollection<RuntimeEvent> _items = [];
    private readonly Dictionary<string, bool> _expanded = new(StringComparer.Ordinal);
    private readonly HashSet<string> _expandedOutput = new(StringComparer.Ordinal);
    /// <summary>Command output longer than this folds, so a chatty command does not bury the rest of the detail.</summary>
    private const int OutputLinesShown = 20;
    /// <summary>A detail of more than three lines is a wall, not a line: it folds behind a closed disclosure.</summary>
    internal static bool DetailFolds(string detail) => detail.Count(character => character == '\n') >= 3;
    private readonly StackPanel _detail = Kit.Column(8);
    private readonly TextBlock _category = Kit.Text("", "subtitle"), _source = Kit.Text("", "caption"),
        _result = Kit.Text("", "small"), _usage = Kit.Text("", "small");
    private readonly SelectableTextBlock _title = Kit.Selectable("", "small"), _path = Kit.Selectable("", "small"),
        _text = Kit.Selectable("", "small"), _metadataText = Kit.Selectable("", "caption");
    private readonly StackPanel _single = Kit.Column(8);
    private readonly ListBox _evidence;
    private readonly Grid _evidenceLayer = new();
    private readonly TextDisclosure _metadata;
    /// <summary>A detail long enough to be a wall folds behind this, closed, so the run itself stays on the screen.</summary>
    private readonly TextDisclosure _longDetail = new() { IsExpanded = false, IsVisible = false };
    private readonly ContentControl _operation = new();
    private readonly ContentControl _actions = new();
    private readonly Action<RuntimeEvent>? _open;
    private readonly TextDisclosure _diagnostics = new() { Header = "Technical diagnostics" };
    /// <summary>The short form shown under a line on Home: what happened and its output, without provenance or badges.</summary>
    private readonly bool _minimal;
    private readonly bool _showEvidence;
    private FollowScrollView? _evidenceFollow;
    private string _selected = "";
    private bool _updating;

    public RuntimeDetailsView(ActivityGroup group, RuntimeEvent selected, bool compact, Action<string>? select, Action<RuntimeEvent>? open = null, bool showEvidence = false,
        IReadOnlyList<FileChange>? changes = null, bool minimal = false)
    {
        _open = open; _showEvidence = showEvidence; _minimal = minimal;
        Changes = changes ?? [];
        _single.Children.Add(_title); _single.Children.Add(_path); _single.Children.Add(_text);
        _metadata = new TextDisclosure { Header = "Source metadata", Content = _metadataText };
        _evidence = new ListBox { MaxHeight = compact ? 160 : 240, ItemsSource = _items,
            AutoScrollToSelectedItem = !showEvidence,
            ItemTemplate = new FuncDataTemplate<RuntimeEvent>((item, _) =>
            {
                if (item is null) return null;
                var row = Kit.Column(4, Kit.Text(ActivityProjection.IsProtocol(item.Title) ? "Protocol evidence recorded" : item.Title.Length > 0 ? Redactor.Redact(item.Title) : ActivityProjection.Category(item), "small"),
                    item.Path.Length > 0 ? Kit.Selectable(Redactor.Redact(item.Path), "caption") : null);
                if (item.Detail.Length > 0 || item.Diagnostics.Length > 0 || item.FailureStage.Length > 0)
                {
                    var evidence = string.Join('\n', new[] { item.FailureStage.Length > 0 ? "Stage: " + item.FailureStage : "", item.Detail, item.Diagnostics }.Where(value => value.Length > 0).Distinct());
                    var expander = new TextDisclosure { Header = item.Diagnostics.Length > 0 || ActivityProjection.IsProtocol(item.Detail) || item.Kind == RuntimeEventKind.Error ? "Technical diagnostics" : "Details", Tag = item.Id, IsExpanded = _expanded.GetValueOrDefault(item.Id), Content = Kit.Selectable(Redactor.Redact(evidence), "small") };
                    expander.Toggled += open => _expanded[item.Id] = open;
                    row.Children.Add(expander);
                }
                return row;
            }) };
        _evidence.SelectionChanged += (_, _) =>
        {
            if (!_updating && _evidence.SelectedItem is RuntimeEvent item && item.Id != _selected) select?.Invoke(item.Id);
        };
        _evidence.LayoutUpdated += (_, _) =>
        {
            if (_evidenceFollow is not null || !_evidenceLayer.IsVisible) return;
            if (_evidence.GetVisualDescendants().OfType<ScrollViewer>().FirstOrDefault() is not { } scroll) return;
            _evidenceFollow = new FollowScrollView(scroll, hostScroll: false);
            _evidenceLayer.Children.Add(_evidenceFollow);
        };
        _evidenceLayer.Children.Add(_evidence);
        _category.IsVisible = false; _detail.Children.Add(_category); _detail.Children.Add(_source); _detail.Children.Add(_badges); _detail.Children.Add(_evidenceLayer);
        _detail.Children.Add(_tools); _detail.Children.Add(_single); _detail.Children.Add(_operation); _detail.Children.Add(_changed);
        _detail.Children.Add(_actions); _detail.Children.Add(_result); _detail.Children.Add(_usage);
        _badges.IsVisible = false; _tools.IsVisible = false; _changed.IsVisible = false;
        var scroll = new ScrollViewer { MaxHeight = compact ? 300 : 420, Content = _detail, HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled };
        // The inspector retains its reading position. Only the bounded event list follows appended evidence.
        Content = scroll;
        Update(group, selected);
    }

    public void Update(ActivityGroup group, RuntimeEvent selected)
    {
        _category.Text = ActivityProjection.DisplayTitle(group); _source.Text = RuntimeEvents.SourceLabel(selected.Source); _selected = selected.Id;
        _source.IsVisible = !_minimal;
        _updating = true;
        try
        {
            // Append and update records rather than replacing the collection and its realized rows.
            for (var index = 0; index < group.Events.Count; index++)
            {
                if (index >= _items.Count) _items.Add(group.Events[index]);
                else if (_items[index] != group.Events[index]) _items[index] = group.Events[index];
            }
            while (_items.Count > group.Events.Count) _items.RemoveAt(_items.Count - 1);
            _evidence.SelectedItem = _items.FirstOrDefault(item => item.Id == selected.Id);
        }
        finally { _updating = false; }
        var terminal = group.Events.Any(item => item.Kind is RuntimeEventKind.CommandStarted or RuntimeEventKind.CommandOutput or RuntimeEventKind.CommandCompleted or RuntimeEventKind.TestStarted or RuntimeEventKind.TestCompleted);
        var advanced = selected.Diagnostics.Length > 0 || ActivityProjection.IsInitialization(selected) || selected.Kind == RuntimeEventKind.Error || ActivityProjection.IsProtocol(selected.Detail) || ActivityProjection.IsProtocol(selected.Title);
        // A grouped block replaces the flat evidence list it summarises: one row of tool calls, or one row of changed files.
        var grouped = ToolCalls(group).Length >= 2 || ChangedFiles(Changes, group).Length > 0;
        _evidenceLayer.IsVisible = group.Events.Count > 1 && !grouped && (!terminal || _showEvidence);
        _single.IsVisible = !_evidenceLayer.IsVisible && !terminal && !grouped;
        Set(_title, Redactor.Redact(selected.Title), selected.Title != group.Category && !ActivityProjection.IsProtocol(selected.Title));
        var address = string.Join('\n', new[] { selected.Path, selected.Url }.Where(value => value.Length > 0).Distinct());
        Set(_path, Redactor.Redact(address), address != selected.Title);
        var detail = Redactor.Redact(selected.Detail);
        var folds = selected.Detail != selected.Title && !advanced && DetailFolds(detail);
        // The newest step's detail is shown without a click, which is right for a line and wrong for a wall: a report of
        // fourteen lines pushes the run it describes off the screen. The first line stays, the rest opens on a click.
        Set(_text, folds ? detail.Split('\n')[0] : detail, selected.Detail != selected.Title && !advanced);
        // Added only when there is something folded, so an event with one line of detail carries no empty disclosure at all.
        _longDetail.IsVisible = folds;
        if (folds)
        {
            _longDetail.Header = Kit.Text("Details", "caption");
            _longDetail.Content = Kit.Selectable(detail, "small");
            if (!_single.Children.Contains(_longDetail)) _single.Children.Add(_longDetail);
        }
        else _single.Children.Remove(_longDetail);
        _diagnostics.IsVisible = advanced || group.Events.Any(item => item.Diagnostics.Length > 0 || item.FailureStage.Length > 0 || item.Kind == RuntimeEventKind.Error);
        if (_diagnostics.IsVisible) _diagnostics.Content = Kit.Selectable(Redactor.Redact(string.Join("\n\n", group.Events.Select(item => string.Join('\n', new[] { item.Title, item.FailureStage.Length > 0 ? "Stage: " + item.FailureStage : "", item.Detail, item.Diagnostics }.Where(value => value.Length > 0).Distinct())))), "mono");
        if (_diagnostics.IsVisible && !_detail.Children.Contains(_diagnostics)) _detail.Children.Add(_diagnostics);
        else if (!_diagnostics.IsVisible) _detail.Children.Remove(_diagnostics);
        _operation.Content = terminal ? CommandEvidence(group, selected) : null;
        _operation.IsVisible = terminal;
        var browser = Uri.TryCreate(selected.Url, UriKind.Absolute, out var uri) && uri.UserInfo.Length == 0 && PreviewPolicy.IsAllowedWebTab(uri);
        _actions.Content = _open is null ? null : browser
            ? Kit.Button("Inspect recorded page", () => _open(selected), "subtle", Icons.Globe)
            : selected.Kind is RuntimeEventKind.FileRead or RuntimeEventKind.FileChanged && selected.Path.Length > 0
                ? Kit.Button(selected.Kind == RuntimeEventKind.FileChanged ? "Inspect available changes" : "Preview recorded file", () => _open(selected), "subtle", Icons.File) : null;
        _actions.IsVisible = _actions.Content is not null;
        var result = terminal ? group.Events.LastOrDefault(item => item.Kind is RuntimeEventKind.CommandCompleted or RuntimeEventKind.TestCompleted) ?? selected : selected;
        _result.Text = string.Join(" · ", new[] { result.FailureStage.Length > 0 ? "Stage: " + result.FailureStage : "", result.State, result.ExitCode is { } code ? $"Exit {code}" : "", result.Seconds is { } seconds && double.IsFinite(seconds) && seconds >= 0 ? TaskContributionProjection.Precise(seconds) : "" }.Where(value => value.Length > 0));
        _result.IsVisible = _result.Text.Length > 0;
        _usage.Text = selected.Usage is { } usage ? ProviderUsage.Describe(usage) : ""; _usage.IsVisible = _usage.Text.Length > 0;
        var metadata = new[] { ("Agent", selected.Agent), ("Provider", selected.Provider), ("Model", selected.Model), ("Task", selected.TaskId), ("Run", selected.RunId), ("Native event", selected.NativeType), ("Native ID", selected.NativeId) }
            .Where(pair => !string.IsNullOrWhiteSpace(pair.Item2)).Select(pair => pair.Item1 + ": " + Redactor.Redact(pair.Item2)).ToArray();
        _metadataText.Text = string.Join('\n', metadata);
        // Agent, run and native ids are provenance for the Activity page. Under a line on Home they are noise.
        if (metadata.Length > 0 && !_minimal && !_detail.Children.Contains(_metadata)) _detail.Children.Add(_metadata);
        else if (metadata.Length == 0 || _minimal) _detail.Children.Remove(_metadata);
        var retained = _items.Select(item => item.Id).ToHashSet(StringComparer.Ordinal);
        foreach (var id in _expanded.Keys.Where(id => !retained.Contains(id)).ToArray()) _expanded.Remove(id);
        UpdateBlocks(group);
        _evidenceFollow?.ContentChanged();
    }

    private Control CommandEvidence(ActivityGroup group, RuntimeEvent selected)
    {
        var start = group.Events.FirstOrDefault(item => item.Kind is RuntimeEventKind.CommandStarted or RuntimeEventKind.TestStarted);
        var finish = group.Events.LastOrDefault(item => item.Kind is RuntimeEventKind.CommandCompleted or RuntimeEventKind.TestCompleted);
        var command = Redactor.Redact(group.Events.Select(item => item.Command).FirstOrDefault(value => value.Length > 0) ?? start?.Title ?? group.Title);
        var directory = group.Events.Select(item => item.WorkingDirectory).FirstOrDefault(path => path.Length > 0);
        var streams = group.Events.Where(item => item.Stdout is not null || item.Stderr is not null).ToArray();
        var output = Redactor.Redact(streams.Length > 0
            ? string.Join('\n', streams.Select(item => (item.Stdout is not null ? "stdout:\n" + item.Stdout : "stdout not reported") + "\n" + (item.Stderr is not null ? "stderr:\n" + item.Stderr : "stderr not reported")))
            : string.Join('\n', group.Events.Where(item => item.Kind == RuntimeEventKind.CommandOutput || item == finish).Select(item => item.Detail).Where(value => value.Length > 0)));
        // Output is folded after a bounded number of lines and says how many it is holding back.
        var expanded = _expandedOutput.Contains(group.Id);
        var (shown, hidden) = Fold(output, expanded);
        var commandText = Kit.Selectable("$ " + command, "mono"); commandText.Res(SelectableTextBlock.ForegroundProperty, _minimal ? "Text2Brush" : "TextBrush");
        var outputText = Kit.Selectable(shown.Length > 0 ? shown : "No output was recorded.", "mono"); outputText.Res(SelectableTextBlock.ForegroundProperty, "TextBrush");
        var outcome = Kit.Row(8,
            // A successful command shows no badge at all; a failure names the code here, in the detail, where it belongs.
            finish?.ExitCode is { } exit && exit != 0 ? Kit.Badge("Failed · exit " + exit, Tone.Danger) : null,
            finish?.Seconds is { } seconds && double.IsFinite(seconds) && seconds >= 0 ? Kit.Text(TaskContributionProjection.Precise(seconds), "caption", "Text3Brush") : null);
        // The minimal form is the command and what it printed. The record's provenance lines belong to the Activity page.
        var terminal = new Border { Padding = new Thickness(0, 4), Child = Kit.Column(6,
            _minimal ? (finish?.ExitCode is { } failed && failed != 0 ? outcome : null) : Kit.Row(8, Kit.Text("Read-only command record", "caption"), outcome), commandText,
            _minimal ? null : Kit.Text(directory is null ? "Working directory not reported" : "Working directory: " + Redactor.Redact(directory), "caption"),
            _minimal ? null : Kit.Text(streams.Length > 0 ? "Reported output" : "Output (stream not reported)", "caption"),
            group.Events.Any(item => item.OutputTruncated) ? Kit.Text("Retained output was truncated.", "caption") : null,
            new ScrollViewer { Content = outputText, MaxHeight = 160, HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled },
            hidden > 0 ? Kit.Button(expanded ? "Show fewer lines" : "… " + hidden + " more line" + (hidden == 1 ? "" : "s"),
                () => { if (!_expandedOutput.Remove(group.Id)) _expandedOutput.Add(group.Id); Update(group, selected); }, "link") : null) };
        // Only recorded output uses terminal contrast; command metadata inherits the row surface.
        // On Home the output reads as part of the line it hangs under: dim text, no slab behind it.
        if (_minimal) { outputText.Res(SelectableTextBlock.ForegroundProperty, "Text3Brush"); }
        else { outputText.Margin = new Thickness(10, 8); outputText.Res(SelectableTextBlock.BackgroundProperty, "Surface2Brush"); }
        AutomationProperties.SetName(terminal, "Read-only agent command evidence");
        return Kit.Column(8, terminal, Kit.Wrap(
            Kit.Button("Copy command", () => _ = CopyAsync(command), "link"),
            Kit.Button("Copy output", () => _ = CopyAsync(output), "link")),
            start is not null && finish is null ? Kit.Text("No completion was recorded. This record does not attach to a live shell.", "caption") : null);
    }

    /// <summary>
    /// The bounded output view: the text to show and how many lines it holds back. Nothing is dropped silently; the
    /// count is what the "more lines" control reads out.
    /// </summary>
    internal static (string Shown, int Hidden) Fold(string output, bool expanded)
    {
        if (output.Length == 0) return ("", 0);
        var lines = output.Split('\n');
        var hidden = Math.Max(0, lines.Length - OutputLinesShown);
        return hidden == 0 || expanded ? (output, 0) : (string.Join('\n', lines.Take(OutputLinesShown)), hidden);
    }

    private async Task CopyAsync(string value)
    {
        if (TopLevel.GetTopLevel(this)?.Clipboard is not { } clipboard) return;
        var item = new Avalonia.Input.DataTransferItem();
        item.Set(Avalonia.Input.DataFormat.Text, value);
        var data = new Avalonia.Input.DataTransfer(); data.Add(item);
        await clipboard.SetDataAsync(data);
    }

    private static void Set(SelectableTextBlock control, string text, bool relevant)
    { control.Text = text; control.IsVisible = relevant && text.Length > 0; }
}
