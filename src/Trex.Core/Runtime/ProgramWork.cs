using System.Net;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using Microsoft.Win32.SafeHandles;

namespace Trex.Core.Runtime;

/// <summary>A file a program is writing right now, and how much of it is there.</summary>
public sealed record OpenFile(string Path, long Length);

/// <summary>One program an agent started, with everything that program started in turn: one command is one of these.</summary>
/// <param name="Online">A program in it holds a connection to another computer.</param>
/// <param name="Effort">Processor time and bytes moved so far. Compared with an earlier look it tells a program at work from one that waits.</param>
public sealed record ProgramGroup(int Root, DateTimeOffset Started, IReadOnlyList<int> Processes, IReadOnlyList<OpenFile> Files, bool Online, long Effort);

/// <summary>
/// What the programs under an agent are doing, read from Windows itself: which run, which files they write and whether they are talking to
/// another computer. It works for every installer and download tool alike because it asks none of them. It only reads.
/// </summary>
public static class ProgramWork
{
    // A handle Windows does not answer about would hold the reader forever. Such a program is asked once and then left alone.
    private static readonly HashSet<(int Id, long Started)> Silent = [];
    private static readonly TimeSpan Patience = TimeSpan.FromSeconds(2);

    private static readonly System.Collections.Concurrent.ConcurrentDictionary<int, (long Worked, long Downloaded)> Marks = new();

    /// <summary>Records that programs under this agent are at work, so its own silence is not taken for a hang.</summary>
    internal static void Mark(int agent, bool downloading)
    {
        var now = Environment.TickCount64;
        Marks.AddOrUpdate(agent, (now, downloading ? now : 0), (_, was) => (now, downloading ? now : was.Downloaded));
    }
    internal static void Forget(int agent) => Marks.TryRemove(agent, out _);
    internal static bool WorkedWithin(int agent, TimeSpan span) => Marks.TryGetValue(agent, out var at) && Environment.TickCount64 - at.Worked < span.TotalMilliseconds;
    internal static bool DownloadedWithin(int agent, TimeSpan span) => Marks.TryGetValue(agent, out var at) && at.Downloaded > 0 && Environment.TickCount64 - at.Downloaded < span.TotalMilliseconds;

