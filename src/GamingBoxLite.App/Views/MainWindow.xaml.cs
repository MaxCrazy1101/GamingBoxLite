using System.ComponentModel;
using System.Windows;
using System.Windows.Input;
using System.Windows.Threading;
using GamingBoxLite.App.Native;
using GamingBoxLite.App.Services;
using GamingBoxLite.App.ViewModels;
using GamingBoxLite.Core.Models;
using GamingBoxLite.Core.Services;

namespace GamingBoxLite.App.Views;

public partial class MainWindow : Window
{
    private readonly MainViewModel _viewModel;
    private readonly DispatcherTimer _telemetryTimer;
    private PixelPoint _lastAnchorPoint = new(1850, 1040);
    private long _lastDeactivatedTicks;
    private bool _allowRealClose;
    private bool _suppressLocationSave;

    public MainWindow(MainViewModel viewModel)
    {
        _viewModel = viewModel;
        DataContext = _viewModel;
        InitializeComponent();

        _telemetryTimer = new DispatcherTimer
        {
            Interval = TimeSpan.FromSeconds(2)
        };
        _telemetryTimer.Tick += async (_, _) =>
        {
            if (IsVisible)
            {
                await _viewModel.RefreshTelemetryOnlyAsync().ConfigureAwait(true);
            }
        };

        _viewModel.PinnedModeChanged += OnPinnedModeChanged;
        _viewModel.PropertyChanged += OnViewModelPropertyChanged;

        Deactivated += MainWindow_Deactivated;
        IsVisibleChanged += MainWindow_IsVisibleChanged;
        LocationChanged += MainWindow_LocationChanged;

        ApplyWindowModeAppearance(_viewModel.IsPinned);
        Icon = TrayIconService.GetWindowIcon(_viewModel.PerformanceMode);
    }

    public void ShowAtStartup(PixelPoint trayAnchorPx)
    {
        _lastAnchorPoint = trayAnchorPx;
        ApplyWindowModeAppearance(_viewModel.IsPinned);
        PositionWindowForCurrentMode(trayAnchorPx);
        Show();
        PositionWindowForCurrentMode(trayAnchorPx);
        Activate();
        Win32WindowInterop.ForceForegroundWindow(this);
        _ = _viewModel.RefreshAllAsync();
    }

    public void ToggleFromTray(PixelPoint trayAnchorPx)
    {
        _lastAnchorPoint = trayAnchorPx;

        if (!_viewModel.IsPinned)
        {
            // Prevent immediate re-open when clicking tray icon caused Deactivated just milliseconds earlier.
            if (IsVisible || Environment.TickCount64 - _lastDeactivatedTicks < 250)
            {
                Hide();
                return;
            }
        }
        else if (IsVisible && IsActive)
        {
            Hide();
            return;
        }

        ShowFromActivation(trayAnchorPx);
    }

    public void ToggleFromHotkey(PixelPoint trayAnchorPx)
    {
        _lastAnchorPoint = trayAnchorPx;
        if (IsVisible)
        {
            Hide();
            return;
        }

        ShowFromActivation(trayAnchorPx);
    }

    public void ShowFromActivation(PixelPoint trayAnchorPx)
    {
        _lastAnchorPoint = trayAnchorPx;
        ApplyWindowModeAppearance(_viewModel.IsPinned);
        PositionWindowForCurrentMode(trayAnchorPx);

        if (WindowState == WindowState.Minimized)
        {
            WindowState = WindowState.Normal;
        }

        Show();
        PositionWindowForCurrentMode(trayAnchorPx);
        Activate();
        Win32WindowInterop.ForceForegroundWindow(this);
        _ = _viewModel.RefreshAllAsync();
    }

    public void ForceClose()
    {
        _allowRealClose = true;
        _telemetryTimer.Stop();
        Close();
    }

