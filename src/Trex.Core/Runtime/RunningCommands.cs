using System.Globalization;
using System.Text.RegularExpressions;

namespace Trex.Core.Runtime;

/// <summary>A file one of an agent's commands is downloading.</summary>
/// <param name="Total">Its full size, or null while nobody has said it.</param>
/// <param name="Source">Where it comes from, when the command or its output named it.</param>
public sealed record RunningDownload(string Path, string Name, long Bytes, long? Total, double BytesPerSecond, string Source = "")
{
    public double? Fraction => Total is > 0 ? Math.Min(1, Bytes / (double)Total.Value) : null;
    public TimeSpan? Left => Total is { } total && total > Bytes && BytesPerSecond > 1024 ? TimeSpan.FromSeconds((total - Bytes) / BytesPerSecond) : null;
}

/// <summary>A command an agent started that has not ended, in words and numbers a person can read.</summary>
/// <param name="Title">What it is for, in the agent's own words, or the command itself.</param>
/// <param name="LastLine">The last thing it printed.</param>
/// <param name="Background">The agent went on without waiting for it.</param>
/// <param name="Working">It used the processor, the disk or the network since the last look.</param>
public sealed record RunningCommand(string Id, string Agent, string Title, string Command, DateTimeOffset Started, string LastLine, bool Background, bool Working,
    IReadOnlyList<RunningDownload> Downloads);

/// <summary>
/// The commands one agent call has running. The agent's own events say what was started; Windows says what is still running, what it writes and
/// whether it moves. Nothing here depends on which program it is.
/// </summary>
public sealed partial class RunningCommands(string agent, int process, Func<Uri, CancellationToken, Task<long?>>? sizeOf = null)
{
    private const long SmallestDownload = 4_000_000;
    private sealed class Entry
    {
        public required string Id, Title, Command;
        public DateTimeOffset At;
        public bool Reported;
        public string Printed = "";
        public ProgramGroup? Group;
        public bool Working;
        public readonly Dictionary<string, Growth> Files = new(StringComparer.OrdinalIgnoreCase);
    }
    private sealed class Growth
    {
        public long First, Last;
        public long At;
        public double Rate;
        public long? Total;
        public string Source = "";
        public bool Asked, Download;
    }

    private readonly object _gate = new();
    private readonly List<Entry> _entries = [];
    private IReadOnlyList<RunningCommand> _now = [];

    /// <summary>What was running at the last look.</summary>
    public IReadOnlyList<RunningCommand> Now { get { lock (_gate) return _now; } }

    public void Started(string id, string command, string purpose)
    {
        lock (_gate)
        {
            if (_entries.Any(entry => entry.Id == id)) return;
            _entries.Add(new() { Id = id, Command = command, Title = purpose.Trim().Length > 0 ? purpose.Trim() : Short(command), At = DateTimeOffset.UtcNow });
            Publish();
        }
    }

    public void Printed(string id, string text) { lock (_gate) if (_entries.Find(entry => entry.Id == id) is { } entry) entry.Printed = text; }

    /// <summary>The agent got its answer. A command whose program lives on moved to the background and stays listed.</summary>
    public void Reported(string id)
    {
        lock (_gate)
        {
            if (_entries.Find(entry => entry.Id == id) is not { } entry) return;
            entry.Reported = true;
            if (entry.Group is null) _entries.Remove(entry);
            Publish();
        }
    }

    public bool Stop(string id)
    {
        ProgramGroup? group;
        lock (_gate) group = _entries.Find(entry => entry.Id == id)?.Group;
        return group is not null && ProgramWork.Stop(group);
    }

    /// <summary>Looks once. True while a command is really at work, which is what tells waiting for a download from a hang.</summary>
    public bool Look(CancellationToken token = default)
    {
        DateTimeOffset first;
        lock (_gate)
        {
            if (_entries.Count == 0) return false;
            // The program can be a moment older than the agent's line about it.
            first = _entries.Min(entry => entry.At) - TimeSpan.FromSeconds(3);
        }
        return Take(ProgramWork.Under(process, first), ReadEnd, token);
    }

