using System.Buffers.Binary;
using GamingBoxLite.Core.Models;

namespace GamingBoxLite.Core.Hardware;

/// <summary>
/// Encodes and decodes 32-byte little-endian MIFS WMI buffers and 8-byte HID_EVENT20 payloads
/// matching Inventec WMI firmware protocol on TIMI A7S (TM2037).
/// </summary>
public static class MifsPacketCodec
{
    public const int BufferLength = 32;
    public const int MinResponseLength = 22;

    public const ushort OpGet = 0xFA00;
    public const ushort OpSet = 0xFB00;
    public const ushort OpSuccess = 0x8000;
    public const ushort OpUnsupported = 0xE000;

    public const ushort FuncPerformanceMode = 0x0800;
    public const ushort FuncFanAndThermal = 0x0900;
    public const ushort FuncHardwareSwitch = 0x0A00;
    public const ushort FuncGraphicMode = 0x0B00;

    public const ushort SwitchTouchpad = 0x0000;
    public const ushort SwitchFnLock = 0x0001;
    public const ushort SwitchWinKey = 0x0002;
    public const ushort SwitchDownKey = 0x0004;

    public static byte[] BuildGetPerformanceMode() => BuildPacket(OpGet, FuncPerformanceMode);

    public static byte[] BuildSetPerformanceMode(PerformanceMode mode)
    {
        if (!Enum.IsDefined(mode))
        {
            throw new ArgumentOutOfRangeException(nameof(mode));
        }

        return BuildPacket(OpSet, FuncPerformanceMode, (ushort)mode);
    }

    public static bool TryParsePerformanceMode(ReadOnlySpan<byte> buffer, out PerformanceMode mode)
    {
        mode = PerformanceMode.Balance;
        if (!HasValidHeader(buffer, FuncPerformanceMode))
        {
            return false;
        }

        ushort raw = BinaryPrimitives.ReadUInt16LittleEndian(buffer.Slice(4, 2));
        return TryMapPerformanceMode(raw, out mode);
    }

    public static byte[] BuildGetFanAndThermal() => BuildPacket(OpGet, FuncFanAndThermal);

    public static bool TryParseFanAndThermal(
        ReadOnlySpan<byte> buffer,
        out ushort cpuRpm,
        out uint gpuRpm,
        out uint cpuTempC,
        out uint rawAuxValue)
    {
        cpuRpm = 0;
        gpuRpm = 0;
        cpuTempC = 0;
        rawAuxValue = 0;

        if (!HasValidHeader(buffer, FuncFanAndThermal))
        {
            return false;
        }

        cpuRpm = BinaryPrimitives.ReadUInt16LittleEndian(buffer.Slice(4, 2));
        gpuRpm = BinaryPrimitives.ReadUInt32LittleEndian(buffer.Slice(6, 4));
        cpuTempC = BinaryPrimitives.ReadUInt32LittleEndian(buffer.Slice(10, 4));
        rawAuxValue = BinaryPrimitives.ReadUInt32LittleEndian(buffer.Slice(14, 4));
        return true;
    }

    public static byte[] BuildGetHardwareSwitch(ushort subId) =>
        BuildPacket(OpGet, FuncHardwareSwitch, subId);

    public static byte[] BuildSetTouchpadEnabled(bool enabled) =>
        BuildPacket(OpSet, FuncHardwareSwitch, SwitchTouchpad, enabled ? 0u : 1u);

    public static byte[] BuildSetFnKeyLocked(bool locked) =>
        BuildPacket(OpSet, FuncHardwareSwitch, SwitchFnLock, locked ? 1u : 0u);

    public static byte[] BuildSetWinKeyLocked(bool locked) =>
        BuildPacket(OpSet, FuncHardwareSwitch, SwitchWinKey, locked ? 1u : 0u);

    public static byte[] BuildSetDownKeyMode(DownKeyMode mode)
    {
        if (mode is not (DownKeyMode.ModeB or DownKeyMode.ModeA))
        {
            throw new ArgumentOutOfRangeException(nameof(mode), "Only ModeA (1) or ModeB (0) can be written.");
        }

        return BuildPacket(OpSet, FuncHardwareSwitch, SwitchDownKey, (uint)mode);
    }

    public static bool TryParseHardwareSwitchRaw(ReadOnlySpan<byte> buffer, ushort expectedSubId, out uint rawValue)
    {
        rawValue = 0;
        if (!HasValidHeader(buffer, FuncHardwareSwitch))
        {
            return false;
        }

        ushort subId = BinaryPrimitives.ReadUInt16LittleEndian(buffer.Slice(4, 2));
        if (subId != expectedSubId)
        {
            return false;
        }

        rawValue = BinaryPrimitives.ReadUInt32LittleEndian(buffer.Slice(6, 4));
        return true;
    }

