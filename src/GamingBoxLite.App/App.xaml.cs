using System.ComponentModel;
using System.Diagnostics;
using System.Diagnostics.CodeAnalysis;
using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using GamingBoxLite.App.Native;
using GamingBoxLite.App.Services;
using GamingBoxLite.App.ViewModels;
using GamingBoxLite.App.Views;
using GamingBoxLite.Core.Hardware;
using GamingBoxLite.Core.Models;
using GamingBoxLite.Core.Services;

namespace GamingBoxLite.App;

[SuppressMessage("Design", "CA1001:Types that own disposable fields should be disposable", Justification = "WPF Application disposes owned resources in OnExit.")]
public partial class App : Application
{
    private const string SingleInstanceMutexName = @"Local\GamingBoxLite_SingleInstance_Mutex";
    private const string ShowWindowEventName = @"Local\GamingBoxLite_ShowWindow_Event";
    private static readonly JsonSerializerOptions IndentedJsonOptions = new() { WriteIndented = true };

    private Mutex? _singleInstanceMutex;
    private bool _ownsSingleInstanceMutex;
    private EventWaitHandle? _showEvent;
    private CancellationTokenSource? _showListenerCts;
    private IHardwareController? _controller;
    private TrayIconService? _trayIcon;
    private MainViewModel? _viewModel;
    private MainWindow? _mainWindow;
    private OsdWindow? _osdWindow;
    private ContextMenu? _trayMenu;

    protected override async void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        string[] args = e.Args ?? [];

        if (HasArg(args, "--probe"))
        {
            int code = await RunProbeCliAsync(args).ConfigureAwait(true);
            Shutdown(code);
            return;
        }

        if (HasArg(args, "--self-test-ui"))
        {
            int code = await RunSelfTestUiAsync().ConfigureAwait(true);
            Shutdown(code);
            return;
        }

        bool isDemo = HasArg(args, "--demo");
        bool noElevate = HasArg(args, "--no-elevate");
        bool startInTray = HasArg(args, "--tray");

        if (!isDemo && !noElevate && !MifsHardwareController.IsProcessElevated())
        {
            if (TryRelaunchElevated(args))
            {
                Shutdown(0);
                return;
            }
        }

        _singleInstanceMutex = new Mutex(true, SingleInstanceMutexName, out bool createdNew);
        _ownsSingleInstanceMutex = createdNew;
        if (!createdNew)
        {
            try
            {
                using var existingEvent = EventWaitHandle.OpenExisting(ShowWindowEventName);
                existingEvent.Set();
            }
            catch
            {
            }

            Shutdown(0);
            return;
        }

        _showEvent = new EventWaitHandle(false, EventResetMode.AutoReset, ShowWindowEventName);
        _showListenerCts = new CancellationTokenSource();
        StartShowEventListener(_showListenerCts.Token);

        _controller = isDemo ? new MockHardwareController() : new MifsHardwareController();
        var settingsService = new SettingsService();
        _viewModel = new MainViewModel(_controller, settingsService, canManageAutoStart: !isDemo);

        _osdWindow = new OsdWindow();
        _mainWindow = new MainWindow(_viewModel);
        MainWindow = _mainWindow;

        _viewModel.OsdRequested += (title, value) => _osdWindow.ShowMessage(title, value);
        _viewModel.TrayStatusChanged += (mode, tip) => _trayIcon?.UpdateStatus(mode, tip);

        _trayIcon = new TrayIconService();
        _trayMenu = BuildTrayContextMenu();

        _trayIcon.LeftClicked += anchor =>
        {
            Dispatcher.BeginInvoke(() => _mainWindow.ToggleFromTray(anchor));
        };

        _trayIcon.RightClicked += _ =>
        {
            Dispatcher.BeginInvoke(() => OpenTrayContextMenu());
        };

        _trayIcon.PowerStatusChanged += () =>
        {
            Dispatcher.BeginInvoke(async () => await _viewModel.HandlePowerBroadcastAsync().ConfigureAwait(true));
        };

        await _viewModel.InitializeAsync().ConfigureAwait(true);
        _trayIcon.UpdateStatus(_viewModel.PerformanceMode, $"GamingBoxLite · {_viewModel.GraphicModeLabel}");

