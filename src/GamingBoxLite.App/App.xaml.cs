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

        if (HasArg(args, "--listen-events"))
        {
            int code = await RunListenEventsCliAsync(args).ConfigureAwait(true);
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
        _viewModel.TrayStatusChanged += (mode, tip) => _ = _trayIcon?.UpdateStatus(mode, tip);
        _viewModel.ToggleMainWindowRequested += () => Dispatcher.BeginInvoke(() =>
        {
            if (_mainWindow is not null && _trayIcon is not null)
            {
                _mainWindow.ToggleFromHotkey(_trayIcon.GetTrayAnchorPoint());
            }
        });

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

        await _viewModel.InitializeAsync(applyStartupPowerPolicy: startInTray).ConfigureAwait(true);
        _ = _trayIcon.UpdateStatus(_viewModel.PerformanceMode, _viewModel.TrayTooltipText);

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

        var refreshSeparator = new Separator { Visibility = Visibility.Collapsed };
        var refreshItems = new List<MenuItem>();
        var exitSeparator = new Separator();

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

            foreach (MenuItem oldItem in refreshItems)
            {
                menu.Items.Remove(oldItem);
            }
            refreshItems.Clear();

            if (_viewModel.IsRefreshRateSupported)
            {
                refreshSeparator.Visibility = Visibility.Visible;
                int insertIndex = menu.Items.IndexOf(exitSeparator);
                foreach (int hz in _viewModel.SupportedRefreshRates)
                {
                    int capturedHz = hz;
                    var hzItem = new MenuItem
                    {
                        Header = $"刷新率 {capturedHz} Hz",
                        IsCheckable = true,
                        IsChecked = capturedHz == _viewModel.CurrentRefreshRateHz
                    };
                    hzItem.Click += async (_, _) =>
                    {
                        if (_viewModel is not null)
                        {
                            await _viewModel.SetRefreshRateAsync(capturedHz, showOsd: true).ConfigureAwait(true);
                        }
                    };
                    menu.Items.Insert(insertIndex++, hzItem);
                    refreshItems.Add(hzItem);
                }
            }
            else
            {
                refreshSeparator.Visibility = Visibility.Collapsed;
            }
        };

        menu.Items.Add(openItem);
        menu.Items.Add(pinItem);
        menu.Items.Add(new Separator());
        menu.Items.Add(quietItem);
        menu.Items.Add(balanceItem);
        menu.Items.Add(turboItem);
        menu.Items.Add(refreshSeparator);
        menu.Items.Add(exitSeparator);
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

    private static async Task<int> RunListenEventsCliAsync(string[] args)
    {
        _ = Win32WindowInterop.TryAttachParentConsole();

        int? durationSeconds = null;
        for (int i = 0; i < args.Length - 1; i++)
        {
            if (args[i].Equals("--seconds", StringComparison.OrdinalIgnoreCase) &&
                int.TryParse(args[i + 1], out int parsed) &&
                parsed > 0)
            {
                durationSeconds = parsed;
                break;
            }
        }

        bool elevated = MifsHardwareController.IsProcessElevated();
        if (!elevated)
        {
            Console.Error.WriteLine("[WARN] Process is not elevated; root\\wmi HID_EVENT subscription may fail.");
        }

        using var stopCts = durationSeconds is int seconds
            ? new CancellationTokenSource(TimeSpan.FromSeconds(seconds))
            : new CancellationTokenSource();
        using var controller = new MifsHardwareController();

        int exitCode = 0;

        void OnCancelKeyPress(object? _, ConsoleCancelEventArgs ev)
        {
            ev.Cancel = true;
            try
            {
                stopCts.Cancel();
            }
            catch (ObjectDisposedException)
            {
            }
        }

        void OnRawWmiEvent(string className, byte[] detail)
        {
            string hex = MifsPacketCodec.ToHexString(detail);
            bool parsedOk = MifsPacketCodec.TryParseHidEvent(detail, out HidHotkeyEvent? evt) && evt is not null;
            string summary = parsedOk ? evt!.ToString() : "Unmapped";
            Console.WriteLine($"[{DateTime.Now:HH:mm:ss.fff}] {className} Raw={hex} -> {summary}");
        }

        void OnDiagnosticsLogged(string msg)
        {
            Console.Error.WriteLine($"[DIAG {DateTime.Now:HH:mm:ss.fff}] {msg}");
            if (msg.Contains("stopped", StringComparison.OrdinalIgnoreCase))
            {
                Volatile.Write(ref exitCode, elevated ? 1 : 2);
                try
                {
                    stopCts.Cancel();
                }
                catch (ObjectDisposedException)
                {
                }
            }
        }

        controller.RawWmiEventReceived += OnRawWmiEvent;
        controller.DiagnosticsLogged += OnDiagnosticsLogged;
        Console.CancelKeyPress += OnCancelKeyPress;
        try
        {
            bool started = await controller.StartMonitoringAsync().ConfigureAwait(true);
            if (!started)
            {
                return elevated ? 1 : 2;
            }

            Console.WriteLine(durationSeconds is int sec
                ? $"Listening for root\\wmi HID_EVENT20..23 events for {sec}s (Ctrl+C to stop)..."
                : "Listening for root\\wmi HID_EVENT20..23 events (Ctrl+C to stop)...");
            await Task.Delay(Timeout.InfiniteTimeSpan, stopCts.Token).ConfigureAwait(true);
        }
        catch (OperationCanceledException)
        {
        }
        finally
        {
            Console.CancelKeyPress -= OnCancelKeyPress;
            controller.DiagnosticsLogged -= OnDiagnosticsLogged;
            controller.RawWmiEventReceived -= OnRawWmiEvent;
        }

        return Volatile.Read(ref exitCode);
    }

    private static async Task<int> RunSelfTestUiAsync()
    {
        _ = Win32WindowInterop.TryAttachParentConsole();
        string tempSettings = Path.Combine(Path.GetTempPath(), $"GamingBoxLite_SelfTest_{Environment.ProcessId}.json");
        string tempTraySettings = Path.Combine(Path.GetTempPath(), $"GamingBoxLite_SelfTestTray_{Environment.ProcessId}.json");

        try
        {
            using var mock = new MockHardwareController();
            var settingsService = new SettingsService(tempSettings);
            var vm = new MainViewModel(mock, settingsService, canManageAutoStart: false);

            var osd = new OsdWindow();
            vm.OsdRequested += (title, value) => osd.ShowMessage(title, value);
            var win = new MainWindow(vm);
            await vm.InitializeAsync().ConfigureAwait(true);

            // 1. Test compact Flyout Main View
            win.ShowAtStartup(new PixelPoint(1850, 1050));
            await Task.Delay(120).ConfigureAwait(true);
            win.UpdateLayout();
            if (!win.IsVisible || win.ActualWidth <= 0 || win.ActualHeight <= 0 || win.ShowInTaskbar || !win.Topmost)
            {
                Console.Error.WriteLine("[SELF-TEST FAIL] Flyout initial state mismatch.");
                return 1;
            }

            if (win.ActualHeight >= 500)
            {
                Console.Error.WriteLine($"[SELF-TEST FAIL] Expected compact Main View height < 500 DIP, found {win.ActualHeight:F1}.");
                return 1;
            }

            double mainWidth = win.ActualWidth;
            double mainHeight = win.ActualHeight;

            int flyoutButtons = CountVisibleButtons(win);
            if (flyoutButtons != 8)
            {
                Console.Error.WriteLine($"[SELF-TEST FAIL] Expected 8 visible buttons in Flyout mode, found {flyoutButtons}.");
                return 1;
            }

            if (win.FindName("TurboModeButton") is not Button turboBtn || turboBtn.ActualWidth < 105)
            {
                Console.Error.WriteLine($"[SELF-TEST FAIL] TurboModeButton did not stretch across column (ActualWidth={(win.FindName("TurboModeButton") as FrameworkElement)?.ActualWidth}).");
                return 1;
            }

            if (win.FindName("DiscreteMuxButton") is not Button discreteBtn || discreteBtn.ActualWidth < 80)
            {
                Console.Error.WriteLine($"[SELF-TEST FAIL] DiscreteMuxButton did not stretch across column (ActualWidth={(win.FindName("DiscreteMuxButton") as FrameworkElement)?.ActualWidth}).");
                return 1;
            }

            // 2. Test Settings View toggle, constant height across views/options/MUX overlays, and stationary position
            bool hadBeforeRect = Win32WindowInterop.TryGetWindowRectPixels(win, out PixelRect beforeSettingsRect);
            vm.IsSettingsOpen = true;
            await Task.Delay(100).ConfigureAwait(true);
            win.UpdateLayout();
            if (win.FindName("SettingsPanel") is not StackPanel { IsVisible: true } ||
                win.FindName("MainControlPanel") is not StackPanel { IsVisible: false } ||
                Math.Abs(win.ActualHeight - mainHeight) >= 0.5)
            {
                Console.Error.WriteLine($"[SELF-TEST FAIL] Settings View state or height changed: Main={mainHeight:F1}, Settings={win.ActualHeight:F1}.");
                return 1;
            }

            // Collapsing sub-options inside Settings View must not shrink window height
            vm.AutoSwitchPowerMode = false;
            await Task.Delay(60).ConfigureAwait(true);
            win.UpdateLayout();
            if (Math.Abs(win.ActualHeight - mainHeight) >= 0.5)
            {
                Console.Error.WriteLine($"[SELF-TEST FAIL] Collapsing Settings options changed height: Main={mainHeight:F1}, Current={win.ActualHeight:F1}.");
                return 1;
            }

            vm.AutoSwitchPowerMode = true;
            await Task.Delay(60).ConfigureAwait(true);
            win.UpdateLayout();

            if (hadBeforeRect &&
                Win32WindowInterop.TryGetWindowRectPixels(win, out PixelRect afterSettingsRect) &&
                (beforeSettingsRect.Left != afterSettingsRect.Left || beforeSettingsRect.Top != afterSettingsRect.Top))
            {
                Console.Error.WriteLine($"[SELF-TEST FAIL] Window jumped on settings toggle: ({beforeSettingsRect.Left},{beforeSettingsRect.Top}) -> ({afterSettingsRect.Left},{afterSettingsRect.Top}).");
                return 1;
            }

            Console.WriteLine($"[SELF-TEST INFO] MainView={mainWidth:F0}x{mainHeight:F1} DIP, SettingsView={win.ActualWidth:F0}x{win.ActualHeight:F1} DIP");

            vm.IsSettingsOpen = false;
            await Task.Delay(80).ConfigureAwait(true);
            win.UpdateLayout();

            // MUX confirmation modal and toast banner must not alter window height
            vm.RequestGraphicModeSwitch(GraphicMode.DiscreteOnly);
            await Task.Delay(60).ConfigureAwait(true);
            win.UpdateLayout();
            if (!vm.IsMuxConfirmVisible || Math.Abs(win.ActualHeight - mainHeight) >= 0.5)
            {
                Console.Error.WriteLine($"[SELF-TEST FAIL] MUX confirm overlay changed height: Main={mainHeight:F1}, Current={win.ActualHeight:F1}.");
                return 1;
            }

            await vm.ConfirmGraphicModeSwitchAsync(rebootNow: false).ConfigureAwait(true);
            await Task.Delay(60).ConfigureAwait(true);
            win.UpdateLayout();
            if (!vm.HasStatusMessage || Math.Abs(win.ActualHeight - mainHeight) >= 0.5)
            {
                Console.Error.WriteLine($"[SELF-TEST FAIL] Status toast overlay changed height: Main={mainHeight:F1}, Current={win.ActualHeight:F1}.");
                return 1;
            }

            vm.DismissStatus();
            await Task.Delay(40).ConfigureAwait(true);
            win.UpdateLayout();

            // 3. Test physical-pixel DPI recalculation across 100%, 125%, 150%, 175%, 200%, and 1080p high-DPI bounds
            foreach (double scale in new[] { 1.0, 1.25, 1.5, 1.75, 2.0, 1.0 })
            {
                var work = new PixelRect(0, 0, (int)(1920 * scale), (int)(1032 * scale));
                var anchor = new PixelPoint((int)(1850 * scale), (int)(1050 * scale));
                PixelPoint pos = FlyoutPositionCalculator.CalculateFlyoutPixelPosition(
                    work,
                    anchor,
                    (int)Math.Round(win.ActualWidth * scale),
                    (int)Math.Round(win.ActualHeight * scale),
                    (int)Math.Round(12 * scale));
                Win32WindowInterop.SetWindowPositionPixels(win, pos.X, pos.Y);
                win.UpdateLayout();
                if (pos.X < work.Left || pos.Y < work.Top || win.ActualWidth < 380 || win.ActualHeight < 200)
                {
                    Console.Error.WriteLine($"[SELF-TEST FAIL] Invalid layout at scale {scale}.");
                    return 1;
                }
            }

            // Check 1080p @ 150% (672 DIP work height) and 1080p @ 200% (492 DIP work height) clamping
            foreach ((double scale, int workHeightPx) in new[] { (1.5, 1008), (2.0, 984) })
            {
                var work1080 = new PixelRect(0, 0, 1920, workHeightPx);
                var anchor1080 = new PixelPoint(1850, workHeightPx + 10);
                double workHeightDip = workHeightPx / scale;
                double clampedMaxHeight = Math.Max(260.0, workHeightDip - 24.0);
                int windowHeightPx = (int)Math.Round(Math.Min(win.ActualHeight, clampedMaxHeight) * scale);
                PixelPoint pos = FlyoutPositionCalculator.CalculateFlyoutPixelPosition(
                    work1080,
                    anchor1080,
                    (int)Math.Round(win.ActualWidth * scale),
                    windowHeightPx,
                    (int)Math.Round(12 * scale));
                if (pos.Y < 0 || pos.Y + windowHeightPx > workHeightPx)
                {
                    Console.Error.WriteLine($"[SELF-TEST FAIL] 1080p high-DPI overflow at {scale * 100:0}%: TopPx={pos.Y}, WorkPx={workHeightPx}.");
                    return 1;
                }
            }

            // 4. Test Pinned standalone mode & Deactivated non-hiding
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
            if (pinnedButtons != 9)
            {
                Console.Error.WriteLine($"[SELF-TEST FAIL] Expected 9 visible buttons in Pinned mode, found {pinnedButtons}.");
                return 1;
            }

            // 5. Test refresh rate control, OSD hotkeys, and power race coalescing
            if (vm.CurrentRefreshRateHz != 144 || vm.RefreshRateOptions.Count != 2)
            {
                Console.Error.WriteLine($"[SELF-TEST FAIL] Unexpected initial refresh state: Hz={vm.CurrentRefreshRateHz}, Count={vm.RefreshRateOptions.Count}.");
                return 1;
            }

            await vm.SetRefreshRateAsync(72, showOsd: true).ConfigureAwait(true);
            if (vm.CurrentRefreshRateHz != 72)
            {
                Console.Error.WriteLine($"[SELF-TEST FAIL] Expected 72 Hz after SetRefreshRateAsync, found {vm.CurrentRefreshRateHz}.");
                return 1;
            }

            mock.SimulateHotkey(new HidHotkeyEvent(HidHotkeyType.DisplayRefreshRateHotkey, 0x1A, 0x00));
            await Task.Delay(80).ConfigureAwait(true);
            if (vm.CurrentRefreshRateHz != 144)
            {
                Console.Error.WriteLine($"[SELF-TEST FAIL] Expected Fn+S hotkey to cycle back to 144 Hz, found {vm.CurrentRefreshRateHz}.");
                return 1;
            }

            // Review #1 regression test: rapid unplug -> 15ms -> replug must settle to AC Balance + 144 Hz
            vm.AutoSwitchRefreshRate = true;
            mock.SimulatedModeSwitchDelayMs = 60;
            mock.SetPowerStatus(false, 85);
            Task unplugTask = vm.HandlePowerBroadcastAsync();
            await Task.Delay(15).ConfigureAwait(true);
            mock.SetPowerStatus(true, 85);
            Task replugTask = vm.HandlePowerBroadcastAsync();
            await Task.WhenAll(unplugTask, replugTask).ConfigureAwait(true);
            mock.SimulatedModeSwitchDelayMs = 0;

            if (!vm.IsAcOnline || vm.PerformanceMode != PerformanceMode.Balance || vm.CurrentRefreshRateHz != 144)
            {
                Console.Error.WriteLine($"[SELF-TEST FAIL] Power race failed: AC={vm.IsAcOnline}, Mode={vm.PerformanceMode}, Hz={vm.CurrentRefreshRateHz}.");
                return 1;
            }

            // Review #2 regression test: battery startup aligns only when applyStartupPowerPolicy == true (--tray)
            var traySettingsService = new SettingsService(tempTraySettings);
            traySettingsService.Save(new AppSettings
            {
                AutoSwitchPowerMode = true,
                BatteryPreferredMode = PerformanceMode.Quiet,
                AutoSwitchRefreshRate = true
            });

            using var batteryMock = new MockHardwareController();
            batteryMock.SetPowerStatus(false, 80);
            var manualOpenVm = new MainViewModel(batteryMock, traySettingsService, canManageAutoStart: false);
            await manualOpenVm.InitializeAsync(applyStartupPowerPolicy: false).ConfigureAwait(true);
            if (manualOpenVm.CurrentRefreshRateHz != 144 || manualOpenVm.PerformanceMode != PerformanceMode.Balance)
            {
                Console.Error.WriteLine($"[SELF-TEST FAIL] Manual open altered battery state unexpectedly: Mode={manualOpenVm.PerformanceMode}, Hz={manualOpenVm.CurrentRefreshRateHz}.");
                return 1;
            }

            var trayBootVm = new MainViewModel(batteryMock, traySettingsService, canManageAutoStart: false);
            await trayBootVm.InitializeAsync(applyStartupPowerPolicy: true).ConfigureAwait(true);
            if (trayBootVm.CurrentRefreshRateHz != 72 || trayBootVm.PerformanceMode != PerformanceMode.Quiet)
            {
                Console.Error.WriteLine($"[SELF-TEST FAIL] --tray battery startup did not align policy: Mode={trayBootVm.PerformanceMode}, Hz={trayBootVm.CurrentRefreshRateHz}.");
                return 1;
            }

            mock.SimulateHotkey(new HidHotkeyEvent(HidHotkeyType.KeyboardBacklightChanged, 0x05, 0x08, BacklightLevel: 8));
            mock.SimulateHotkey(new HidHotkeyEvent(HidHotkeyType.CapsLockChanged, 0x09, 0x01, BoolState: true));
            await Task.Delay(80).ConfigureAwait(true);

            vm.IsPinned = false;
            await vm.SetPerformanceModeAsync(PerformanceMode.Turbo, showOsd: false).ConfigureAwait(true);

            // 6. Test tray state recovery across WM_DPICHANGED / TaskbarCreated and dynamic window icon sync
            bool shellHasIcon = true;
            bool simulatedAdded = false;
            bool recovered = TrayIconService.SyncNotifyIcon(
                ref simulatedAdded,
                msg => msg switch
                {
                    0 => !shellHasIcon && (shellHasIcon = true), // NIM_ADD
                    1 => shellHasIcon,                           // NIM_MODIFY
                    _ => false
                });
            if (!recovered || !simulatedAdded)
            {
                Console.Error.WriteLine("[SELF-TEST FAIL] SyncNotifyIcon failed to fall back to NIM_MODIFY when shell still held the icon.");
                return 1;
            }

            shellHasIcon = false;
            bool reAddedAfterExplorerRestart = TrayIconService.SyncNotifyIcon(
                ref simulatedAdded,
                msg => msg switch
                {
                    0 => !shellHasIcon && (shellHasIcon = true),
                    1 => shellHasIcon,
                    _ => false
                });
            if (!reAddedAfterExplorerRestart || !simulatedAdded || !shellHasIcon)
            {
                Console.Error.WriteLine("[SELF-TEST FAIL] SyncNotifyIcon failed to fall back to NIM_ADD after Explorer restart.");
                return 1;
            }

            await vm.SetPerformanceModeAsync(PerformanceMode.Quiet, showOsd: false).ConfigureAwait(true);
            ImageSource? quietIcon = win.Icon;
            await vm.SetPerformanceModeAsync(PerformanceMode.Balance, showOsd: false).ConfigureAwait(true);
            ImageSource? balanceIcon = win.Icon;
            await vm.SetPerformanceModeAsync(PerformanceMode.Turbo, showOsd: false).ConfigureAwait(true);
            ImageSource? turboIcon = win.Icon;
            if (quietIcon is null ||
                balanceIcon is null ||
                turboIcon is null ||
                !quietIcon.IsFrozen ||
                !balanceIcon.IsFrozen ||
                !turboIcon.IsFrozen ||
                ReferenceEquals(quietIcon, balanceIcon) ||
                ReferenceEquals(balanceIcon, turboIcon) ||
                ReferenceEquals(quietIcon, turboIcon))
            {
                Console.Error.WriteLine("[SELF-TEST FAIL] MainWindow.Icon did not update cleanly across Quiet/Balance/Turbo modes.");
                return 1;
            }

            using var testTray = new TrayIconService();
            if (testTray.IsRegistered)
            {
                if (!testTray.SimulateDpiChangedForSelfTest(144) ||
                    !testTray.SimulateTaskbarCreatedForSelfTest() ||
                    !testTray.UpdateStatus(PerformanceMode.Turbo, "SelfTest") ||
                    !testTray.IsRegistered)
                {
                    Console.Error.WriteLine("[SELF-TEST FAIL] Live TrayIconService failed to update after DPI or TaskbarCreated recovery.");
                    return 1;
                }
            }

            osd.ShowMessage("性能模式", "极速模式 (SelfTest)");
            await Task.Delay(100).ConfigureAwait(true);

            osd.Close();
            win.ForceClose();
            Console.WriteLine("[SELF-TEST PASS] Compact dual-view Flyout/Pinned, high-DPI bounds, tray recovery, and power policies verified.");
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
            try { File.Delete(tempTraySettings); } catch { }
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
