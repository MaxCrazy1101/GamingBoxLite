using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using GamingBoxLite.Core.Services;
using Microsoft.Win32;

namespace GamingBoxLite.App.Native;

internal static unsafe class Win32WindowInterop
{
    public const int WM_USER = 0x0400;
    public const int WM_POWERBROADCAST = 0x0218;
    public const int PBT_APMPOWERSTATUSCHANGE = 0x000A;
    public const int PBT_APMRESUMEAUTOMATIC = 0x0012;

    private const uint MONITOR_DEFAULTTONEAREST = 0x00000002;
    private const int MDT_EFFECTIVE_DPI = 0;

    private const int DWMWA_USE_IMMERSIVE_DARK_MODE = 20;
    private const int DWMWA_WINDOW_CORNER_PREFERENCE = 33;
    private const int DWMWA_SYSTEMBACKDROP_TYPE = 38;
    private const int DWMWCP_ROUND = 2;
    private const int DWMSBT_MAINWINDOW = 2; // Mica

    private const int GWL_STYLE = -16;
    private const int WS_SYSMENU = 0x00080000;
    private const int GWL_EXSTYLE = -20;
    private const int WS_EX_TRANSPARENT = 0x00000020;
    private const int WS_EX_TOOLWINDOW = 0x00000080;
    private const int WS_EX_NOACTIVATE = 0x08000000;
    private const uint SWP_NOSIZE = 0x0001;
    private const uint SWP_NOMOVE = 0x0002;
    private const uint SWP_NOZORDER = 0x0004;
    private const uint SWP_NOACTIVATE = 0x0010;
    private const uint SWP_FRAMECHANGED = 0x0020;

    public static bool IsSystemDarkTheme()
    {
        try
        {
            using RegistryKey? key = Registry.CurrentUser.OpenSubKey(
                @"SOFTWARE\Microsoft\Windows\CurrentVersion\Themes\Personalize");
            object? val = key?.GetValue("AppsUseLightTheme");
            return val is int i && i == 0;
        }
        catch
        {
            return true;
        }
    }

    public static void ApplyWindows11MicaAndCorners(Window window, bool enableMica = true)
    {
        nint hwnd = new WindowInteropHelper(window).Handle;
        if (hwnd == 0)
        {
            return;
        }

        nint style = GetWindowLongPtr(hwnd, GWL_STYLE);
        if ((style & WS_SYSMENU) != 0)
        {
            _ = SetWindowLongPtr(hwnd, GWL_STYLE, style & ~WS_SYSMENU);
            _ = SetWindowPos(hwnd, 0, 0, 0, 0, 0,
                SWP_NOMOVE | SWP_NOSIZE | SWP_NOZORDER | SWP_NOACTIVATE | SWP_FRAMECHANGED);
        }

        int dark = IsSystemDarkTheme() ? 1 : 0;
        _ = DwmSetWindowAttribute(hwnd, DWMWA_USE_IMMERSIVE_DARK_MODE, ref dark, sizeof(int));

        int corner = DWMWCP_ROUND;
        _ = DwmSetWindowAttribute(hwnd, DWMWA_WINDOW_CORNER_PREFERENCE, ref corner, sizeof(int));

        if (enableMica)
        {
            var margins = new MARGINS { cxLeftWidth = -1, cxRightWidth = -1, cyTopHeight = -1, cyBottomHeight = -1 };
            _ = DwmExtendFrameIntoClientArea(hwnd, ref margins);

            int backdrop = DWMSBT_MAINWINDOW;
            int hr = DwmSetWindowAttribute(hwnd, DWMWA_SYSTEMBACKDROP_TYPE, ref backdrop, sizeof(int));
            if (hr != 0)
            {
                window.SetResourceReference(Window.BackgroundProperty, "ApplicationBackgroundBrush");
            }
        }
    }

    public static void MakeNonActivatingOverlay(Window window)
    {
        nint hwnd = new WindowInteropHelper(window).Handle;
        if (hwnd == 0)
        {
            return;
        }

        nint style = GetWindowLongPtr(hwnd, GWL_EXSTYLE);
        nint updated = style | (nint)(WS_EX_TOOLWINDOW | WS_EX_NOACTIVATE | WS_EX_TRANSPARENT);
        _ = SetWindowLongPtr(hwnd, GWL_EXSTYLE, updated);
    }

    public static void ForceForegroundWindow(Window window)
    {
        nint hwnd = new WindowInteropHelper(window).Handle;
        if (hwnd != 0)
        {
            _ = SetForegroundWindow(hwnd);
        }
    }

    public static (PixelRect WorkArea, double ScaleX, double ScaleY) GetMonitorWorkAreaAndDpiAtPoint(PixelPoint point)
    {
        nint hMonitor = MonitorFromPoint(new POINT(point.X, point.Y), MONITOR_DEFAULTTONEAREST);
        return ReadMonitorInfoAndDpi(hMonitor);
    }

    public static (PixelRect WorkArea, double ScaleX, double ScaleY) GetMonitorWorkAreaAndDpiForWindow(Window window)
    {
        nint hwnd = new WindowInteropHelper(window).Handle;
        if (hwnd == 0)
        {
            return GetMonitorWorkAreaAndDpiAtPoint(GetCursorScreenPixelPoint());
        }

        nint hMonitor = MonitorFromWindow(hwnd, MONITOR_DEFAULTTONEAREST);
        return ReadMonitorInfoAndDpi(hMonitor);
    }