    public static bool TryParseTouchpadEnabled(ReadOnlySpan<byte> buffer, out bool enabled)
    {
        enabled = false;
        if (!TryParseHardwareSwitchRaw(buffer, SwitchTouchpad, out uint raw))
        {
            return false;
        }

        enabled = raw == 0;
        return true;
    }

    public static bool TryParseFnKeyLocked(ReadOnlySpan<byte> buffer, out bool locked)
    {
        locked = false;
        if (!TryParseHardwareSwitchRaw(buffer, SwitchFnLock, out uint raw))
        {
            return false;
        }

        locked = raw == 1;
        return true;
    }

    public static bool TryParseWinKeyLocked(ReadOnlySpan<byte> buffer, out bool locked)
    {
        locked = false;
        if (!TryParseHardwareSwitchRaw(buffer, SwitchWinKey, out uint raw))
        {
            return false;
        }

        locked = raw == 1;
        return true;
    }

    public static bool TryParseDownKeyMode(ReadOnlySpan<byte> buffer, out DownKeyMode mode)
    {
        mode = DownKeyMode.Unsupported;
        if (buffer.Length >= MinResponseLength &&
            BinaryPrimitives.ReadUInt16LittleEndian(buffer.Slice(0, 2)) == OpUnsupported)
        {
            return true;
        }

        if (!TryParseHardwareSwitchRaw(buffer, SwitchDownKey, out uint raw))
        {
            return false;
        }

        mode = raw switch
        {
            0 => DownKeyMode.ModeB,
            1 => DownKeyMode.ModeA,
            _ => DownKeyMode.Unsupported
        };
        return true;
    }

    public static byte[] BuildGetGraphicMode() => BuildPacket(OpGet, FuncGraphicMode);

    public static byte[] BuildSetGraphicMode(GraphicMode mode)
    {
        if (!Enum.IsDefined(mode))
        {
            throw new ArgumentOutOfRangeException(nameof(mode));
        }

        return BuildPacket(OpSet, FuncGraphicMode, (ushort)mode);
    }

    public static bool TryParseGraphicMode(ReadOnlySpan<byte> buffer, out GraphicMode mode)
    {
        mode = GraphicMode.Hybrid;
        if (!HasValidHeader(buffer, FuncGraphicMode))
        {
            return false;
        }

        ushort raw = BinaryPrimitives.ReadUInt16LittleEndian(buffer.Slice(4, 2));
        if (raw > (ushort)GraphicMode.DiscreteOnly)
        {
            return false;
        }

        mode = (GraphicMode)raw;
        return true;
    }

