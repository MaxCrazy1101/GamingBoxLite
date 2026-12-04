using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Security.Principal;
using GamingBoxLite.Core.Models;
using GamingBoxLite.Core.Native;
using GamingBoxLite.Core.Services;
using Microsoft.Win32;

namespace GamingBoxLite.Core.Hardware;

public sealed class MifsHardwareController : IHardwareController
{
    private readonly WmiNativeClient _wmi = new();
    private bool _monitoringStarted;

    public bool IsMock => false;
    public SystemIdentity Identity { get; } = ReadSystemIdentity();

    public event Action<HidHotkeyEvent>? HotkeyReceived;
    public event Action<string, byte[]>? RawWmiEventReceived;
    public event Action<string>? DiagnosticsLogged;

    public MifsHardwareController()
    {
        _wmi.RawWmiEventReceived += (cls, detail) => RawWmiEventReceived?.Invoke(cls, detail);

        _wmi.HidEventReceived += detail =>
        {
            if (MifsPacketCodec.TryParseHidEvent(detail, out HidHotkeyEvent? evt) && evt is not null)
            {
                HotkeyReceived?.Invoke(evt);
            }
        };

        _wmi.EventListenerError += msg => DiagnosticsLogged?.Invoke(msg);
    }

    public static bool IsProcessElevated()
    {
        using WindowsIdentity identity = WindowsIdentity.GetCurrent();
        var principal = new WindowsPrincipal(identity);
        return principal.IsInRole(WindowsBuiltInRole.Administrator);
    }

    public void StartMonitoring()
    {
        if (_monitoringStarted) return;
        _monitoringStarted = true;
        _wmi.StartHidEventListener();
    }

    public Task<bool> StartMonitoringAsync()
    {
        _monitoringStarted = true;
        return _wmi.StartHidEventListenerAsync();
    }

    public (bool IsAcOnline, int BatteryPercent) GetPowerStatus()
    {
        if (!GetSystemPowerStatus(out SYSTEM_POWER_STATUS sps))
        {
            return (true, 100);
        }

        bool ac = sps.ACLineStatus == 1;
        int pct = sps.BatteryLifePercent <= 100 ? sps.BatteryLifePercent : 100;
        return (ac, pct);
    }

    public DiscreteGpuStatus CheckDiscreteGpuHealth() => GpuMonitorService.InspectDiscreteGpu();

    public DisplayRefreshStatus GetDisplayRefreshStatus() => DisplayRefreshService.GetStatus();

    public bool SetDisplayRefreshRate(int hz) => DisplayRefreshService.SetRefreshRate(hz);

    public int? CycleDisplayRefreshRate() => DisplayRefreshService.CycleRefreshRate();

    public bool IsLegacyOsdUtilityRunning()
    {
        Process[] procs = Process.GetProcessesByName("OSDUtility");
        try
        {
            return procs.Length > 0;
        }
        finally
        {
            foreach (Process p in procs)
            {
                p.Dispose();
            }
        }
    }

    public void TriggerSnippingTool()
    {
        INPUT[] inputs =
        [
            CreateKeyInput(VK_LWIN, keyUp: false),
            CreateKeyInput(VK_LSHIFT, keyUp: false),
            CreateKeyInput(VK_S, keyUp: false),
            CreateKeyInput(VK_S, keyUp: true),
            CreateKeyInput(VK_LSHIFT, keyUp: true),
            CreateKeyInput(VK_LWIN, keyUp: true)
        ];

        uint sent = SendInput((uint)inputs.Length, inputs, Marshal.SizeOf<INPUT>());
        if (sent != (uint)inputs.Length)
        {
            _ = Process.Start(new ProcessStartInfo("ms-screenclip:") { UseShellExecute = true });
        }
    }

    public void OpenCalculator()
    {
        _ = Process.Start(new ProcessStartInfo("calc.exe") { UseShellExecute = true });
    }

    public void TriggerScreenSaver()
    {
        nint foreground = GetForegroundWindow();
        if (foreground != 0)
        {
            _ = PostMessageW(foreground, WM_SYSCOMMAND, SC_SCREENSAVE, 0);
        }
    }

