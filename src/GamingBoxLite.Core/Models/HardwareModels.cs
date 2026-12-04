namespace GamingBoxLite.Core.Models;

/// <summary>
/// Inventec A7/A7S performance profile values mapped to WMI function 0x0800.
/// </summary>
public enum PerformanceMode : ushort
{
    Turbo = 0,
    Balance = 1,
    Quiet = 2
}

/// <summary>
/// MUX display output mode mapped to WMI function 0x0B00 on A7SR (TM2037 / TM2101).
/// </summary>
public enum GraphicMode : ushort
{
    Hybrid = 0,
    DiscreteOnly = 1
}

/// <summary>
/// Down-arrow / numeric keypad swap mode mapped to WMI function 0x0A00 sub-id 4.
/// </summary>
public enum DownKeyMode : uint
{
    ModeB = 0,
    ModeA = 1,
    Unsupported = 2
}

/// <summary>
/// Status of the discrete NVIDIA GPU probed via CfgMgr32 before MUX switching.
/// </summary>
public enum DiscreteGpuHealth
{
    Healthy = 0,
    DisabledOrError = 1,
    MissingInHybrid = 2
}

public sealed record DiscreteGpuStatus(
    DiscreteGpuHealth Health,
    string DeviceName,
    uint StatusFlags,
    uint ProblemCode,
    int MostRecentPowerState,
    bool IsSleepingD3);

public sealed record FanAndThermalStatus(
    ushort CpuFanRpm,
    uint GpuFanRpm,
    uint CpuTempC,
    uint? GpuTempC,
    bool IsGpuSleeping,
    uint RawAuxValue);

public sealed record SystemIdentity(
    string ProductName,
    string SystemSku,
    string BiosVersion,
    string BaseBoardProduct);

public sealed record DisplayRefreshStatus(
    bool IsSupported,
    string DeviceName,
    int CurrentHz,
    IReadOnlyList<int> SupportedHz);

public sealed record HardwareSnapshot(
    PerformanceMode PerformanceMode,
    GraphicMode GraphicMode,
    bool IsTouchpadEnabled,
    bool IsFnKeyLocked,
    bool IsWinKeyLocked,
    DownKeyMode DownKeyMode,
    FanAndThermalStatus FanAndThermal,
    DiscreteGpuStatus DiscreteGpu,
    bool IsAcOnline,
    int BatteryPercent,
    DisplayRefreshStatus DisplayRefresh,
    DateTimeOffset CapturedAt);

public enum HidHotkeyType
{
    Unknown = 0,
    PerformanceModeChanged = 1,
    TouchpadToggled = 2,
    FnLockToggled = 3,
    SnippingKeyPressed = 4,
    KeyboardBacklightChanged = 5,
    CapsLockChanged = 6,
    GamingBoxKeyPressed = 7,
    CalculatorKeyPressed = 8,
    NumLockChanged = 9,
    WinKeyBlockedNotification = 10,
    ScreenSaverKeyPressed = 11,
    DisplayRefreshRateHotkey = 12,
    ChargerWrongSocketWarning = 13,
    ChargerLowPowerWarning = 14,
    AudioJackWarning = 15
}

public sealed record HidHotkeyEvent(
    HidHotkeyType Type,
    byte RawCommand,
    byte RawValue,
    PerformanceMode? PerformanceMode = null,
    bool? BoolState = null,
    int? BacklightLevel = null,
    bool IsBacklightAuto = false);

public sealed class AppSettings
{
    public bool AutoSwitchPowerMode { get; set; } = true;
    public PerformanceMode AcPreferredMode { get; set; } = PerformanceMode.Balance;
    public PerformanceMode BatteryPreferredMode { get; set; } = PerformanceMode.Quiet;
    public bool AutoSwitchRefreshRate { get; set; }
    public bool ShowLockKeyOsd { get; set; } = true;
    public bool StartPinned { get; set; }
    public double? PinnedLeft { get; set; }
    public double? PinnedTop { get; set; }
    public int? PinnedLeftPx { get; set; }
    public int? PinnedTopPx { get; set; }
    public bool KeepPinnedTopmost { get; set; }
}
