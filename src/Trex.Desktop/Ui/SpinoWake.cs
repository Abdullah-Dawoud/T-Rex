using System.Diagnostics;
using System.Globalization;
using System.Text;
using Trex.Core.Platform;

namespace Trex.Desktop.Ui;

/// <summary>
/// The wake word "Spino": a small local listener (spino-tools' wake module, Vosk, offline) that prints WAKE when it hears the word.
/// No audio leaves the computer. It is off until the person turns it on in the Spino page; when it stops, it says why.
/// </summary>
public sealed class SpinoWake : IDisposable
{
    private readonly Process? _process;
    private volatile bool _disposed;

    /// <summary>The word was heard. Background thread.</summary>
    public event Action? Woke;
    /// <summary>The listener is up. Background thread.</summary>
    public event Action? Ready;
    /// <summary>A plain reason it can't listen. Background thread.</summary>
    public event Action<string>? Problem;

    /// <summary>The last problem, for the Spino page.</summary>
    public string LastProblem { get; private set; } = "";

    /// <summary>The phrases the listener can hear with this model, as it reported them.</summary>
    public string Phrases { get; private set; } = "";

    /// <summary>True once the listener said it is ready.</summary>
    public bool Listening { get; private set; }

    public SpinoWake(IPlatformService platform, string python, double sensitivity)
    {
        var info = new ProcessStartInfo(python)
        {
            RedirectStandardOutput = true, RedirectStandardError = true, RedirectStandardInput = true,
            UseShellExecute = false, CreateNoWindow = true, StandardOutputEncoding = new UTF8Encoding(false),
        };
        foreach (var argument in Arguments(sensitivity)) info.ArgumentList.Add(argument);
        info.Environment.Clear();
        foreach (var (name, value) in ChildEnvironments.Default(platform)) info.Environment[name] = value;
        info.Environment["PYTHONUNBUFFERED"] = "1";
        _process = Process.Start(info) ?? throw new InvalidOperationException("The wake word listener did not start.");
        _process.OutputDataReceived += (_, e) => { if (e.Data is { } line) Read(line); };
        _process.ErrorDataReceived += (_, _) => { };
        _process.Exited += (_, _) => { Listening = false; if (!_disposed && LastProblem.Length == 0) Report("The wake word listener stopped."); };
        _process.EnableRaisingEvents = true;
        _process.BeginOutputReadLine();
        _process.BeginErrorReadLine();
    }

    internal static IReadOnlyList<string> Arguments(double sensitivity) =>
        ["-m", "spino_tools.wake", "--sensitivity", Math.Clamp(sensitivity, 0, 1).ToString("0.##", CultureInfo.InvariantCulture)];

    /// <summary>One line from the listener.</summary>
    internal void Read(string line)
    {
        line = line.Trim();
        if (line == "WAKE") Woke?.Invoke();
        else if (line == "READY" || line.StartsWith("READY ", StringComparison.Ordinal))
        {
            Phrases = line.Length > 6 ? line[6..].Trim() : "";
            Listening = true;
            LastProblem = "";
            Ready?.Invoke();
        }
        else if (line.StartsWith("ERROR ", StringComparison.Ordinal)) Report(line[6..].Trim());
    }

    private void Report(string problem)
    {
        LastProblem = problem;
        Problem?.Invoke(problem);
    }

    /// <summary>For tests: a listener with no process, fed lines by hand.</summary>
    internal SpinoWake() { }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        try { if (_process is { HasExited: false }) _process.Kill(entireProcessTree: true); }
        catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception) { }
        _process?.Dispose();
    }
}