    public async Task<HardwareSnapshot> GetSnapshotAsync(CancellationToken cancellationToken = default)
    {
        byte[] perfRaw = await ExecuteWmiAsync(MifsPacketCodec.BuildGetPerformanceMode(), cancellationToken).ConfigureAwait(false);
        byte[] graphicRaw = await ExecuteWmiAsync(MifsPacketCodec.BuildGetGraphicMode(), cancellationToken).ConfigureAwait(false);
        byte[] fanRaw = await ExecuteWmiAsync(MifsPacketCodec.BuildGetFanAndThermal(), cancellationToken).ConfigureAwait(false);
        byte[] tpRaw = await ExecuteWmiAsync(MifsPacketCodec.BuildGetHardwareSwitch(MifsPacketCodec.SwitchTouchpad), cancellationToken).ConfigureAwait(false);
        byte[] fnRaw = await ExecuteWmiAsync(MifsPacketCodec.BuildGetHardwareSwitch(MifsPacketCodec.SwitchFnLock), cancellationToken).ConfigureAwait(false);
        byte[] winRaw = await ExecuteWmiAsync(MifsPacketCodec.BuildGetHardwareSwitch(MifsPacketCodec.SwitchWinKey), cancellationToken).ConfigureAwait(false);
        byte[] downRaw = await ExecuteWmiAsync(MifsPacketCodec.BuildGetHardwareSwitch(MifsPacketCodec.SwitchDownKey), cancellationToken).ConfigureAwait(false);

        if (!MifsPacketCodec.TryParsePerformanceMode(perfRaw, out PerformanceMode perfMode))
            throw new InvalidOperationException($"Unexpected 0x0800 response: {MifsPacketCodec.ToHexString(perfRaw)}");

        if (!MifsPacketCodec.TryParseGraphicMode(graphicRaw, out GraphicMode graphicMode))
            throw new InvalidOperationException($"Unexpected 0x0B00 response: {MifsPacketCodec.ToHexString(graphicRaw)}");

        FanAndThermalStatus fan = BuildFanStatus(fanRaw, out DiscreteGpuStatus gpuStatus);

        // Some BIOS builds omit optional sub-switches (for example 0x0A00/4 returning 0xE000),
        // so TryParse* failures intentionally fall back to safe default values.
        _ = MifsPacketCodec.TryParseTouchpadEnabled(tpRaw, out bool tpEnabled);
        _ = MifsPacketCodec.TryParseFnKeyLocked(fnRaw, out bool fnLocked);
        _ = MifsPacketCodec.TryParseWinKeyLocked(winRaw, out bool winLocked);
        _ = MifsPacketCodec.TryParseDownKeyMode(downRaw, out DownKeyMode downMode);

        (bool isAc, int batteryPct) = GetPowerStatus();
        DisplayRefreshStatus displayRefresh = DisplayRefreshService.GetStatus();

        return new HardwareSnapshot(
            perfMode,
            graphicMode,
            tpEnabled,
            fnLocked,
            winLocked,
            downMode,
            fan,
            gpuStatus,
            isAc,
            batteryPct,
            displayRefresh,
            DateTimeOffset.Now);
    }

    public async Task<FanAndThermalStatus> GetFanAndThermalAsync(CancellationToken cancellationToken = default)
    {
        byte[] fanRaw = await ExecuteWmiAsync(MifsPacketCodec.BuildGetFanAndThermal(), cancellationToken).ConfigureAwait(false);
        return BuildFanStatus(fanRaw, out _);
    }

    public async Task SetPerformanceModeAsync(PerformanceMode mode, CancellationToken cancellationToken = default)
    {
        if (mode == PerformanceMode.Turbo && !GetPowerStatus().IsAcOnline)
        {
            throw new InvalidOperationException("未连接交流电源，为防止电池过载已禁止开启极速模式。");
        }

        byte[] outData = await ExecuteWmiAsync(MifsPacketCodec.BuildSetPerformanceMode(mode), cancellationToken).ConfigureAwait(false);
        EnsureSuccessResponse(outData, MifsPacketCodec.FuncPerformanceMode);
    }

    public async Task SetGraphicModeAsync(GraphicMode mode, CancellationToken cancellationToken = default)
    {
        if (mode == GraphicMode.DiscreteOnly)
        {
            DiscreteGpuStatus gpu = GpuMonitorService.InspectDiscreteGpu();
            if (gpu.Health != DiscreteGpuHealth.Healthy)
            {
                throw new InvalidOperationException(
                    $"当前独立显卡状态异常 ({gpu.DeviceName}, Code={gpu.ProblemCode})。为防止重启后黑屏，请先在设备管理器启用独立显卡后再切换独显直连。");
            }
        }

        byte[] outData = await ExecuteWmiAsync(MifsPacketCodec.BuildSetGraphicMode(mode), cancellationToken).ConfigureAwait(false);
        EnsureSuccessResponse(outData, MifsPacketCodec.FuncGraphicMode);
    }

