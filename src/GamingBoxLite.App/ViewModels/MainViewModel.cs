using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Windows;
using GamingBoxLite.Core.Hardware;
using GamingBoxLite.Core.Models;
using GamingBoxLite.Core.Services;

namespace GamingBoxLite.App.ViewModels;

public sealed class MainViewModel : INotifyPropertyChanged
{
    private readonly IHardwareController _controller;
    private readonly SettingsService _settingsService;
    private readonly AppSettings _settings;
    private readonly bool _canManageAutoStart;
    private bool? _lastAcOnline;
    private bool _suppressBindingCallbacks;

    private PerformanceMode _performanceMode = PerformanceMode.Balance;
    private GraphicMode _graphicMode = GraphicMode.Hybrid;
    private DownKeyMode _downKeyMode = DownKeyMode.Unsupported;
    private bool _isTouchpadEnabled = true;
    private bool _isFnKeyLocked;
    private bool _isWinKeyLocked;
    private bool _isAcOnline = true;
    private int _batteryPercent = 100;
    private ushort _cpuFanRpm;
    private uint _gpuFanRpm;
    private uint _cpuTempC;
    private uint? _gpuTempC;
    private bool _isGpuSleeping = true;
    private string _gpuHealthText = "NVIDIA 独显正常";
    private bool _isBusy;
    private bool _isPinned;
    private bool _autoStartEnabled;
    private string _statusMessage = string.Empty;
    private bool _hasError;
    private bool _showDeviceManagerAction;
    private GraphicMode? _pendingMuxTarget;
    private bool _showRebootBanner;

    public MainViewModel(IHardwareController controller, SettingsService settingsService, bool canManageAutoStart)
    {
        _controller = controller;
        _settingsService = settingsService;
        _canManageAutoStart = canManageAutoStart;
        _settings = _settingsService.Load();

        _isPinned = _settings.StartPinned;
        _autoStartEnabled = _canManageAutoStart && AutoStartService.IsEnabled();

        _controller.HotkeyReceived += OnHotkeyReceived;
        _controller.DiagnosticsLogged += msg => Application.Current?.Dispatcher.BeginInvoke(() => SetStatus(msg, isError: false));
    }

    public event PropertyChangedEventHandler? PropertyChanged;
    public event Action<string, string>? OsdRequested;
    public event Action<PerformanceMode, string>? TrayStatusChanged;
    public event Action<bool>? PinnedModeChanged;

    public string DeviceTitle
    {
        get
        {
            string product = _controller.Identity.ProductName;
            if (_controller.IsMock)
            {
                return $"{product} · 演示模式";
            }

            string displayModel = product.StartsWith("TIMI", StringComparison.OrdinalIgnoreCase)
                ? product
                : $"TIMI {product}";
            return $"{displayModel} ({_controller.Identity.BaseBoardProduct})";
        }
    }

    public string BiosSubtitle => $"BIOS {_controller.Identity.BiosVersion}";

    public sealed record ModeOption(PerformanceMode Mode, string Label);

    public IReadOnlyList<ModeOption> AcModeOptions { get; } =
    [
        new(PerformanceMode.Quiet, "安静模式"),
        new(PerformanceMode.Balance, "均衡模式"),
        new(PerformanceMode.Turbo, "极速模式")
    ];

    public IReadOnlyList<ModeOption> BatteryModeOptions { get; } =
    [
        new(PerformanceMode.Quiet, "安静模式"),
        new(PerformanceMode.Balance, "均衡模式")
    ];

    public PerformanceMode PerformanceMode
    {
        get => _performanceMode;
        private set
        {
            if (SetField(ref _performanceMode, value))
            {
                OnPropertyChanged(nameof(IsQuietMode));
                OnPropertyChanged(nameof(IsBalanceMode));
                OnPropertyChanged(nameof(IsTurboMode));
                NotifyTray();
            }
        }
    }

