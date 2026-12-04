using System.Runtime.InteropServices;
using GamingBoxLite.Core.Models;

namespace GamingBoxLite.Core.Services;

/// <summary>
/// Queries and switches the internal laptop panel refresh rate via Win32 DisplayConfig
/// and ChangeDisplaySettingsExW, gracefully degrading when running without an active display.
/// </summary>
public static unsafe class DisplayRefreshService
{
    private const uint QDC_ONLY_ACTIVE_PATHS = 0x00000002;
    private const int ERROR_INSUFFICIENT_BUFFER = 122;

    private const int DISPLAYCONFIG_DEVICE_INFO_GET_SOURCE_NAME = 1;
    private const int DISPLAYCONFIG_DEVICE_INFO_GET_TARGET_NAME = 2;

    private const uint DISPLAYCONFIG_OUTPUT_TECHNOLOGY_LVDS = 6;
    private const uint DISPLAYCONFIG_OUTPUT_TECHNOLOGY_DISPLAYPORT_EMBEDDED = 11;
    private const uint DISPLAYCONFIG_OUTPUT_TECHNOLOGY_UDI_EMBEDDED = 13;
    private const uint DISPLAYCONFIG_OUTPUT_TECHNOLOGY_INTERNAL = 0x80000000;

    private const int ENUM_CURRENT_SETTINGS = -1;
    private const uint DM_DISPLAYFREQUENCY = 0x00400000;
    private const uint CDS_UPDATEREGISTRY = 0x00000001;
    private const int DISP_CHANGE_SUCCESSFUL = 0;

    public static DisplayRefreshStatus GetStatus()
    {
        string? deviceName = TryFindInternalDisplayViaDisplayConfig();
        if (string.IsNullOrWhiteSpace(deviceName))
        {
            return new DisplayRefreshStatus(false, string.Empty, 0, []);
        }

        DEVMODEW current = CreateDevMode();
        if (!EnumDisplaySettingsExW(deviceName, ENUM_CURRENT_SETTINGS, ref current, 0))
        {
            return new DisplayRefreshStatus(false, deviceName, 0, []);
        }

        IReadOnlyList<int> supported = NormalizeRefreshRates(EnumerateMatchingFrequencies(deviceName, in current));
        int currentHz = (int)current.dmDisplayFrequency;
        if (!supported.Contains(currentHz) && supported.Contains(currentHz + 1))
        {
            currentHz++;
        }

        return new DisplayRefreshStatus(supported.Count >= 2, deviceName, currentHz, supported);
    }

    public static bool SetRefreshRate(int targetHz)
    {
        if (targetHz <= 0)
        {
            return false;
        }

        string? deviceName = TryFindInternalDisplayViaDisplayConfig();
        if (string.IsNullOrWhiteSpace(deviceName))
        {
            return false;
        }

        DEVMODEW current = CreateDevMode();
        if (!EnumDisplaySettingsExW(deviceName, ENUM_CURRENT_SETTINGS, ref current, 0))
        {
            return false;
        }

        List<int> rawFrequencies = EnumerateMatchingFrequencies(deviceName, in current);
        int matchedRawHz = 0;
        if (rawFrequencies.Contains(targetHz))
        {
            matchedRawHz = targetHz;
        }
        else if (rawFrequencies.Contains(targetHz - 1))
        {
            matchedRawHz = targetHz - 1;
        }

        if (matchedRawHz <= 0)
        {
            return false;
        }

        if ((int)current.dmDisplayFrequency == matchedRawHz)
        {
            return true;
        }

        current.dmDisplayFrequency = (uint)matchedRawHz;
        current.dmFields = DM_DISPLAYFREQUENCY;
        return ChangeDisplaySettingsExW(deviceName, ref current, 0, CDS_UPDATEREGISTRY, 0) == DISP_CHANGE_SUCCESSFUL;
    }

    public static int? CycleRefreshRate()
    {
        DisplayRefreshStatus status = GetStatus();
        int? nextHz = SelectNextRefreshRate(status.SupportedHz, status.CurrentHz);
        if (nextHz is not int target)
        {
            return null;
        }

        return SetRefreshRate(target) ? target : null;
    }

    public static IReadOnlyList<int> NormalizeRefreshRates(IEnumerable<int> rawRates)
    {
        ArgumentNullException.ThrowIfNull(rawRates);

        var distinct = rawRates
            .Where(hz => hz >= 48)
            .Distinct()
            .Order()
            .ToList();

        // Collapse fractional NTSC pairs (e.g., 59/60 or 143/144) to the canonical integer rate.
        var filtered = new List<int>(distinct.Count);
        foreach (int hz in distinct)
        {
            if (distinct.Contains(hz + 1))
            {
                continue;
            }

            filtered.Add(hz);
        }

        return filtered;
    }

