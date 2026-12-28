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
    public void VerticalCollisionResolver_CollapsesGapWhenMiddleMediaHidesAndRestoresOnReappear()
    {
        var workArea = new ScreenRect(0, 0, 1920, 1040);
        var restingTops = new Dictionary<string, double>
        {
            ["sys"] = 200,
            ["battery"] = 370,
            ["media"] = 482,
            ["weather"] = 598,
            ["api1"] = 758,
            ["otherCol"] = 600
        };
        var restingHeights = new Dictionary<string, double>
        {
            ["sys"] = 158,
            ["battery"] = 100,
            ["media"] = 104,
            ["weather"] = 148,
            ["api1"] = 110,
            ["otherCol"] = 120
        };

        // Media auto-hides after closing music app -> weather & api1 pull up cleanly to close the gap!
        var widgets = new List<WidgetRect>
        {
            new("sys", 1620, 200, 280, 158),
            new("battery", 1620, 370, 280, 100),
            new("media", 1620, 482, 280, 80), // Even if IdlePanel shrank, restingHeights keeps 104px contiguity
            new("weather", 1620, 598, 280, 148),
            new("api1", 1620, 758, 280, 110),
            new("otherCol", 20, 600, 280, 120)
        };

        var hidden = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "media" };
        var collapsed = VerticalCollisionResolver.Resolve(
            "media", widgets, restingTops, workArea,
            verticalGap: 12,
            hiddenWidgetIds: hidden,
            restingHeights: restingHeights);

        Assert.Equal(2, collapsed.Count);
        Assert.Equal("weather", collapsed[0].WidgetId);
        Assert.Equal(482, collapsed[0].NewTop); // 370 + 100 + 12 (fills exact media slot)
        Assert.False(collapsed[0].WasPushed);

        Assert.Equal("api1", collapsed[1].WidgetId);
        Assert.Equal(642, collapsed[1].NewTop); // 482 + 148 + 12
        Assert.False(collapsed[1].WasPushed);

        // Music app reopens -> media reappears at 482, weather & api1 glide smoothly back to resting tops!
        var afterReappearWidgets = new List<WidgetRect>
        {
            new("sys", 1620, 200, 280, 158),
            new("battery", 1620, 370, 280, 100),
            new("media", 1620, 482, 280, 104),
            new("weather", 1620, 482, 280, 148),
            new("api1", 1620, 642, 280, 110),
            new("otherCol", 20, 600, 280, 120)
        };

        var restored = VerticalCollisionResolver.Resolve(
            "media", afterReappearWidgets, restingTops, workArea,
            verticalGap: 12,
            hiddenWidgetIds: new HashSet<string>(),
            restingHeights: restingHeights);

        Assert.Equal(2, restored.Count);
        Assert.Equal("weather", restored[0].WidgetId);
        Assert.Equal(598, restored[0].NewTop);
        Assert.Equal("api1", restored[1].WidgetId);
        Assert.Equal(758, restored[1].NewTop);
    }

    [Fact]
    public void VerticalCollisionResolver_PullsUpToTopWhenTopCardHidesAndRespectsSeparateStacks()
    {
        var workArea = new ScreenRect(0, 0, 1920, 1040);

        // Scenario A: top card hides -> cards directly underneath pull up to top card's restingTop (20)
        var topResting = new Dictionary<string, double>
        {
            ["media"] = 20,
            ["weather"] = 136,
            ["distantBottom"] = 800 // Deliberate huge gap (516px below weather) -> must NOT jump up!
        };
        var topWidgets = new List<WidgetRect>
        {
            new("media", 1620, 20, 280, 104),
            new("weather", 1620, 136, 280, 148),
            new("distantBottom", 1620, 800, 280, 120)
        };
        var hiddenTop = new HashSet<string> { "media" };

        var topCollapse = VerticalCollisionResolver.Resolve("media", topWidgets, topResting, workArea, hiddenWidgetIds: hiddenTop);
        Assert.Single(topCollapse);
        Assert.Equal("weather", topCollapse[0].WidgetId);
        Assert.Equal(20, topCollapse[0].NewTop);

        // Scenario B: two separate stacks in one column — hiding top card of LOWER stack must NOT pull into UPPER stack
        var twoStackResting = new Dictionary<string, double>
        {
            ["sys"] = 20,
            ["media"] = 580,
            ["weather"] = 696
        };
        var twoStackWidgets = new List<WidgetRect>
        {
            new("sys", 1620, 20, 280, 158),
            new("media", 1620, 580, 280, 104),
            new("weather", 1620, 696, 280, 148)
        };

        var lowerStackCollapse = VerticalCollisionResolver.Resolve("media", twoStackWidgets, twoStackResting, workArea, hiddenWidgetIds: hiddenTop);
        Assert.Single(lowerStackCollapse);
        Assert.Equal("weather", lowerStackCollapse[0].WidgetId);
        Assert.Equal(580, lowerStackCollapse[0].NewTop); // Pulls to lower stack's top (580), NOT 190!
    }

    [Fact]
    public void VerticalCollisionResolver_HandlesBatteryExpansionWhileMediaHiddenAndWhenMediaWakesUp()
    {
        var workArea = new ScreenRect(0, 0, 1920, 1040);
        var restingTops = new Dictionary<string, double>
        {
            ["battery"] = 370,
            ["media"] = 482,
            ["weather"] = 598
        };
        var restingHeights = new Dictionary<string, double>
        {
            ["battery"] = 100,
            ["media"] = 104,
            ["weather"] = 148
        };

        // 1. Media is hidden and weather already collapsed to 482; now battery expands to 150px (bottom = 520)!
        var hidden = new HashSet<string> { "media" };
        var expandedWhileHidden = new List<WidgetRect>
        {
            new("battery", 1620, 370, 280, 150),
            new("media", 1620, 482, 280, 104),
            new("weather", 1620, 482, 280, 148)
        };

        var pushWithHidden = VerticalCollisionResolver.Resolve(
            "battery", expandedWhileHidden, restingTops, workArea,
            hiddenWidgetIds: hidden, restingHeights: restingHeights);
        Assert.Single(pushWithHidden);
        Assert.Equal("weather", pushWithHidden[0].WidgetId);
        Assert.Equal(532, pushWithHidden[0].NewTop); // 370 + 150 + 12 (stays tight below expanded battery!)

        // 2. While battery is STILL expanded (bottom = 520), media wakes up -> BOTH media and weather push cleanly!
        var mediaWakesWhileExpanded = new List<WidgetRect>
        {
            new("battery", 1620, 370, 280, 150),
            new("media", 1620, 482, 280, 104),
            new("weather", 1620, 532, 280, 148)
        };

        var wakeAdjust = VerticalCollisionResolver.Resolve(
            "media", mediaWakesWhileExpanded, restingTops, workArea,
            hiddenWidgetIds: new HashSet<string>(), restingHeights: restingHeights);
        Assert.Equal(2, wakeAdjust.Count);
        Assert.Equal("media", wakeAdjust[0].WidgetId);
        Assert.Equal(532, wakeAdjust[0].NewTop); // 520 + 12 (no overlap with expanded battery!)
        Assert.Equal("weather", wakeAdjust[1].WidgetId);
        Assert.Equal(648, wakeAdjust[1].NewTop); // 532 + 104 + 12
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
