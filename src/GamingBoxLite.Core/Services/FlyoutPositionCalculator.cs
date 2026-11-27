namespace GamingBoxLite.Core.Services;

public readonly record struct PixelRect(int Left, int Top, int Right, int Bottom)
{
    public int Width => Right - Left;
    public int Height => Bottom - Top;
}

public readonly record struct PixelPoint(int X, int Y);

public readonly record struct DipPoint(double Left, double Top);

/// <summary>
/// Pure DPI-aware layout calculator converting Win32 physical work-area pixels into WPF DIPs
/// for Per-Monitor DPI v2 multi-screen tray flyouts and pinned standalone windows.
/// </summary>
public static class FlyoutPositionCalculator
{
    public static DipPoint CalculateFlyoutPosition(
        PixelRect workAreaPx,
        PixelPoint anchorPx,
        double dpiScaleX,
        double dpiScaleY,
        double windowWidthDip,
        double windowHeightDip,
        double marginDip = 12.0)
    {
        double sx = dpiScaleX > 0 ? dpiScaleX : 1.0;
        double sy = dpiScaleY > 0 ? dpiScaleY : 1.0;

        double workLeft = workAreaPx.Left / sx;
        double workTop = workAreaPx.Top / sy;
        double workRight = workAreaPx.Right / sx;
        double workBottom = workAreaPx.Bottom / sy;

        double anchorX = anchorPx.X / sx;
        double anchorY = anchorPx.Y / sy;

        double desiredLeft = anchorX - windowWidthDip / 2.0;
        double minLeft = workLeft + marginDip;
        double maxLeft = workRight - windowWidthDip - marginDip;

        double left = maxLeft >= minLeft
            ? Math.Clamp(desiredLeft, minLeft, maxLeft)
            : workLeft;

        bool anchorInLowerHalf = anchorY >= (workTop + workBottom) / 2.0;
        double desiredTop = anchorInLowerHalf
            ? workBottom - windowHeightDip - marginDip
            : workTop + marginDip;

        double minTop = workTop + marginDip;
        double maxTop = workBottom - windowHeightDip - marginDip;

        double top = maxTop >= minTop
            ? Math.Clamp(desiredTop, minTop, maxTop)
            : workTop;

        return new DipPoint(Math.Round(left, 1), Math.Round(top, 1));
    }

    public static DipPoint ClampStandalonePosition(
        PixelRect workAreaPx,
        double currentLeftDip,
        double currentTopDip,
        double dpiScaleX,
        double dpiScaleY,
        double windowWidthDip,
        double windowHeightDip,
        double marginDip = 8.0)
    {
        double sx = dpiScaleX > 0 ? dpiScaleX : 1.0;
        double sy = dpiScaleY > 0 ? dpiScaleY : 1.0;

        double workLeft = workAreaPx.Left / sx;
        double workTop = workAreaPx.Top / sy;
        double workRight = workAreaPx.Right / sx;
        double workBottom = workAreaPx.Bottom / sy;

        double minLeft = workLeft + marginDip;
        double maxLeft = workRight - windowWidthDip - marginDip;
        double minTop = workTop + marginDip;
        double maxTop = workBottom - windowHeightDip - marginDip;

        double left = maxLeft >= minLeft
            ? Math.Clamp(currentLeftDip, minLeft, maxLeft)
            : workLeft;
        double top = maxTop >= minTop
            ? Math.Clamp(currentTopDip, minTop, maxTop)
            : workTop;

        return new DipPoint(Math.Round(left, 1), Math.Round(top, 1));
    }
}