    /// <summary>
    /// The programs under an agent that started at or after <paramref name="since"/>. What started before is the agent itself (a launcher,
    /// its own helpers) and is looked through, not listed.
    /// </summary>
    public static IReadOnlyList<ProgramGroup> Under(int agent, DateTimeOffset since)
    {
        if (!OperatingSystem.IsWindows() || agent <= 0) return [];
        try { return Read(agent, since.ToFileTime()); }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException or IOException or EntryPointNotFoundException) { return []; }
    }

    [SupportedOSPlatform("windows")]
    private static List<ProgramGroup> Read(int agent, long since)
    {
        var children = new Dictionary<int, List<int>>();
        using (var list = CreateToolhelp32Snapshot(2, 0))
        {
            if (list.IsInvalid) return [];
            var entry = new ProcessEntry { Size = (uint)Marshal.SizeOf<ProcessEntry>() };
            for (var more = Process32First(list, ref entry); more; more = Process32Next(list, ref entry))
            {
                if (entry.File.Equals("conhost.exe", StringComparison.OrdinalIgnoreCase)) continue;
                if (!children.TryGetValue((int)entry.Parent, out var under)) children[(int)entry.Parent] = under = [];
                under.Add((int)entry.Id);
            }
        }
        var born = Born(agent);
        if (born == 0 || !children.TryGetValue(agent, out var roots)) return [];
        HashSet<int>? online = null;
        var groups = new List<ProgramGroup>();
        var look = new Queue<(int Id, long Above)>(roots.Select(root => (root, born)));
        for (var seen = 0; seen < 500 && look.TryDequeue(out var candidate); seen++)
        {
            // Windows reuses process numbers: a "child" older than its parent is somebody else's.
            var root = candidate.Id;
            var started = Born(root);
            if (started == 0 || started < candidate.Above) continue;
            if (started < since)
            {
                foreach (var child in children.GetValueOrDefault(root) ?? []) look.Enqueue((child, started));
                continue;
            }
            var members = new List<int>();
            var line = new Queue<(int Id, long Born)>([(root, started)]);
            while (line.TryDequeue(out var next) && members.Count < 200)
            {
                members.Add(next.Id);
                foreach (var child in children.GetValueOrDefault(next.Id) ?? [])
                    if (Born(child) is var at && at >= next.Born) line.Enqueue((child, at));
            }
            var files = members.SelectMany(FilesOf).DistinctBy(file => file.Path, StringComparer.OrdinalIgnoreCase).ToArray();
            groups.Add(new(root, DateTimeOffset.FromFileTime(started), members, files, members.Any((online ??= Online()).Contains), members.Sum(EffortOf)));
        }
        return groups;
    }

    /// <summary>When a process started, or 0 when it is gone or not ours to ask about.</summary>
    [SupportedOSPlatform("windows")]
    private static long Born(int id)
    {
        using var process = OpenProcess(0x1000, false, id);
        return !process.IsInvalid && GetProcessTimes(process, out var created, out _, out _, out _) ? created : 0;
    }

    [SupportedOSPlatform("windows")]
    private static long EffortOf(int id)
    {
        using var process = OpenProcess(0x1000, false, id);
        if (process.IsInvalid || !GetProcessTimes(process, out _, out _, out var kernel, out var user)) return 0;
        return kernel + user + (GetProcessIoCounters(process, out var io) ? (long)Math.Min(io.ReadBytes + io.WriteBytes + io.OtherBytes, long.MaxValue / 1024) : 0);
    }

    /// <summary>
    /// Ends one command and what it started, after checking that it is still the same program. The agent goes on and reads that it stopped.
    /// </summary>
    public static bool Stop(ProgramGroup group)
    {
        if (!OperatingSystem.IsWindows() || Born(group.Root) != group.Started.ToFileTime()) return false;
        try { using var process = System.Diagnostics.Process.GetProcessById(group.Root); process.Kill(entireProcessTree: true); return true; }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception or AggregateException) { return false; }
    }

    [SupportedOSPlatform("windows")]
    private static IReadOnlyList<OpenFile> FilesOf(int id)
    {
        var key = (id, Born(id));
        lock (Silent) if (Silent.Contains(key)) return [];
        IReadOnlyList<OpenFile> found = [];
        var reader = new Thread(() => { try { found = WrittenBy(id); } catch (Exception) { } }) { IsBackground = true, Name = "T-Rex program files" };
        reader.Start();
        if (reader.Join(Patience)) return found;
        lock (Silent) Silent.Add(key);
        return [];
    }

    [SupportedOSPlatform("windows")]
    private static List<OpenFile> WrittenBy(int id)
    {
        var found = new List<OpenFile>();
        using var process = OpenProcess(0x0400 | 0x0040, false, id); // query, and copy a handle to look at it
        if (process.IsInvalid) return found;
        var size = 1 << 16;
        var memory = Marshal.AllocHGlobal(size);
        try
        {
            int status;
            while ((status = NtQueryInformationProcess(process, 51, memory, size, out var needed)) == unchecked((int)0xC0000004) && size < 1 << 24)
            {
                size = Math.Max(size * 2, needed + 4096);
                memory = Marshal.ReAllocHGlobal(memory, size);
            }
            if (status != 0) return found;
            var count = (int)Marshal.ReadIntPtr(memory);
            for (var i = 0; i < count; i++)
            {
                var entry = memory + 2 * IntPtr.Size + i * (3 * IntPtr.Size + 16);
                var access = Marshal.ReadInt32(entry + 3 * IntPtr.Size);
                if ((access & 0x6) == 0 || Marshal.ReadInt32(entry + 3 * IntPtr.Size + 4) != FileKind.Value) continue;
                if (!DuplicateHandle(process, Marshal.ReadIntPtr(entry), GetCurrentProcess(), out var copy, 0, false, 2)) { copy?.Dispose(); continue; }
                using (copy)
                {
                    if (GetFileType(copy) != 1 || !GetFileSizeEx(copy, out var length)) continue;
                    var name = new char[1024];
                    var written = GetFinalPathNameByHandle(copy, name, name.Length, 0);
                    if (written <= 0 || written >= name.Length) continue;
                    var path = new string(name, 0, written);
                    found.Add(new(path.StartsWith(@"\\?\UNC\", StringComparison.Ordinal) ? @"\\" + path[8..] : path.StartsWith(@"\\?\", StringComparison.Ordinal) ? path[4..] : path, length));
                }
            }
            return found;
        }
        finally { Marshal.FreeHGlobal(memory); }
    }

    /// <summary>The number Windows gives handles to files; it differs between versions, so it is read from a file of our own.</summary>
    private static readonly Lazy<int> FileKind = new(() =>
    {
        if (!OperatingSystem.IsWindows()) return -1;
        using var known = File.OpenHandle(typeof(ProgramWork).Assembly.Location is { Length: > 0 } own ? own : Environment.ProcessPath!, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        var size = 1 << 20;
        var memory = Marshal.AllocHGlobal(size);
        try
        {
            using var self = OpenProcess(0x0400, false, Environment.ProcessId);
            if (NtQueryInformationProcess(self, 51, memory, size, out _) != 0) return -1;
            var count = (int)Marshal.ReadIntPtr(memory);
            for (var i = 0; i < count; i++)
            {
                var entry = memory + 2 * IntPtr.Size + i * (3 * IntPtr.Size + 16);
                if (Marshal.ReadIntPtr(entry) == known.DangerousGetHandle()) return Marshal.ReadInt32(entry + 3 * IntPtr.Size + 4);
            }
            return -1;
        }
        finally { Marshal.FreeHGlobal(memory); }
    });

    /// <summary>The processes that hold a connection to another computer.</summary>
    [SupportedOSPlatform("windows")]
    private static HashSet<int> Online()
    {
        var found = new HashSet<int>();
        foreach (var (family, row, state, remote, bytes, owner) in new[] { (2, 24, 0, 12, 4, 20), (23, 56, 48, 24, 16, 52) })
        {
            var size = 0;
            _ = GetExtendedTcpTable(IntPtr.Zero, ref size, false, family, 5, 0);
            size += 16 * row;
            var memory = Marshal.AllocHGlobal(size);
            try
            {
                if (GetExtendedTcpTable(memory, ref size, false, family, 5, 0) != 0) continue;
                var count = Marshal.ReadInt32(memory);
                var address = new byte[bytes];
                for (var i = 0; i < count; i++)
                {
                    var at = memory + 4 + i * row;
                    if (Marshal.ReadInt32(at + state) != 5) continue;
                    Marshal.Copy(at + remote, address, 0, bytes);
                    if (!IPAddress.IsLoopback(new IPAddress(address))) found.Add(Marshal.ReadInt32(at + owner));
                }
            }
            finally { Marshal.FreeHGlobal(memory); }
        }
        return found;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)] private struct ProcessEntry
    {
        public uint Size, Usage, Id;
        public UIntPtr Heap;
        public uint Module, Threads, Parent;
        public int Priority;
        public uint Flags;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)] public string File;
    }
    [StructLayout(LayoutKind.Sequential)] private struct IoCounters { public ulong Reads, Writes, Others, ReadBytes, WriteBytes, OtherBytes; }
    [DllImport("kernel32.dll")] private static extern bool GetProcessIoCounters(SafeProcessHandle process, out IoCounters counters);
    [DllImport("kernel32.dll", SetLastError = true)] private static extern SafeFileHandle CreateToolhelp32Snapshot(uint what, uint process);
    [DllImport("kernel32.dll", EntryPoint = "Process32FirstW", CharSet = CharSet.Unicode)] private static extern bool Process32First(SafeFileHandle list, ref ProcessEntry entry);
    [DllImport("kernel32.dll", EntryPoint = "Process32NextW", CharSet = CharSet.Unicode)] private static extern bool Process32Next(SafeFileHandle list, ref ProcessEntry entry);
    [DllImport("kernel32.dll", SetLastError = true)] private static extern SafeProcessHandle OpenProcess(uint access, bool inherit, int id);
    [DllImport("kernel32.dll")] private static extern IntPtr GetCurrentProcess();
    [DllImport("kernel32.dll")] private static extern bool GetProcessTimes(SafeProcessHandle process, out long created, out long exited, out long kernel, out long user);
    [DllImport("kernel32.dll")] private static extern bool DuplicateHandle(SafeProcessHandle from, IntPtr handle, IntPtr to, out SafeFileHandle copy, uint access, bool inherit, uint options);
    [DllImport("kernel32.dll")] private static extern int GetFileType(SafeFileHandle file);
    [DllImport("kernel32.dll")] private static extern bool GetFileSizeEx(SafeFileHandle file, out long length);
    [DllImport("kernel32.dll", EntryPoint = "GetFinalPathNameByHandleW", CharSet = CharSet.Unicode)] private static extern int GetFinalPathNameByHandle(SafeFileHandle file, [Out] char[] path, int length, uint flags);
    [DllImport("ntdll.dll")] private static extern int NtQueryInformationProcess(SafeProcessHandle process, int what, IntPtr memory, int size, out int needed);
    [DllImport("iphlpapi.dll")] private static extern int GetExtendedTcpTable(IntPtr table, ref int size, bool sorted, int family, int kind, int reserved);
}
