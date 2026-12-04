using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using GamingBoxLite.App.Native;
using GamingBoxLite.Core.Models;
using GamingBoxLite.Core.Services;

namespace GamingBoxLite.App.Services;

/// <summary>
/// Pure Win32 Shell_NotifyIconW + hidden message-only HwndSource tray icon and power-broadcast listener.
/// Draws crisp SDF anti-aliased icons scaled to system tray DPI with zero System.Drawing dependency.
/// </summary>
internal sealed unsafe class TrayIconService : IDisposable
{
    private const uint TrayIconId = 1;
    private const int WM_TRAYICON = Win32WindowInterop.WM_USER + 100;
    private const int WM_LBUTTONUP = 0x0202;
    private const int WM_RBUTTONUP = 0x0205;
    private const int WM_LBUTTONDBLCLK = 0x0203;
    private const int WM_DPICHANGED = 0x02E0;

    private const uint NIF_MESSAGE = 0x00000001;
    private const uint NIF_ICON = 0x00000002;
    private const uint NIF_TIP = 0x00000004;
    private const uint NIM_ADD = 0x00000000;
    private const uint NIM_MODIFY = 0x00000001;
    private const uint NIM_DELETE = 0x00000002;
    private const int SM_CXSMICON = 49;

    private static ImageSource? s_quietWindowIcon;
    private static ImageSource? s_balanceWindowIcon;
    private static ImageSource? s_turboWindowIcon;

    private readonly HwndSource _hwndSource;
    private readonly uint _taskbarCreatedMsg;
    private nint _currentIcon;
    private uint _currentDpi;
    private PerformanceMode _currentMode = PerformanceMode.Balance;
    private string _tooltip = "GamingBoxLite";
    private bool _added;
    private bool _disposed;

    public event Action<PixelPoint>? LeftClicked;
    public event Action<PixelPoint>? RightClicked;
    public event Action? PowerStatusChanged;

    public bool IsRegistered => _added;

    public TrayIconService()
    {
        var parameters = new HwndSourceParameters("GamingBoxLite.TrayMessageHost")
        {
            Width = 0,
            Height = 0,
            WindowStyle = 0
        };

        _hwndSource = new HwndSource(parameters);
        _hwndSource.AddHook(WndProc);
        _taskbarCreatedMsg = RegisterWindowMessageW("TaskbarCreated");

        uint sysDpi = GetDpiForSystem();
        _currentDpi = sysDpi > 0 ? sysDpi : 96;

        _ = AddOrUpdateIcon(PerformanceMode.Balance, _tooltip);
    }

    public bool UpdateStatus(PerformanceMode mode, string tooltip)
    {
        if (_disposed) return false;
        _currentMode = mode;
        _tooltip = tooltip.Length > 127 ? tooltip[..127] : tooltip;
        return AddOrUpdateIcon(_currentMode, _tooltip);
    }

    internal static bool SyncNotifyIcon(ref bool added, Func<uint, bool> invokeShellNotify)
    {
        bool ok = added
            ? invokeShellNotify(NIM_MODIFY) || invokeShellNotify(NIM_ADD)
            : invokeShellNotify(NIM_ADD) || invokeShellNotify(NIM_MODIFY);
        added = ok;
        return ok;
    }

    internal bool SimulateDpiChangedForSelfTest(uint newDpi)
    {
        if (_disposed) return false;
        if (newDpi > 0)
        {
            _currentDpi = newDpi;
        }

        return AddOrUpdateIcon(_currentMode, _tooltip);
    }

    internal bool SimulateTaskbarCreatedForSelfTest()
    {
        if (_disposed) return false;
        _added = false;
        return AddOrUpdateIcon(_currentMode, _tooltip);
    }