    public bool IsQuietMode => _performanceMode == PerformanceMode.Quiet;
    public bool IsBalanceMode => _performanceMode == PerformanceMode.Balance;
    public bool IsTurboMode => _performanceMode == PerformanceMode.Turbo;
    public bool CanUseTurbo => _isAcOnline;

    public GraphicMode GraphicMode
    {
        get => _graphicMode;
        private set
        {
            if (SetField(ref _graphicMode, value))
            {
                OnPropertyChanged(nameof(IsHybridGraphicMode));
                OnPropertyChanged(nameof(IsDiscreteGraphicMode));
                OnPropertyChanged(nameof(GraphicModeLabel));
            }
        }
    }

    public bool IsHybridGraphicMode => _graphicMode == GraphicMode.Hybrid;
    public bool IsDiscreteGraphicMode => _graphicMode == GraphicMode.DiscreteOnly;
    public string GraphicModeLabel => _graphicMode == GraphicMode.DiscreteOnly ? "独显直连" : "混合输出";

    public bool IsTouchpadEnabled
    {
        get => _isTouchpadEnabled;
        set
        {
            if (_suppressBindingCallbacks || _isTouchpadEnabled == value) return;
            _ = ToggleTouchpadAsync(value);
        }
    }

    public bool IsFnKeyLocked
    {
        get => _isFnKeyLocked;
        set
        {
            if (_suppressBindingCallbacks || _isFnKeyLocked == value) return;
            _ = ToggleFnLockAsync(value);
        }
    }

    public bool IsWinKeyLocked
    {
        get => _isWinKeyLocked;
        set
        {
            if (_suppressBindingCallbacks || _isWinKeyLocked == value) return;
            _ = ToggleWinLockAsync(value);
        }
    }

    public DownKeyMode DownKeyMode
    {
        get => _downKeyMode;
        private set
        {
            if (SetField(ref _downKeyMode, value))
            {
                OnPropertyChanged(nameof(IsDownKeyVisible));
                OnPropertyChanged(nameof(IsDownKeyModeA));
                OnPropertyChanged(nameof(DownKeyLabel));
            }
        }
    }

    public bool IsDownKeyVisible => _downKeyMode != DownKeyMode.Unsupported;
    public bool IsDownKeyModeA => _downKeyMode == DownKeyMode.ModeA;
    public string DownKeyLabel => _downKeyMode == DownKeyMode.ModeA ? "模式 A" : "模式 B";

    public bool IsAcOnline
    {
        get => _isAcOnline;
        private set
        {
            if (SetField(ref _isAcOnline, value))
            {
                OnPropertyChanged(nameof(CanUseTurbo));
                OnPropertyChanged(nameof(PowerBadgeText));
                NotifyTray();
            }
        }
    }

    public int BatteryPercent
    {
        get => _batteryPercent;
        private set
        {
            if (SetField(ref _batteryPercent, value))
            {
                OnPropertyChanged(nameof(PowerBadgeText));
            }
        }
    }

    public string PowerBadgeText => _isAcOnline ? $"交流电源 · {_batteryPercent}%" : $"电池供电 · {_batteryPercent}%";

    public ushort CpuFanRpm
    {
        get => _cpuFanRpm;
        private set { if (SetField(ref _cpuFanRpm, value)) OnPropertyChanged(nameof(CpuFanText)); }
    }

    public uint GpuFanRpm
    {
        get => _gpuFanRpm;
        private set { if (SetField(ref _gpuFanRpm, value)) OnPropertyChanged(nameof(GpuFanText)); }
    }

    public uint CpuTempC
    {
        get => _cpuTempC;
        private set { if (SetField(ref _cpuTempC, value)) OnPropertyChanged(nameof(CpuTempText)); }
    }

    public string CpuTempText => $"{_cpuTempC} °C";
    public string CpuFanText => $"{_cpuFanRpm} RPM";
    public string GpuFanText => $"{_gpuFanRpm} RPM";
    public string GpuTempText => _isGpuSleeping || _gpuTempC is null ? "休眠省电" : $"{_gpuTempC} °C";

