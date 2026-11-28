using Trex.Core.Sessions;
using Trex.Desktop.Ui;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;

namespace Trex.Desktop.Pages;

public sealed partial class HomePage
{
    private readonly SlashPalette _slash = new();
    private readonly Button _contextPill = new();
    private long _pillAt;

    private void BuildSlashAndContext()
    {
        _slash.Picked += entry => _ = PickSlashAsync(entry);
        _composer.TextChanged += (_, _) => _slash.Update(_composer.Text, SkillEntries());
        _contextPill.Classes.Add("chip");
        AutomationProperties.SetName(_contextPill, "Context window");
        ToolTip.SetTip(_contextPill, "How much of the model's context window this conversation uses. Click for the breakdown.");
        _contextPill.Click += async (_, _) => await ShowContextInspectorAsync();
        Workspace.SessionChanged += () => RefreshContextPill();
        RefreshContextPill(force: true);
    }

    /// <summary>Loaded skills as slash entries (enabled instruction skills and tools).</summary>
    private IReadOnlyList<SlashEntry> SkillEntries() => Workspace.Core.Skills.Installed().Where(skill => skill.Enabled && skill.DisabledReason.Length == 0)
        .Select(skill => new SlashEntry(SlashCommands.SkillCommand(skill.Manifest.Name), skill.Manifest.Description.Length > 90 ? skill.Manifest.Description[..90] + "…" : skill.Manifest.Description, "skill", skill.Id)).ToList();

    private void RefreshContextPill(bool force = false)
    {
        var now = Environment.TickCount64;
        if (!force && now - _pillAt < 2000) return;
        _pillAt = now;
        try
        {
            var context = Workspace.BuildContext();
            _contextPill.Content = Kit.Row(4, Kit.Icon(Icons.Pulse, 13), Kit.Text($"{context.Percent}% · {ContextBreakdown.Compact(context.Used)}", "small"));
            ToolTip.SetTip(_contextPill, context.Headline + " (estimated). Click for the breakdown.");
        }
        catch (Exception ex) when (ex is IOException or InvalidOperationException or UnauthorizedAccessException)
        {
            _contextPill.Content = Kit.Text("Context", "small");
        }
    }

    /// <summary>Handles a slash entry picked from the menu: commands that need no text run now; others fill the composer.</summary>
    private async Task PickSlashAsync(SlashEntry entry)
    {
        _slash.Close();
        if (entry.SkillId is { } skillId)
        {
            // A picked skill becomes an equipped skill of this chat, exactly like the Skills picker, and leaves no "/name" in the box.
            _composer.Text = "";
            Workspace.SetSkillOverride(skillId, true);
            Window.Toast("Skill added", entry.Command + " is on for this conversation.", ToastKind.Success);
            _composer.Focus();
            return;
        }
        if (entry.Command == "/plan") { _composer.Text = entry.Command + " "; _composer.CaretIndex = _composer.Text.Length; _composer.Focus(); return; }
        _composer.Text = "";
        await RunSlashAsync(entry, "");
    }

    /// <summary>Runs "/command args" typed in the composer. Returns true when the text was a slash command.</summary>
    private async Task<bool> TryRunSlashAsync(string text)
    {
        if (SlashCommands.Parse(text, SkillEntries()) is not { } parsed) return false;
        await RunSlashAsync(parsed.Entry, parsed.Arguments);
        return true;
    }

    private async Task RunSlashAsync(SlashEntry entry, string args)
    {
        switch (entry.Command)
        {
            case "/compact":
                if (Workspace.IsRunning) Window.Toast("Wait for the request", "Compaction runs between requests. Stop or finish the current one first.", ToastKind.Info);
                else if (Workspace.CompactContext()) Window.Toast("Context compacted", "Older turns were summarized. Files and history are unchanged.", ToastKind.Success);
                else Window.Toast("Nothing to compact", "This conversation has no earlier turns yet.", ToastKind.Info);
                RefreshContextPill(force: true);
                break;
            case "/context": await ShowContextInspectorAsync(); break;
            case "/clear": NewConversation(); break;
            case "/plan":
                Workspace.SetMode(Trex.Core.Orchestration.ChatMode.Plan);
                SyncPickers(); RefreshPlaceholder();
                if (args.Length > 0) { _composer.Text = args; await SendAsync(); }
                else Window.Toast("Plan mode", "Describe what to plan. Nothing will be changed.", ToastKind.Info);
                break;
            case "/status": ShowStatus(); break;
            case "/full-access":
                await Workspace.SetFullAccessAsync(!Workspace.FullAccessActive);
                _fullAccess.IsVisible = Workspace.FullAccessActive;
                break;
            default:
                if (entry.SkillId is { } skill)
                {
                    Workspace.SetSkillOverride(skill, true);
                    Window.Toast("Skill added", entry.Command + " is on for this conversation.", ToastKind.Success);
                    if (args.Length > 0) { _composer.Text = args; await SendAsync(); }
                }
                break;
        }
    }

