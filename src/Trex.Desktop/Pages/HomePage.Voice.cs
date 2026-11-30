using System.Globalization;
using Trex.Desktop.Ui;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Threading;

namespace Trex.Desktop.Pages;

public sealed partial class HomePage
{
    private IDictation? _dictation;
    /// <summary>The recording strip's own row above the composer toolbar; empty and hidden when not dictating.</summary>
    private readonly ContentControl _voiceRow = new() { IsVisible = false, HorizontalContentAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 2, 0, 2) };
    private DispatcherTimer? _voiceClock;
    private DateTime _voiceStarted;
    private TimeSpan _voiceBefore;
    private double _voiceLevel;
    private readonly Queue<double> _voiceBars = new();
    // Rebuilt with every strip: a control can have only one parent, so reusing these across redraws threw on the second redraw
    // (Pause) and ended the dictation. The text is kept here and copied into the fresh controls.
    private TextBlock _voiceTimer = Kit.Text("0:00", "small");
    private TextBlock _voiceWords = Kit.Text("", "caption");
    private string _voiceTimerText = "0:00", _voiceWordsText = "";
    private string _voicePending = "";
    private readonly List<Border> _voiceBarViews = [];

    /// <summary>True while a dictation session owns the action strip.</summary>
    internal bool IsDictating => _dictation is not null;

    /// <summary>The microphone button, or while dictating the recording strip (timer, level bars, pause, cancel, done).</summary>
    private Control VoiceControl()
    {
        if (_dictation is null)
        {
            var mic = Kit.Button("", () => _ = BeginDictationAsync(), "round", Icons.Mic, "Dictate (speech to text, on this computer)");
            AutomationProperties.SetName(mic, "Dictate");
            return mic;
        }
        var bars = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 2, VerticalAlignment = VerticalAlignment.Center, Height = 22 };
        _voiceBarViews.Clear();
        for (var i = 0; i < 12; i++)
        {
            var bar = new Border { Width = 3, Height = 4, CornerRadius = new CornerRadius(1.5), VerticalAlignment = VerticalAlignment.Center };
            bar.Res(Border.BackgroundProperty, "AccentBrush");
            _voiceBarViews.Add(bar);
            bars.Children.Add(bar);
        }
        _voiceTimer = Kit.Text(_voiceTimerText, "small");
        _voiceWords = Kit.Text(_voiceWordsText, "caption");
        _voiceWords.MaxWidth = 180; _voiceWords.TextTrimming = Avalonia.Media.TextTrimming.CharacterEllipsis;
        var paused = _dictation.Paused;
        var pause = Kit.IconButton(paused ? Icons.Play : Icons.Pause, paused ? "Resume dictation" : "Pause dictation", () => { if (_dictation is { } d) { try { if (d.Paused) d.Resume(); else d.Pause(); } catch (Exception ex) when (ex is not OutOfMemoryException) { FailDictation(ex); return; } SyncVoiceClockForPause(); RefreshActions(); } });
        var language = Kit.Button(DictationOptions.LabelOf(DictationOptions.Language), () =>
        {
            DictationOptions.Language = DictationOptions.Next(DictationOptions.Language);
            SaveDictationLanguage();
            RefreshActions();
        }, "subtle");
        ToolTip.SetTip(language, "Spoken language: Auto detects it. Click to switch between Auto, English and Arabic.");
        AutomationProperties.SetName(language, "Dictation language");
        var cancel = Kit.IconButton(Icons.Close, "Cancel dictation: discard what was said", CancelDictation);
        var done = Kit.Button("", () => _ = FinishDictationAsync(), "primary round", Icons.Check, "Done: add the words to the message");
        AutomationProperties.SetName(done, "Finish dictation");
        var strip = Kit.Row(8, Kit.Icon(Icons.Dot, 14, "DangerBrush"), _voiceTimer, bars, _voiceWords, language, pause, cancel, done);
        strip.VerticalAlignment = VerticalAlignment.Center;
        return strip;
    }

    private async Task BeginDictationAsync()
    {
        if (_dictation is not null || _preparingVoice) return;
        IDictation? started = null;
        try
        {
            DictationOptions.ModelFolder = Path.Combine(Workspace.Core.Platform.Paths.DataRoot, "runtimes", "whisper");
            DictationOptions.Language = LoadDictationLanguage();
            if (DictationFactory.NeedsModelDownload)
            {
                // First use only: the offline speech model (multilingual, about 142 MB) is downloaded once into the T-Rex data folder.
                _preparingVoice = true;
                Window.Toast("Getting the speech model", "Downloading the offline speech model once (about 142 MB from huggingface.co). Dictation starts when it is ready.", ToastKind.Info);
                var problem = await DictationFactory.PrepareAsync();
                _preparingVoice = false;
                if (problem.Length > 0) { Window.Toast("Dictation is not ready", problem, ToastKind.Error); return; }
            }
            // Creating the recognizer loads speech components and may probe devices: never on the UI thread.
            var culture = CultureInfo.CurrentUICulture;
            var (dictation, createProblem) = await Task.Run(() => DictationFactory.Create(culture));
            if (dictation is null) { Window.Toast("Dictation is not ready", createProblem, ToastKind.Error); return; }
            started = dictation;
            _voiceBefore = TimeSpan.Zero; _voiceStarted = DateTime.UtcNow; _voiceLevel = 0; _voiceBars.Clear(); SetVoiceWords(""); _voicePending = "";
            dictation.Level += level => _voiceLevel = level;
            dictation.Partial += words => Dispatcher.UIThread.Post(() =>
            {
                SetVoiceWords(words);
                // Words heard but not yet final: kept so Done never loses them.
                if (words.Length > 0 && words is not ("Transcribing..." or "Finishing...")) _voicePending = words;
            });
            dictation.Final += words => Dispatcher.UIThread.Post(() => { InsertDictated(words); SetVoiceWords(""); _voicePending = ""; });
            dictation.Failed += message => Dispatcher.UIThread.Post(() => Window.Toast("Dictation problem", message, ToastKind.Error));
            await Task.Run(dictation.Start);
            _dictation = dictation;
            started = null;
            _voiceClock = new DispatcherTimer(TimeSpan.FromMilliseconds(90), DispatcherPriority.Background, (_, _) => TickVoice());
            _voiceClock.Start();
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            Window.Toast("The microphone could not start", DictationHelp.Explain(ex), ToastKind.Error);
        }
        finally
        {
            _preparingVoice = false;
            // Whatever happened, the composer toolbar, microphone and Send button are drawn again.
            if (started is not null) { try { started.Dispose(); } catch (Exception ex) when (ex is not OutOfMemoryException) { } }
            RefreshActions();
        }
    }

    private void TickVoice()
    {
        if (_dictation is not { } dictation) return;
        var elapsed = _voiceBefore + (dictation.Paused ? TimeSpan.Zero : DateTime.UtcNow - _voiceStarted);
        _voiceTimerText = $"{(int)elapsed.TotalMinutes}:{elapsed.Seconds:00}";
        _voiceTimer.Text = _voiceTimerText;
        _voiceBars.Enqueue(dictation.Paused ? 0 : _voiceLevel);
        while (_voiceBars.Count > _voiceBarViews.Count) _voiceBars.Dequeue();
        var levels = _voiceBars.ToArray();
        for (var i = 0; i < _voiceBarViews.Count; i++)
            _voiceBarViews[i].Height = 4 + 18 * (i < levels.Length ? Math.Clamp(levels[i], 0, 1) : 0);
    }

    // Pause keeps the time already recorded; the clock restarts from this moment on resume.
    private void SyncVoiceClockForPause()
    {
        if (_dictation is { } dictation && dictation.Paused) _voiceBefore += DateTime.UtcNow - _voiceStarted;
        else _voiceStarted = DateTime.UtcNow;
    }

    private bool _preparingVoice;
    private const string DictationLanguageKey = "dictation_language";

    private string LoadDictationLanguage() =>
        Workspace.Settings.AdditionalData?.TryGetValue(DictationLanguageKey, out var value) == true && value.ValueKind == System.Text.Json.JsonValueKind.String
            && value.GetString() is { } code && DictationOptions.Languages.Any(item => item.Code == code) ? code : "auto";

    private void SaveDictationLanguage()
    {
        Workspace.Settings.AdditionalData ??= new();
        Workspace.Settings.AdditionalData[DictationLanguageKey] = System.Text.Json.JsonSerializer.SerializeToElement(DictationOptions.Language);
        Workspace.SaveSettings();
    }

    private void SetVoiceWords(string words) { _voiceWordsText = words; _voiceWords.Text = words; }

    private void InsertDictated(string words)
    {
        words = words.Trim();
        if (words.Length == 0) return;
        var text = _composer.Text ?? "";
        var at = Math.Clamp(_composer.CaretIndex, 0, text.Length);
        var before = text[..at]; var after = text[at..];
        var spaceBefore = before.Length > 0 && !char.IsWhiteSpace(before[^1]) ? " " : "";
        var spaceAfter = after.Length > 0 && !char.IsWhiteSpace(after[0]) ? " " : "";
        _composer.Text = before + spaceBefore + words + spaceAfter + after;
        _composer.CaretIndex = (before + spaceBefore + words).Length;
    }

    private async Task FinishDictationAsync()
    {
        if (_dictation is not { } dictation) return;
        SetVoiceWords("Finishing...");
        try
        {
            await dictation.StopAsync();
            // Let any phrase raised just before the recognizer stopped reach the box first.
            await Task.Yield();
            Dispatcher.UIThread.RunJobs(DispatcherPriority.Background);
            if (_voicePending.Length > 0) { InsertDictated(_voicePending); _voicePending = ""; }
        }
        catch (Exception ex) when (ex is not OutOfMemoryException) { Window.Toast("Dictation problem", DictationHelp.Explain(ex), ToastKind.Error); }
        finally
        {
            EndVoice(dictation);
            _composer.Focus();
        }
    }

    private void CancelDictation()
    {
        if (_dictation is not { } dictation) return;
        try { dictation.Cancel(); }
        catch (Exception ex) when (ex is not OutOfMemoryException) { }
        finally { EndVoice(dictation); }
    }

    private void FailDictation(Exception ex)
    {
        Window.Toast("Dictation problem", DictationHelp.Explain(ex), ToastKind.Error);
        if (_dictation is { } dictation) EndVoice(dictation);
    }

    /// <summary>Drops a dictation session without touching it again (used when building the strip itself failed).</summary>
    private void ForgetDictation()
    {
        _voiceClock?.Stop(); _voiceClock = null;
        var dictation = _dictation; _dictation = null;
        try { dictation?.Dispose(); } catch (Exception ex) when (ex is not OutOfMemoryException) { }
    }

    /// <summary>Always ends in a redrawn toolbar, even when stopping the recorder throws.</summary>
    private void EndVoice(IDictation dictation)
    {
        try
        {
            _voiceClock?.Stop(); _voiceClock = null;
            try { dictation.Dispose(); } catch (Exception ex) when (ex is not OutOfMemoryException) { }
        }
        finally
        {
            if (ReferenceEquals(_dictation, dictation)) _dictation = null;
            RefreshActions();
        }
    }
}