    public string GpuHealthText
    {
        get => _gpuHealthText;
        private set => SetField(ref _gpuHealthText, value);
    }

    public bool IsBusy
    {
        get => _isBusy;
        private set => SetField(ref _isBusy, value);
    }

    public bool IsPinned
    {
        get => _isPinned;
        set
        {
            if (SetField(ref _isPinned, value))
            {
                _settings.StartPinned = value;
                _settingsService.Save(_settings);
                OnPropertyChanged(nameof(PinTooltip));
                PinnedModeChanged?.Invoke(value);
            }
        }
    }

    public string PinTooltip => _isPinned ? "取消固定 (恢复托盘弹出卡片)" : "固定为独立窗口";

    public bool KeepPinnedTopmost
    {
        get => _settings.KeepPinnedTopmost;
        set
        {
            if (_settings.KeepPinnedTopmost != value)
            {
                _settings.KeepPinnedTopmost = value;
                _settingsService.Save(_settings);
                OnPropertyChanged();
                PinnedModeChanged?.Invoke(_isPinned);
            }
        }
    }

    public bool AutoSwitchPowerMode
    {
        get => _settings.AutoSwitchPowerMode;
        set
        {
            if (_settings.AutoSwitchPowerMode != value)
            {
                _settings.AutoSwitchPowerMode = value;
                _settingsService.Save(_settings);
                OnPropertyChanged();
            }
        }
    }

    public PerformanceMode AcPreferredMode
    {
        get => _settings.AcPreferredMode;
        set
        {
            if (_settings.AcPreferredMode != value)
            {
                _settings.AcPreferredMode = value;
                _settingsService.Save(_settings);
                OnPropertyChanged();
            }
        }
    }

    public PerformanceMode BatteryPreferredMode
    {
        get => _settings.BatteryPreferredMode;
        set
        {
            PerformanceMode clamped = value == PerformanceMode.Turbo ? PerformanceMode.Balance : value;
            if (_settings.BatteryPreferredMode != clamped)
            {
                _settings.BatteryPreferredMode = clamped;
                _settingsService.Save(_settings);
                OnPropertyChanged();
            }
        }
    }

    public bool AutoStartEnabled
    {
        get => _autoStartEnabled;
        set
        {
            if (_autoStartEnabled == value) return;
            if (!_canManageAutoStart)
            {
                SetStatus("演示模式下不可修改系统计划任务。", isError: true);
                return;
            }

            try
            {
                string exePath = Environment.ProcessPath
                    ?? throw new InvalidOperationException("无法定位可执行文件路径。");
                AutoStartService.SetEnabled(value, exePath);
                _autoStartEnabled = value;
                OnPropertyChanged();
                SetStatus(value ? "已注册开机免 UAC 自动启动。" : "已关闭开机自动启动。", isError: false);
            }
            catch (Exception ex)
            {
                SetStatus(ex.Message, isError: true);
                OnPropertyChanged();
            }
        }
    }

    public bool CanManageAutoStart => _canManageAutoStart;

    public string StatusMessage
    {
        get => _statusMessage;
        private set
        {
            if (SetField(ref _statusMessage, value))
            {
                OnPropertyChanged(nameof(HasStatusMessage));
            }
        }
    }

    public bool HasStatusMessage => !string.IsNullOrWhiteSpace(_statusMessage);

    public bool HasError
    {
        get => _hasError;
        private set => SetField(ref _hasError, value);
    }

    public bool ShowDeviceManagerAction
    {
        get => _showDeviceManagerAction;
        private set
        {
            if (SetField(ref _showDeviceManagerAction, value))
            {
                OnPropertyChanged(nameof(HasBannerActions));
            }
        }
    }

    public bool HasBannerActions => _showDeviceManagerAction || _showRebootBanner;

    public bool IsMuxConfirmVisible => _pendingMuxTarget is not null;

