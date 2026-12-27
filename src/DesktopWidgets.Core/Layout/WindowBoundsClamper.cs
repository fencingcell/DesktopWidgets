namespace DesktopWidgets.Core.Layout;

public static class WindowBoundsClamper
{
    public static (double Left, double Top) Clamp(
        double left,
        double top,
        double width,
        double height,
        IReadOnlyList<ScreenRect> screens,
        ScreenRect primaryScreen)
    {
        var target = SelectTargetScreen(left, top, width, height, screens, primaryScreen);

        var maxLeft = Math.Max(target.Left, target.Right - width);
        var maxTop = Math.Max(target.Top, target.Bottom - height);

        var clampedLeft = Math.Clamp(left, target.Left, maxLeft);
        var clampedTop = Math.Clamp(top, target.Top, maxTop);
        return (clampedLeft, clampedTop);
    }

    private static ScreenRect SelectTargetScreen(
        double left,
        double top,
        double width,
        double height,
        IReadOnlyList<ScreenRect> screens,
        ScreenRect primaryScreen)
    {
        if (screens.Count == 0)
        {
            return primaryScreen;
        }

        var right = left + width;
        var bottom = top + height;

        ScreenRect? bestOverlap = null;
        double bestArea = 0;

        foreach (var screen in screens)
        {
            var overlapW = Math.Max(0, Math.Min(right, screen.Right) - Math.Max(left, screen.Left));
            var overlapH = Math.Max(0, Math.Min(bottom, screen.Bottom) - Math.Max(top, screen.Top));
            var area = overlapW * overlapH;
            if (area > bestArea)
            {
                bestArea = area;
                bestOverlap = screen;
            }
        }

        if (bestOverlap.HasValue)
        {
            return bestOverlap.Value;
        }

        // Completely off-screen: fall back to primary screen so widgets never disappear after monitor disconnect.
        return primaryScreen;
    }
}