    internal static ImageSource? GetWindowIcon(PerformanceMode mode)
    {
        ImageSource? cached = mode switch
        {
            PerformanceMode.Quiet => s_quietWindowIcon,
            PerformanceMode.Turbo => s_turboWindowIcon,
            _ => s_balanceWindowIcon
        };
        if (cached is not null)
        {
            return cached;
        }

        nint hIcon = CreateModeIconWithSize(mode, 48);
        if (hIcon == 0)
        {
            return null;
        }

        try
        {
            BitmapSource bmp = Imaging.CreateBitmapSourceFromHIcon(
                hIcon,
                Int32Rect.Empty,
                BitmapSizeOptions.FromEmptyOptions());
            bmp.Freeze();

            switch (mode)
            {
                case PerformanceMode.Quiet:
                    s_quietWindowIcon = bmp;
                    break;
                case PerformanceMode.Turbo:
                    s_turboWindowIcon = bmp;
                    break;
                default:
                    s_balanceWindowIcon = bmp;
                    break;
            }

            return bmp;
        }
        finally
        {
            _ = DestroyIcon(hIcon);
        }
    }

    public PixelPoint GetTrayAnchorPoint()
    {
        var id = new NOTIFYICONIDENTIFIER
        {
            cbSize = (uint)sizeof(NOTIFYICONIDENTIFIER),
            hWnd = _hwndSource.Handle,
            uID = TrayIconId,
            guidItem = Guid.Empty
        };

        if (Shell_NotifyIconGetRect(in id, out Win32WindowInterop.RECT rect) == 0 &&
            rect.Right > rect.Left &&
            rect.Bottom > rect.Top)
        {
            return new PixelPoint((rect.Left + rect.Right) / 2, (rect.Top + rect.Bottom) / 2);
        }

        return Win32WindowInterop.GetCursorScreenPixelPoint();
    }

    private bool AddOrUpdateIcon(PerformanceMode mode, string tip)
    {
        nint newIcon = CreateModeIcon(mode, _currentDpi);
        var nid = new NOTIFYICONDATAW
        {
            cbSize = (uint)Marshal.SizeOf<NOTIFYICONDATAW>(),
            hWnd = _hwndSource.Handle,
            uID = TrayIconId,
            uFlags = NIF_MESSAGE | NIF_ICON | NIF_TIP,
            uCallbackMessage = WM_TRAYICON,
            hIcon = newIcon,
            szTip = tip
        };

        bool ok = SyncNotifyIcon(ref _added, msg => Shell_NotifyIconW(msg, ref nid));

        nint oldIcon = _currentIcon;
        _currentIcon = newIcon;
        if (oldIcon != 0)
        {
            _ = DestroyIcon(oldIcon);
        }

        return ok;
    }

    private nint WndProc(nint hwnd, int msg, nint wParam, nint lParam, ref bool handled)
    {
        if (msg == WM_TRAYICON)
        {
            int mouseMsg = (int)(lParam & 0xFFFF);
            if (mouseMsg == WM_LBUTTONUP || mouseMsg == WM_LBUTTONDBLCLK)
            {
                LeftClicked?.Invoke(GetTrayAnchorPoint());
                handled = true;
            }
            else if (mouseMsg == WM_RBUTTONUP)
            {
                RightClicked?.Invoke(Win32WindowInterop.GetCursorScreenPixelPoint());
                handled = true;
            }
        }
        else if (msg == Win32WindowInterop.WM_POWERBROADCAST)
        {
            int evt = (int)wParam;
            if (evt == Win32WindowInterop.PBT_APMPOWERSTATUSCHANGE ||
                evt == Win32WindowInterop.PBT_APMRESUMEAUTOMATIC)
            {
                PowerStatusChanged?.Invoke();
            }
        }
        else if (msg == WM_DPICHANGED)
        {
            uint newDpi = (uint)((nuint)wParam & 0xFFFF);
            if (newDpi > 0)
            {
                _currentDpi = newDpi;
            }

            _ = AddOrUpdateIcon(_currentMode, _tooltip);
        }
        else if ((uint)msg == _taskbarCreatedMsg)
        {
            _added = false;
            _ = AddOrUpdateIcon(_currentMode, _tooltip);
        }

        return 0;
    }

