using System.Buffers.Binary;
using System.Xml.Linq;
using GamingBoxLite.Core.Hardware;
using GamingBoxLite.Core.Models;
using GamingBoxLite.Core.Services;

int passed = 0;
int failed = 0;

void Assert(bool condition, string name)
{
    if (condition)
    {
        passed++;
        Console.WriteLine($"[PASS] {name}");
    }
    else
    {
        failed++;
        Console.WriteLine($"[FAIL] {name}");
    }
}

byte[] MakeSuccessResponse(ushort funcId, ushort arg0 = 0, uint arg1 = 0, uint arg2 = 0, uint arg3 = 0)
{
    var buf = new byte[32];
    BinaryPrimitives.WriteUInt16LittleEndian(buf.AsSpan(0, 2), MifsPacketCodec.OpSuccess);
    BinaryPrimitives.WriteUInt16LittleEndian(buf.AsSpan(2, 2), funcId);
    BinaryPrimitives.WriteUInt16LittleEndian(buf.AsSpan(4, 2), arg0);
    BinaryPrimitives.WriteUInt32LittleEndian(buf.AsSpan(6, 4), arg1);
    BinaryPrimitives.WriteUInt32LittleEndian(buf.AsSpan(10, 4), arg2);
    BinaryPrimitives.WriteUInt32LittleEndian(buf.AsSpan(14, 4), arg3);
    return buf;
}

// 1. Performance Mode (0x0800)
byte[] getPerf = MifsPacketCodec.BuildGetPerformanceMode();
Assert(getPerf.Length == 32 && getPerf[0] == 0x00 && getPerf[1] == 0xFA && getPerf[2] == 0x00 && getPerf[3] == 0x08,
    "0x0800 GET packet bytes");

foreach (PerformanceMode mode in new[] { PerformanceMode.Turbo, PerformanceMode.Balance, PerformanceMode.Quiet })
{
    byte[] setPerf = MifsPacketCodec.BuildSetPerformanceMode(mode);
    Assert(setPerf[0] == 0x00 && setPerf[1] == 0xFB && setPerf[2] == 0x00 && setPerf[3] == 0x08 &&
           BinaryPrimitives.ReadUInt16LittleEndian(setPerf.AsSpan(4, 2)) == (ushort)mode,
        $"0x0800 SET {mode}");

    byte[] resp = MakeSuccessResponse(MifsPacketCodec.FuncPerformanceMode, (ushort)mode);
    Assert(MifsPacketCodec.TryParsePerformanceMode(resp, out PerformanceMode parsed) && parsed == mode,
        $"0x0800 Parse {mode}");
}

Assert(MifsPacketCodec.TryParsePerformanceMode(MakeSuccessResponse(MifsPacketCodec.FuncPerformanceMode, 3), out PerformanceMode parsedTurbo3) &&
       parsedTurbo3 == PerformanceMode.Turbo,
    "0x0800 Parse raw=3 -> Turbo (RMGCZ6T0P0909 BIOS quirk)");
Assert(!MifsPacketCodec.TryParsePerformanceMode(MakeSuccessResponse(MifsPacketCodec.FuncPerformanceMode, 4), out _),
    "0x0800 Reject invalid mode raw=4");

Assert(MifsPacketCodec.HasValidSetHeader(MakeSuccessResponse(MifsPacketCodec.FuncPerformanceMode), MifsPacketCodec.FuncPerformanceMode),
    "HasValidSetHeader exact FuncId -> true");
Assert(MifsPacketCodec.HasValidSetHeader(MakeSuccessResponse(0x0000), MifsPacketCodec.FuncPerformanceMode),
    "HasValidSetHeader FUTR=0x0000 for 0x0800 -> true");
Assert(MifsPacketCodec.HasValidSetHeader(MakeSuccessResponse(0x0000), MifsPacketCodec.FuncGraphicMode),
    "HasValidSetHeader FUTR=0x0000 for 0x0B00 -> true");
