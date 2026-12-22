using System.Diagnostics;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Trex.Core.Spino;

/// <summary>A program Spino keeps running and talks to in lines of JSON over its standard input and output.</summary>
internal sealed class SpinoLineProcess : IDisposable
{
    private readonly Process _process;
    private readonly object _writing = new();
    private readonly StringBuilder _errors = new();
    private IDisposable? _contained;

    private SpinoLineProcess(Process process) => _process = process;

    /// <summary>Starts it. <paramref name="line"/> gets each JSON line it writes, <paramref name="ended"/> runs once when it has stopped.</summary>
    public static SpinoLineProcess Start(string executable, IReadOnlyList<string> arguments, IDictionary<string, string?> environment, string folder,
        Trex.Core.Runtime.ProcessRunner? runner, Action<SpinoLineProcess, JsonElement> line, Action<SpinoLineProcess> ended)
    {
        Directory.CreateDirectory(folder);
        var start = new ProcessStartInfo
        {
            UseShellExecute = false, CreateNoWindow = true, WorkingDirectory = folder,
            RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true,
            StandardInputEncoding = new UTF8Encoding(false), StandardOutputEncoding = new UTF8Encoding(false), StandardErrorEncoding = new UTF8Encoding(false),
        };
        start.Environment.Clear();
        foreach (var (name, value) in environment) if (value is not null) start.Environment[name] = value;
        SpinoOpenCode.Launch(start, executable, arguments, runner);
        var process = Process.Start(start) ?? throw new InvalidOperationException("It didn't start.");
        var running = new SpinoLineProcess(process) { _contained = Contain(process) };
        process.ErrorDataReceived += (_, e) => { if (e.Data is { Length: > 0 } text) lock (running._errors) if (running._errors.Length < 4000) running._errors.AppendLine(text); };
        process.BeginErrorReadLine();
        var reader = process.StandardOutput;
        _ = Task.Run(async () =>
        {
            try
            {
                while (await reader.ReadLineAsync().ConfigureAwait(false) is { } text)
                {
                    if (!text.StartsWith('{')) continue;
                    JsonElement message;
                    try { using var document = JsonDocument.Parse(text); message = document.RootElement.Clone(); }
                    catch (JsonException) { continue; }
                    line(running, message);
                }
            }
            catch (Exception ex) when (ex is IOException or ObjectDisposedException or InvalidOperationException) { }
            ended(running);
        });
        return running;
    }

    /// <summary>Ties a kept process to T-Rex: however T-Rex ends, nothing it kept running stays behind.</summary>
    internal static IDisposable? Contain(Process process)
    {
        try { return Trex.Core.Runtime.OwnedProcessJob.Attach(process); }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException) { return null; }
    }

    public bool Running { get { try { return !_process.HasExited; } catch (InvalidOperationException) { return false; } } }

    /// <summary>What it wrote on its error stream, for the reason it stopped.</summary>
    public string Errors { get { lock (_errors) return _errors.ToString().Trim(); } }

    public void Send(JsonObject message)
    {
        var text = message.ToJsonString();
        try
        {
            lock (_writing)
            {
                _process.StandardInput.Write(text);
                _process.StandardInput.Write('\n');
                _process.StandardInput.Flush();
            }
        }
        catch (Exception ex) when (ex is ObjectDisposedException or InvalidOperationException) { throw new IOException("It isn't running anymore.", ex); }
    }

    public void Dispose()
    {
        try { if (!_process.HasExited) Trex.Core.Runtime.ProcessRunner.KillTree(_process); } catch (InvalidOperationException) { }
        _contained?.Dispose();
        _process.Dispose();
    }
}
