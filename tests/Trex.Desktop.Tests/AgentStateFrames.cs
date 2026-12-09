using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Styling;
using Trex.Core.Sessions;
using Trex.Desktop.Pages;
using Xunit;

namespace Trex.Desktop.Tests;

/// <summary>
/// Frames for one agent row of the Usage panel: the call's own outcome as the row states it. Rendered through the
/// headless renderer so the question "does this read like the rest of the screen" is answered by a picture.
/// Skipped unless TREX_AGENTSTATE_FRAMES_OUT is set.
/// </summary>
public sealed class AgentStateFrames
{
    [AvaloniaFact]
    public void Render_agent_state_frames()
    {
        var output = Environment.GetEnvironmentVariable("TREX_AGENTSTATE_FRAMES_OUT");
        if (string.IsNullOrWhiteSpace(output)) return;
        Directory.CreateDirectory(output);
        var label = Environment.GetEnvironmentVariable("TREX_AGENTSTATE_FRAMES_LABEL") ?? "agentstate";

        var originalTheme = Application.Current!.RequestedThemeVariant;
        try
        {
            foreach (var theme in new[] { ThemeVariant.Light, ThemeVariant.Dark })
            {
                Application.Current.RequestedThemeVariant = theme;
                var host = new Window { Width = 520, Height = 360, Content = Row(theme) };
                host.Show();
                Avalonia.Threading.Dispatcher.UIThread.RunJobs();
                host.UpdateLayout();
                using (host.CaptureRenderedFrame()) { }
                host.InvalidateVisual();
                host.UpdateLayout();
                Avalonia.Threading.Dispatcher.UIThread.RunJobs();
                using var bitmap = host.CaptureRenderedFrame();
                bitmap!.Save(Path.Combine(output, $"{label}-{theme.Key}.png"), Avalonia.Media.Imaging.PngBitmapEncoderOptions.Default);
                host.Close();
            }
        }
        finally { Application.Current.RequestedThemeVariant = originalTheme; }
    }

    /// <summary>
    /// One call that finished and one that ran out of time. The events carry the engine's own code for how each call
    /// ended, which is what the row used to print.
    /// </summary>
    private static Control Row(ThemeVariant theme)
    {
        var session = new Session { Status = SessionStatus.Complete };
        void Add(string run, RuntimeEventKind kind, string title, string state, double seconds, string agent) =>
            RuntimeEvents.Append(session, new()
            {
                Kind = kind, RunId = run, ParentId = kind == RuntimeEventKind.AgentStarted ? "" : run, Agent = agent,
                Provider = "OpenCode", Model = "claude-sonnet-4-5", Title = title, State = state, Seconds = seconds,
                TaskId = "frame-task", Source = RuntimeEventSource.Synthetic,
            });
        Add("a", RuntimeEventKind.AgentStarted, "Frame fixture started working", "", 0, "Builder");
        Add("a", RuntimeEventKind.AgentCompleted, "Implementation: Ok", "Ok", 12.4, "Builder");
        Add("b", RuntimeEventKind.AgentStarted, "Frame fixture started working", "", 0, "Reviewer");
        Add("b", RuntimeEventKind.Error, "Review: TimedOut", "TimedOut", 90, "Reviewer");
        return new Border
        {
            Padding = new Thickness(16),
            Background = theme == ThemeVariant.Dark ? Avalonia.Media.Brushes.Black : Avalonia.Media.Brushes.White,
            Child = AgentStatusView.Build(session, RuntimeEvents.Snapshot(session)),
        };
    }
}