Assert(!MifsPacketCodec.HasValidSetHeader(MakeSuccessResponse(MifsPacketCodec.FuncHardwareSwitch), MifsPacketCodec.FuncPerformanceMode),
    "HasValidSetHeader mismatched non-zero FuncId -> false");
byte[] errResp = new byte[32];
BinaryPrimitives.WriteUInt16LittleEndian(errResp.AsSpan(0, 2), 0xE000);
Assert(!MifsPacketCodec.HasValidSetHeader(errResp, MifsPacketCodec.FuncPerformanceMode),
    "HasValidSetHeader error OpCode 0xE000 -> false");

// 2. Fan & Thermal (0x0900)
byte[] getFan = MifsPacketCodec.BuildGetFanAndThermal();
Assert(getFan[0] == 0x00 && getFan[1] == 0xFA && getFan[2] == 0x00 && getFan[3] == 0x09,
    "0x0900 GET packet bytes");

byte[] fanResp = MakeSuccessResponse(MifsPacketCodec.FuncFanAndThermal, arg0: 3450, arg1: 3600, arg2: 67, arg3: 0x12);
Assert(MifsPacketCodec.TryParseFanAndThermal(fanResp, out ushort cpuRpm, out uint gpuRpm, out uint cpuTemp, out uint aux) &&
       cpuRpm == 3450 && gpuRpm == 3600 && cpuTemp == 67 && aux == 0x12,
    "0x0900 Parse RPM/Temp/Aux");

// 3. Hardware Switches (0x0A00) including inverted polarity for Touchpad & WinKey
byte[] tpOn = MifsPacketCodec.BuildSetTouchpadEnabled(true);
Assert(BinaryPrimitives.ReadUInt16LittleEndian(tpOn.AsSpan(4, 2)) == 0 &&
       BinaryPrimitives.ReadUInt32LittleEndian(tpOn.AsSpan(6, 4)) == 0,
    "0x0A00/0 Touchpad enable encodes raw=0");

byte[] tpOff = MifsPacketCodec.BuildSetTouchpadEnabled(false);
Assert(BinaryPrimitives.ReadUInt16LittleEndian(tpOff.AsSpan(4, 2)) == 0 &&
       BinaryPrimitives.ReadUInt32LittleEndian(tpOff.AsSpan(6, 4)) == 1,
    "0x0A00/0 Touchpad disable encodes raw=1");

Assert(MifsPacketCodec.TryParseTouchpadEnabled(MakeSuccessResponse(0x0A00, 0, 0), out bool tp1) && tp1,
    "0x0A00/0 Touchpad raw=0 -> true");
Assert(MifsPacketCodec.TryParseTouchpadEnabled(MakeSuccessResponse(0x0A00, 0, 1), out bool tp2) && !tp2,
    "0x0A00/0 Touchpad raw=1 -> false");

byte[] fnLock = MifsPacketCodec.BuildSetFnKeyLocked(true);
Assert(BinaryPrimitives.ReadUInt16LittleEndian(fnLock.AsSpan(4, 2)) == 1 &&
       BinaryPrimitives.ReadUInt32LittleEndian(fnLock.AsSpan(6, 4)) == 1,
    "0x0A00/1 FnLock true encodes raw=1");
Assert(MifsPacketCodec.TryParseFnKeyLocked(MakeSuccessResponse(0x0A00, 1, 1), out bool fn1) && fn1,
    "0x0A00/1 FnLock raw=1 -> true");
Assert(MifsPacketCodec.TryParseFnKeyLocked(MakeSuccessResponse(0x0A00, 1, 0), out bool fn2) && !fn2,
    "0x0A00/1 FnLock raw=0 -> false");

byte[] winLock = MifsPacketCodec.BuildSetWinKeyLocked(true);
Assert(BinaryPrimitives.ReadUInt16LittleEndian(winLock.AsSpan(4, 2)) == 2 &&
       BinaryPrimitives.ReadUInt32LittleEndian(winLock.AsSpan(6, 4)) == 1,
    "0x0A00/2 WinKey lock encodes raw=1");