    public static nint EnsureWindowHandle(Window window) => new WindowInteropHelper(window).EnsureHandle();

    public static bool TryGetWindowRectPixels(Window window, out PixelRect rect)
    {
        nint hwnd = new WindowInteropHelper(window).Handle;
        if (hwnd != 0 && GetWindowRect(hwnd, out RECT raw))
        {
            rect = new PixelRect(raw.Left, raw.Top, raw.Right, raw.Bottom);
            return true;
        }

        rect = default;
        return false;
    }

    public static void SetWindowPositionPixels(Window window, int leftPx, int topPx)
    {
        nint hwnd = new WindowInteropHelper(window).EnsureHandle();
        if (hwnd != 0)
        {
            _ = SetWindowPos(hwnd, 0, leftPx, topPx, 0, 0, SWP_NOSIZE | SWP_NOZORDER | SWP_NOACTIVATE);
        }
    }

    public static (PixelRect WorkArea, double ScaleX, double ScaleY) GetMonitorWorkAreaAndDpiForRect(
        int leftPx, int topPx, int widthPx, int heightPx)
    {
        int centerX = leftPx + Math.Max(1, widthPx) / 2;
        int centerY = topPx + Math.Max(1, heightPx) / 2;
        nint hMonitor = MonitorFromPoint(new POINT(centerX, centerY), MONITOR_DEFAULTTONEAREST);
        return ReadMonitorInfoAndDpi(hMonitor);
    }

    public static PixelPoint GetCursorScreenPixelPoint()
    {
        return GetCursorPos(out POINT pt) ? new PixelPoint(pt.X, pt.Y) : new PixelPoint(1920, 1080);
    }

    public static bool TryAttachParentConsole() => AttachConsole(-1);

    private static (PixelRect WorkArea, double ScaleX, double ScaleY) ReadMonitorInfoAndDpi(nint hMonitor)
    {
        var mi = new MONITORINFO { cbSize = (uint)sizeof(MONITORINFO) };
        PixelRect work = GetMonitorInfoW(hMonitor, ref mi)
            ? new PixelRect(mi.rcWork.Left, mi.rcWork.Top, mi.rcWork.Right, mi.rcWork.Bottom)
            : new PixelRect(0, 0, 1920, 1032);

        double sx = 1.0;
        double sy = 1.0;
        if (hMonitor != 0 && GetDpiForMonitor(hMonitor, MDT_EFFECTIVE_DPI, out uint dpiX, out uint dpiY) == 0)
        {
            if (dpiX > 0) sx = dpiX / 96.0;
            if (dpiY > 0) sy = dpiY / 96.0;
        }

        return (work, sx, sy);
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct POINT(int x, int y)
    {
        public int X = x;
        public int Y = y;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct RECT
    {
        public int Left;
        public int Top;
        public int Right;
        public int Bottom;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MONITORINFO
    {
        public uint cbSize;
        public RECT rcMonitor;
        public RECT rcWork;
        public uint dwFlags;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MARGINS
    {
        public int cxLeftWidth;
        public int cxRightWidth;
        public int cyTopHeight;
        public int cyBottomHeight;
    }

    [DllImport("dwmapi.dll", ExactSpelling = true)]
    private static extern int DwmSetWindowAttribute(nint hwnd, int dwAttribute, ref int pvAttribute, int cbAttribute);

    [DllImport("dwmapi.dll", ExactSpelling = true)]
    private static extern int DwmExtendFrameIntoClientArea(nint hwnd, ref MARGINS pMarInset);

    [DllImport("user32.dll", ExactSpelling = true)]
    private static extern nint MonitorFromPoint(POINT pt, uint dwFlags);

    [DllImport("user32.dll", ExactSpelling = true)]
    private static extern nint MonitorFromWindow(nint hwnd, uint dwFlags);

    [DllImport("user32.dll", ExactSpelling = true)]
    private static extern bool GetMonitorInfoW(nint hMonitor, ref MONITORINFO lpmi);

    [DllImport("user32.dll", ExactSpelling = true)]
    private static extern bool GetCursorPos(out POINT lpPoint);

    [DllImport("user32.dll", ExactSpelling = true)]
    private static extern bool SetForegroundWindow(nint hWnd);

    [DllImport("user32.dll", ExactSpelling = true)]
    private static extern bool SetWindowPos(
        nint hWnd, nint hWndInsertAfter, int X, int Y, int cx, int cy, uint uFlags);

    [DllImport("user32.dll", ExactSpelling = true)]
    private static extern bool GetWindowRect(nint hWnd, out RECT lpRect);

    [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW", ExactSpelling = true)]
    private static extern nint GetWindowLongPtr(nint hWnd, int nIndex);

    [DllImport("user32.dll", EntryPoint = "SetWindowLongPtrW", ExactSpelling = true)]
    private static extern nint SetWindowLongPtr(nint hWnd, int nIndex, nint dwNewLong);

    [DllImport("shcore.dll", ExactSpelling = true)]
    private static extern int GetDpiForMonitor(nint hMonitor, int dpiType, out uint dpiX, out uint dpiY);

    [DllImport("kernel32.dll", ExactSpelling = true)]
    private static extern bool AttachConsole(int dwProcessId);
}
