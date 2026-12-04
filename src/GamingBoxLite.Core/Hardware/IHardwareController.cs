using GamingBoxLite.Core.Models;

namespace GamingBoxLite.Core.Hardware;

public interface IHardwareController : IDisposable
{
    bool IsMock { get; }
    SystemIdentity Identity { get; }
    event Action<HidHotkeyEvent>? HotkeyReceived;
    event Action<string, byte[]>? RawWmiEventReceived;
    event Action<string>? DiagnosticsLogged;

    void StartMonitoring();
    Task<bool> StartMonitoringAsync();
    (bool IsAcOnline, int BatteryPercent) GetPowerStatus();
    DiscreteGpuStatus CheckDiscreteGpuHealth();
    DisplayRefreshStatus GetDisplayRefreshStatus();
    bool SetDisplayRefreshRate(int hz);
    int? CycleDisplayRefreshRate();
    bool IsLegacyOsdUtilityRunning();
    void TriggerSnippingTool();
    void OpenCalculator();
    void TriggerScreenSaver();
    Task<HardwareSnapshot> GetSnapshotAsync(CancellationToken cancellationToken = default);
    Task<FanAndThermalStatus> GetFanAndThermalAsync(CancellationToken cancellationToken = default);
    Task SetPerformanceModeAsync(PerformanceMode mode, CancellationToken cancellationToken = default);
    Task SetGraphicModeAsync(GraphicMode mode, CancellationToken cancellationToken = default);
    Task SetTouchpadEnabledAsync(bool enabled, CancellationToken cancellationToken = default);
    Task SetFnKeyLockedAsync(bool locked, CancellationToken cancellationToken = default);
    Task SetWinKeyLockedAsync(bool locked, CancellationToken cancellationToken = default);
    Task SetDownKeyModeAsync(DownKeyMode mode, CancellationToken cancellationToken = default);
    Task<ProbeReport> RunReadOnlyProbeAsync(CancellationToken cancellationToken = default);
    void RebootSystem();
    void OpenDeviceManager();
}

public sealed record ProbeEntry(
    string Name,
    string RequestHex,
    string ResponseHex,
    bool Success,
    string ParsedSummary,
    string? Error);

public sealed record ProbeReport(
    DateTimeOffset Timestamp,
    bool IsElevated,
    SystemIdentity Identity,
    bool IsAcOnline,
    int BatteryPercent,
    DiscreteGpuStatus DiscreteGpu,
    uint? NvmlTempC,
    DisplayRefreshStatus DisplayRefresh,
    IReadOnlyList<ProbeEntry> Entries);