    internal bool Take(IReadOnlyList<ProgramGroup> groups, Func<string, string> readEnd, CancellationToken token = default)
    {
        lock (_gate)
        {
            var free = groups.Where(group => _entries.All(entry => entry.Group?.Root != group.Root || entry.Group.Started != group.Started)).OrderBy(group => group.Started).ToList();
            var working = false;
            foreach (var entry in _entries.ToArray())
            {
                var before = entry.Group;
                var now = before is null
                    ? free.Find(group => group.Started > entry.At - TimeSpan.FromSeconds(3) && group.Started < entry.At + TimeSpan.FromSeconds(20))
                    : groups.FirstOrDefault(group => group.Root == before.Root && group.Started == before.Started);
                if (before is null && now is not null) free.Remove(now);
                if (now is null)
                {
                    entry.Working = false;
                    if (before is not null || entry.Reported) { entry.Group = null; if (entry.Reported) _entries.Remove(entry); }
                    continue;
                }
                // Less than this between two looks is a program that only waits: a prompt nobody answers, a server with no visitors.
                entry.Working = before is null || Math.Abs(now.Effort - before.Effort) > 200_000;
                entry.Group = now;
                var said = now.Files.FirstOrDefault(file => IsOutput(file)) is { } output ? readEnd(output.Path) : entry.Printed;
                if (said.Length > 0) entry.Printed = said;
                Measure(entry, now, token);
                working |= entry.Working;
            }
            if (working) ProgramWork.Mark(process, _entries.Any(entry => entry.Files.Values.Any(file => file.Download && file.Rate > 1024)));
            Publish();
            return working;
        }
    }

    private void Measure(Entry entry, ProgramGroup group, CancellationToken token)
    {
        var at = Environment.TickCount64;
        // Some installers write the file twice at once, to its place and to a store. It is one download: the copy with a real name stands for both.
        var files = group.Files.Where(file => !IsOutput(file))
            .GroupBy(file => file.Length >= SmallestDownload ? file.Length.ToString(CultureInfo.InvariantCulture) : file.Path)
            .Select(same => same.OrderByDescending(file => Path.HasExtension(file.Path)).ThenBy(file => file.Path, StringComparer.OrdinalIgnoreCase).First()).ToArray();
        foreach (var gone in entry.Files.Keys.Where(path => files.All(file => !file.Path.Equals(path, StringComparison.OrdinalIgnoreCase))).ToArray()) entry.Files.Remove(gone);
        foreach (var file in files)
        {
            if (!entry.Files.TryGetValue(file.Path, out var growth)) { entry.Files[file.Path] = new() { First = file.Length, Last = file.Length, At = at }; continue; }
            var seconds = (at - growth.At) / 1000d;
            if (seconds < 0.2) continue;
            var rate = Math.Max(0, file.Length - growth.Last) / seconds;
            growth.Rate = growth.Rate <= 0 ? rate : growth.Rate * 0.7 + rate * 0.3;
            growth.Last = file.Length; growth.At = at;
            growth.Download |= group.Online && file.Length >= SmallestDownload && file.Length - growth.First >= 500_000;
            if (!growth.Download) continue;
            var name = FileName(file.Path);
            growth.Total = growth.Total is { } known && known >= file.Length ? known : SizeSaid(entry.Printed, name, file.Length);
            if (growth.Asked) continue;
            growth.Asked = true;
            if (AddressOf(entry.Command + "\n" + entry.Printed, name) is not { } address) continue;
            growth.Source = address.GetLeftPart(UriPartial.Path);
            if (sizeOf is not null) _ = AskAsync(growth, address, token);
        }
    }

    private async Task AskAsync(Growth growth, Uri address, CancellationToken token)
    {
        try { if (await sizeOf!(address, token).ConfigureAwait(false) is { } size) lock (_gate) if (size >= growth.Last) growth.Total = size; }
        catch (Exception ex) when (ex is System.Net.Http.HttpRequestException or OperationCanceledException or InvalidOperationException) { }
    }

    private void Publish() => _now = _entries.Select(entry => new RunningCommand(entry.Id, agent, entry.Title, entry.Command, entry.Group?.Started ?? entry.At, LastLine(entry.Printed),
        entry.Reported, entry.Working, entry.Files.Where(file => file.Value.Download).Select(file => new RunningDownload(file.Key, NameOf(file.Key), file.Value.Last, file.Value.Total, file.Value.Rate, file.Value.Source)).ToArray())).ToArray();

    private static bool IsOutput(OpenFile file) => Path.GetExtension(file.Path).ToLowerInvariant() is ".output" or ".log" or ".out";

