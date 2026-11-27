using System.Runtime.InteropServices;
using GamingBoxLite.Core.Models;

namespace GamingBoxLite.Core.Hardware;

/// <summary>
/// Checks NVIDIA discrete GPU health and power state via CfgMgr32 before touching NVML,
/// ensuring an Optimus dGPU in D3cold sleep is never woken up by temperature polling.
/// </summary>
public static unsafe class GpuMonitorService
{
    private const uint CR_SUCCESS = 0;
    private const uint CM_GETIDLIST_FILTER_ENUMERATOR = 0x00000001;
    private const uint CM_GETIDLIST_FILTER_PRESENT = 0x00000100;
    private const uint CM_LOCATE_DEVNODE_PHANTOM = 0x00000001;
    private const uint DN_STARTED = 0x00000008;
    private const uint DN_HAS_PROBLEM = 0x00000400;
    private const int PowerDeviceD0 = 1;
    private const int NVML_TEMPERATURE_GPU = 0;

    private static readonly Guid GUID_DEVCLASS_DISPLAY = new("4d36e968-e325-11ce-bfc1-08002be10318");

    private static readonly DEVPROPKEY DEVPKEY_Device_DeviceDesc =
        new(new Guid("a45c254e-df1c-4efd-8020-67d146a850e0"), 2);

    private static readonly DEVPROPKEY DEVPKEY_Device_ClassGuid =
        new(new Guid("a45c254e-df1c-4efd-8020-67d146a850e0"), 10);

    private static readonly DEVPROPKEY DEVPKEY_Device_FriendlyName =
        new(new Guid("a45c254e-df1c-4efd-8020-67d146a850e0"), 14);

    private static readonly DEVPROPKEY DEVPKEY_Device_PowerData =
        new(new Guid("a45c254e-df1c-4efd-8020-67d146a850e0"), 32);