    private static nint CreateModeIcon(PerformanceMode mode, uint dpi)
    {
        uint effectiveDpi = dpi > 0 ? dpi : 96;
        int size = Math.Clamp(GetSystemMetricsForDpi(SM_CXSMICON, effectiveDpi), 16, 64);
        return CreateModeIconWithSize(mode, size);
    }

    private static nint CreateModeIconWithSize(PerformanceMode mode, int size)
    {
        (byte r, byte g, byte b) accent = mode switch
        {
            PerformanceMode.Quiet => (0x38, 0xBD, 0xF8),   // Sky blue
            PerformanceMode.Turbo => (0xF9, 0x73, 0x16),   // Vivid orange
            _ => (0x10, 0xB9, 0x81)                        // Emerald teal
        };

        var bmi = new BITMAPINFO
        {
            biSize = (uint)sizeof(BITMAPINFO),
            biWidth = size,
            biHeight = -size, // top-down
            biPlanes = 1,
            biBitCount = 32,
            biCompression = 0
        };

        nint screenDc = GetDC(0);
        nint pBits = 0;
        nint hColorBmp = CreateDIBSection(screenDc, in bmi, 0, out pBits, 0, 0);
        _ = ReleaseDC(0, screenDc);

        nint hMaskBmp = CreateBitmap(size, size, 1, 1, null);
        if (hColorBmp == 0 || pBits == 0 || hMaskBmp == 0)
        {
            if (hColorBmp != 0) _ = DeleteObject(hColorBmp);
            if (hMaskBmp != 0) _ = DeleteObject(hMaskBmp);
            return 0;
        }

        try
        {
            uint* pixels = (uint*)pBits;
            float inv = 1.0f / size;

            for (int y = 0; y < size; y++)
            {
                float ny = (y + 0.5f) * inv * 2.0f - 1.0f;
                for (int x = 0; x < size; x++)
                {
                    float nx = (x + 0.5f) * inv * 2.0f - 1.0f;

                    // Outer rounded square badge SDF
                    float qx = MathF.Abs(nx) - 0.56f;
                    float qy = MathF.Abs(ny) - 0.56f;
                    float outerDist = MathF.Sqrt(MathF.Max(qx, 0) * MathF.Max(qx, 0) + MathF.Max(qy, 0) * MathF.Max(qy, 0)) +
                                      MathF.Min(MathF.Max(qx, qy), 0) - 0.28f;

                    float bgAlpha = Math.Clamp(0.5f - outerDist / (2.0f * inv), 0f, 1f);
                    if (bgAlpha <= 0.001f)
                    {
                        pixels[y * size + x] = 0;
                        continue;
                    }

                    // Dark slate background with subtle accent border
                    float br = 0x1E, bg = 0x24, bb = 0x30;
                    if (outerDist > -0.11f)
                    {
                        float ring = Math.Clamp((outerDist + 0.11f) / 0.11f, 0f, 1f);
                        br = Lerp(br, accent.r, ring * 0.85f);
                        bg = Lerp(bg, accent.g, ring * 0.85f);
                        bb = Lerp(bb, accent.b, ring * 0.85f);
                    }

                    // Center glowing mode circle
                    float centerDist = MathF.Sqrt(nx * nx + ny * ny) - 0.34f;
                    float dotCoverage = Math.Clamp(0.5f - centerDist / (2.0f * inv), 0f, 1f);
                    if (dotCoverage > 0)
                    {
                        br = Lerp(br, accent.r, dotCoverage);
                        bg = Lerp(bg, accent.g, dotCoverage);
                        bb = Lerp(bb, accent.b, dotCoverage);
                    }

                    byte a = (byte)(bgAlpha * 255);
                    byte pr = (byte)(br * bgAlpha);
                    byte pg = (byte)(bg * bgAlpha);
                    byte pb = (byte)(bb * bgAlpha);
                    pixels[y * size + x] = ((uint)a << 24) | ((uint)pr << 16) | ((uint)pg << 8) | pb;
                }
            }

            var ii = new ICONINFO
            {
                fIcon = true,
                hbmMask = hMaskBmp,
                hbmColor = hColorBmp
            };
            return CreateIconIndirect(in ii);
        }
        finally
        {
            _ = DeleteObject(hColorBmp);
            _ = DeleteObject(hMaskBmp);
        }
    }

