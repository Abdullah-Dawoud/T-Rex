using System.Globalization;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Threading;

namespace Trex.Desktop.Ui;

/// <summary>
/// T-Rex's microphone for any message box: the round mic button, and while dictating T-Rex's own recording strip (red dot, timer, level
/// bars, the words so far, pause, cancel, done) in a row above the box's toolbar. The same recognizer, the same strip and the same
/// steps as T-Rex's composer, so dictating feels the same everywhere.
/// </summary>
public sealed class DictationStrip
{
    private readonly TextBox _box;
    private readonly Func<CultureInfo> _culture;
    private readonly Action<string, string> _problem;
    private IDictation? _dictation;
    private DispatcherTimer? _clock;
    private DateTime _started;
    private TimeSpan _before;
    private double _level;
    private readonly Queue<double> _bars = new();
    private readonly List<Border> _barViews = [];
    private TextBlock _timer = Kit.Text("0:00", "small");
    private TextBlock _words = Kit.Text("", "caption");
    private string _timerText = "0:00", _wordsText = "", _pending = "";

    /// <summary>The row above the toolbar that holds the strip while dictating; hidden otherwise.</summary>
    public ContentControl Row { get; } = new() { IsVisible = false, HorizontalContentAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 2, 0, 2) };

    /// <summary>The mic button's place in the toolbar; empty while dictating (the strip has the controls then).</summary>
    public ContentControl Button { get; } = new();

    public bool IsDictating => _dictation is not null;

    public DictationStrip(TextBox box, Func<CultureInfo> culture, Action<string, string> problem)
    {
        _box = box;
        _culture = culture;
        _problem = problem;
        Refresh();
    }

    private void Refresh()
    {
        if (_dictation is null)
        {
            Row.Content = null;
            Row.IsVisible = false;
            if (DictationFactory.NoMicrophone) { Button.Content = null; return; }
            var mic = Kit.Button("", () => _ = BeginAsync(), "round", Icons.Mic, "Dictate (speech to text)");
            AutomationProperties.SetName(mic, "Dictate");
            Button.Content = mic;
            return;
        }
        Button.Content = null;
        Row.Content = Strip(_dictation);
        Row.IsVisible = true;
    }

    private Control Strip(IDictation dictation)
    {
        var bars = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 2, VerticalAlignment = VerticalAlignment.Center, Height = 22 };
        _barViews.Clear();
        for (var i = 0; i < 12; i++)
        {
            var bar = new Border { Width = 3, Height = 4, CornerRadius = new CornerRadius(1.5), VerticalAlignment = VerticalAlignment.Center };
            bar.Res(Border.BackgroundProperty, "AccentBrush");
            _barViews.Add(bar);
            bars.Children.Add(bar);
        }
        // Fresh controls every time: a control can have only one parent.
        _timer = Kit.Text(_timerText, "small");
        _words = Kit.Text(_wordsText, "caption");
        _words.MaxWidth = 180; _words.TextTrimming = Avalonia.Media.TextTrimming.CharacterEllipsis;
        var paused = dictation.Paused;
        var pause = Kit.IconButton(paused ? Icons.Play : Icons.Pause, paused ? "Resume dictation" : "Pause dictation", () =>
        {
            if (_dictation is not { } d) return;
            try { if (d.Paused) d.Resume(); else d.Pause(); }
            catch (Exception ex) when (ex is not OutOfMemoryException) { Fail(ex); return; }
            if (d.Paused) _before += DateTime.UtcNow - _started; else _started = DateTime.UtcNow;
            Refresh();
        });
        var cancel = Kit.IconButton(Icons.Close, "Cancel dictation: discard what was said", Cancel);
        var done = Kit.Button("", () => _ = FinishAsync(), "primary round", Icons.Check, "Done: add the words to the message");
        AutomationProperties.SetName(done, "Finish dictation");
        var strip = Kit.Row(8, Kit.Icon(Icons.Dot, 14, "DangerBrush"), _timer, bars, _words, pause, cancel, done);
        strip.VerticalAlignment = VerticalAlignment.Center;
        return strip;
    }

    private async Task BeginAsync()
    {
        if (_dictation is not null) return;
        IDictation? started = null;
        try
        {
            var culture = _culture();
            var (dictation, problem) = await Task.Run(() => DictationFactory.Create(culture));
            if (dictation is null) { _problem("Dictation is not ready", problem); return; }
            started = dictation;
            _before = TimeSpan.Zero; _started = DateTime.UtcNow; _level = 0; _bars.Clear(); SetWords(""); _pending = "";
            dictation.Level += level => _level = level;
            dictation.Partial += words => Dispatcher.UIThread.Post(() =>
            {
                SetWords(words);
                if (words.Length > 0 && words is not ("Transcribing..." or "Finishing...")) _pending = words;
            });
            dictation.Final += words => Dispatcher.UIThread.Post(() => { Insert(words); SetWords(""); _pending = ""; });
            dictation.Failed += message => Dispatcher.UIThread.Post(() => _problem("Dictation problem", message));
            await Task.Run(dictation.Start);
            _dictation = dictation;
            started = null;
            _clock = new DispatcherTimer(TimeSpan.FromMilliseconds(90), DispatcherPriority.Background, (_, _) => Tick());
            _clock.Start();
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            _problem("The microphone could not start", DictationHelp.Explain(ex));
        }
        finally
        {
            if (started is not null) { try { started.Dispose(); } catch (Exception ex) when (ex is not OutOfMemoryException) { } }
            Refresh();
        }
    }

    private void Tick()
    {
        if (_dictation is not { } dictation) return;
        var elapsed = _before + (dictation.Paused ? TimeSpan.Zero : DateTime.UtcNow - _started);
        _timerText = $"{(int)elapsed.TotalMinutes}:{elapsed.Seconds:00}";
        _timer.Text = _timerText;
        _bars.Enqueue(dictation.Paused ? 0 : _level);
        while (_bars.Count > _barViews.Count) _bars.Dequeue();
        var levels = _bars.ToArray();
        for (var i = 0; i < _barViews.Count; i++)
            _barViews[i].Height = 4 + 18 * (i < levels.Length ? Math.Clamp(levels[i], 0, 1) : 0);
    }

    private void SetWords(string words) { _wordsText = words; _words.Text = words; }

    private void Insert(string words)
    {
        words = words.Trim();
        if (words.Length == 0) return;
        var text = _box.Text ?? "";
        var at = Math.Clamp(_box.CaretIndex, 0, text.Length);
        var before = text[..at]; var after = text[at..];
        var spaceBefore = before.Length > 0 && !char.IsWhiteSpace(before[^1]) ? " " : "";
        var spaceAfter = after.Length > 0 && !char.IsWhiteSpace(after[0]) ? " " : "";
        _box.Text = before + spaceBefore + words + spaceAfter + after;
        _box.CaretIndex = (before + spaceBefore + words).Length;
    }

    /// <summary>Ends dictation and adds the words still being heard. Enter while dictating does this before sending.</summary>
    public async Task FinishAsync()
    {
        if (_dictation is not { } dictation) return;
        SetWords("Finishing...");
        try
        {
            await dictation.StopAsync();
            await Task.Yield();
            Dispatcher.UIThread.RunJobs(DispatcherPriority.Background);
            if (_pending.Length > 0) { Insert(_pending); _pending = ""; }
        }
        catch (Exception ex) when (ex is not OutOfMemoryException) { _problem("Dictation problem", DictationHelp.Explain(ex)); }
        finally
        {
            End(dictation);
            _box.Focus();
        }
    }

    public void Cancel()
    {
        if (_dictation is not { } dictation) return;
        try { dictation.Cancel(); }
        catch (Exception ex) when (ex is not OutOfMemoryException) { }
        finally { End(dictation); }
    }

    private void Fail(Exception ex)
    {
        _problem("Dictation problem", DictationHelp.Explain(ex));
        if (_dictation is { } dictation) End(dictation);
    }

    private void End(IDictation dictation)
    {
        try
        {
            _clock?.Stop(); _clock = null;
            try { dictation.Dispose(); } catch (Exception ex) when (ex is not OutOfMemoryException) { }
        }
        finally
        {
            if (ReferenceEquals(_dictation, dictation)) _dictation = null;
            Refresh();
        }
    }
}
