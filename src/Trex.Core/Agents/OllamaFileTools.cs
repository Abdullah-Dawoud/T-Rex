using System.Text;
using System.Text.Json;
using Trex.Core.Orchestration;
using Trex.Core.Projects;
using Trex.Core.Sessions;

namespace Trex.Core.Agents;

/// <summary>
/// The file tools T-Rex runs for a local model during one request. Every path stays inside the working folder, links are not followed,
/// and hidden, key and dependency files stay closed. Writing tools exist only when this run may change files. There is no delete
/// tool and no command tool.
/// </summary>
internal sealed class OllamaFileTools(string root, bool canWrite)
{
    internal const int MaxReadChars = 24_000;
    private const int MaxFileBytes = 1024 * 1024;
    private static readonly UTF8Encoding Utf8 = new(false, true);
    private readonly string _root = Path.GetFullPath(root);
    private readonly HashSet<string> _readInFull = new(OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);

    /// <summary>True once a file was written, so a failure afterwards is never retried as if nothing happened.</summary>
    internal bool Changed { get; private set; }

    internal static readonly IReadOnlySet<string> Names = new HashSet<string>(StringComparer.Ordinal) { "list_files", "read_file", "write_file", "replace_text" };

    internal object[] Definitions()
    {
        var path = new { type = "string", description = "Path relative to the project folder, for example src/app.py" };
        var text = new { type = "string" };
        var tools = new List<object>
        {
            Tool("list_files", "List the files and folders in a project folder. Use \".\" for the project folder itself.", new { path }, "path"),
            Tool("read_file", "Read a text file of the project.", new { path }, "path"),
        };
        if (canWrite)
        {
            tools.Add(Tool("write_file", "Create a file, or replace the whole content of a file you already read.", new { path, content = text }, "path", "content"));
            tools.Add(Tool("replace_text", "Change one exact piece of text in a file. old_text must occur exactly once.", new { path, old_text = text, new_text = text }, "path", "old_text", "new_text"));
        }
        return [.. tools];
    }

    private static object Tool(string name, string description, object properties, params string[] required) =>
        new { type = "function", function = new { name, description, parameters = new { type = "object", properties, required } } };

    /// <summary>Runs one call. A problem is returned to the model as text so it can correct itself.</summary>
    internal string Run(string name, JsonElement arguments, Action<AgentActivity>? report)
    {
        var requested = Argument(arguments, "path") ?? "";
        var id = Guid.NewGuid().ToString("N");
        report?.Invoke(new AgentActivity(ActivityKind.ToolStarted, name + " " + requested) { Id = id, Path = requested, NativeType = name, Source = RuntimeEventSource.Trex });
        string result;
        var failed = false;
        try
        {
            result = name switch
            {
                "list_files" => List(requested),
                "read_file" => Read(requested),
                "write_file" when canWrite => Write(requested, Required(arguments, "content")),
                "replace_text" when canWrite => Replace(requested, Required(arguments, "old_text"), Required(arguments, "new_text")),
                "write_file" or "replace_text" => throw new UnauthorizedAccessException("This run may not change files."),
                _ => throw new ArgumentException("Unknown tool. Use one of the listed tools."),
            };
        }
        catch (Exception ex) when (ex is ArgumentException or IOException or UnauthorizedAccessException or InvalidOperationException or NotSupportedException)
        {
            failed = true;
            result = "Error: " + (ex is DecoderFallbackException ? "This is not a UTF-8 text file." : ex.Message);
        }
        report?.Invoke(new AgentActivity(ActivityKind.ToolFinished, name + " " + requested)
            { Id = id, Path = requested, NativeType = name, State = failed ? "Failed" : "Completed", Source = RuntimeEventSource.Trex });
        return result;
    }

    private static string? Argument(JsonElement arguments, string name) =>
        arguments.ValueKind == JsonValueKind.Object && arguments.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

    private static string Required(JsonElement arguments, string name) => Argument(arguments, name) ?? throw new ArgumentException($"The argument \"{name}\" is missing.");

