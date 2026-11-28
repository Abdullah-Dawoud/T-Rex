using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Styling;

namespace Trex.Desktop.Ui;

/// <summary>
/// Makes the native Windows title bar follow the T-Rex theme. The bar stays the real system caption, so minimize,
/// maximize/restore, close, dragging, snapping and double-click-to-maximize keep native behavior. Dark mode uses the
/// DWM immersive-dark flag (Windows 10 1809+); Windows 11 also gets the caption and text colors of the app palette.
/// Other platforms and failures leave the default bar untouched.
/// </summary>
public static class WindowTitleBarTheme
{
    private const int UseImmersiveDarkModeOld = 19; // Windows 10 before 20H1
    private const int UseImmersiveDarkMode = 20;
    private const int CaptionColor = 35;            // Windows 11 22000+
    private const int TextColor = 36;
    private const uint ColorDefault = 0xFFFFFFFF;

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attribute, ref int value, int size);

    private const uint WmNcActivate = 0x0086;

    [DllImport("user32.dll")]
    private static extern IntPtr SendMessage(IntPtr hwnd, uint message, IntPtr wParam, IntPtr lParam);

    public static void Attach(Window window)
    {
        if (!OperatingSystem.IsWindows()) return;
        window.Opened += (_, _) => Apply(window);
        window.ActualThemeVariantChanged += (_, _) => Apply(window);
    }

    public static void Apply(Window window)
    {
        if (!OperatingSystem.IsWindows()) return;
        try
        {
            if (window.TryGetPlatformHandle()?.Handle is not { } handle || handle == IntPtr.Zero) return;
            var dark = window.ActualThemeVariant == ThemeVariant.Dark;
            var flag = dark ? 1 : 0;
            if (DwmSetWindowAttribute(handle, UseImmersiveDarkMode, ref flag, sizeof(int)) != 0)
                DwmSetWindowAttribute(handle, UseImmersiveDarkModeOld, ref flag, sizeof(int));
            // Same color as the page below, so there is no seam. Failure on Windows 10 is expected and harmless.
            var caption = dark && window.TryFindResource("AppBg", window.ActualThemeVariant, out var bg) && bg is Color color ? Bgr(color) : ColorDefault;
            var text = dark ? Bgr(Color.Parse("#E8EAED")) : ColorDefault;
            var captionValue = unchecked((int)caption); var textValue = unchecked((int)text);
            DwmSetWindowAttribute(handle, CaptionColor, ref captionValue, sizeof(int));
            DwmSetWindowAttribute(handle, TextColor, ref textValue, sizeof(int));
            // Windows repaints the caption only on an activation change; without this the old color stays until the next minimize/restore.
            var active = window.IsActive;
            SendMessage(handle, WmNcActivate, active ? IntPtr.Zero : (IntPtr)1, IntPtr.Zero);
            SendMessage(handle, WmNcActivate, active ? (IntPtr)1 : IntPtr.Zero, IntPtr.Zero);
        }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException or InvalidOperationException) { }
    }

    private static uint Bgr(Color color) => (uint)(color.B << 16 | color.G << 8 | color.R);
}