    public string MuxConfirmText => _pendingMuxTarget == GraphicMode.DiscreteOnly
        ? "切换到【独显直连】需要重启电脑才能生效（将绕过核显直接输出，游戏帧率更高但续航降低）。是否立即执行？"
        : "切换到【混合输出】需要重启电脑才能生效（日常办公更省电）。是否立即执行？";

    public bool ShowRebootBanner
    {
        get => _showRebootBanner;
        private set
        {
            if (SetField(ref _showRebootBanner, value))
            {
                OnPropertyChanged(nameof(HasBannerActions));
            }
        }
    }

    public AppSettings Settings => _settings;

    public void SavePinnedPosition(double left, double top)
    {
        _settings.PinnedLeft = left;
        _settings.PinnedTop = top;
        _settingsService.Save(_settings);
    }

    public async Task InitializeAsync()
    {
        _controller.StartMonitoring();
        await RefreshAllAsync().ConfigureAwait(true);
    }

    public async Task RefreshAllAsync()
    {
        try
        {
            HardwareSnapshot snap = await _controller.GetSnapshotAsync().ConfigureAwait(true);
            ApplySnapshot(snap);
            ClearStatus();
        }
        catch (Exception ex)
        {
            SetStatus($"读取硬件状态失败: {ex.Message}", isError: true);
        }
    }

    public async Task RefreshTelemetryOnlyAsync()
    {
        try
        {
            FanAndThermalStatus fan = await _controller.GetFanAndThermalAsync().ConfigureAwait(true);
            (bool isAc, int pct) = _controller.GetPowerStatus();
            IsAcOnline = isAc;
            BatteryPercent = pct;
            ApplyFanStatus(fan);
        }
        catch
        {
        }
    }

    public async Task SetPerformanceModeAsync(PerformanceMode mode, bool showOsd = false)
    {
        if (IsBusy) return;
        IsBusy = true;
        ClearStatus();
        try
        {
            await _controller.SetPerformanceModeAsync(mode).ConfigureAwait(true);
            PerformanceMode = mode;
            if (showOsd)
            {
                OsdRequested?.Invoke("性能模式", FormatModeName(mode));
            }
        }
        catch (Exception ex)
        {
            SetStatus(ex.Message, isError: true);
        }
        finally
        {
            IsBusy = false;
        }
    }

    public void RequestGraphicModeSwitch(GraphicMode target)
    {
        if (target == GraphicMode)
        {
            return;
        }

        ClearStatus();
        if (target == GraphicMode.DiscreteOnly)
        {
            DiscreteGpuStatus gpu = _controller.CheckDiscreteGpuHealth();
            if (gpu.Health != DiscreteGpuHealth.Healthy)
            {
                ShowDeviceManagerAction = true;
                SetStatus($"独立显卡当前不可用（{gpu.DeviceName}, Code={gpu.ProblemCode}）。请先在设备管理器中启用独立显卡后再尝试，以防重启黑屏。", isError: true);
                return;
            }
        }

        _pendingMuxTarget = target;
        OnPropertyChanged(nameof(IsMuxConfirmVisible));
        OnPropertyChanged(nameof(MuxConfirmText));
    }

    public void CancelGraphicModeSwitch()
    {
        _pendingMuxTarget = null;
        OnPropertyChanged(nameof(IsMuxConfirmVisible));
    }

    public async Task ConfirmGraphicModeSwitchAsync(bool rebootNow)
    {
        if (_pendingMuxTarget is not GraphicMode target)
        {
            return;
        }

        _pendingMuxTarget = null;
        OnPropertyChanged(nameof(IsMuxConfirmVisible));

        IsBusy = true;
        ClearStatus();
        try
        {
            await _controller.SetGraphicModeAsync(target).ConfigureAwait(true);
            GraphicMode = target;
            if (rebootNow)
            {
                _controller.RebootSystem();
            }
            else
            {
                ShowRebootBanner = true;
                SetStatus($"已将 BIOS 显卡模式设为【{(target == GraphicMode.DiscreteOnly ? "独显直连" : "混合输出")}】，下次重启电脑后生效。", isError: false);
            }
        }
        catch (Exception ex)
        {
            ShowDeviceManagerAction = ex.Message.Contains("设备管理器", StringComparison.Ordinal);
            SetStatus(ex.Message, isError: true);
        }
        finally
        {
            IsBusy = false;
        }
    }