Assert(MifsPacketCodec.TryParseWinKeyLocked(MakeSuccessResponse(0x0A00, 2, 1), out bool wk1) && wk1,
    "0x0A00/2 WinKey raw=1 -> locked=true");
Assert(MifsPacketCodec.TryParseWinKeyLocked(MakeSuccessResponse(0x0A00, 2, 0), out bool wk2) && !wk2,
    "0x0A00/2 WinKey raw=0 -> locked=false");

Assert(MifsPacketCodec.TryParseDownKeyMode(MakeSuccessResponse(0x0A00, 4, 0), out DownKeyMode dm0) && dm0 == DownKeyMode.ModeB,
    "0x0A00/4 DownKey raw=0 -> ModeB");
Assert(MifsPacketCodec.TryParseDownKeyMode(MakeSuccessResponse(0x0A00, 4, 1), out DownKeyMode dm1) && dm1 == DownKeyMode.ModeA,
    "0x0A00/4 DownKey raw=1 -> ModeA");
Assert(MifsPacketCodec.TryParseDownKeyMode(MakeSuccessResponse(0x0A00, 4, 2), out DownKeyMode dm2) && dm2 == DownKeyMode.Unsupported,
    "0x0A00/4 DownKey raw=2 -> Unsupported");

// 4. Graphic Mode / MUX Switch (0x0B00)
byte[] setMux = MifsPacketCodec.BuildSetGraphicMode(GraphicMode.DiscreteOnly);
Assert(setMux[0] == 0x00 && setMux[1] == 0xFB && setMux[2] == 0x00 && setMux[3] == 0x0B &&
       BinaryPrimitives.ReadUInt16LittleEndian(setMux.AsSpan(4, 2)) == 1,
    "0x0B00 SET DiscreteOnly");
Assert(MifsPacketCodec.TryParseGraphicMode(MakeSuccessResponse(0x0B00, 0), out GraphicMode gm0) && gm0 == GraphicMode.Hybrid,
    "0x0B00 Parse Hybrid");
Assert(MifsPacketCodec.TryParseGraphicMode(MakeSuccessResponse(0x0B00, 1), out GraphicMode gm1) && gm1 == GraphicMode.DiscreteOnly,
    "0x0B00 Parse DiscreteOnly");

// 5. HID_EVENT20
Assert(MifsPacketCodec.TryParseHidEvent([0x01, 0x16, 0x00, 0, 0, 0, 0, 0], out HidHotkeyEvent? evPerf) &&
       evPerf is { Type: HidHotkeyType.PerformanceModeChanged, PerformanceMode: PerformanceMode.Turbo },
    "HID_EVENT20 0x16 Turbo (0x00)");
Assert(MifsPacketCodec.TryParseHidEvent([0x01, 0x16, 0x03, 0, 0, 0, 0, 0], out HidHotkeyEvent? evPerf3) &&
       evPerf3 is { Type: HidHotkeyType.PerformanceModeChanged, PerformanceMode: PerformanceMode.Turbo },
    "HID_EVENT20 0x16 Turbo (0x03)");
Assert(!MifsPacketCodec.TryParseHidEvent([0x01, 0x16, 0x04, 0, 0, 0, 0, 0], out _),
    "HID_EVENT20 0x16 reject 0x04");
Assert(MifsPacketCodec.TryParseHidEvent([0x01, 0x06, 0x01, 0, 0, 0, 0, 0], out HidHotkeyEvent? evTp) &&
       evTp is { Type: HidHotkeyType.TouchpadToggled, BoolState: true },
    "HID_EVENT20 0x06 Touchpad");
Assert(MifsPacketCodec.TryParseHidEvent([0x01, 0x07, 0x01, 0, 0, 0, 0, 0], out HidHotkeyEvent? evFn) &&
       evFn is { Type: HidHotkeyType.FnLockToggled, BoolState: true },
    "HID_EVENT20 0x07 FnLock");