    private string Resolve(string relative)
    {
        relative = relative.Replace('\\', '/').Trim();
        while (relative.StartsWith("./", StringComparison.Ordinal)) relative = relative[2..];
        if (relative is "." or "") return _root;
        var parts = relative.TrimEnd('/').Split('/');
        if (Path.IsPathRooted(relative) || relative.Contains(':')
            || parts.Any(part => !RequestEngine.Visible(part) || part.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0))
            throw new UnauthorizedAccessException("Only ordinary files inside the project folder are available.");
        var full = Path.GetFullPath(Path.Combine(_root, string.Join('/', parts)));
        if (!ProjectScanner.IsInside(_root, full)) throw new UnauthorizedAccessException("That path is outside the project folder.");
        // Links are not followed. Cloud-synced folders are reparse points without a link target, so they stay usable.
        var current = _root;
        foreach (var part in parts)
        {
            current = Path.Combine(current, part);
            if (new FileInfo(current).LinkTarget is not null) throw new UnauthorizedAccessException("Linked paths are not followed.");
        }
        return full;
    }

    private string List(string relative)
    {
        var folder = Resolve(relative);
        if (!Directory.Exists(folder)) throw new IOException("That folder does not exist.");
        var entries = Directory.EnumerateFileSystemEntries(folder).Where(RequestEngine.Visible)
            .Select(path => Directory.Exists(path) ? Path.GetFileName(path) + "/" : Path.GetFileName(path))
            .Order(StringComparer.OrdinalIgnoreCase).Take(201).ToList();
        if (entries.Count == 0) return "The folder is empty.";
        return string.Join('\n', entries.Take(200)) + (entries.Count > 200 ? "\n[more entries not shown]" : "");
    }

    private string Load(string full)
    {
        if (!File.Exists(full)) throw new IOException("That file does not exist.");
        if (new FileInfo(full).Length > MaxFileBytes) throw new IOException("The file is larger than 1 MB.");
        var bytes = File.ReadAllBytes(full);
        if (Array.IndexOf(bytes, (byte)0) >= 0) throw new IOException("This is not a text file.");
        return Utf8.GetString(bytes);
    }

    private string Read(string relative)
    {
        var full = Resolve(relative);
        var text = Load(full).TrimStart('﻿');
        if (text.Length > MaxReadChars) return text[..MaxReadChars] + "\n[file truncated: use replace_text to change it]";
        _readInFull.Add(full);
        return text;
    }

    private string Write(string relative, string content)
    {
        var full = Resolve(relative);
        if (full == _root || Directory.Exists(full)) throw new IOException("That path is a folder.");
        if (Utf8.GetByteCount(content) > MaxFileBytes) throw new IOException("The content is larger than 1 MB.");
        var bom = false;
        if (File.Exists(full))
        {
            // A small model that never saw the file would replace it with a guess.
            if (!_readInFull.Contains(full)) throw new IOException("Read the whole file first, or change part of it with replace_text.");
            var current = Load(full);
            bom = current.StartsWith('﻿');
            if (current.Contains("\r\n", StringComparison.Ordinal)) content = content.ReplaceLineEndings("\r\n");
        }
        Save(full, content, bom);
        return "Saved " + relative + ".";
    }

    private string Replace(string relative, string oldText, string newText)
    {
        var full = Resolve(relative);
        var text = Load(full);
        var bom = text.StartsWith('﻿');
        text = text.TrimStart('﻿');
        if (oldText.Length == 0) throw new ArgumentException("old_text is empty.");
        if (text.Contains("\r\n", StringComparison.Ordinal))
        {
            oldText = oldText.ReplaceLineEndings("\r\n");
            newText = newText.ReplaceLineEndings("\r\n");
        }
        var at = text.IndexOf(oldText, StringComparison.Ordinal);
        if (at < 0) throw new ArgumentException("old_text was not found. Read the file and copy the text exactly.");
        if (text.IndexOf(oldText, at + 1, StringComparison.Ordinal) >= 0) throw new ArgumentException("old_text occurs more than once. Include more of the surrounding lines.");
        Save(full, string.Concat(text.AsSpan(0, at), newText, text.AsSpan(at + oldText.Length)), bom);
        return "Changed " + relative + ".";
    }

    private void Save(string full, string content, bool bom)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(full)!);
        content = content.TrimStart('﻿');
        var temporary = full + ".trex-" + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            File.WriteAllText(temporary, content, new UTF8Encoding(bom));
            if (!OperatingSystem.IsWindows() && File.Exists(full)) File.SetUnixFileMode(temporary, File.GetUnixFileMode(full));
            File.Move(temporary, full, overwrite: true);
            Changed = true;
            _readInFull.Add(full);
        }
        finally { if (File.Exists(temporary)) File.Delete(temporary); }
    }
}
