using GamingBoxLite.Core.Models;

namespace GamingBoxLite.Core.Hardware;

/// <summary>
/// Non-elevated mock hardware controller for --demo and automated --self-test-ui validation.
/// </summary>
public sealed class MockHardwareController : IHardwareController
{
    private PerformanceMode _perf = PerformanceMode.Balance;
    private GraphicMode _graphic = GraphicMode.Hybrid;
    private bool _touchpad = true;
    private bool _fnLock;
    private bool _winLock;
    private readonly DownKeyMode _downKey = DownKeyMode.Unsupported;

    public bool IsMock => true;
    public SystemIdentity Identity { get; } = new("A7S (Demo)", "TM2037-35171", "RMGCZ6T0P0909", "TM2037");

    public event Action<HidHotkeyEvent>? HotkeyReceived;
    public event Action<string>? DiagnosticsLogged;

    public void StartMonitoring() { }

    public (bool IsAcOnline, int BatteryPercent) GetPowerStatus() => (true, 92);

    public DiscreteGpuStatus CheckDiscreteGpuHealth() =>
        new(DiscreteGpuHealth.Healthy, "NVIDIA GeForce RTX 3060 Laptop GPU", 0x0180200A, 0, 4, true);

    public Task<HardwareSnapshot> GetSnapshotAsync(CancellationToken cancellationToken = default)
    {
        var fan = GetFanSync();
        return Task.FromResult(new HardwareSnapshot(
            _perf,
            _graphic,
            _touchpad,
            _fnLock,
            _winLock,
            _downKey,
            fan,
            CheckDiscreteGpuHealth(),
            true,
            92,
            DateTimeOffset.Now));
    }

    public Task<FanAndThermalStatus> GetFanAndThermalAsync(CancellationToken cancellationToken = default) =>
        Task.FromResult(GetFanSync());

    public Task SetPerformanceModeAsync(PerformanceMode mode, CancellationToken cancellationToken = default)
    {
        _perf = mode;
        return Task.CompletedTask;
    }

    public Task SetGraphicModeAsync(GraphicMode mode, CancellationToken cancellationToken = default)
    {
        _graphic = mode;
        return Task.CompletedTask;
    }

    public Task SetTouchpadEnabledAsync(bool enabled, CancellationToken cancellationToken = default)
    {
        _touchpad = enabled;
        return Task.CompletedTask;
    }

    public Task SetFnKeyLockedAsync(bool locked, CancellationToken cancellationToken = default)
    {
        _fnLock = locked;
        return Task.CompletedTask;
    }

    public Task SetWinKeyLockedAsync(bool locked, CancellationToken cancellationToken = default)
    {
        _winLock = locked;
        return Task.CompletedTask;
    }

    public Task SetDownKeyModeAsync(DownKeyMode mode, CancellationToken cancellationToken = default) =>
        Task.CompletedTask;

    public Task<ProbeReport> RunReadOnlyProbeAsync(CancellationToken cancellationToken = default) =>
        Task.FromResult(new ProbeReport(
            DateTimeOffset.Now,
            false,
            Identity,
            true,
            92,
            CheckDiscreteGpuHealth(),
            null,
            []));

    public void RebootSystem() => DiagnosticsLogged?.Invoke("Demo mode: reboot suppressed.");
    public void OpenDeviceManager() { }
    public void Dispose() { }

    public void SimulateHotkey(HidHotkeyEvent evt) => HotkeyReceived?.Invoke(evt);

    private FanAndThermalStatus GetFanSync() => _perf switch
    {
        PerformanceMode.Quiet => new(1950, 0, 46, null, true, 0),
        PerformanceMode.Turbo => new(4600, 4750, 74, 68, false, 0),
        _ => new(2750, 2600, 54, null, true, 0)
    };
}