Assert(MifsPacketCodec.TryParseHidEvent([0x01, 0x02, 0x00, 0, 0, 0, 0, 0], out HidHotkeyEvent? evSnip) &&
       evSnip is { Type: HidHotkeyType.SnippingKeyPressed },
    "HID_EVENT20 0x02 Snipping key");
Assert(MifsPacketCodec.TryParseHidEvent([0x01, 0x05, 0x00, 0, 0, 0, 0, 0], out HidHotkeyEvent? evBk0) &&
       evBk0 is { Type: HidHotkeyType.KeyboardBacklightChanged, BacklightLevel: 0, IsBacklightAuto: false },
    "HID_EVENT20 0x05 Keyboard backlight Off (0)");
Assert(MifsPacketCodec.TryParseHidEvent([0x01, 0x05, 0x05, 0, 0, 0, 0, 0], out HidHotkeyEvent? evBk5) &&
       evBk5 is { Type: HidHotkeyType.KeyboardBacklightChanged, BacklightLevel: 5, IsBacklightAuto: false },
    "HID_EVENT20 0x05 Keyboard backlight Level 5");
Assert(MifsPacketCodec.TryParseHidEvent([0x01, 0x05, 0x0A, 0, 0, 0, 0, 0], out HidHotkeyEvent? evBk10) &&
       evBk10 is { Type: HidHotkeyType.KeyboardBacklightChanged, BacklightLevel: 10, IsBacklightAuto: false },
    "HID_EVENT20 0x05 Keyboard backlight Level 10");
Assert(MifsPacketCodec.TryParseHidEvent([0x01, 0x05, 0x80, 0, 0, 0, 0, 0], out HidHotkeyEvent? evBkAuto) &&
       evBkAuto is { Type: HidHotkeyType.KeyboardBacklightChanged, BacklightLevel: null, IsBacklightAuto: true },
    "HID_EVENT20 0x05 Keyboard backlight Auto (0x80)");
Assert(!MifsPacketCodec.TryParseHidEvent([0x01, 0x05, 0x0B, 0, 0, 0, 0, 0], out _),
    "HID_EVENT20 0x05 reject invalid backlight level 0x0B");
Assert(MifsPacketCodec.TryParseHidEvent([0x01, 0x09, 0x01, 0, 0, 0, 0, 0], out HidHotkeyEvent? evCapsOn) &&
       evCapsOn is { Type: HidHotkeyType.CapsLockChanged, BoolState: true },
    "HID_EVENT20 0x09 CapsLock On");
Assert(MifsPacketCodec.TryParseHidEvent([0x01, 0x09, 0x00, 0, 0, 0, 0, 0], out HidHotkeyEvent? evCapsOff) &&
       evCapsOff is { Type: HidHotkeyType.CapsLockChanged, BoolState: false },
    "HID_EVENT20 0x09 CapsLock Off");
Assert(MifsPacketCodec.TryParseHidEvent([0x01, 0x0A, 0x00, 0, 0, 0, 0, 0], out HidHotkeyEvent? evGb) &&
       evGb is { Type: HidHotkeyType.GamingBoxKeyPressed },
    "HID_EVENT20 0x0A GamingBox key");
Assert(MifsPacketCodec.TryParseHidEvent([0x01, 0x0B, 0x00, 0, 0, 0, 0, 0], out HidHotkeyEvent? evCalc) &&
       evCalc is { Type: HidHotkeyType.CalculatorKeyPressed },
    "HID_EVENT20 0x0B Calculator key");
Assert(MifsPacketCodec.TryParseHidEvent([0x01, 0x0D, 0x01, 0, 0, 0, 0, 0], out HidHotkeyEvent? evNumOn) &&
       evNumOn is { Type: HidHotkeyType.NumLockChanged, BoolState: true },
    "HID_EVENT20 0x0D NumLock On");