    public async Task SetTouchpadEnabledAsync(bool enabled, CancellationToken cancellationToken = default)
    {
        byte[] outData = await ExecuteWmiAsync(MifsPacketCodec.BuildSetTouchpadEnabled(enabled), cancellationToken).ConfigureAwait(false);
        EnsureSuccessResponse(outData, MifsPacketCodec.FuncHardwareSwitch);
    }

    public async Task SetFnKeyLockedAsync(bool locked, CancellationToken cancellationToken = default)
    {
        byte[] outData = await ExecuteWmiAsync(MifsPacketCodec.BuildSetFnKeyLocked(locked), cancellationToken).ConfigureAwait(false);
        EnsureSuccessResponse(outData, MifsPacketCodec.FuncHardwareSwitch);
    }

    public async Task SetWinKeyLockedAsync(bool locked, CancellationToken cancellationToken = default)
    {
        byte[] outData = await ExecuteWmiAsync(MifsPacketCodec.BuildSetWinKeyLocked(locked), cancellationToken).ConfigureAwait(false);
        EnsureSuccessResponse(outData, MifsPacketCodec.FuncHardwareSwitch);
    }

    public async Task SetDownKeyModeAsync(DownKeyMode mode, CancellationToken cancellationToken = default)
    {
        byte[] outData = await ExecuteWmiAsync(MifsPacketCodec.BuildSetDownKeyMode(mode), cancellationToken).ConfigureAwait(false);
        EnsureSuccessResponse(outData, MifsPacketCodec.FuncHardwareSwitch);
    }

    public async Task<ProbeReport> RunReadOnlyProbeAsync(CancellationToken cancellationToken = default)
    {
        bool elevated = IsProcessElevated();
        (bool ac, int battery) = GetPowerStatus();
        (uint? nvmlTemp, _, DiscreteGpuStatus gpuStatus) = GpuMonitorService.ReadGpuTemperatureSafe();
        DisplayRefreshStatus displayRefresh = DisplayRefreshService.GetStatus();

        var queries = new (string Name, byte[] Request, Func<byte[], (bool Ok, string Summary)> Parser)[]
        {
            ("0x0800 PerformanceMode", MifsPacketCodec.BuildGetPerformanceMode(),
                r => MifsPacketCodec.TryParsePerformanceMode(r, out PerformanceMode m) ? (true, $"Mode={m} ({(ushort)m})") : (false, "Invalid header")),
            ("0x0900 FanAndThermal", MifsPacketCodec.BuildGetFanAndThermal(),
                r => MifsPacketCodec.TryParseFanAndThermal(r, out ushort cr, out uint gr, out uint ct, out uint aux)
                    ? (true, $"CPU={ct}C {cr}RPM, GPU={gr}RPM, Aux=0x{aux:X}")
                    : (false, "Invalid header")),
            ("0x0A00/0 Touchpad", MifsPacketCodec.BuildGetHardwareSwitch(MifsPacketCodec.SwitchTouchpad),
                r => MifsPacketCodec.TryParseTouchpadEnabled(r, out bool en) ? (true, $"TouchpadEnabled={en}") : (false, "Invalid header")),
            ("0x0A00/1 FnLock", MifsPacketCodec.BuildGetHardwareSwitch(MifsPacketCodec.SwitchFnLock),
                r => MifsPacketCodec.TryParseFnKeyLocked(r, out bool lk) ? (true, $"FnKeyLocked={lk}") : (false, "Invalid header")),
            ("0x0A00/2 WinKey", MifsPacketCodec.BuildGetHardwareSwitch(MifsPacketCodec.SwitchWinKey),
                r => MifsPacketCodec.TryParseWinKeyLocked(r, out bool lk) ? (true, $"WinKeyLocked={lk}") : (false, "Invalid header")),
            ("0x0A00/4 DownKeyMode", MifsPacketCodec.BuildGetHardwareSwitch(MifsPacketCodec.SwitchDownKey),
                r => MifsPacketCodec.TryParseDownKeyMode(r, out DownKeyMode dm) ? (true, $"DownKeyMode={dm} ({(uint)dm})") : (false, "Invalid header")),
            ("0x0B00 GraphicMode", MifsPacketCodec.BuildGetGraphicMode(),
                r => MifsPacketCodec.TryParseGraphicMode(r, out GraphicMode gm) ? (true, $"GraphicMode={gm} ({(ushort)gm})") : (false, "Invalid header"))
        };

        var entries = new List<ProbeEntry>(queries.Length);
        foreach ((string name, byte[] req, Func<byte[], (bool Ok, string Summary)> parser) in queries)
        {
            try
            {
                byte[] resp = await _wmi.ExecuteMiInterfaceAsync(req, cancellationToken).ConfigureAwait(false);
                (bool ok, string summary) = parser(resp);
                entries.Add(new ProbeEntry(name, MifsPacketCodec.ToHexString(req), MifsPacketCodec.ToHexString(resp), ok, summary, null));
            }
            catch (Exception ex)
            {
                entries.Add(new ProbeEntry(name, MifsPacketCodec.ToHexString(req), string.Empty, false, string.Empty, ex.Message));
            }
        }

        return new ProbeReport(DateTimeOffset.Now, elevated, Identity, ac, battery, gpuStatus, nvmlTemp, displayRefresh, entries);
    }

