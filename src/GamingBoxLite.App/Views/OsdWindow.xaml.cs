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
        PixelPoint cursor = Win32WindowInterop.GetCursorScreenPixelPoint();
        (PixelRect workPx, double sx, double sy) = Win32WindowInterop.GetMonitorWorkAreaAndDpiAtPoint(cursor);

        double workLeft = workPx.Left / sx;
        double workRight = workPx.Right / sx;
        double workBottom = workPx.Bottom / sy;

        double w = ActualWidth > 0 ? ActualWidth : 200;
        double h = ActualHeight > 0 ? ActualHeight : 44;

        Left = Math.Round(workLeft + (workRight - workLeft - w) / 2.0, 1);
        Top = Math.Round(workBottom - h - 42.0, 1);
    }
}