Assert(MifsPacketCodec.TryParseHidEvent([0x01, 0x0D, 0x00, 0, 0, 0, 0, 0], out HidHotkeyEvent? evNumOff) &&
       evNumOff is { Type: HidHotkeyType.NumLockChanged, BoolState: false },
    "HID_EVENT20 0x0D NumLock Off");
Assert(MifsPacketCodec.TryParseHidEvent([0x01, 0x17, 0x00, 0, 0, 0, 0, 0], out HidHotkeyEvent? evWinBlocked) &&
       evWinBlocked is { Type: HidHotkeyType.WinKeyBlockedNotification },
    "HID_EVENT20 0x17 WinKey blocked notification");
Assert(MifsPacketCodec.TryParseHidEvent([0x01, 0x18, 0x00, 0, 0, 0, 0, 0], out HidHotkeyEvent? evScreenSaver18) &&
       evScreenSaver18 is { Type: HidHotkeyType.ScreenSaverKeyPressed },
    "HID_EVENT20 0x18 ScreenSaver key");
Assert(MifsPacketCodec.TryParseHidEvent([0x01, 0x19, 0x00, 0, 0, 0, 0, 0], out HidHotkeyEvent? evScreenSaver19) &&
       evScreenSaver19 is { Type: HidHotkeyType.ScreenSaverKeyPressed },
    "HID_EVENT20 0x19 ScreenSaver key");
Assert(MifsPacketCodec.TryParseHidEvent([0x01, 0x1A, 0x00, 0, 0, 0, 0, 0], out HidHotkeyEvent? evHz) &&
       evHz is { Type: HidHotkeyType.DisplayRefreshRateHotkey },
    "HID_EVENT20 0x1A Fn+S display refresh rate switch");

// 5b. HID_EVENT23 charger / audio jack warnings (category 0x04)
Assert(MifsPacketCodec.TryParseHidEvent([0x04, 0x01, 0x01, 0, 0, 0, 0, 0], out HidHotkeyEvent? evWrongSock) &&
       evWrongSock is { Type: HidHotkeyType.ChargerWrongSocketWarning },
    "HID_EVENT23 04 01 01 Wrong charging socket warning");
Assert(MifsPacketCodec.TryParseHidEvent([0x04, 0x01, 0x02, 0, 0, 0, 0, 0], out HidHotkeyEvent? evLowPwr) &&
       evLowPwr is { Type: HidHotkeyType.ChargerLowPowerWarning },
    "HID_EVENT23 04 01 02 Low-power charger warning");
Assert(MifsPacketCodec.TryParseHidEvent([0x04, 0x02, 0x00, 0, 0, 0, 0, 0], out HidHotkeyEvent? evJack) &&
       evJack is { Type: HidHotkeyType.AudioJackWarning },
    "HID_EVENT23 04 02 00 Audio jack warning");

// 5c. DisplayRefreshService normalization and cycling
{
    IReadOnlyList<int> stdRates = DisplayRefreshService.NormalizeRefreshRates([144, 72, 72]);
    Assert(stdRates.SequenceEqual([72, 144]), "DisplayRefreshService.NormalizeRefreshRates [72, 144]");

    IReadOnlyList<int> ntscRates = DisplayRefreshService.NormalizeRefreshRates([59, 60, 143, 144]);
    Assert(ntscRates.SequenceEqual([60, 144]), "DisplayRefreshService.NormalizeRefreshRates collapses NTSC pairs");

    IReadOnlyList<int> singleRate = DisplayRefreshService.NormalizeRefreshRates([60, 24]);
    Assert(singleRate.SequenceEqual([60]), "DisplayRefreshService.NormalizeRefreshRates filters < 48 Hz");

    Assert(DisplayRefreshService.SelectNextRefreshRate([72, 144], 144) == 72 &&
           DisplayRefreshService.SelectNextRefreshRate([72, 144], 72) == 144,
        "DisplayRefreshService.SelectNextRefreshRate cycles 144 <-> 72");
    Assert(DisplayRefreshService.SelectNextRefreshRate([60, 120, 165], 60) == 120 &&
           DisplayRefreshService.SelectNextRefreshRate([60, 120, 165], 120) == 165 &&
           DisplayRefreshService.SelectNextRefreshRate([60, 120, 165], 165) == 60,
        "DisplayRefreshService.SelectNextRefreshRate cycles 60 -> 120 -> 165 -> 60");
    Assert(DisplayRefreshService.SelectNextRefreshRate([60], 60) is null,
        "DisplayRefreshService.SelectNextRefreshRate returns null for single rate");
}

