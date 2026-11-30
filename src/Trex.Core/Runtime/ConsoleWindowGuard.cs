using System.Runtime.InteropServices;
using System.Text;

namespace Trex.Core.Runtime;

/// <summary>
/// Agents sometimes start their own helper programs with a fresh console (detached Node children, "start", nested
/// shells). CREATE_NO_WINDOW on the agent itself cannot stop that, so a console window appears outside T-Rex.
/// While T-Rex owns processes, this guard hides every console window that belongs to one of their descendants.
/// It never touches windows of unrelated programs and never touches the user's own terminal (those are not descendants).
/// </summary>
internal sealed class ConsoleWindowGuard : IDisposable
{
    private readonly Func<IReadOnlyCollection<int>> _roots;
    private readonly CancellationTokenSource _stop = new();
    private int _running;

    public ConsoleWindowGuard(Func<IReadOnlyCollection<int>> roots) => _roots = roots;

    /// <summary>Starts the sweep loop when it is not running. Safe to call on every process start.</summary>
    public void EnsureRunning()
    {
        if (!OperatingSystem.IsWindows() || _stop.IsCancellationRequested) return;
        if (Interlocked.CompareExchange(ref _running, 1, 0) != 0) return;
        Background.FireAndLog(LoopAsync, "console_window_guard");
    }

    private async Task LoopAsync()
    {
        try
        {
            using var timer = new PeriodicTimer(TimeSpan.FromMilliseconds(200));
            var idleTicks = 0;
            while (await timer.WaitForNextTickAsync(_stop.Token).ConfigureAwait(false))
            {
                var roots = _roots();
                if (roots.Count == 0) { if (++idleTicks > 10) break; continue; }
                idleTicks = 0;
                try { Sweep(roots); } catch (Exception) { /* a sweep must never disturb a run */ }
            }
        }
        catch (OperationCanceledException) { }
        finally
        {
            Volatile.Write(ref _running, 0);
            // A process may have started between the last tick and the reset.
            if (!_stop.IsCancellationRequested && _roots().Count > 0) EnsureRunning();
        }
    }

    internal static int Sweep(IReadOnlyCollection<int> roots)
    {
        var descendants = Descendants(roots);
        if (descendants.Count == 0) return 0;
        var hidden = 0;
        var self = Environment.ProcessId;
        NativeMethods.EnumWindows((window, _) =>
        {
            if (!NativeMethods.IsWindowVisible(window)) return true;
            NativeMethods.GetWindowThreadProcessId(window, out var pid);
            if (pid == (uint)self || !IsConsoleClass(window)) return true;
            // A classic console window belongs to conhost.exe, a child of the console program, so descendants cover it.
            if (!descendants.Contains((int)pid)) return true;
            if (NativeMethods.ShowWindow(window, NativeMethods.SwHide)) hidden++;
            return true;
        }, IntPtr.Zero);
        return hidden;
    }

    private static bool IsConsoleClass(IntPtr window)
    {
        var name = new StringBuilder(64);
        return NativeMethods.GetClassName(window, name, name.Capacity) > 0
            && (name.ToString() is "ConsoleWindowClass" or "CASCADIA_HOSTING_WINDOW_CLASS" or "PseudoConsoleWindow");
    }

    /// <summary>Every live process whose parent chain reaches one of the roots (the roots themselves excluded).</summary>
    internal static HashSet<int> Descendants(IReadOnlyCollection<int> roots)
    {
        var parentOf = SnapshotParents();
        var found = new HashSet<int>();
        var added = true;
        var frontier = new HashSet<int>(roots);
        while (added)
        {
            added = false;
            foreach (var (pid, parent) in parentOf)
                if (!found.Contains(pid) && (frontier.Contains(parent) || found.Contains(parent))) { found.Add(pid); added = true; }
        }
        return found;
    }

    private static Dictionary<int, int> SnapshotParents()
    {
        var map = new Dictionary<int, int>();
        var snapshot = NativeMethods.CreateToolhelp32Snapshot(NativeMethods.Th32csSnapProcess, 0);
        if (snapshot == new IntPtr(-1)) return map;
        try
        {
            var entry = new NativeMethods.ProcessEntry32 { Size = (uint)Marshal.SizeOf<NativeMethods.ProcessEntry32>() };
            if (!NativeMethods.Process32First(snapshot, ref entry)) return map;
            do { map[(int)entry.ProcessId] = (int)entry.ParentProcessId; }
            while (NativeMethods.Process32Next(snapshot, ref entry));
        }
        finally { NativeMethods.CloseHandle(snapshot); }
        return map;
    }

    public void Dispose() => _stop.Cancel();

    private static class NativeMethods
    {
        public const int SwHide = 0;
        public const uint Th32csSnapProcess = 2;
        public delegate bool EnumWindowsProc(IntPtr window, IntPtr parameter);

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        public struct ProcessEntry32
        {
            public uint Size, Usage, ProcessId;
            public UIntPtr DefaultHeapId;
            public uint ModuleId, Threads, ParentProcessId;
            public int PriorityClassBase;
            public uint Flags;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)] public string ExeFile;
        }

        [DllImport("user32.dll")] public static extern bool EnumWindows(EnumWindowsProc callback, IntPtr parameter);
        [DllImport("user32.dll")] public static extern bool IsWindowVisible(IntPtr window);
        [DllImport("user32.dll")] public static extern bool ShowWindow(IntPtr window, int command);
        [DllImport("user32.dll")] public static extern uint GetWindowThreadProcessId(IntPtr window, out uint processId);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] public static extern int GetClassName(IntPtr window, StringBuilder name, int count);
        [DllImport("kernel32.dll", SetLastError = true)] public static extern IntPtr CreateToolhelp32Snapshot(uint flags, uint processId);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] public static extern bool Process32First(IntPtr snapshot, ref ProcessEntry32 entry);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] public static extern bool Process32Next(IntPtr snapshot, ref ProcessEntry32 entry);
        [DllImport("kernel32.dll")] public static extern bool CloseHandle(IntPtr handle);
    }
}