    public static int? SelectNextRefreshRate(IReadOnlyList<int> supportedHz, int currentHz)
    {
        ArgumentNullException.ThrowIfNull(supportedHz);

        if (supportedHz.Count < 2)
        {
            return null;
        }

        for (int i = 0; i < supportedHz.Count; i++)
        {
            if (Math.Abs(supportedHz[i] - currentHz) <= 1)
            {
                return supportedHz[(i + 1) % supportedHz.Count];
            }
        }

        return supportedHz[^1];
    }

    private static string? TryFindInternalDisplayViaDisplayConfig()
    {
        uint pathCount = 0;
        uint modeCount = 0;
        DISPLAYCONFIG_PATH_INFO[]? paths = null;

        for (int attempt = 0; attempt < 2; attempt++)
        {
            int sizeErr = GetDisplayConfigBufferSizes(QDC_ONLY_ACTIVE_PATHS, out pathCount, out modeCount);
            if (sizeErr != 0 || pathCount == 0 || modeCount == 0)
            {
                return null;
            }

            paths = new DISPLAYCONFIG_PATH_INFO[pathCount];
            var modes = new DISPLAYCONFIG_MODE_INFO[modeCount];
            fixed (DISPLAYCONFIG_PATH_INFO* pPaths = paths)
            fixed (DISPLAYCONFIG_MODE_INFO* pModes = modes)
            {
                int queryErr = QueryDisplayConfig(
                    QDC_ONLY_ACTIVE_PATHS,
                    ref pathCount,
                    pPaths,
                    ref modeCount,
                    pModes,
                    nint.Zero);

                if (queryErr == 0)
                {
                    break;
                }

                paths = null;
                if (queryErr != ERROR_INSUFFICIENT_BUFFER)
                {
                    return null;
                }
            }
        }

        if (paths is null)
        {
            return null;
        }

        int activeCount = (int)Math.Min(pathCount, (uint)paths.Length);
        for (int i = 0; i < activeCount; i++)
        {
            DISPLAYCONFIG_PATH_INFO path = paths[i];
            uint outputTech = path.targetInfo.outputTechnology;

            var targetName = new DISPLAYCONFIG_TARGET_DEVICE_NAME();
            targetName.header.type = DISPLAYCONFIG_DEVICE_INFO_GET_TARGET_NAME;
            targetName.header.size = (uint)sizeof(DISPLAYCONFIG_TARGET_DEVICE_NAME);
            targetName.header.adapterId = path.targetInfo.adapterId;
            targetName.header.id = path.targetInfo.id;

            if (DisplayConfigGetDeviceInfo(ref targetName.header) == 0)
            {
                outputTech = targetName.outputTechnology;
            }

            if (!IsInternalOutputTechnology(outputTech))
            {
                continue;
            }

            var sourceName = new DISPLAYCONFIG_SOURCE_DEVICE_NAME();
            sourceName.header.type = DISPLAYCONFIG_DEVICE_INFO_GET_SOURCE_NAME;
            sourceName.header.size = (uint)sizeof(DISPLAYCONFIG_SOURCE_DEVICE_NAME);
            sourceName.header.adapterId = path.sourceInfo.adapterId;
            sourceName.header.id = path.sourceInfo.id;

            if (DisplayConfigGetDeviceInfo(ref sourceName.header) == 0)
            {
                string gdiName = ReadFixedString(sourceName.viewGdiDeviceName, 32);
                if (!string.IsNullOrWhiteSpace(gdiName))
                {
                    return gdiName;
                }
            }
        }

        return null;
    }

    private static bool IsInternalOutputTechnology(uint outputTechnology) =>
        outputTechnology is DISPLAYCONFIG_OUTPUT_TECHNOLOGY_INTERNAL
            or DISPLAYCONFIG_OUTPUT_TECHNOLOGY_DISPLAYPORT_EMBEDDED
            or DISPLAYCONFIG_OUTPUT_TECHNOLOGY_LVDS
            or DISPLAYCONFIG_OUTPUT_TECHNOLOGY_UDI_EMBEDDED;

    private static List<int> EnumerateMatchingFrequencies(string deviceName, in DEVMODEW reference)
    {
        var rates = new List<int>();
        DEVMODEW probe = CreateDevMode();
        int modeIdx = 0;
        while (EnumDisplaySettingsExW(deviceName, modeIdx++, ref probe, 0))
        {
            if (probe.dmPelsWidth == reference.dmPelsWidth &&
                probe.dmPelsHeight == reference.dmPelsHeight &&
                probe.dmBitsPerPel == reference.dmBitsPerPel &&
                probe.dmDisplayOrientation == reference.dmDisplayOrientation &&
                probe.dmDisplayFrequency > 0)
            {
                rates.Add((int)probe.dmDisplayFrequency);
            }
        }

        return rates;
    }