    public static bool TryParseHidEvent(ReadOnlySpan<byte> eventDetail, out HidHotkeyEvent? hotkeyEvent)
    {
        hotkeyEvent = null;
        if (eventDetail.Length < 3)
        {
            return false;
        }

        byte category = eventDetail[0];
        byte cmd = eventDetail[1];
        byte val = eventDetail[2];

        if (category == 0x01)
        {
            switch (cmd)
            {
                case 0x02:
                    hotkeyEvent = new HidHotkeyEvent(HidHotkeyType.SnippingKeyPressed, cmd, val);
                    return true;

                case 0x05 when val == 0x80:
                    hotkeyEvent = new HidHotkeyEvent(
                        HidHotkeyType.KeyboardBacklightChanged,
                        cmd,
                        val,
                        IsBacklightAuto: true);
                    return true;

                case 0x05 when val <= 0x0A:
                    hotkeyEvent = new HidHotkeyEvent(
                        HidHotkeyType.KeyboardBacklightChanged,
                        cmd,
                        val,
                        BacklightLevel: val);
                    return true;

                case 0x06:
                    hotkeyEvent = new HidHotkeyEvent(
                        HidHotkeyType.TouchpadToggled,
                        cmd,
                        val,
                        BoolState: val == 1);
                    return true;

                case 0x07:
                    hotkeyEvent = new HidHotkeyEvent(
                        HidHotkeyType.FnLockToggled,
                        cmd,
                        val,
                        BoolState: val == 1);
                    return true;

                case 0x09:
                    hotkeyEvent = new HidHotkeyEvent(
                        HidHotkeyType.CapsLockChanged,
                        cmd,
                        val,
                        BoolState: val == 1);
                    return true;

                case 0x0A:
                    hotkeyEvent = new HidHotkeyEvent(HidHotkeyType.GamingBoxKeyPressed, cmd, val);
                    return true;

                case 0x0B:
                    hotkeyEvent = new HidHotkeyEvent(HidHotkeyType.CalculatorKeyPressed, cmd, val);
                    return true;

                case 0x0D:
                    hotkeyEvent = new HidHotkeyEvent(
                        HidHotkeyType.NumLockChanged,
                        cmd,
                        val,
                        BoolState: val == 1);
                    return true;

                case 0x16 when TryMapPerformanceMode(val, out PerformanceMode parsedMode):
                    hotkeyEvent = new HidHotkeyEvent(
                        HidHotkeyType.PerformanceModeChanged,
                        cmd,
                        val,
                        PerformanceMode: parsedMode);
                    return true;

                case 0x17:
                    hotkeyEvent = new HidHotkeyEvent(HidHotkeyType.WinKeyBlockedNotification, cmd, val);
                    return true;

                case 0x18:
                case 0x19:
                    hotkeyEvent = new HidHotkeyEvent(HidHotkeyType.ScreenSaverKeyPressed, cmd, val);
                    return true;

                case 0x1A:
                    hotkeyEvent = new HidHotkeyEvent(HidHotkeyType.DisplayRefreshRateHotkey, cmd, val);
                    return true;

                default:
                    return false;
            }
        }

        if (category == 0x04)
        {
            switch (cmd)
            {
                case 0x01 when val == 0x01:
                    hotkeyEvent = new HidHotkeyEvent(HidHotkeyType.ChargerWrongSocketWarning, cmd, val);
                    return true;

                case 0x01 when val == 0x02:
                    hotkeyEvent = new HidHotkeyEvent(HidHotkeyType.ChargerLowPowerWarning, cmd, val);
                    return true;

                case 0x02:
                    hotkeyEvent = new HidHotkeyEvent(HidHotkeyType.AudioJackWarning, cmd, val);
                    return true;

                default:
                    return false;
            }
        }

        return false;
    }

    public static string ToHexString(ReadOnlySpan<byte> buffer) => Convert.ToHexString(buffer);

    private static byte[] BuildPacket(ushort opCode, ushort funcId, ushort arg0 = 0, uint arg1 = 0)
    {
        var buffer = new byte[BufferLength];
        BinaryPrimitives.WriteUInt16LittleEndian(buffer.AsSpan(0, 2), opCode);
        BinaryPrimitives.WriteUInt16LittleEndian(buffer.AsSpan(2, 2), funcId);
        BinaryPrimitives.WriteUInt16LittleEndian(buffer.AsSpan(4, 2), arg0);
        BinaryPrimitives.WriteUInt32LittleEndian(buffer.AsSpan(6, 4), arg1);
        return buffer;
    }

    /// <summary>
    /// Validates a SET command response header. Some firmware handlers (such as SET 0x0800 and
    /// SET 0x0B00 in RMGCZ6T0P0909) write SGER=0x8000 while leaving FUTR=0x0000.
    /// </summary>
    public static bool HasValidSetHeader(ReadOnlySpan<byte> buffer, ushort expectedFuncId)
    {
        if (buffer.Length < MinResponseLength)
        {
            return false;
        }

        ushort op = BinaryPrimitives.ReadUInt16LittleEndian(buffer.Slice(0, 2));
        ushort func = BinaryPrimitives.ReadUInt16LittleEndian(buffer.Slice(2, 2));
        return op == OpSuccess && (func == expectedFuncId || func == 0);
    }

    private static bool TryMapPerformanceMode(uint raw, out PerformanceMode mode)
    {
        switch (raw)
        {
            case 0:
            case 3:
                mode = PerformanceMode.Turbo;
                return true;
            case 1:
                mode = PerformanceMode.Balance;
                return true;
            case 2:
                mode = PerformanceMode.Quiet;
                return true;
            default:
                mode = PerformanceMode.Balance;
                return false;
        }
    }

    private static bool HasValidHeader(ReadOnlySpan<byte> buffer, ushort expectedFuncId)
    {
        if (buffer.Length < MinResponseLength)
        {
            return false;
        }

        ushort op = BinaryPrimitives.ReadUInt16LittleEndian(buffer.Slice(0, 2));
        ushort func = BinaryPrimitives.ReadUInt16LittleEndian(buffer.Slice(2, 2));
        return op == OpSuccess && func == expectedFuncId;
    }
}