// 6. FlyoutPositionCalculator across DPIs & multi-monitor coordinates
foreach (double scale in new[] { 1.0, 1.25, 1.5, 1.75, 2.0 })
{
    var workPx = new PixelRect(0, 0, (int)(1920 * scale), (int)(1032 * scale));
    var anchorPx = new PixelPoint((int)(1860 * scale), (int)(1055 * scale));
    DipPoint pos = FlyoutPositionCalculator.CalculateFlyoutPosition(workPx, anchorPx, scale, scale, 380, 520, 12);

    double expectedMaxLeft = 1920 - 380 - 12;
    double expectedTop = 1032 - 520 - 12;
    Assert(Math.Abs(pos.Left - expectedMaxLeft) < 0.2 && Math.Abs(pos.Top - expectedTop) < 0.2,
        $"FlyoutPositionCalculator bottom-right clamp at {scale * 100:0}% DPI");
}

// Multi-monitor: secondary 4K monitor to the right of primary (Left=2560px) at 200% DPI (scale=2.0)
{
    var workPx = new PixelRect(2560, 0, 2560 + 3840, 2064);
    var anchorPx = new PixelPoint(2560 + 3700, 2100);
    DipPoint pos = FlyoutPositionCalculator.CalculateFlyoutPosition(workPx, anchorPx, 2.0, 2.0, 380, 500, 12);
    // workLeft=1280 DIP, workRight=3200 DIP, workBottom=1032 DIP -> Left=2808, Top=520
    Assert(Math.Abs(pos.Left - 2808.0) < 0.2 && Math.Abs(pos.Top - 520.0) < 0.2,
        "FlyoutPositionCalculator multi-monitor offset 200% DPI");
}

// Top taskbar placement
{
    var workPx = new PixelRect(0, 48, 1920, 1080);
    var anchorPx = new PixelPoint(1800, 20);
    DipPoint pos = FlyoutPositionCalculator.CalculateFlyoutPosition(workPx, anchorPx, 1.0, 1.0, 380, 500, 12);
    Assert(Math.Abs(pos.Top - 60.0) < 0.2 && Math.Abs(pos.Left - (1920 - 380 - 12)) < 0.2,
        "FlyoutPositionCalculator top taskbar");
}

// 6b. Physical-pixel Flyout & Standalone placement across negative / multi-DPI monitors
{
    // Left secondary monitor (-1920..0) at 100% DPI + primary at 150%
    var leftWork = new PixelRect(-1920, 0, 0, 1032);
    PixelPoint clamped = FlyoutPositionCalculator.ClampStandalonePixelPosition(
        leftWork, -1200, 400, 648, 610, 12);
    Assert(clamped.X == -1200 && clamped.Y == 400,
        "ClampStandalonePixelPosition preserves negative secondary monitor coordinates");

    PixelPoint overflowClamped = FlyoutPositionCalculator.ClampStandalonePixelPosition(
        leftWork, -50, 900, 648, 610, 12);
    Assert(overflowClamped.X == -660 && overflowClamped.Y == 410,
        "ClampStandalonePixelPosition clamps right/bottom overflow on secondary monitor");

    // Offset 4K right monitor (2560..6400)
    var right4kWork = new PixelRect(2560, 0, 6400, 2064);
    PixelPoint flyoutPx = FlyoutPositionCalculator.CalculateFlyoutPixelPosition(
        right4kWork, new PixelPoint(6260, 2100), 864, 820, 24);
    Assert(flyoutPx.X == 6400 - 864 - 24 && flyoutPx.Y == 2064 - 820 - 24,
        "CalculateFlyoutPixelPosition handles heterogeneous multi-monitor pixel bounds");
}