    private static DEVMODEW CreateDevMode() =>
        new() { dmSize = (ushort)sizeof(DEVMODEW) };

    private static string ReadFixedString(char* ptr, int maxChars)
    {
        var span = new ReadOnlySpan<char>(ptr, maxChars);
        int nul = span.IndexOf('\0');
        return (nul >= 0 ? span[..nul] : span).ToString();
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct LUID
    {
        public uint LowPart;
        public int HighPart;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct DISPLAYCONFIG_RATIONAL
    {
        public uint Numerator;
        public uint Denominator;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct DISPLAYCONFIG_PATH_SOURCE_INFO
    {
        public LUID adapterId;
        public uint id;
        public uint modeInfoIdx;
        public uint statusFlags;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct DISPLAYCONFIG_PATH_TARGET_INFO
    {
        public LUID adapterId;
        public uint id;
        public uint modeInfoIdx;
        public uint outputTechnology;
        public uint rotation;
        public uint scaling;
        public DISPLAYCONFIG_RATIONAL refreshRate;
        public uint scanLineOrdering;
        public int targetAvailable;
        public uint statusFlags;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct DISPLAYCONFIG_PATH_INFO
    {
        public DISPLAYCONFIG_PATH_SOURCE_INFO sourceInfo;
        public DISPLAYCONFIG_PATH_TARGET_INFO targetInfo;
        public uint flags;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct DISPLAYCONFIG_MODE_INFO
    {
        public uint infoType;
        public uint id;
        public LUID adapterId;
        public ulong payload0;
        public ulong payload1;
        public ulong payload2;
        public ulong payload3;
        public ulong payload4;
        public ulong payload5;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct DISPLAYCONFIG_DEVICE_INFO_HEADER
    {
        public int type;
        public uint size;
        public LUID adapterId;
        public uint id;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct DISPLAYCONFIG_SOURCE_DEVICE_NAME
    {
        public DISPLAYCONFIG_DEVICE_INFO_HEADER header;
        public fixed char viewGdiDeviceName[32];
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct DISPLAYCONFIG_TARGET_DEVICE_NAME
    {
        public DISPLAYCONFIG_DEVICE_INFO_HEADER header;
        public uint flags;
        public uint outputTechnology;
        public ushort edidManufactureId;
        public ushort edidProductCodeId;
        public uint connectorInstance;
        public fixed char monitorFriendlyDeviceName[64];
        public fixed char monitorDevicePath[128];
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct DEVMODEW
    {
        public fixed char dmDeviceName[32];
        public ushort dmSpecVersion;
        public ushort dmDriverVersion;
        public ushort dmSize;
        public ushort dmDriverExtra;
        public uint dmFields;
        public int dmPositionX;
        public int dmPositionY;
        public uint dmDisplayOrientation;
        public uint dmDisplayFixedOutput;
        public short dmColor;
        public short dmDuplex;
        public short dmYResolution;
        public short dmTTOption;
        public short dmCollate;
        public fixed char dmFormName[32];
        public ushort dmLogPixels;
        public uint dmBitsPerPel;
        public uint dmPelsWidth;
        public uint dmPelsHeight;
        public uint dmDisplayFlags;
        public uint dmDisplayFrequency;
        public uint dmICMMethod;
        public uint dmICMIntent;
        public uint dmMediaType;
        public uint dmDitherType;
        public uint dmReserved1;
        public uint dmReserved2;
        public uint dmPanningWidth;
        public uint dmPanningHeight;
    }

    [DllImport("user32.dll", ExactSpelling = true)]
    private static extern int GetDisplayConfigBufferSizes(
        uint flags,
        out uint numPathArrayElements,
        out uint numModeInfoArrayElements);

    [DllImport("user32.dll", ExactSpelling = true)]
    private static extern int QueryDisplayConfig(
        uint flags,
        ref uint numPathArrayElements,
        DISPLAYCONFIG_PATH_INFO* pathArray,
        ref uint numModeInfoArrayElements,
        DISPLAYCONFIG_MODE_INFO* modeInfoArray,
        nint currentTopologyId);

    [DllImport("user32.dll", ExactSpelling = true)]
    private static extern int DisplayConfigGetDeviceInfo(ref DISPLAYCONFIG_DEVICE_INFO_HEADER requestPacket);

    [DllImport("user32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern bool EnumDisplaySettingsExW(
        string lpszDeviceName,
        int iModeNum,
        ref DEVMODEW lpDevMode,
        uint dwFlags);

    [DllImport("user32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern int ChangeDisplaySettingsExW(
        string lpszDeviceName,
        ref DEVMODEW lpDevMode,
        nint hwnd,
        uint dwflags,
        nint lParam);
}