    public static DiscreteGpuStatus InspectDiscreteGpu()
    {
        foreach (string deviceId in EnumeratePresentPciDevices())
        {
            if (!deviceId.Contains("VEN_10DE", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            uint rc = CM_Locate_DevNodeW(out uint devInst, deviceId, CM_LOCATE_DEVNODE_PHANTOM);
            if (rc != CR_SUCCESS)
            {
                continue;
            }

            if (!TryGetDevNodeGuid(devInst, DEVPKEY_Device_ClassGuid, out Guid classGuid) || classGuid != GUID_DEVCLASS_DISPLAY)
            {
                continue;
            }

            string name = TryGetDevNodeString(devInst, DEVPKEY_Device_FriendlyName)
                ?? TryGetDevNodeString(devInst, DEVPKEY_Device_DeviceDesc)
                ?? "NVIDIA Discrete GPU";

            uint status = 0;
            uint problem = 0;
            bool gotStatus = CM_Get_DevNode_Status(out status, out problem, devInst, 0) == CR_SUCCESS;

            int powerState = TryGetPowerState(devInst);
            bool isHealthy = gotStatus && (status & DN_STARTED) != 0 && (status & DN_HAS_PROBLEM) == 0 && problem == 0;
            bool isSleeping = isHealthy && powerState != PowerDeviceD0;

            return new DiscreteGpuStatus(
                isHealthy ? DiscreteGpuHealth.Healthy : DiscreteGpuHealth.DisabledOrError,
                name,
                status,
                problem,
                powerState,
                isSleeping);
        }

        return new DiscreteGpuStatus(
            DiscreteGpuHealth.MissingInHybrid,
            "未检测到 NVIDIA 独立显卡",
            0,
            0,
            0,
            IsSleepingD3: true);
    }

    public static (uint? TemperatureC, bool IsSleeping, DiscreteGpuStatus Status) ReadGpuTemperatureSafe()
    {
        DiscreteGpuStatus status = InspectDiscreteGpu();
        if (status.Health != DiscreteGpuHealth.Healthy || status.IsSleepingD3)
        {
            return (null, status.IsSleepingD3 || status.Health != DiscreteGpuHealth.Healthy, status);
        }

        uint? temp = TryReadNvmlTemperature();
        return (temp, temp is null, status);
    }

    private static List<string> EnumeratePresentPciDevices()
    {
        var list = new List<string>();
        uint flags = CM_GETIDLIST_FILTER_ENUMERATOR | CM_GETIDLIST_FILTER_PRESENT;
        uint cr = CM_Get_Device_ID_List_SizeW(out uint len, "PCI", flags);
        if (cr != CR_SUCCESS || len <= 1)
        {
            return list;
        }

        var buffer = new char[len];
        fixed (char* pBuf = buffer)
        {
            cr = CM_Get_Device_ID_ListW("PCI", pBuf, len, flags);
            if (cr != CR_SUCCESS)
            {
                return list;
            }
        }

        int start = 0;
        for (int i = 0; i < buffer.Length; i++)
        {
            if (buffer[i] != '\0')
            {
                continue;
            }

            if (i == start)
            {
                break;
            }

            list.Add(new string(buffer, start, i - start));
            start = i + 1;
        }

        return list;
    }

    private static bool TryGetDevNodeGuid(uint devInst, DEVPROPKEY key, out Guid guid)
    {
        guid = Guid.Empty;
        uint size = (uint)sizeof(Guid);
        Guid value = default;
        uint cr = CM_Get_DevNode_PropertyW(devInst, in key, out _, (byte*)&value, ref size, 0);
        if (cr != CR_SUCCESS || size < sizeof(Guid))
        {
            return false;
        }

        guid = value;
        return true;
    }

    private static string? TryGetDevNodeString(uint devInst, DEVPROPKEY key)
    {
        uint size = 0;
        _ = CM_Get_DevNode_PropertyW(devInst, in key, out _, null, ref size, 0);
        if (size < 2 || size > 4096)
        {
            return null;
        }

        var buf = new byte[size];
        fixed (byte* pBuf = buf)
        {
            uint cr = CM_Get_DevNode_PropertyW(devInst, in key, out _, pBuf, ref size, 0);
            if (cr != CR_SUCCESS)
            {
                return null;
            }

            return Marshal.PtrToStringUni((nint)pBuf)?.TrimEnd('\0');
        }
    }

    private static int TryGetPowerState(uint devInst)
    {
        uint size = 0;
        DEVPROPKEY key = DEVPKEY_Device_PowerData;
        _ = CM_Get_DevNode_PropertyW(devInst, in key, out _, null, ref size, 0);
        if (size < 8 || size > 1024)
        {
            return 0;
        }

        var buf = new byte[size];
        fixed (byte* pBuf = buf)
        {
            uint cr = CM_Get_DevNode_PropertyW(devInst, in key, out _, pBuf, ref size, 0);
            if (cr != CR_SUCCESS || size < 8)
            {
                return 0;
            }

            // CM_Power_Data_s: offset 0 = ULONG PD_Size, offset 4 = DEVICE_POWER_STATE PD_MostRecentPowerState
            return *(int*)(pBuf + 4);
        }
    }

    private static uint? TryReadNvmlTemperature()
    {
        string nvmlPath = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "nvml.dll");
        if (!NativeLibrary.TryLoad(nvmlPath, out nint handle))
        {
            return null;
        }

        try
        {
            if (!NativeLibrary.TryGetExport(handle, "nvmlInit_v2", out nint pInit) ||
                !NativeLibrary.TryGetExport(handle, "nvmlShutdown", out nint pShutdown) ||
                !NativeLibrary.TryGetExport(handle, "nvmlDeviceGetHandleByIndex_v2", out nint pGetHandle) ||
                !NativeLibrary.TryGetExport(handle, "nvmlDeviceGetTemperature", out nint pGetTemp))
            {
                return null;
            }

            var nvmlInit = (delegate* unmanaged[Cdecl]<int>)pInit;
            var nvmlShutdown = (delegate* unmanaged[Cdecl]<int>)pShutdown;
            var nvmlGetHandle = (delegate* unmanaged[Cdecl]<uint, nint*, int>)pGetHandle;
            var nvmlGetTemp = (delegate* unmanaged[Cdecl]<nint, int, uint*, int>)pGetTemp;

            if (nvmlInit() != 0)
            {
                return null;
            }

            try
            {
                nint device = 0;
                if (nvmlGetHandle(0, &device) != 0 || device == 0)
                {
                    return null;
                }

                uint temp = 0;
                return nvmlGetTemp(device, NVML_TEMPERATURE_GPU, &temp) == 0 ? temp : null;
            }
            finally
            {
                _ = nvmlShutdown();
            }
        }
        catch
        {
            return null;
        }
        finally
        {
            NativeLibrary.Free(handle);
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private readonly struct DEVPROPKEY(Guid fmtid, uint pid)
    {
        public readonly Guid fmtid = fmtid;
        public readonly uint pid = pid;
    }

    [DllImport("CfgMgr32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern uint CM_Get_Device_ID_List_SizeW(out uint pulLen, string pszFilter, uint ulFlags);

    [DllImport("CfgMgr32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern uint CM_Get_Device_ID_ListW(string pszFilter, char* Buffer, uint BufferLen, uint ulFlags);

    [DllImport("CfgMgr32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern uint CM_Locate_DevNodeW(out uint pdnDevInst, string pDeviceID, uint ulFlags);

    [DllImport("CfgMgr32.dll", ExactSpelling = true)]
    private static extern uint CM_Get_DevNode_Status(out uint pulStatus, out uint pulProblemNumber, uint dnDevInst, uint ulFlags);

    [DllImport("CfgMgr32.dll", ExactSpelling = true)]
    private static extern uint CM_Get_DevNode_PropertyW(
        uint dnDevInst,
        in DEVPROPKEY PropertyKey,
        out uint PropertyType,
        byte* PropertyBuffer,
        ref uint PropertyBufferSize,
        uint ulFlags);
}
