using System.Text;
using System.Text.Json;
using Trex.Core.Runtime;

namespace Trex.Core.Spino;

/// <summary>Every command Spino runs with what it prints, as it happens: the text of Spino's tab in the side panel's Terminal.</summary>
public sealed class SpinoTerminalLog
{
    private const int Most = 100_000;
    private readonly object _gate = new();
    private readonly StringBuilder _text = new();
    private readonly HashSet<string> _running = [];

    /// <summary>Something was added or a command ended. Background thread.</summary>
    public event Action? Changed;

    public string Text { get { lock (_gate) return _text.ToString(); } }
    public int Running { get { lock (_gate) return _running.Count; } }

    /// <summary>True once Spino ran a command.</summary>
    public bool Used { get; private set; }

    public void Clear()
    {
        lock (_gate) _text.Clear();
        Changed?.Invoke();
    }

    /// <summary>Takes one event of Spino's tools (spino_tools/jobs.py): a command begun, its output, its end, or the end of the tools.</summary>
    public void Apply(JsonElement happened)
    {
        string Get(string name) => happened.TryGetProperty(name, out var value) ? value.ToString() : "";
        lock (_gate)
        {
            switch (Get("kind"))
            {
                case "command":
                    Used = true;
                    _running.Add(Get("id"));
                    NewLine();
                    if (_text.Length > 0) _text.Append('\n');
                    _text.Append(Redactor.ForReading(Get("folder"))).Append("> ").Append(Redactor.Redact(Get("text"))).Append('\n');
                    break;
                case "output":
                    _text.Append(Redactor.Redact(Get("text")).Replace("\r\n", "\n"));
                    break;
                case "ended":
                    _running.Remove(Get("id"));
                    NewLine();
                    if (Get("stopped") == "True") _text.Append("[stopped]\n");
                    else if (Get("code") is not "0") _text.Append("[exit code ").Append(Get("code")).Append("]\n");
                    break;
                // The tools were closed (see McpSpinoTools): what they were running ended with them, without a word of its own.
                case "closed":
                    if (_running.Count == 0) return;
                    _running.Clear();
                    NewLine();
                    _text.Append("[stopped]\n");
                    break;
                default: return;
            }
            if (_text.Length > Most) _text.Remove(0, _text.Length - Most * 4 / 5);
        }
        Changed?.Invoke();
    }

    private void NewLine() { if (_text.Length > 0 && _text[^1] != '\n') _text.Append('\n'); }
}