    public void SimulateDeactivatedForSelfTest()
    {
        MainWindow_Deactivated(this, EventArgs.Empty);
    }

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        Win32WindowInterop.ApplyWindows11MicaAndCorners(this, enableMica: true);
    }

    protected override void OnDpiChanged(DpiScale oldDpi, DpiScale newDpi)
    {
        base.OnDpiChanged(oldDpi, newDpi);
        UpdateLayout();
        if (!_viewModel.IsPinned && IsVisible)
        {
            PositionWindowForCurrentMode(_lastAnchorPoint);
        }
    }

    protected override void OnClosing(CancelEventArgs e)
    {
        if (!_allowRealClose)
        {
            e.Cancel = true;
            Hide();
            return;
        }

        base.OnClosing(e);
    }

    private void OnPinnedModeChanged(bool isPinned)
    {
        ApplyWindowModeAppearance(isPinned);
        if (!IsVisible)
        {
            return;
        }

        if (isPinned &&
            _viewModel.Settings.PinnedLeftPx is null &&
            Win32WindowInterop.TryGetWindowRectPixels(this, out PixelRect rect))
        {
            _viewModel.SavePinnedPosition(rect.Left, rect.Top);
        }

        Activate();
    }

    private void OnViewModelPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(MainViewModel.PerformanceMode))
        {
            Icon = TrayIconService.GetWindowIcon(_viewModel.PerformanceMode);
        }

        if ((e.PropertyName == nameof(MainViewModel.IsSettingsOpen) ||
             e.PropertyName == nameof(MainViewModel.IsMuxConfirmVisible)) &&
            IsVisible)
        {
            KeepVisibleWindowInWorkArea();
        }
    }

    private void ApplyWindowModeAppearance(bool isPinned)
    {
        if (isPinned)
        {
            ShowInTaskbar = true;
            Topmost = _viewModel.KeepPinnedTopmost;
        }
        else
        {
            ShowInTaskbar = false;
            Topmost = true;
        }
    }

    private void PositionWindowForCurrentMode(PixelPoint anchorPx)
    {
        _ = Win32WindowInterop.EnsureWindowHandle(this);

        bool useSavedPinned = _viewModel.IsPinned &&
                              _viewModel.Settings.PinnedLeftPx is int &&
                              _viewModel.Settings.PinnedTopPx is int;

        (PixelRect work, double sx, double sy) = useSavedPinned &&
            _viewModel.Settings.PinnedLeftPx is int savedX &&
            _viewModel.Settings.PinnedTopPx is int savedY
            ? Win32WindowInterop.GetMonitorWorkAreaAndDpiForRect(savedX, savedY, 432, 410)
            : Win32WindowInterop.GetMonitorWorkAreaAndDpiAtPoint(anchorPx);

        double scaleX = sx > 0 ? sx : 1.0;
        double scaleY = sy > 0 ? sy : 1.0;
        double maxWorkHeightDip = (work.Height / scaleY) - 24.0;
        MaxHeight = Math.Max(260.0, maxWorkHeightDip);

        UpdateLayout();
        (int widthPx, int heightPx) = MeasurePixelSize(scaleX, scaleY);

        PixelPoint targetPx;
        if (useSavedPinned &&
            _viewModel.Settings.PinnedLeftPx is int pinnedX &&
            _viewModel.Settings.PinnedTopPx is int pinnedY)
        {
            int marginPx = (int)Math.Round(8.0 * scaleX);
            targetPx = FlyoutPositionCalculator.ClampStandalonePixelPosition(
                work, pinnedX, pinnedY, widthPx, heightPx, marginPx);
        }
        else
        {
            int marginPx = (int)Math.Round(12.0 * scaleX);
            targetPx = FlyoutPositionCalculator.CalculateFlyoutPixelPosition(
                work, anchorPx, widthPx, heightPx, marginPx);
        }

        SetPositionWithoutSaving(targetPx.X, targetPx.Y);
    }

    private void KeepVisibleWindowInWorkArea()
    {
        (PixelRect work, _, double sy) = Win32WindowInterop.GetMonitorWorkAreaAndDpiForWindow(this);
        double scaleY = sy > 0 ? sy : 1.0;
        MaxHeight = Math.Max(260.0, (work.Height / scaleY) - 24.0);

        _ = Dispatcher.BeginInvoke(DispatcherPriority.Loaded, () =>
        {
            if (!IsVisible || !Win32WindowInterop.TryGetWindowRectPixels(this, out PixelRect rect) || rect.Width <= 0)
            {
                return;
            }

            (PixelRect curWork, double curSx, _) = Win32WindowInterop.GetMonitorWorkAreaAndDpiForWindow(this);
            if (rect.Left >= curWork.Left &&
                rect.Right <= curWork.Right &&
                rect.Top >= curWork.Top &&
                rect.Bottom <= curWork.Bottom)
            {
                return;
            }

            int marginPx = (int)Math.Round(8.0 * (curSx > 0 ? curSx : 1.0));
            PixelPoint clamped = FlyoutPositionCalculator.ClampStandalonePixelPosition(
                curWork, rect.Left, rect.Top, rect.Width, rect.Height, marginPx);
            if (clamped.X != rect.Left || clamped.Y != rect.Top)
            {
                SetPositionWithoutSaving(clamped.X, clamped.Y);
            }
        });
    }

    private (int WidthPx, int HeightPx) MeasurePixelSize(double scaleX, double scaleY)
    {
        if (IsVisible && Win32WindowInterop.TryGetWindowRectPixels(this, out PixelRect rect) && rect.Width > 0 && rect.Height > 0)
        {
            return (rect.Width, rect.Height);
        }

        double wDip = ActualWidth > 0 ? ActualWidth : (DesiredSize.Width > 0 ? DesiredSize.Width : Width);
        double hDip = ActualHeight > 0 ? ActualHeight : (DesiredSize.Height > 0 ? DesiredSize.Height : 410.0);
        return ((int)Math.Round(wDip * scaleX), (int)Math.Round(hDip * scaleY));
    }

    private void SetPositionWithoutSaving(int leftPx, int topPx)
    {
        _suppressLocationSave = true;
        try
        {
            Win32WindowInterop.SetWindowPositionPixels(this, leftPx, topPx);
        }
        finally
        {
            _suppressLocationSave = false;
        }
    }

    private void MainWindow_Deactivated(object? sender, EventArgs e)
    {
        if (_viewModel.IsPinned)
        {
            return;
        }

        _lastDeactivatedTicks = Environment.TickCount64;
        _viewModel.CancelGraphicModeSwitch();
        _viewModel.IsSettingsOpen = false;
        Hide();
    }

    private void MainWindow_IsVisibleChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (IsVisible)
        {
            _telemetryTimer.Start();
        }
        else
        {
            _telemetryTimer.Stop();
        }
    }

    private void MainWindow_LocationChanged(object? sender, EventArgs e)
    {
        if (!_suppressLocationSave &&
            _viewModel.IsPinned &&
            IsVisible &&
            IsLoaded &&
            Win32WindowInterop.TryGetWindowRectPixels(this, out PixelRect rect))
        {
            _viewModel.SavePinnedPosition(rect.Left, rect.Top);
        }
    }

    private void Header_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (_viewModel.IsPinned && e.ButtonState == MouseButtonState.Pressed)
        {
            try
            {
                DragMove();
            }
            catch
            {
            }
        }
    }

    private async void RefreshButton_Click(object sender, RoutedEventArgs e) =>
        await _viewModel.RefreshAllAsync().ConfigureAwait(true);

    private void HideButton_Click(object sender, RoutedEventArgs e) => Hide();

    private void OpenDeviceManager_Click(object sender, RoutedEventArgs e) => _viewModel.OpenDeviceManager();

    private void RebootNow_Click(object sender, RoutedEventArgs e) => _viewModel.RebootNow();

    private async void QuietMode_Click(object sender, RoutedEventArgs e) =>
        await _viewModel.SetPerformanceModeAsync(PerformanceMode.Quiet).ConfigureAwait(true);

    private async void BalanceMode_Click(object sender, RoutedEventArgs e) =>
        await _viewModel.SetPerformanceModeAsync(PerformanceMode.Balance).ConfigureAwait(true);

    private async void TurboMode_Click(object sender, RoutedEventArgs e) =>
        await _viewModel.SetPerformanceModeAsync(PerformanceMode.Turbo).ConfigureAwait(true);

    private void HybridMux_Click(object sender, RoutedEventArgs e) =>
        _viewModel.RequestGraphicModeSwitch(GraphicMode.Hybrid);

    private void DiscreteMux_Click(object sender, RoutedEventArgs e) =>
        _viewModel.RequestGraphicModeSwitch(GraphicMode.DiscreteOnly);

    private void CancelMux_Click(object sender, RoutedEventArgs e) => _viewModel.CancelGraphicModeSwitch();

    private async void SaveMuxOnly_Click(object sender, RoutedEventArgs e) =>
        await _viewModel.ConfirmGraphicModeSwitchAsync(rebootNow: false).ConfigureAwait(true);

    private async void SaveMuxAndReboot_Click(object sender, RoutedEventArgs e) =>
        await _viewModel.ConfirmGraphicModeSwitchAsync(rebootNow: true).ConfigureAwait(true);

    private async void ToggleDownKey_Click(object sender, RoutedEventArgs e) =>
        await _viewModel.ToggleDownKeyModeAsync().ConfigureAwait(true);

    private async void RefreshRateOption_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { DataContext: MainViewModel.RefreshRateOption option })
        {
            await _viewModel.SetRefreshRateAsync(option.Hz).ConfigureAwait(true);
        }
    }

    private void OpenSettings_Click(object sender, MouseButtonEventArgs e) =>
        _viewModel.IsSettingsOpen = true;

    private void DismissStatus_Click(object sender, RoutedEventArgs e) =>
        _viewModel.DismissStatus();

    private void CancelMuxScrim_Click(object sender, MouseButtonEventArgs e) =>
        _viewModel.CancelGraphicModeSwitch();
}
