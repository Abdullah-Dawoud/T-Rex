using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using Trex.Core.Downloads;
using Trex.Core.Runtime;
using Trex.Desktop.Ui;

namespace Trex.Desktop.Pages;

/// <summary>What the agent's running commands mean for the person, in one line.</summary>
internal static class RunningWorkText
{
    /// <summary>The state word beside the clock.</summary>
    public static string State(IReadOnlyList<RunningCommand> commands) =>
        commands.Any(command => command.Downloads.Count > 0) ? "Downloading" : commands.Count == 1 ? "Running a command" : $"Running {commands.Count} commands";

    /// <summary>What it is, and how far when that is known.</summary>
    public static string Step(IReadOnlyList<RunningCommand> commands)
    {
        var files = commands.SelectMany(command => command.Downloads).ToArray();
        if (files.Length == 0) return commands.Count == 1 ? commands[0].Title : "";
        var name = files.Length == 1 ? files[0].Name : files.Length + " files";
        return files.All(file => file.Total is > 0) ? $"{name} · {DownloadText.Percent(files.Sum(file => file.Bytes), files.Sum(file => file.Total!.Value))}%" : name;
    }

    /// <summary>What happens next, so waiting never looks like having stopped.</summary>
    public static string Next(IReadOnlyList<RunningCommand> commands)
    {
        var agent = commands[0].Agent;
        if (commands.All(command => !command.Working && DateTimeOffset.UtcNow - command.Started > TimeSpan.FromMinutes(2)))
            return "Nothing has moved for a while. If it should have ended by now, stop it: " + agent + " is told and goes on.";
        return commands.Any(command => command.Downloads.Count > 0)
            ? "Waiting for the download to finish. " + agent + " then goes on by itself."
            : commands.Count == 1 ? agent + " goes on by itself when this finishes." : agent + " goes on by itself when these finish.";
    }
}

/// <summary>
/// The commands an agent has running now: what each is for, how long it has run, the last thing it printed, how far a download is, and a way to
/// stop it. The chat and the Terminal show this same list.
/// </summary>
public sealed class RunningWorkView : Border
{
    private sealed class Row
    {
        public required Control View;
        public required TextBlock Title, Clock, Line;
        public required StackPanel Files;
        public required Button Stop;
        public readonly Dictionary<string, (Control View, TextBlock Text, ProgressBar Bar)> Bars = new(StringComparer.OrdinalIgnoreCase);
    }

    private readonly Func<IReadOnlyList<RunningCommand>> _read;
    private readonly Func<string, bool> _stop;
    private readonly TextBlock _heading = Kit.Text("Running now", "small", "TextBrush"), _next = Kit.Text("", "caption", "Text2Brush");
    private readonly StackPanel _rows = Kit.Column(12);
    private readonly Dictionary<string, Row> _shown = new(StringComparer.Ordinal);
    private readonly DispatcherTimer _tick = new() { Interval = TimeSpan.FromSeconds(1) };

    public RunningWorkView(Func<IReadOnlyList<RunningCommand>> read, Func<string, bool> stop)
    {
        _read = read; _stop = stop;
        Classes.Add("panel");
        Padding = new Thickness(14, 12);
        _heading.FontWeight = FontWeight.SemiBold;
        Child = Kit.Column(10, Kit.Column(2, _heading, _next), _rows);
        AutomationProperties.SetName(this, "Running commands");
        IsVisible = false;
        _tick.Tick += (_, _) => Refresh();
        AttachedToVisualTree += (_, _) => { Refresh(); _tick.Start(); };
        DetachedFromVisualTree += (_, _) => _tick.Stop();
    }

