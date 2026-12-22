using System.Diagnostics;
using System.Runtime.InteropServices;

namespace Trex.Desktop.Ui;

/// <summary>
/// Keeps the small browser window that listens (and speaks) for T-Rex and Spino out of sight: off screen, with no taskbar button, and
/// never in front. A browser may restore the size and place it remembers from an earlier run, or show the window for a moment while it
/// starts, so the window is put back off screen whenever it appears during its first seconds and every few seconds after. Windows only.
/// </summary>
internal static class BrowserWindowKeeper
{
    private const int OffScreen = -32000;

    /// <summary>Watches the windows of <paramref name="browser"/> until it exits.</summary>
    public static void Keep(Process? browser)
    {
        if (browser is null || !OperatingSystem.IsWindows()) return;
        int pid;
        try { pid = browser.Id; } catch (InvalidOperationException) { return; }
        _ = Task.Run(async () =>
        {
            var started = Stopwatch.StartNew();
            while (true)
            {
                try { if (browser.HasExited) return; } catch (InvalidOperationException) { return; }
                HideWindowsOf(pid);
                // Often at first, while the browser starts and opens its window; then a light check in case it comes back.
                await Task.Delay(started.Elapsed < TimeSpan.FromSeconds(20) ? 60 : 2000).ConfigureAwait(false);
            }
        });
    }

    /// <summary>
    /// Keeps every window titled <paramref name="title"/> off screen, off the taskbar and out of Alt+Tab for as long as the app runs, whichever
    /// process owns it (Edge and Chrome hand a window to a process other than the one started). Checked often just after each launch.
    /// </summary>
    public static void KeepTitled(string title, Func<bool> stop, Func<DateTime> launchedAt)
    {
        if (!OperatingSystem.IsWindows()) return;
        _ = Task.Run(async () =>
        {
            while (!stop())
            {
                HideWindowsTitled(title);
                await Task.Delay(DateTime.UtcNow - launchedAt() < TimeSpan.FromSeconds(20) ? 60 : 1000).ConfigureAwait(false);
            }
        });
    }

    /// <summary>Hides every visible window whose title starts with <paramref name="title"/> (a browser may add its own name after it).</summary>
    internal static int HideWindowsTitled(string title)
    {
        if (!OperatingSystem.IsWindows()) return 0;
        var moved = 0;
        var text = new System.Text.StringBuilder(256);
        EnumWindows((hwnd, _) =>
        {
            if (!IsWindowVisible(hwnd)) return true;
            text.Clear();
            GetWindowText(hwnd, text, text.Capacity);
            if (!text.ToString().StartsWith(title, StringComparison.Ordinal)) return true;
            if (Hide(hwnd)) moved++;
            return true;
        }, IntPtr.Zero);
        return moved;
    }

    private static bool Hide(IntPtr hwnd)
    {
        if (GetWindowRect(hwnd, out var rect) && rect.Left <= OffScreen + 100 && rect.Top <= OffScreen + 100 && IsTool(hwnd)) return false;
        var style = GetWindowLongPtr(hwnd, ExStyle).ToInt64();
        var wanted = (style | ToolWindow | NoActivate) & ~AppWindow;
        if (wanted != style)
        {
            ShowWindow(hwnd, 0);
            SetWindowLongPtr(hwnd, ExStyle, new IntPtr(wanted));
        }
        SetWindowPos(hwnd, IntPtr.Zero, OffScreen, OffScreen, 320, 140, NoZOrder | NoActivateFlag | ShowFlag);
        return true;
    }

    /// <summary>Moves every visible window of the process off screen and takes it off the taskbar. Returns how many it moved.</summary>
    internal static int HideWindowsOf(int pid)
    {
        if (!OperatingSystem.IsWindows()) return 0;
        var moved = 0;
        EnumWindows((hwnd, _) =>
        {
            GetWindowThreadProcessId(hwnd, out var owner);
            if (owner != pid || !IsWindowVisible(hwnd)) return true;
            if (GetWindowRect(hwnd, out var rect) && rect.Left <= OffScreen + 100 && rect.Top <= OffScreen + 100 && IsTool(hwnd)) return true;
            var style = GetWindowLongPtr(hwnd, ExStyle).ToInt64();
            var wanted = (style | ToolWindow | NoActivate) & ~AppWindow;
            if (wanted != style)
            {
                // The taskbar reads the style when a window is shown, so it is hidden, changed and shown again (off screen, not activated).
                ShowWindow(hwnd, 0);
                SetWindowLongPtr(hwnd, ExStyle, new IntPtr(wanted));
            }
            SetWindowPos(hwnd, IntPtr.Zero, OffScreen, OffScreen, 320, 140, NoZOrder | NoActivateFlag | ShowFlag);
            moved++;
            return true;
        }, IntPtr.Zero);
        return moved;
    }

    private static bool IsTool(IntPtr hwnd) => (GetWindowLongPtr(hwnd, ExStyle).ToInt64() & ToolWindow) != 0;

    private const int ExStyle = -20;
    private const long ToolWindow = 0x80, AppWindow = 0x40000, NoActivate = 0x08000000;
    private const uint NoZOrder = 0x0004, NoActivateFlag = 0x0010, ShowFlag = 0x0040;

    [StructLayout(LayoutKind.Sequential)]
    private struct Rect { public int Left, Top, Right, Bottom; }

    private delegate bool EnumProc(IntPtr hwnd, IntPtr data);

    [DllImport("user32.dll")] private static extern bool EnumWindows(EnumProc callback, IntPtr data);
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr hwnd, out int pid);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetWindowText(IntPtr hwnd, System.Text.StringBuilder text, int length);
    [DllImport("user32.dll")] private static extern bool IsWindowVisible(IntPtr hwnd);
    [DllImport("user32.dll")] private static extern bool GetWindowRect(IntPtr hwnd, out Rect rect);
    [DllImport("user32.dll")] private static extern bool ShowWindow(IntPtr hwnd, int command);
    [DllImport("user32.dll")] private static extern bool SetWindowPos(IntPtr hwnd, IntPtr after, int x, int y, int width, int height, uint flags);
    [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW")] private static extern IntPtr GetWindowLongPtr(IntPtr hwnd, int index);
    [DllImport("user32.dll", EntryPoint = "SetWindowLongPtrW")] private static extern IntPtr SetWindowLongPtr(IntPtr hwnd, int index, IntPtr value);
}
