using System.ComponentModel;
using System.Windows;
using System.Windows.Input;
using System.Windows.Threading;
using GamingBoxLite.App.Native;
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

        Deactivated += MainWindow_Deactivated;
        IsVisibleChanged += MainWindow_IsVisibleChanged;
        LocationChanged += MainWindow_LocationChanged;

        ApplyWindowModeAppearance(_viewModel.IsPinned);
    }

    public void ShowAtStartup(PixelPoint trayAnchorPx)
    {
        _lastAnchorPoint = trayAnchorPx;
        ApplyWindowModeAppearance(_viewModel.IsPinned);
        PositionWindowForCurrentMode(trayAnchorPx);
        Show();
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
        if (IsVisible)
        {
            PositionWindowForCurrentMode(_lastAnchorPoint);
            Activate();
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
        UpdateLayout();
        double widthDip = ActualWidth > 0 ? ActualWidth : Width;
        double heightDip = ActualHeight > 0 ? ActualHeight : 560;

        if (_viewModel.IsPinned &&
            _viewModel.Settings.PinnedLeft is double savedLeft &&
            _viewModel.Settings.PinnedTop is double savedTop)
        {
            (PixelRect work, double sx, double sy) = Win32WindowInterop.GetMonitorWorkAreaAndDpiForWindow(this);
            DipPoint clamped = FlyoutPositionCalculator.ClampStandalonePosition(
                work, savedLeft, savedTop, sx, sy, widthDip, heightDip);
            Left = clamped.Left;
            Top = clamped.Top;
            return;
        }

        (PixelRect monitorWork, double scaleX, double scaleY) =
            Win32WindowInterop.GetMonitorWorkAreaAndDpiAtPoint(anchorPx);

        DipPoint pos = FlyoutPositionCalculator.CalculateFlyoutPosition(
            monitorWork, anchorPx, scaleX, scaleY, widthDip, heightDip, marginDip: 12.0);
        Left = pos.Left;
        Top = pos.Top;
    }

    private void MainWindow_Deactivated(object? sender, EventArgs e)
    {
        if (_viewModel.IsPinned)
        {
            return;
        }

        _lastDeactivatedTicks = Environment.TickCount64;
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
        if (_viewModel.IsPinned && IsVisible && IsLoaded)
        {
            _viewModel.SavePinnedPosition(Left, Top);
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
}