    public void Refresh()
    {
        var commands = _read();
        IsVisible = commands.Count > 0;
        foreach (var gone in _shown.Keys.Where(id => commands.All(command => command.Id != id)).ToArray())
        {
            _rows.Children.Remove(_shown[gone].View);
            _shown.Remove(gone);
        }
        if (commands.Count == 0) return;
        Set(_heading, commands.Count == 1 ? "Running now" : $"Running now · {commands.Count}");
        Set(_next, RunningWorkText.Next(commands));
        foreach (var command in commands)
        {
            if (!_shown.TryGetValue(command.Id, out var row)) { _shown[command.Id] = row = Build(command); _rows.Children.Add(row.View); }
            Set(row.Clock, (command.Background ? "In the background · " : "") + HomeLiveView.ClockText(DateTimeOffset.UtcNow - command.Started));
            // The bar and its numbers already say what a downloading program prints.
            Set(row.Line, command.Downloads.Count == 0 ? command.LastLine : "");
            row.Line.IsVisible = row.Line.Text is { Length: > 0 };
            foreach (var gone in row.Bars.Keys.Where(path => command.Downloads.All(file => file.Path != path)).ToArray())
            {
                row.Files.Children.Remove(row.Bars[gone].View);
                row.Bars.Remove(gone);
            }
            foreach (var file in command.Downloads)
            {
                if (!row.Bars.TryGetValue(file.Path, out var bar))
                {
                    var name = Kit.Text(file.Name, "small", "TextBrush");
                    name.TextWrapping = TextWrapping.NoWrap; name.TextTrimming = TextTrimming.CharacterEllipsis;
                    ToolTip.SetTip(name, file.Name);
                    var progress = new ProgressBar { Minimum = 0, Maximum = 1, Height = 6, MinWidth = 0, CornerRadius = new CornerRadius(3) };
                    AutomationProperties.SetName(progress, file.Name + " download progress");
                    var text = Kit.Text("", "caption", "Text2Brush");
                    bar = (Kit.Column(5, name, progress, text), text, progress);
                    row.Bars[file.Path] = bar;
                    row.Files.Children.Add(bar.View);
                }
                bar.Bar.IsIndeterminate = file.Fraction is null;
                bar.Bar.Value = file.Fraction ?? 0;
                Set(bar.Text, DownloadText.Progress(file.Bytes, file.Total, file.BytesPerSecond, file.Left));
            }
            row.Files.IsVisible = row.Bars.Count > 0;
        }
    }

    private static void Set(TextBlock block, string text) { if (block.Text != text) block.Text = text; }

    private Row Build(RunningCommand command)
    {
        var title = Kit.Text(command.Title, "small", "TextBrush");
        title.MaxLines = 2; title.TextTrimming = TextTrimming.CharacterEllipsis;
        ToolTip.SetTip(title, Redactor.Redact(command.Command));
        var clock = Kit.Text("", "caption", "Text2Brush");
        clock.TextWrapping = TextWrapping.NoWrap; clock.VerticalAlignment = VerticalAlignment.Center;
        var line = Kit.Text("", "mono", "Text2Brush");
        line.FontSize = 12; line.TextWrapping = TextWrapping.NoWrap; line.TextTrimming = TextTrimming.CharacterEllipsis;
        Button stop = null!;
        stop = Kit.IconButton(Icons.Stop, "Stop this command", () => { stop.IsEnabled = !_stop(command.Id); });
        var files = Kit.Column(10);
        var head = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto,Auto"), ColumnSpacing = 8 };
        Control mark = new BusySpinner(16) { VerticalAlignment = VerticalAlignment.Center };
        title.VerticalAlignment = VerticalAlignment.Center;
        head.Children.Add(mark);
        Grid.SetColumn(title, 1); head.Children.Add(title);
        Grid.SetColumn(clock, 2); head.Children.Add(clock);
        Grid.SetColumn(stop, 3); head.Children.Add(stop);
        var under = Kit.Column(6, line, files);
        under.Margin = new Thickness(24, 0, 0, 0);
        return new Row { View = Kit.Column(4, head, under), Title = title, Clock = clock, Line = line, Files = files, Stop = stop };
    }
}