    private void ShowStatus()
    {
        if (Workspace.Engine is { } engine) { Window.Toast("Status", engine.StatusReport(), ToastKind.Info); return; }
        var session = Workspace.Session;
        Window.Toast("Status", session is null ? "No request yet." : $"{SessionStatusText.Label(session.Status)} · {session.Outcome?.Headline ?? session.Title}", ToastKind.Info);
    }

    private static readonly string[] SegmentColors = ["#6C8CFF", "#9B7BFF", "#43B8A5", "#E5A04B", "#E26D8A", "#6DB7E2", "#8FCB6E", "#B0B6C3", "#8B93A7"];

    private async Task ShowContextInspectorAsync()
    {
        var context = Workspace.BuildContext(_composer.Text ?? "");
        var bar = new Grid { Height = 12, ColumnSpacing = 1 };
        var index = 0;
        void Segment(long tokens, string color)
        {
            if (tokens <= 0) return;
            bar.ColumnDefinitions.Add(new ColumnDefinition(new GridLength(tokens, GridUnitType.Star)));
            var part = new Border { Background = new SolidColorBrush(Color.Parse(color)), CornerRadius = new CornerRadius(2) };
            Grid.SetColumn(part, bar.ColumnDefinitions.Count - 1);
            bar.Children.Add(part);
        }
        foreach (var item in context.Items.Where(item => !item.Deferred)) Segment(item.Tokens, SegmentColors[index++ % 7]);
        Segment(context.AutocompleteBuffer, "#5A6072");
        Segment(context.Free, "#2A2F3D");
        if (bar.ColumnDefinitions.Count == 0) Segment(1, "#2A2F3D");

        string Share(long tokens) => $"{ContextBreakdown.Compact(tokens)} ({(context.Window == 0 ? 0 : tokens * 100.0 / context.Window):0.#}%)";
        var rows = Kit.Column(6);
        var color = 0;
        foreach (var item in context.Items)
        {
            var swatch = new Border { Width = 10, Height = 10, CornerRadius = new CornerRadius(2), VerticalAlignment = VerticalAlignment.Center,
                Background = new SolidColorBrush(Color.Parse(item.Deferred ? "#8B93A7" : SegmentColors[color++ % 7])), Opacity = item.Deferred ? 0.5 : 1 };
            var line = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto"), ColumnSpacing = 8 };
            line.Children.Add(swatch);
            var label = Kit.Text(item.Name + (item.Resources.Count > 0 ? $" ({item.Resources.Count})" : ""), "small");
            Grid.SetColumn(label, 1);
            line.Children.Add(label);
            var amount = Kit.Text(Share(item.Tokens), "small", "Text2Brush");
            Grid.SetColumn(amount, 2);
            line.Children.Add(amount);
            if (item.Resources.Count == 0) { rows.Children.Add(line); continue; }
            rows.Children.Add(new Expander
            {
                Header = line, HorizontalAlignment = HorizontalAlignment.Stretch,
                Content = Kit.Column(2, item.Resources.Take(40).Select(resource => (Control)Kit.Text(resource, "caption", "Text3Brush")).ToArray()),
            });
        }
        var buffer = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto"), ColumnSpacing = 8 };
        buffer.Children.Add(new Border { Width = 10, Height = 10, CornerRadius = new CornerRadius(2), Background = new SolidColorBrush(Color.Parse("#5A6072")) });
        var bufferLabel = Kit.Text("Autocompact buffer", "small"); Grid.SetColumn(bufferLabel, 1); buffer.Children.Add(bufferLabel);
        var bufferAmount = Kit.Text(Share(context.AutocompleteBuffer), "small", "Text2Brush"); Grid.SetColumn(bufferAmount, 2); buffer.Children.Add(bufferAmount);
        var free = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto"), ColumnSpacing = 8 };
        free.Children.Add(new Border { Width = 10, Height = 10, CornerRadius = new CornerRadius(2), Background = new SolidColorBrush(Color.Parse("#2A2F3D")) });
        var freeLabel = Kit.Text("Free space", "small"); Grid.SetColumn(freeLabel, 1); free.Children.Add(freeLabel);
        var freeAmount = Kit.Text(Share(context.Free), "small", "Text2Brush"); Grid.SetColumn(freeAmount, 2); free.Children.Add(freeAmount);
        rows.Children.Add(buffer);
        rows.Children.Add(free);

        var headline = Kit.Text(context.Headline, "subtitle");
        var note = Kit.Text("Estimated from this conversation only (about four characters per token). Another conversation or Team has its own numbers."
            + (context.NearLimit ? " This conversation is near its limit and will compact automatically on the next request." : ""), "caption", "Text3Brush");
        note.TextWrapping = TextWrapping.Wrap;
        var body = Kit.Column(10, headline, bar, rows, note);
        var chosen = await Window.Dialogs.ShowAsync("Context window", body, ["Compact Context", "Close"], defaultIndex: 1, cancelIndex: 1, maxWidth: 560);
        if (chosen == 0) await RunSlashAsync(SlashCommands.BuiltIn[0], "");
    }
}