        if (!startInTray)
        {
            PixelPoint anchor = _trayIcon.GetTrayAnchorPoint();
            _mainWindow.ShowAtStartup(anchor);
        }
    }

    private ContextMenu BuildTrayContextMenu()
    {
        var menu = new ContextMenu();

        var openItem = new MenuItem { Header = "打开控制面板" };
        openItem.Click += (_, _) =>
        {
            if (_mainWindow is not null && _trayIcon is not null)
            {
                _mainWindow.ShowFromActivation(_trayIcon.GetTrayAnchorPoint());
            }
        };

        var pinItem = new MenuItem { Header = "固定为独立窗口", IsCheckable = true };
        pinItem.Click += (_, _) =>
        {
            if (_viewModel is not null)
            {
                _viewModel.IsPinned = !_viewModel.IsPinned;
                if (_mainWindow is not null && _trayIcon is not null)
                {
                    _mainWindow.ShowFromActivation(_trayIcon.GetTrayAnchorPoint());
                }
            }
        };

        var quietItem = new MenuItem { Header = "安静模式", IsCheckable = true };
        quietItem.Click += async (_, _) => { if (_viewModel is not null) await _viewModel.SetPerformanceModeAsync(PerformanceMode.Quiet, true); };

        var balanceItem = new MenuItem { Header = "均衡模式", IsCheckable = true };
        balanceItem.Click += async (_, _) => { if (_viewModel is not null) await _viewModel.SetPerformanceModeAsync(PerformanceMode.Balance, true); };

        var turboItem = new MenuItem { Header = "极速模式", IsCheckable = true };
        turboItem.Click += async (_, _) => { if (_viewModel is not null) await _viewModel.SetPerformanceModeAsync(PerformanceMode.Turbo, true); };

        var exitItem = new MenuItem { Header = "退出 GamingBoxLite" };
        exitItem.Click += (_, _) => ExitApplication();

        menu.Opened += (_, _) =>
        {
            if (_viewModel is null) return;
            pinItem.IsChecked = _viewModel.IsPinned;
            quietItem.IsChecked = _viewModel.IsQuietMode;
            balanceItem.IsChecked = _viewModel.IsBalanceMode;
            turboItem.IsChecked = _viewModel.IsTurboMode;
            turboItem.IsEnabled = _viewModel.CanUseTurbo;
        };

        menu.Items.Add(openItem);
        menu.Items.Add(pinItem);
        menu.Items.Add(new Separator());
        menu.Items.Add(quietItem);
        menu.Items.Add(balanceItem);
        menu.Items.Add(turboItem);
        menu.Items.Add(new Separator());
        menu.Items.Add(exitItem);
        return menu;
    }

    private void OpenTrayContextMenu()
    {
        if (_trayMenu is null || _mainWindow is null) return;
        Win32WindowInterop.ForceForegroundWindow(_mainWindow);
        _trayMenu.IsOpen = true;
    }

    private void StartShowEventListener(CancellationToken token)
    {
        Task.Run(() =>
        {
            WaitHandle[] handles = [_showEvent!, token.WaitHandle];
            while (!token.IsCancellationRequested)
            {
                int idx = WaitHandle.WaitAny(handles);
                if (idx != 0) break;

                Dispatcher.BeginInvoke(() =>
                {
                    if (_mainWindow is not null && _trayIcon is not null)
                    {
                        _mainWindow.ShowFromActivation(_trayIcon.GetTrayAnchorPoint());
                    }
                });
            }
        }, token);
    }

    private void ExitApplication()
    {
        CleanupResources(closeWindows: true);
        Shutdown(0);
    }

    protected override void OnExit(ExitEventArgs e)
    {
        CleanupResources(closeWindows: false);
        base.OnExit(e);
    }

    private void CleanupResources(bool closeWindows)
    {
        if (_showListenerCts is not null)
        {
            _showListenerCts.Cancel();
            _showListenerCts.Dispose();
            _showListenerCts = null;
        }

        _trayIcon?.Dispose();
        _trayIcon = null;

        if (closeWindows)
        {
            _osdWindow?.Close();
            _mainWindow?.ForceClose();
        }

        _controller?.Dispose();
        _controller = null;

        _showEvent?.Dispose();
        _showEvent = null;

        if (_singleInstanceMutex is not null)
        {
            if (_ownsSingleInstanceMutex)
            {
                _singleInstanceMutex.ReleaseMutex();
                _ownsSingleInstanceMutex = false;
            }

            _singleInstanceMutex.Dispose();
            _singleInstanceMutex = null;
        }
    }

    private static bool TryRelaunchElevated(string[] args)
    {
        string? exe = Environment.ProcessPath;
        if (string.IsNullOrEmpty(exe))
        {
            return false;
        }

        try
        {
            var psi = new ProcessStartInfo(exe)
            {
                UseShellExecute = true,
                Verb = "runas"
            };
            foreach (string arg in args)
            {
                psi.ArgumentList.Add(arg);
            }

            Process.Start(psi);
            return true;
        }
        catch (Win32Exception)
        {
            return false;
        }
    }

    private static async Task<int> RunProbeCliAsync(string[] args)
    {
        _ = Win32WindowInterop.TryAttachParentConsole();

        string? outFile = null;
        for (int i = 0; i < args.Length; i++)
        {
            if (args[i].Equals("--probe", StringComparison.OrdinalIgnoreCase) && i + 1 < args.Length && !args[i + 1].StartsWith('-'))
            {
                outFile = args[i + 1];
                break;
            }
        }

        using var controller = new MifsHardwareController();
        ProbeReport report = await controller.RunReadOnlyProbeAsync().ConfigureAwait(true);
        string json = JsonSerializer.Serialize(report, IndentedJsonOptions);

        Console.WriteLine(json);
        if (!string.IsNullOrWhiteSpace(outFile))
        {
            string? dir = Path.GetDirectoryName(outFile);
            if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
            File.WriteAllText(outFile, json);
        }

        if (!report.IsElevated)
        {
            return 2;
        }

        return report.Entries.All(x => x.Success) ? 0 : 1;
    }

    private static async Task<int> RunSelfTestUiAsync()
    {
        _ = Win32WindowInterop.TryAttachParentConsole();
        string tempSettings = Path.Combine(Path.GetTempPath(), $"GamingBoxLite_SelfTest_{Environment.ProcessId}.json");

        try
        {
            using var mock = new MockHardwareController();
            var settingsService = new SettingsService(tempSettings);
            var vm = new MainViewModel(mock, settingsService, canManageAutoStart: false);

            var osd = new OsdWindow();
            var win = new MainWindow(vm);
            await vm.InitializeAsync().ConfigureAwait(true);

            // 1. Test Flyout mode
            win.ShowAtStartup(new PixelPoint(1850, 1050));
            await Task.Delay(120).ConfigureAwait(true);
            win.UpdateLayout();
            if (!win.IsVisible || win.ActualWidth <= 0 || win.ActualHeight <= 0 || win.ShowInTaskbar || !win.Topmost)
            {
                Console.Error.WriteLine("[SELF-TEST FAIL] Flyout initial state mismatch.");
                return 1;
            }

            int flyoutButtons = CountVisibleButtons(win);
            if (flyoutButtons != 6)
            {
                Console.Error.WriteLine($"[SELF-TEST FAIL] Expected 6 visible buttons in Flyout mode, found {flyoutButtons}.");
                return 1;
            }

            if (win.FindName("TurboModeButton") is not Button turboBtn || turboBtn.ActualWidth < 95)
            {
                Console.Error.WriteLine($"[SELF-TEST FAIL] TurboModeButton did not stretch across column (ActualWidth={(win.FindName("TurboModeButton") as FrameworkElement)?.ActualWidth}).");
                return 1;
            }

            if (win.FindName("DiscreteMuxButton") is not Button discreteBtn || discreteBtn.ActualWidth < 145)
            {
                Console.Error.WriteLine($"[SELF-TEST FAIL] DiscreteMuxButton did not stretch across column (ActualWidth={(win.FindName("DiscreteMuxButton") as FrameworkElement)?.ActualWidth}).");
                return 1;
            }

            // 2. Test DPI recalculation across 100%, 125%, 150%, 200%, 100%
            foreach (double scale in new[] { 1.0, 1.25, 1.5, 2.0, 1.0 })
            {
                var work = new PixelRect(0, 0, (int)(1920 * scale), (int)(1032 * scale));
                var anchor = new PixelPoint((int)(1850 * scale), (int)(1050 * scale));
                DipPoint pos = FlyoutPositionCalculator.CalculateFlyoutPosition(
                    work, anchor, scale, scale, win.ActualWidth, win.ActualHeight);
                win.Left = pos.Left;
                win.Top = pos.Top;
                win.UpdateLayout();
                if (double.IsNaN(win.Left) || double.IsNaN(win.Top) || win.ActualWidth < 300 || win.ActualHeight < 200)
                {
                    Console.Error.WriteLine($"[SELF-TEST FAIL] Invalid layout at scale {scale}.");
                    return 1;
                }
            }

            // 3. Test Pinned standalone mode & Deactivated non-hiding
            vm.IsPinned = true;
            await Task.Delay(80).ConfigureAwait(true);
            win.UpdateLayout();
            win.SimulateDeactivatedForSelfTest();
            if (!win.IsVisible || !win.ShowInTaskbar)
            {
                Console.Error.WriteLine("[SELF-TEST FAIL] Pinned standalone window hid on deactivate or missing taskbar.");
                return 1;
            }

            int pinnedButtons = CountVisibleButtons(win);
            if (pinnedButtons != 7)
            {
                Console.Error.WriteLine($"[SELF-TEST FAIL] Expected 7 visible buttons in Pinned mode, found {pinnedButtons}.");
                return 1;
            }

            // 4. Test returning to Flyout mode + OSD
            vm.IsPinned = false;
            await vm.SetPerformanceModeAsync(PerformanceMode.Turbo, showOsd: false).ConfigureAwait(true);
            osd.ShowMessage("性能模式", "极速模式 (SelfTest)");
            await Task.Delay(100).ConfigureAwait(true);

            osd.Close();
            win.ForceClose();
            Console.WriteLine("[SELF-TEST PASS] Combined-mode Flyout/Pinned & Per-Monitor DPI layout verified.");
            return 0;
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine($"[SELF-TEST EXCEPTION] {ex}");
            return 1;
        }
        finally
        {
            try { File.Delete(tempSettings); } catch { }
        }
    }

    private static int CountVisibleButtons(DependencyObject root)
    {
        int count = 0;
        int children = VisualTreeHelper.GetChildrenCount(root);
        for (int i = 0; i < children; i++)
        {
            DependencyObject child = VisualTreeHelper.GetChild(root, i);
            if (child is Button { IsVisible: true })
            {
                count++;
            }

            count += CountVisibleButtons(child);
        }

        return count;
    }

    private static bool HasArg(string[] args, string flag) =>
        args.Any(a => a.Equals(flag, StringComparison.OrdinalIgnoreCase));
}