    public void RebootNow()
    {
        try
        {
            _controller.RebootSystem();
        }
        catch (Exception ex)
        {
            SetStatus($"重启失败: {ex.Message}", isError: true);
        }
    }

    public void OpenDeviceManager() => _controller.OpenDeviceManager();

    public async Task ToggleDownKeyModeAsync()
    {
        if (DownKeyMode == DownKeyMode.Unsupported || IsBusy) return;
        DownKeyMode next = DownKeyMode == DownKeyMode.ModeA ? DownKeyMode.ModeB : DownKeyMode.ModeA;
        IsBusy = true;
        try
        {
            await _controller.SetDownKeyModeAsync(next).ConfigureAwait(true);
            DownKeyMode = next;
            ShowRebootBanner = true;
            SetStatus("小键盘/方向键模式已写入 BIOS，重启后生效。", isError: false);
        }
        catch (Exception ex)
        {
            SetStatus(ex.Message, isError: true);
        }
        finally
        {
            IsBusy = false;
        }
    }

    public async Task HandlePowerBroadcastAsync()
    {
        (bool isAc, int pct) = _controller.GetPowerStatus();
        bool? previousAc = _lastAcOnline;
        _lastAcOnline = isAc;

        IsAcOnline = isAc;
        BatteryPercent = pct;

        if (previousAc == isAc)
        {
            return;
        }

        if (!isAc && PerformanceMode == PerformanceMode.Turbo && !AutoSwitchPowerMode)
        {
            await SetPerformanceModeAsync(PerformanceMode.Balance, showOsd: true).ConfigureAwait(true);
            return;
        }

        if (AutoSwitchPowerMode)
        {
            PerformanceMode target = isAc ? AcPreferredMode : BatteryPreferredMode;
            if (!isAc && target == PerformanceMode.Turbo)
            {
                target = PerformanceMode.Balance;
            }

            if (target != PerformanceMode)
            {
                await SetPerformanceModeAsync(target, showOsd: true).ConfigureAwait(true);
            }
        }
    }

    private async Task ToggleTouchpadAsync(bool enabled)
    {
        try
        {
            await _controller.SetTouchpadEnabledAsync(enabled).ConfigureAwait(true);
            SetSuppressing(ref _isTouchpadEnabled, enabled, nameof(IsTouchpadEnabled));
        }
        catch (Exception ex)
        {
            SetStatus(ex.Message, isError: true);
            OnPropertyChanged(nameof(IsTouchpadEnabled));
        }
    }

    private async Task ToggleFnLockAsync(bool locked)
    {
        try
        {
            await _controller.SetFnKeyLockedAsync(locked).ConfigureAwait(true);
            SetSuppressing(ref _isFnKeyLocked, locked, nameof(IsFnKeyLocked));
        }
        catch (Exception ex)
        {
            SetStatus(ex.Message, isError: true);
            OnPropertyChanged(nameof(IsFnKeyLocked));
        }
    }

    private async Task ToggleWinLockAsync(bool locked)
    {
        try
        {
            await _controller.SetWinKeyLockedAsync(locked).ConfigureAwait(true);
            SetSuppressing(ref _isWinKeyLocked, locked, nameof(IsWinKeyLocked));
        }
        catch (Exception ex)
        {
            SetStatus(ex.Message, isError: true);
            OnPropertyChanged(nameof(IsWinKeyLocked));
        }
    }

