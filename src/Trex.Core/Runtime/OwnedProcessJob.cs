using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace Trex.Core.Runtime;

/// <summary>Contains only a newly launched process and its future descendants. A process is only ever ended after Windows confirmed that it is in this job.</summary>
internal sealed class OwnedProcessJob : IDisposable
{
    private SafeFileHandle? _handle;
    private OwnedProcessJob(SafeFileHandle handle) => _handle = handle;

    public static OwnedProcessJob? Attach(Process process)
    {
        if (!OperatingSystem.IsWindows()) return null;
        var handle = CreateJobObject(IntPtr.Zero, null);
        if (handle.IsInvalid) { handle.Dispose(); throw new Win32Exception(Marshal.GetLastWin32Error()); }
        try
        {
            var limits = new ExtendedLimit { Basic = new BasicLimit { LimitFlags = 0x2000 } }; // KILL_ON_JOB_CLOSE, no breakaway.
            if (!SetInformationJobObject(handle, 9, ref limits, (uint)Marshal.SizeOf<ExtendedLimit>())) throw new Win32Exception(Marshal.GetLastWin32Error());
            if (!AssignProcessToJobObject(handle, process.SafeHandle))
            {
                if (process.HasExited) { handle.Dispose(); return null; }
                throw new Win32Exception(Marshal.GetLastWin32Error(), "Could not contain the newly launched helper process.");
            }
            return new(handle);
        }
        catch { handle.Dispose(); throw; }
    }

    /// <summary>
    /// Ends everything in the job except programs that show a window of their own (and what those started), and lets these live on.
    /// Returns how many were left; with none, nothing is ended here and closing the job ends it all as usual.
    /// </summary>
    public int EndExceptWindows()
    {
        if (!OperatingSystem.IsWindows() || _handle is not { IsInvalid: false } job) return 0;
        var members = Members(job);
        var kept = WithWindows();
        kept.IntersectWith(members);
        if (kept.Count == 0) return 0;
        var parents = Parents();
        foreach (var id in members)
        {
            // Up the line of who started whom: a browser's own helpers belong to its window.
            var above = id;
            for (var step = 0; step < 32 && parents.TryGetValue(above, out var parent) && members.Contains(parent); step++)
                if (kept.Contains(above = parent)) { kept.Add(id); break; }
        }
        foreach (var id in members.Where(id => !kept.Contains(id)))
            try
            {
                using var process = Process.GetProcessById(id);
                if (IsProcessInJob(process.SafeHandle, job, out var inside) && inside) process.Kill();
            }
            catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or Win32Exception) { }
        var free = new ExtendedLimit();
        return SetInformationJobObject(job, 9, ref free, (uint)Marshal.SizeOf<ExtendedLimit>()) ? kept.Count : 0;
    }

    private static HashSet<int> Members(SafeFileHandle job)
    {
        const int room = 4096;
        var size = 8 + room * IntPtr.Size;
        var memory = Marshal.AllocHGlobal(size);
        try
        {
            var found = new HashSet<int>();
            if (!QueryInformationJobObject(job, 3, memory, (uint)size, IntPtr.Zero)) return found;
            var count = Math.Min(Marshal.ReadInt32(memory, 4), room);
            for (var i = 0; i < count; i++) found.Add((int)Marshal.ReadIntPtr(memory, 8 + i * IntPtr.Size));
            return found;
        }
        finally { Marshal.FreeHGlobal(memory); }
    }

    /// <summary>The processes that show the person a window. A terminal's is no program of its own: it goes with what ran in it.</summary>
    private static HashSet<int> WithWindows()
    {
        var found = new HashSet<int>();
        EnumWindows((window, data) =>
        {
            if (!IsWindowVisible(window) || !GetWindowRect(window, out var box) || box.Right - box.Left < 2 || box.Bottom - box.Top < 2) return true;
            var name = new char[64];
            if (new string(name, 0, GetClassName(window, name, name.Length)) == "ConsoleWindowClass") return true;
            _ = GetWindowThreadProcessId(window, out var process);
            found.Add((int)process);
            return true;
        }, IntPtr.Zero);
        return found;
    }

    private static Dictionary<int, int> Parents()
    {
        var found = new Dictionary<int, int>();
        using var list = CreateToolhelp32Snapshot(2, 0);
        var entry = new ProcessEntry { Size = (uint)Marshal.SizeOf<ProcessEntry>() };
        if (list.IsInvalid) return found;
        for (var more = Process32First(list, ref entry); more; more = Process32Next(list, ref entry)) found[(int)entry.Id] = (int)entry.Parent;
        return found;
    }

    public void Dispose() => Interlocked.Exchange(ref _handle, null)?.Dispose();

    [StructLayout(LayoutKind.Sequential)] private struct BasicLimit
    {
        public long PerProcessUserTime, PerJobUserTime;
        public uint LimitFlags;
        public UIntPtr MinimumWorkingSet, MaximumWorkingSet;
        public uint ActiveProcessLimit;
        public UIntPtr Affinity;
        public uint PriorityClass, SchedulingClass;
    }
    [StructLayout(LayoutKind.Sequential)] private struct IoCounters
    {
        public ulong ReadOperations, WriteOperations, OtherOperations, ReadBytes, WriteBytes, OtherBytes;
    }
    [StructLayout(LayoutKind.Sequential)] private struct ExtendedLimit
    {
        public BasicLimit Basic;
        public IoCounters Io;
        public UIntPtr ProcessMemory, JobMemory, PeakProcessMemory, PeakJobMemory;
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
    [StructLayout(LayoutKind.Sequential)] private struct Box { public int Left, Top, Right, Bottom; }
    private delegate bool WindowSeen(IntPtr window, IntPtr data);
    [DllImport("user32.dll")] private static extern bool EnumWindows(WindowSeen seen, IntPtr data);
    [DllImport("user32.dll")] private static extern bool IsWindowVisible(IntPtr window);
    [DllImport("user32.dll")] private static extern bool GetWindowRect(IntPtr window, out Box box);
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr window, out uint process);
    [DllImport("user32.dll", EntryPoint = "GetClassNameW", CharSet = CharSet.Unicode)] private static extern int GetClassName(IntPtr window, [Out] char[] name, int length);
    [DllImport("kernel32.dll", SetLastError = true)] private static extern bool IsProcessInJob(SafeProcessHandle process, SafeFileHandle job, out bool inside);
    [DllImport("kernel32.dll", SetLastError = true)] private static extern bool QueryInformationJobObject(SafeFileHandle job, int informationClass, IntPtr information, uint length, IntPtr returned);
    [DllImport("kernel32.dll", SetLastError = true)] private static extern SafeFileHandle CreateToolhelp32Snapshot(uint what, uint process);
    [DllImport("kernel32.dll", EntryPoint = "Process32FirstW", CharSet = CharSet.Unicode, SetLastError = true)] private static extern bool Process32First(SafeFileHandle list, ref ProcessEntry entry);
    [DllImport("kernel32.dll", EntryPoint = "Process32NextW", CharSet = CharSet.Unicode, SetLastError = true)] private static extern bool Process32Next(SafeFileHandle list, ref ProcessEntry entry);
    [DllImport("kernel32.dll", EntryPoint = "CreateJobObjectW", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern SafeFileHandle CreateJobObject(IntPtr attributes, string? name);
    [DllImport("kernel32.dll", SetLastError = true)] [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetInformationJobObject(SafeFileHandle job, int informationClass, ref ExtendedLimit information, uint length);
    [DllImport("kernel32.dll", SetLastError = true)] [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool AssignProcessToJobObject(SafeFileHandle job, SafeProcessHandle process);
}
