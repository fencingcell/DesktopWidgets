using DesktopWidgets.Core.Layout;
using Xunit;

namespace DesktopWidgets.Tests;

public sealed class LayoutMathTests
{
    [Fact]
    public void Clamp_KeepsWidgetInsideCurrentMonitor()
    {
        var primary = new ScreenRect(0, 0, 1920, 1040);
        var secondary = new ScreenRect(1920, 0, 1920, 1080);

        var (left, top) = WindowBoundsClamper.Clamp(3750, 1000, 280, 150, [primary, secondary], primary);

        Assert.Equal(3560, left);
        Assert.Equal(930, top);
    }

    [Fact]
    public void Clamp_WhenCompletelyOffScreen_FallsBackToPrimary()
    {
        var primary = new ScreenRect(0, 0, 1920, 1040);

        var (left, top) = WindowBoundsClamper.Clamp(5000, -500, 280, 150, [primary], primary);

        Assert.Equal(1640, left);
        Assert.Equal(0, top);
    }

    [Fact]
    public void Snap_AlignsSameWidthLeftEdgeAndTwelvePixelVerticalGap()
    {
        var anchor = new WidgetRect("sys", 1620, 20, 280, 154);
        var moving = new WidgetRect("media", 1626, 190, 280, 96);

        var result = SnapAlignmentCalculator.Snap(moving, [anchor], snapThreshold: 10, verticalGap: 12);

        Assert.True(result.SnappedX);
        Assert.True(result.SnappedY);
        Assert.Equal(1620, result.Left);
        Assert.Equal(186, result.Top); // 20 + 154 + 12
    }

    [Fact]
    public void BuildDefaultRightStack_UniformWidthVerticalColumnWithWrap()
    {
        var workArea = new ScreenRect(0, 0, 1920, 420);
        var positions = SnapAlignmentCalculator.BuildDefaultRightStack(
            workArea,
            cardWidth: 280,
            cards: [("sys", 154), ("media", 96), ("battery", 110), ("weather", 146)]);

        // First three fit vertically: 20, 186, 294 (294+110=404 > 400 so 3rd wraps!)
        Assert.Equal((1620, 20), positions["sys"]);
        Assert.Equal((1620, 186), positions["media"]);
        // Wrapped into adjacent left column: 1620 - 280 - 12 = 1328
        Assert.Equal((1328, 20), positions["battery"]);
        Assert.Equal((1328, 142), positions["weather"]);
    }
}