    public void RebootSystem()
    {
        if (!OpenProcessToken(GetCurrentProcess(), TOKEN_ADJUST_PRIVILEGES | TOKEN_QUERY, out nint tokenHandle))
        {
            throw new InvalidOperationException($"OpenProcessToken failed: {Marshal.GetLastWin32Error()}");
        }

        try
        {
            if (!LookupPrivilegeValueW(null, "SeShutdownPrivilege", out LUID luid))
            {
                throw new InvalidOperationException($"LookupPrivilegeValueW failed: {Marshal.GetLastWin32Error()}");
            }

            var tp = new TOKEN_PRIVILEGES
            {
                PrivilegeCount = 1,
                Luid = luid,
                Attributes = SE_PRIVILEGE_ENABLED
            };

            if (!AdjustTokenPrivileges(tokenHandle, false, ref tp, 0, nint.Zero, nint.Zero))
            {
                throw new InvalidOperationException($"AdjustTokenPrivileges failed: {Marshal.GetLastWin32Error()}");
            }

            if (!ExitWindowsEx(EWX_REBOOT | EWX_FORCEIFHUNG, 0))
            {
                throw new InvalidOperationException($"ExitWindowsEx failed: {Marshal.GetLastWin32Error()}");
            }
        }
        finally
        {
            _ = CloseHandle(tokenHandle);
        }
    }

    public void OpenDeviceManager()
    {
        _ = Process.Start(new ProcessStartInfo("devmgmt.msc") { UseShellExecute = true });
    }

    private static FanAndThermalStatus BuildFanStatus(byte[] fanRaw, out DiscreteGpuStatus gpuStatus)
    {
        if (!MifsPacketCodec.TryParseFanAndThermal(fanRaw, out ushort cpuRpm, out uint gpuRpm, out uint cpuTemp, out uint aux))
        {
            throw new InvalidOperationException($"Unexpected 0x0900 response: {MifsPacketCodec.ToHexString(fanRaw)}");
        }

        (uint? gpuTemp, bool gpuSleeping, gpuStatus) = GpuMonitorService.ReadGpuTemperatureSafe();
        if (!gpuSleeping && gpuTemp is null && aux is > 0 and < 125)
        {
            gpuTemp = aux;
        }

        return new FanAndThermalStatus(cpuRpm, gpuRpm, cpuTemp, gpuTemp, gpuSleeping, aux);
    }

    private async Task<byte[]> ExecuteWmiAsync(byte[] inData32, CancellationToken cancellationToken)
    {
        try
        {
            return await _wmi.ExecuteMiInterfaceAsync(inData32, cancellationToken).ConfigureAwait(false);
        }
        catch (COMException ex) when (ex.HResult == unchecked((int)0x80041003))
        {
            throw new UnauthorizedAccessException(
                "未获得管理员权限，无法访问 BIOS WMI 接口（请退出后右键以管理员身份运行）。",
                ex);
        }
    }

    private static void EnsureSuccessResponse(byte[] outData, ushort expectedFuncId)
    {
        if (!MifsPacketCodec.HasValidSetHeader(outData, expectedFuncId))
        {
            throw new InvalidOperationException(
                $"BIOS rejected WMI command 0x{expectedFuncId:X4}: {MifsPacketCodec.ToHexString(outData)}");
        }
    }