    private static string ReadEnd(string path)
    {
        try
        {
            using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            var bytes = new byte[(int)Math.Min(file.Length, 8192)];
            file.Seek(-bytes.Length, SeekOrigin.End);
            return System.Text.Encoding.UTF8.GetString(bytes, 0, file.ReadAtLeast(bytes, bytes.Length, throwOnEndOfStream: false));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return ""; }
    }

    internal static string LastLine(string text)
    {
        var line = Redactor.StripAnsi(text).Split('\n', '\r').Select(part => part.Trim()).LastOrDefault(part => part.Any(char.IsLetterOrDigit)) ?? "";
        line = Redactor.Redact(line);
        return line.Length > 160 ? line[..160] + "…" : line;
    }

    private static string Short(string command)
    {
        var line = command.ReplaceLineEndings(" ").Trim();
        return line.Length > 90 ? line[..90] + "…" : line;
    }

    /// <summary>The last part of a path as any system writes it.</summary>
    private static string FileName(string path) => path[(path.LastIndexOfAny(['\\', '/']) + 1)..];

    /// <summary>A name to show. Model stores keep a file under a code, inside a folder that says which model it belongs to.</summary>
    internal static string NameOf(string path)
    {
        var store = path.Split('\\', '/').FirstOrDefault(part => part.StartsWith("models--", StringComparison.Ordinal) || part.StartsWith("datasets--", StringComparison.Ordinal));
        if (store is not null) return string.Join("/", store.Split("--").Skip(1));
        var name = FileName(path);
        foreach (var ending in new[] { ".incomplete", ".partial", ".part", ".crdownload", ".tmp", ".aria2" })
            if (name.EndsWith(ending, StringComparison.OrdinalIgnoreCase) && name.Length > ending.Length) name = name[..^ending.Length];
        return name;
    }

    /// <summary>The full size, if the program printed it: beside the file's name, or as "so much / so much" where the first number is where the file is now.</summary>
    internal static long? SizeSaid(string output, string name, long now)
    {
        foreach (var line in Redactor.StripAnsi(output).Split('\n', '\r').Reverse())
        {
            var sizes = SizeText().Matches(line).Select(match => Bytes(match.Groups[1].Value, match.Groups[2].Value)).ToArray();
            if (sizes.Length == 0) continue;
            if (Uri.UnescapeDataString(line).Contains(name, StringComparison.OrdinalIgnoreCase) && sizes.Max() >= now * 0.99) return Math.Max(sizes.Max(), now);
            var pair = PairText().Match(line);
            if (!pair.Success) continue;
            var unit = pair.Groups[4].Value;
            var total = Bytes(pair.Groups[3].Value, unit);
            var done = Bytes(pair.Groups[1].Value, pair.Groups[2].Value.Length > 0 ? pair.Groups[2].Value : unit);
            if (total >= now * 0.99 && Math.Abs(done - now) < Math.Max(total * 0.05, 30_000_000)) return Math.Max(total, now);
        }
        return null;
    }

    private static long Bytes(string number, string unit)
    {
        var value = double.Parse(number, CultureInfo.InvariantCulture);
        var step = unit.Contains('i', StringComparison.OrdinalIgnoreCase) ? 1024d : 1000d;
        return (long)(value * Math.Pow(step, char.ToUpperInvariant(unit.FirstOrDefault('B')) switch { 'K' => 1, 'M' => 2, 'G' => 3, 'T' => 4, _ => 0 }));
    }

    internal static Uri? AddressOf(string text, string name)
    {
        var addresses = AddressText().Matches(text).Select(match => Uri.TryCreate(match.Value.TrimEnd('.', ',', ')', '\'', '"'), UriKind.Absolute, out var address) ? address : null)
            .OfType<Uri>().Where(address => address.UserInfo.Length == 0).Distinct().ToArray();
        return addresses.LastOrDefault(address => Uri.UnescapeDataString(address.Segments[^1]).Equals(name, StringComparison.OrdinalIgnoreCase));
    }

    [GeneratedRegex(@"(?<![\d.])(\d+(?:\.\d+)?)\s?([KMGTkmgt]i?B)\b")] private static partial Regex SizeText();
    [GeneratedRegex(@"(?<![\d.])(\d+(?:\.\d+)?)\s?([KMGTkmgt]i?B?)?\s?/\s?(\d+(?:\.\d+)?)\s?([KMGTkmgt]i?B?)(?!\w|/s)")] private static partial Regex PairText();
    [GeneratedRegex(@"https://[^\s<>""'|]+")] private static partial Regex AddressText();
}