    private void OnHotkeyReceived(HidHotkeyEvent evt)
    {
        Application.Current?.Dispatcher.BeginInvoke(async () =>
        {
            switch (evt.Type)
            {
                case HidHotkeyType.PerformanceModeChanged when evt.PerformanceMode is PerformanceMode pm:
                    PerformanceMode = pm;
                    OsdRequested?.Invoke("性能模式", FormatModeName(pm));
                    break;

                case HidHotkeyType.TouchpadToggled when evt.BoolState is bool tp:
                    SetSuppressing(ref _isTouchpadEnabled, tp, nameof(IsTouchpadEnabled));
                    OsdRequested?.Invoke("触摸板", tp ? "已启用" : "已禁用");
                    await RefreshAllAsync().ConfigureAwait(true);
                    break;

                case HidHotkeyType.FnLockToggled when evt.BoolState is bool fn:
                    SetSuppressing(ref _isFnKeyLocked, fn, nameof(IsFnKeyLocked));
                    OsdRequested?.Invoke("Fn 键锁定", fn ? "已锁定 (F1-F12)" : "已解锁 (多媒体)");
                    await RefreshAllAsync().ConfigureAwait(true);
                    break;
            }
        });
    }

    private void ApplySnapshot(HardwareSnapshot snap)
    {
        _lastAcOnline = snap.IsAcOnline;
        IsAcOnline = snap.IsAcOnline;
        BatteryPercent = snap.BatteryPercent;
        PerformanceMode = snap.PerformanceMode;
        GraphicMode = snap.GraphicMode;
        DownKeyMode = snap.DownKeyMode;

        SetSuppressing(ref _isTouchpadEnabled, snap.IsTouchpadEnabled, nameof(IsTouchpadEnabled));
        SetSuppressing(ref _isFnKeyLocked, snap.IsFnKeyLocked, nameof(IsFnKeyLocked));
        SetSuppressing(ref _isWinKeyLocked, snap.IsWinKeyLocked, nameof(IsWinKeyLocked));

        GpuHealthText = snap.DiscreteGpu.Health switch
        {
            DiscreteGpuHealth.Healthy => snap.DiscreteGpu.DeviceName,
            DiscreteGpuHealth.DisabledOrError => $"{snap.DiscreteGpu.DeviceName} (异常/已禁用 Code={snap.DiscreteGpu.ProblemCode})",
            _ => "未检测到独立显卡"
        };

        ApplyFanStatus(snap.FanAndThermal);
    }

    private void ApplyFanStatus(FanAndThermalStatus fan)
    {
        CpuFanRpm = fan.CpuFanRpm;
        GpuFanRpm = fan.GpuFanRpm;
        CpuTempC = fan.CpuTempC;
        _gpuTempC = fan.GpuTempC;
        _isGpuSleeping = fan.IsGpuSleeping;
        OnPropertyChanged(nameof(GpuTempText));
    }

    private void NotifyTray()
    {
        string tip = $"GamingBoxLite · {FormatModeName(_performanceMode)} · {GraphicModeLabel}";
        TrayStatusChanged?.Invoke(_performanceMode, tip);
    }

    private static string FormatModeName(PerformanceMode mode) => mode switch
    {
        PerformanceMode.Quiet => "安静模式",
        PerformanceMode.Turbo => "极速模式",
        _ => "均衡模式"
    };

    private void SetStatus(string msg, bool isError)
    {
        HasError = isError;
        if (!isError) ShowDeviceManagerAction = false;
        StatusMessage = msg;
    }

    private void ClearStatus()
    {
        HasError = false;
        ShowDeviceManagerAction = false;
        StatusMessage = string.Empty;
    }

    private void SetSuppressing(ref bool field, bool value, string propertyName)
    {
        if (field == value) return;
        _suppressBindingCallbacks = true;
        try
        {
            field = value;
            OnPropertyChanged(propertyName);
        }
        finally
        {
            _suppressBindingCallbacks = false;
        }
    }

    private bool SetField<T>(ref T field, T value, [CallerMemberName] string? name = null)
    {
        if (EqualityComparer<T>.Default.Equals(field, value))
        {
            return false;
        }

        field = value;
        OnPropertyChanged(name);
        return true;
    }

    private void OnPropertyChanged([CallerMemberName] string? name = null) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}