    private static float Lerp(float a, float b, float t) => a + (b - a) * t;

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;

        if (_hwndSource.Handle != 0)
        {
            var nid = new NOTIFYICONDATAW
            {
                cbSize = (uint)Marshal.SizeOf<NOTIFYICONDATAW>(),
                hWnd = _hwndSource.Handle,
                uID = TrayIconId
            };
            _ = Shell_NotifyIconW(NIM_DELETE, ref nid);
        }
        _added = false;

        if (_currentIcon != 0)
        {
            _ = DestroyIcon(_currentIcon);
            _currentIcon = 0;
        }

        _hwndSource.RemoveHook(WndProc);
        _hwndSource.Dispose();
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct NOTIFYICONDATAW
    {
        public uint cbSize;
        public nint hWnd;
        public uint uID;
        public uint uFlags;
        public uint uCallbackMessage;
        public nint hIcon;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)]
        public string szTip;
        public uint dwState;
        public uint dwStateMask;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 256)]
        public string szInfo;
        public uint uTimeoutOrVersion;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 64)]
        public string szInfoTitle;
        public uint dwInfoFlags;
        public Guid guidItem;
        public nint hBalloonIcon;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct NOTIFYICONIDENTIFIER
    {
        public uint cbSize;
        public nint hWnd;
        public uint uID;
        public Guid guidItem;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct BITMAPINFO
    {
        public uint biSize;
        public int biWidth;
        public int biHeight;
        public ushort biPlanes;
        public ushort biBitCount;
        public uint biCompression;
        public uint biSizeImage;
        public int biXPelsPerMeter;
        public int biYPelsPerMeter;
        public uint biClrUsed;
        public uint biClrImportant;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct ICONINFO
    {
        [MarshalAs(UnmanagedType.Bool)]
        public bool fIcon;
        public int xHotspot;
        public int yHotspot;
        public nint hbmMask;
        public nint hbmColor;
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern bool Shell_NotifyIconW(uint dwMessage, ref NOTIFYICONDATAW lpData);

    [DllImport("shell32.dll", ExactSpelling = true)]
    private static extern int Shell_NotifyIconGetRect(in NOTIFYICONIDENTIFIER identifier, out Win32WindowInterop.RECT iconLocation);

    [DllImport("user32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern uint RegisterWindowMessageW(string lpString);

    [DllImport("user32.dll", ExactSpelling = true)]
    private static extern uint GetDpiForSystem();

    [DllImport("user32.dll", ExactSpelling = true)]
    private static extern int GetSystemMetricsForDpi(int nIndex, uint dpi);

    [DllImport("user32.dll", ExactSpelling = true)]
    private static extern nint GetDC(nint hWnd);

    [DllImport("user32.dll", ExactSpelling = true)]
    private static extern int ReleaseDC(nint hWnd, nint hDC);

    [DllImport("gdi32.dll", ExactSpelling = true)]
    private static extern nint CreateDIBSection(nint hdc, in BITMAPINFO pbmi, uint usage, out nint ppvBits, nint hSection, uint offset);

    [DllImport("gdi32.dll", ExactSpelling = true)]
    private static extern nint CreateBitmap(int nWidth, int nHeight, uint nPlanes, uint nBitCount, void* lpBits);

    [DllImport("gdi32.dll", ExactSpelling = true)]
    private static extern bool DeleteObject(nint ho);

    [DllImport("user32.dll", ExactSpelling = true)]
    private static extern nint CreateIconIndirect(in ICONINFO piconinfo);

    [DllImport("user32.dll", ExactSpelling = true)]
    private static extern bool DestroyIcon(nint hIcon);
}
