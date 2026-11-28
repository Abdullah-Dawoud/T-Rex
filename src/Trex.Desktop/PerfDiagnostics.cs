using System.Collections.Concurrent;
using System.Diagnostics;
using System.Diagnostics.Tracing;
using System.Text;

namespace Trex.Desktop;

/// <summary>
/// Opt-in performance diagnostics (set TREX_PERF_LOG to a file path). Every second it writes one line with UI-thread
/// stall time, process CPU, managed allocations, GC counts, thrown exceptions (by type and first message) and the
/// hottest allocated types. It uses only in-process runtime events, so it needs no external profiler.
/// Off by default: nothing is collected unless the variable is set.
/// </summary>
public sealed class PerfDiagnostics : EventListener
{
    private static PerfDiagnostics? _current;
    private readonly string _path;
    private readonly ConcurrentDictionary<string, int> _exceptions = new();
    private readonly ConcurrentDictionary<string, long> _allocations = new();
    private readonly ConcurrentDictionary<string, int> _marks = new();
    private readonly ConcurrentDictionary<string, int> _exceptionSites = new();
    [ThreadStatic] private static bool _inHandler;
    private long _stallMs, _maxStallMs;
    private readonly Thread _writer;
    private volatile bool _stopped;

    private PerfDiagnostics(string path)
    {
        _path = path;
        AppDomain.CurrentDomain.FirstChanceException += (_, e) =>
        {
            if (Volatile.Read(ref _inHandler)) return;
            Volatile.Write(ref _inHandler, true);
            try { _exceptionSites.AddOrUpdate(e.Exception.GetType().Name + " @ " + Caller(new StackTrace(1, false)), 1, (_, count) => count + 1); }
            finally { Volatile.Write(ref _inHandler, false); }
        };
        _writer = new Thread(Loop) { IsBackground = true, Name = "T-Rex perf diagnostics" };
        _writer.Start();
    }