// 7. AutoStartService XML
string xmlText = AutoStartService.BuildTaskXml(@"C:\code\GamingBox\publish\GamingBoxLite.exe", "--tray");
XDocument doc = XDocument.Parse(xmlText);
XNamespace ns = "http://schemas.microsoft.com/windows/2004/02/mit/task";
Assert(doc.Root?.Element(ns + "Settings")?.Element(ns + "DisallowStartIfOnBatteries")?.Value == "false" &&
       doc.Root?.Element(ns + "Settings")?.Element(ns + "StopIfGoingOnBatteries")?.Value == "false" &&
       doc.Root?.Element(ns + "Settings")?.Element(ns + "ExecutionTimeLimit")?.Value == "PT0S" &&
       doc.Root?.Element(ns + "Principals")?.Element(ns + "Principal")?.Element(ns + "RunLevel")?.Value == "HighestAvailable",
    "AutoStartService Task XML flags");

// 8. Real 30-byte WMI OutData regression tests captured from TIMI A7S (TM2037)
{
    byte[] livePerf = Convert.FromHexString("008000080300000000000000000000000000000000000000000000000000");
    Assert(livePerf.Length == 30 &&
           MifsPacketCodec.TryParsePerformanceMode(livePerf, out PerformanceMode liveMode) &&
           liveMode == PerformanceMode.Turbo,
        "Live 30B 0x0800 Turbo=3");

    byte[] liveFan = Convert.FromHexString("00800009CF0AEC0A00003D0000002D000000000000000000000000000000");
    Assert(liveFan.Length == 30 &&
           MifsPacketCodec.TryParseFanAndThermal(liveFan, out ushort lCpuRpm, out uint lGpuRpm, out uint lCpuTemp, out uint lAux) &&
           lCpuRpm == 2767 && lGpuRpm == 2796 && lCpuTemp == 61 && lAux == 45,
        "Live 30B 0x0900 2767RPM/2796RPM/61C/45C");

    byte[] liveTp = Convert.FromHexString("0080000A0000000000000000000000000000000000000000000000000000");
    Assert(MifsPacketCodec.TryParseTouchpadEnabled(liveTp, out bool lTp) && lTp,
        "Live 30B 0x0A00/0 Touchpad enabled");

    byte[] liveDown = Convert.FromHexString("00E0000A0000000000000000000000000000000000000000000000000000");
    Assert(MifsPacketCodec.TryParseDownKeyMode(liveDown, out DownKeyMode lDown) && lDown == DownKeyMode.Unsupported,
        "Live 30B 0x0A00/4 0xE000 -> Unsupported");

    byte[] liveMux = Convert.FromHexString("0080000B0000000000000000000000000000000000000000000000000000");
    Assert(MifsPacketCodec.TryParseGraphicMode(liveMux, out GraphicMode lMux) && lMux == GraphicMode.Hybrid,
        "Live 30B 0x0B00 Hybrid");

    byte[] liveSet = Convert.FromHexString("008000000000000000000000000000000000000000000000000000000000");
    Assert(liveSet.Length == 30 &&
           MifsPacketCodec.HasValidSetHeader(liveSet, MifsPacketCodec.FuncPerformanceMode) &&
           MifsPacketCodec.HasValidSetHeader(liveSet, MifsPacketCodec.FuncGraphicMode),
        "Live 30B HasValidSetHeader FUTR=0x0000");
}

Console.WriteLine($"\nSummary: {passed} passed, {failed} failed.");
return failed == 0 ? 0 : 1;
