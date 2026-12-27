using DesktopWidgets.Core.Layout;
using DesktopWidgets.Core.Services;
using Xunit;

namespace DesktopWidgets.Tests;

public sealed class CollisionAndSpringTests
{
    [Fact]
    public void VerticalCollisionResolver_PushesDownLowerWidgetsWhenBatteryExpandsAndRecoversOnShrink()
    {
        var workArea = new ScreenRect(0, 0, 1920, 1040);
        var restingTops = new Dictionary<string, double>
        {
            ["sys"] = 20,
            ["battery"] = 200,
            ["weather"] = 312,
            ["api1"] = 470,
            ["otherCol"] = 320
        };

        // Battery grew from 100px tall -> 180px tall (Bottom = 380, overlaps Weather at 312!)
        var expanded = new List<WidgetRect>
        {
            new("sys", 1620, 20, 280, 168),
            new("battery", 1620, 200, 280, 180),
            new("weather", 1620, 312, 280, 146),
            new("api1", 1620, 470, 280, 120),
            new("otherCol", 20, 320, 280, 120) // Different column, must NOT move!
        };

        var pushed = VerticalCollisionResolver.Resolve("battery", expanded, restingTops, workArea, verticalGap: 12);

        Assert.Equal(2, pushed.Count);
        Assert.Equal("weather", pushed[0].WidgetId);
        Assert.Equal(392, pushed[0].NewTop); // 200 + 180 + 12
        Assert.True(pushed[0].WasPushed);

        Assert.Equal("api1", pushed[1].WidgetId);
        Assert.Equal(550, pushed[1].NewTop); // 392 + 146 + 12
        Assert.True(pushed[1].WasPushed);

        // Now battery shrinks back to 100px tall (Bottom = 300) -> Weather and api1 bounce back to restingTops!
        var shrunk = new List<WidgetRect>
        {
            new("sys", 1620, 20, 280, 168),
            new("battery", 1620, 200, 280, 100),
            new("weather", 1620, 392, 280, 146),
            new("api1", 1620, 550, 280, 120),
            new("otherCol", 20, 320, 280, 120)
        };

        var recovered = VerticalCollisionResolver.Resolve("battery", shrunk, restingTops, workArea, verticalGap: 12);

        Assert.Equal(2, recovered.Count);
        Assert.Equal(312, recovered[0].NewTop);
        Assert.False(recovered[0].WasPushed);
        Assert.Equal(470, recovered[1].NewTop);
        Assert.False(recovered[1].WasPushed);
    }

    [Fact]
    public void DampedSpring_ConvergesSmoothlyToTargetAndRests()
    {
        var spring = new DampedSpring(0.0) { Target = 1.0 };

        for (var i = 0; i < 120; i++)
        {
            spring.Step(1.0 / 60.0, stiffness: 240.0, damping: 20.0);
        }

        Assert.True(spring.IsAtRest());
        Assert.Equal(1.0, spring.Value, precision: 3);
    }
}
