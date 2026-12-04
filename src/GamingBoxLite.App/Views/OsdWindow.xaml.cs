using System.Windows;
using System.Windows.Threading;
using GamingBoxLite.App.Native;
using GamingBoxLite.Core.Services;

namespace GamingBoxLite.App.Views;

public partial class OsdWindow : Window
{
    private readonly DispatcherTimer _hideTimer;

    public OsdWindow()
    {
        InitializeComponent();
        _hideTimer = new DispatcherTimer
        {
            Interval = TimeSpan.FromMilliseconds(1800)
        };
        _hideTimer.Tick += (_, _) =>
        {
            _hideTimer.Stop();
            Hide();
        };
    }

    public void ShowMessage(string title, string value)
    {
        TitleText.Text = title;
        ValueText.Text = value;

        if (!IsVisible)
        {
            Show();
        }

        UpdateLayout();
        PositionBottomCenter();

        _hideTimer.Stop();
        _hideTimer.Start();
    }

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        Win32WindowInterop.MakeNonActivatingOverlay(this);
        Win32WindowInterop.ApplyWindows11MicaAndCorners(this, enableMica: true);
    }

    private void PositionBottomCenter()
    {
        _ = Win32WindowInterop.EnsureWindowHandle(this);
        PixelPoint cursor = Win32WindowInterop.GetCursorScreenPixelPoint();
        (PixelRect workPx, double sx, double sy) = Win32WindowInterop.GetMonitorWorkAreaAndDpiAtPoint(cursor);

        int wPx;
        int hPx;
        if (Win32WindowInterop.TryGetWindowRectPixels(this, out PixelRect rect) && rect.Width > 0 && rect.Height > 0)
        {
            wPx = rect.Width;
            hPx = rect.Height;
        }
        else
        {
            wPx = (int)Math.Round((ActualWidth > 0 ? ActualWidth : 200) * (sx > 0 ? sx : 1.0));
            hPx = (int)Math.Round((ActualHeight > 0 ? ActualHeight : 44) * (sy > 0 ? sy : 1.0));
        }

        int marginBottomPx = (int)Math.Round(42.0 * (sy > 0 ? sy : 1.0));
        int leftPx = workPx.Left + (workPx.Width - wPx) / 2;
        int topPx = Math.Max(workPx.Top, workPx.Bottom - hPx - marginBottomPx);
        Win32WindowInterop.SetWindowPositionPixels(this, leftPx, topPx);
    }
}