    public static void StartFromEnvironment()
    {
        if (Environment.GetEnvironmentVariable("TREX_PERF_LOG") is not { Length: > 0 } path || _current is not null) return;
        try { Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!); File.WriteAllText(path, ""); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return; }
        _current = new PerfDiagnostics(path);
    }

    /// <summary>Counts a named event (for example a page refresh) when diagnostics are on. Free otherwise.</summary>
    public static void Mark(string name)
    {
        if (_current is not { } current) return;
        var key = name + "<" + Caller(new StackTrace(1, false));
        current._marks.AddOrUpdate(key, 1, (_, count) => count + 1);
    }

    private readonly ConcurrentDictionary<string, (int Count, long TotalMs, long MaxMs)> _slow = new();

    /// <summary>Times a UI operation; operations slower than 30 ms are reported with count, total and maximum.</summary>
    public static Timing Time(string name)
    {
        if (_current is null) return default;
        _activeScope = name;
        return new Timing(name, Stopwatch.GetTimestamp());
    }

    private static volatile string? _activeScope;
    private readonly ConcurrentDictionary<string, long> _stallScopes = new();

    public readonly struct Timing(string name, long started) : IDisposable
    {
        public void Dispose()
        {
            if (_current is not { } current || name is null) return;
            if (ReferenceEquals(_activeScope, name)) _activeScope = null;
            var ms = (long)Stopwatch.GetElapsedTime(started).TotalMilliseconds;
            if (ms < 30) return;
            current._slow.AddOrUpdate(name, (1, ms, ms), (_, value) => (value.Count + 1, value.TotalMs + ms, Math.Max(value.MaxMs, ms)));
        }
    }

    /// <summary>First two T-Rex frames of a stack (the code that caused the event), outside this class.</summary>
    private static string Caller(StackTrace trace)
    {
        var names = new List<string>();
        foreach (var frame in trace.GetFrames())
        {
            var method = frame.GetMethod();
            var type = method?.DeclaringType;
            var full = type?.FullName ?? "";
            if (!full.StartsWith("Trex.", StringComparison.Ordinal) || full.StartsWith("Trex.Desktop.PerfDiagnostics", StringComparison.Ordinal)) continue;
            names.Add((type!.Name.Length > 30 ? type.Name[..30] : type.Name) + "." + method!.Name);
            if (names.Count == 3) break;
        }
        return names.Count == 0 ? "external" : string.Join("<", names);
    }

    protected override void OnEventSourceCreated(EventSource source)
    {
        if (source.Name == "Microsoft-Windows-DotNETRuntime")
            EnableEvents(source, EventLevel.Verbose, (EventKeywords)(0x1 /* GC */ | 0x8000 /* Exception */));
    }

    protected override void OnEventWritten(EventWrittenEventArgs e)
    {
        if (e.EventName is null || e.Payload is null) return;
        if (e.EventName.StartsWith("ExceptionThrown", StringComparison.Ordinal))
        {
            var type = Payload(e, "ExceptionType");
            var message = Payload(e, "ExceptionMessage");
            _exceptions.AddOrUpdate(type + ": " + (message.Length > 90 ? message[..90] : message), 1, (_, count) => count + 1);
        }
        else if (e.EventName.StartsWith("GCAllocationTick", StringComparison.Ordinal))
            _allocations.AddOrUpdate(Payload(e, "TypeName"), 100_000, (_, total) => total + 100_000); // one tick ~ 100 KB
    }

    private static string Payload(EventWrittenEventArgs e, string name)
    {
        var index = e.PayloadNames?.IndexOf(name) ?? -1;
        return index >= 0 && index < e.Payload!.Count ? e.Payload[index]?.ToString() ?? "" : "";
    }

    private void Loop()
    {
        var process = Process.GetCurrentProcess();
        var cpu = process.TotalProcessorTime;
        var gc = (GC.CollectionCount(0), GC.CollectionCount(1), GC.CollectionCount(2));
        var allocated = GC.GetTotalAllocatedBytes();
        var watch = Stopwatch.StartNew();
        // UI stall probe: a posted no-op that should run within a frame.
        _ = Task.Run(async () =>
        {
            while (!_stopped)
            {
                var sent = Stopwatch.StartNew();
                var scopeAtSend = _activeScope;
                try { await Avalonia.Threading.Dispatcher.UIThread.InvokeAsync(() => { }, Avalonia.Threading.DispatcherPriority.Input); }
                catch (Exception) { return; }
                var ms = sent.ElapsedMilliseconds;
                if (ms > 50) { Interlocked.Add(ref _stallMs, ms); InterlockedMax(ref _maxStallMs, ms); }
                if (ms > 400) _stallScopes.AddOrUpdate((scopeAtSend ?? _activeScope ?? "no timed scope (layout, render or untimed handler)"), ms, (_, total) => total + ms);
                await Task.Delay(50).ConfigureAwait(false);
            }
        });
        while (!_stopped)
        {
            Thread.Sleep(1000);
            process.Refresh();
            var nowCpu = process.TotalProcessorTime;
            var elapsed = watch.Elapsed.TotalMilliseconds; watch.Restart();
            var cpuPercent = (nowCpu - cpu).TotalMilliseconds / elapsed * 100; cpu = nowCpu;
            var nowGc = (GC.CollectionCount(0), GC.CollectionCount(1), GC.CollectionCount(2));
            var nowAllocated = GC.GetTotalAllocatedBytes();
            var line = new StringBuilder()
                .Append(DateTime.Now.ToString("HH:mm:ss")).Append(" cpu=").Append(cpuPercent.ToString("0")).Append("%core")
                .Append(" alloc=").Append(((nowAllocated - allocated) / 1048576d).ToString("0.0")).Append("MB")
                .Append(" gc=").Append(nowGc.Item1 - gc.Item1).Append('/').Append(nowGc.Item2 - gc.Item2).Append('/').Append(nowGc.Item3 - gc.Item3)
                .Append(" heap=").Append((GC.GetTotalMemory(false) / 1048576d).ToString("0")).Append("MB")
                .Append(" uiStall=").Append(Interlocked.Exchange(ref _stallMs, 0)).Append("ms max=").Append(Interlocked.Exchange(ref _maxStallMs, 0)).Append("ms")
                .Append(" threads=").Append(process.Threads.Count)
                .Append(" pool=").Append(ThreadPool.ThreadCount).Append('/').Append(ThreadPool.PendingWorkItemCount);
            gc = nowGc; allocated = nowAllocated;
            foreach (var (name, ms) in Drain(_stallScopes)) line.Append(" | STALL in ").Append(name).Append(' ').Append(ms).Append("ms");
            foreach (var (name, value) in Drain(_slow).OrderByDescending(pair => pair.Value.TotalMs).Take(8))
                line.Append(" | SLOW ").Append(name).Append(' ').Append(value.Count).Append("x total=").Append(value.TotalMs).Append("ms max=").Append(value.MaxMs).Append("ms");
            foreach (var (name, count) in Drain(_marks).OrderByDescending(pair => pair.Value).Take(12)) line.Append(" | ").Append(name).Append('=').Append(count);
            foreach (var (name, count) in Drain(_exceptions).OrderByDescending(pair => pair.Value).Take(3)) line.Append(" | EX ").Append(count).Append("x ").Append(name);
            foreach (var (name, count) in Drain(_exceptionSites).OrderByDescending(pair => pair.Value).Take(3)) line.Append(" | EXAT ").Append(count).Append("x ").Append(name);
            foreach (var (name, bytes) in Drain(_allocations).OrderByDescending(pair => pair.Value).Take(5)) line.Append(" | AL ").Append(bytes / 1048576d >= 1 ? (bytes / 1048576d).ToString("0.0") + "MB " : (bytes / 1024) + "KB ").Append(name);
            try { File.AppendAllText(_path, line.AppendLine().ToString()); } catch (IOException) { }
        }
    }

    private static List<KeyValuePair<string, T>> Drain<T>(ConcurrentDictionary<string, T> source)
    {
        var items = new List<KeyValuePair<string, T>>();
        foreach (var key in source.Keys) if (source.TryRemove(key, out var value)) items.Add(new(key, value));
        return items;
    }

    private static void InterlockedMax(ref long target, long value)
    {
        long current;
        while ((current = Interlocked.Read(ref target)) < value && Interlocked.CompareExchange(ref target, value, current) != current) { }
    }

    public override void Dispose() { _stopped = true; base.Dispose(); }
}