    private static SystemIdentity ReadSystemIdentity()
    {
        try
        {
            using RegistryKey? key = Registry.LocalMachine.OpenSubKey(@"HARDWARE\DESCRIPTION\System\BIOS");
            return new SystemIdentity(
                key?.GetValue("SystemProductName")?.ToString() ?? "A7S",
                key?.GetValue("SystemSKU")?.ToString() ?? "TM2037",
                key?.GetValue("BIOSVersion")?.ToString() ?? "Unknown",
                key?.GetValue("BaseBoardProduct")?.ToString() ?? "TM2037");
        }
        catch
        {
            return new SystemIdentity("A7S", "TM2037", "Unknown", "TM2037");
        }
    }

    public void Dispose() => _wmi.Dispose();

    private static INPUT CreateKeyInput(ushort vk, bool keyUp) =>
        new()
        {
            type = INPUT_KEYBOARD,
            ki = new KEYBDINPUT
            {
                wVk = vk,
                dwFlags = keyUp ? KEYEVENTF_KEYUP : 0u
            }
        };

    private const uint INPUT_KEYBOARD = 1;
    private const uint KEYEVENTF_KEYUP = 0x0002;
    private const ushort VK_LWIN = 0x5B;
    private const ushort VK_LSHIFT = 0xA0;
    private const ushort VK_S = 0x53;
    private const uint WM_SYSCOMMAND = 0x0112;
    private const nuint SC_SCREENSAVE = 0xF140;

    private const uint TOKEN_ADJUST_PRIVILEGES = 0x0020;
    private const uint TOKEN_QUERY = 0x0008;
    private const uint SE_PRIVILEGE_ENABLED = 0x00000002;
    private const uint EWX_REBOOT = 0x00000002;
    private const uint EWX_FORCEIFHUNG = 0x00000010;

    [StructLayout(LayoutKind.Explicit, Size = 40)]
    private struct INPUT
    {
        [FieldOffset(0)] public uint type;
        [FieldOffset(8)] public KEYBDINPUT ki;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct KEYBDINPUT
    {
        public ushort wVk;
        public ushort wScan;
        public uint dwFlags;
        public uint time;
        public nuint dwExtraInfo;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct SYSTEM_POWER_STATUS
    {
        public byte ACLineStatus;
        public byte BatteryFlag;
        public byte BatteryLifePercent;
        public byte SystemStatusFlag;
        public int BatteryLifeTime;
        public int BatteryFullLifeTime;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct LUID
    {
        public uint LowPart;
        public int HighPart;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct TOKEN_PRIVILEGES
    {
        public uint PrivilegeCount;
        public LUID Luid;
        public uint Attributes;
    }

    [DllImport("kernel32.dll", ExactSpelling = true)]
    private static extern bool GetSystemPowerStatus(out SYSTEM_POWER_STATUS lpSystemPowerStatus);

    [DllImport("kernel32.dll", ExactSpelling = true)]
    private static extern nint GetCurrentProcess();

    [DllImport("kernel32.dll", ExactSpelling = true)]
    private static extern bool CloseHandle(nint hObject);

    [DllImport("advapi32.dll", ExactSpelling = true, SetLastError = true)]
    private static extern bool OpenProcessToken(nint ProcessHandle, uint DesiredAccess, out nint TokenHandle);

    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)]
    private static extern bool LookupPrivilegeValueW(string? lpSystemName, string lpName, out LUID lpLuid);

    [DllImport("advapi32.dll", ExactSpelling = true, SetLastError = true)]
    private static extern bool AdjustTokenPrivileges(
        nint TokenHandle,
        bool DisableAllPrivileges,
        ref TOKEN_PRIVILEGES NewState,
        uint BufferLength,
        nint PreviousState,
        nint ReturnLength);

    [DllImport("user32.dll", ExactSpelling = true, SetLastError = true)]
    private static extern bool ExitWindowsEx(uint uFlags, uint dwReason);

    [DllImport("user32.dll", ExactSpelling = true, SetLastError = true)]
    private static extern uint SendInput(uint cInputs, [In] INPUT[] pInputs, int cbSize);

    [DllImport("user32.dll", ExactSpelling = true)]
    private static extern nint GetForegroundWindow();

    [DllImport("user32.dll", ExactSpelling = true)]
    private static extern bool PostMessageW(nint hWnd, uint msg, nuint wParam, nint lParam);
}
