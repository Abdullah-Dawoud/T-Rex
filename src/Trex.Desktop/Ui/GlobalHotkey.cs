using System.Runtime.InteropServices;

namespace Trex.Desktop.Ui;

/// <summary>
/// A keyboard shortcut that works in every app (Windows only), for calling Spino without touching the mouse.
/// It runs on a thread of its own with its own message loop, so it never depends on which T-Rex window is open.
/// </summary>
public sealed class GlobalHotkey : IDisposable
{
    public const uint ModAlt = 0x1, ModControl = 0x2, ModShift = 0x4, ModWin = 0x8, ModNoRepeat = 0x4000;
    public const uint VkSpace = 0x20;
    private const uint WmHotkey = 0x0312, WmQuit = 0x0012;
    private const int Id = 0x5350; // "SP"

    private readonly Thread? _thread;
    private uint _threadId;
    private readonly TaskCompletionSource<bool> _registered = new(TaskCreationOptions.RunContinuationsAsynchronously);

    /// <summary>Raised on the hotkey thread when the shortcut is pressed.</summary>
    public event Action? Pressed;

    /// <summary>True when Windows accepted the shortcut (another app may already own it).</summary>
    public bool Registered { get; private set; }

    /// <summary>The shortcut as people read it.</summary>
    public string Label { get; }

    public GlobalHotkey(uint modifiers = ModControl | ModAlt, uint key = VkSpace, string label = "Ctrl+Alt+Space")
    {
        Label = label;
        if (!OperatingSystem.IsWindows()) { _registered.TrySetResult(false); return; }
        _thread = new Thread(() => Run(modifiers, key)) { IsBackground = true, Name = "Spino hotkey" };
        _thread.SetApartmentState(ApartmentState.STA);
        _thread.Start();
        Registered = _registered.Task.Wait(TimeSpan.FromSeconds(2)) && _registered.Task.Result;
    }

    private void Run(uint modifiers, uint key)
    {
        _threadId = GetCurrentThreadId();
        var ok = RegisterHotKey(IntPtr.Zero, Id, modifiers | ModNoRepeat, key);
        _registered.TrySetResult(ok);
        if (!ok) return;
        try
        {
            while (GetMessage(out var message, IntPtr.Zero, 0, 0) > 0)
                if (message.message == WmHotkey && message.wParam == Id) Pressed?.Invoke();
        }
        finally { UnregisterHotKey(IntPtr.Zero, Id); }
    }

    public void Dispose()
    {
        if (_threadId != 0) PostThreadMessage(_threadId, WmQuit, IntPtr.Zero, IntPtr.Zero);
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Msg { public IntPtr hwnd; public uint message; public IntPtr wParam; public IntPtr lParam; public uint time; public int x; public int y; }

    [DllImport("user32.dll", SetLastError = true)] private static extern bool RegisterHotKey(IntPtr hWnd, int id, uint modifiers, uint vk);
    [DllImport("user32.dll", SetLastError = true)] private static extern bool UnregisterHotKey(IntPtr hWnd, int id);
    [DllImport("user32.dll")] private static extern int GetMessage(out Msg message, IntPtr hWnd, uint min, uint max);
    [DllImport("user32.dll")] private static extern bool PostThreadMessage(uint threadId, uint message, IntPtr wParam, IntPtr lParam);
    [DllImport("kernel32.dll")] private static extern uint GetCurrentThreadId();
}
