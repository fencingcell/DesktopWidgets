using DesktopWidgets.Core.Layout;
using DesktopWidgets.Core.Services;
using Xunit;

namespace DesktopWidgets.Tests;

public sealed class CollisionAndSpringTests
{
    [Theory]
    [InlineData(false, 846)]
    [InlineData(true, 602)]
    public void VerticalCollisionResolver_UsesAdjacentSpaceWhenColumnFillsAndRestoresSavedPosition(bool adjacentCard, double overflowTop)
    {
        var area = new ScreenRect(0, 0, 1920, 1032);
        var widgets = new List<WidgetRect>
        {
            new("audio", 1640, 524, 280, 211),
            new("media", 1640, 640, 280, 140),
            new("weather", 1640, 792, 280, 186)
        };
        if (adjacentCard) widgets.Add(new("other", 1348, 800, 280, 232));
        var homeLefts = widgets.ToDictionary(widget => widget.Id, widget => widget.Left);
        var homeTops = widgets.ToDictionary(widget => widget.Id, widget => widget.Top);

        var expanded = VerticalCollisionResolver.Resolve("audio", widgets, homeTops, area, restingLefts: homeLefts);

        Assert.Collection(expanded,
            move => Assert.Equal(new VerticalPushAdjustment("media", 747, true), move),
            move =>
            {
                Assert.Equal("weather", move.WidgetId);
                Assert.Equal(1348, move.NewLeft);
                Assert.Equal(overflowTop, move.NewTop);
            });

        widgets[0] = widgets[0] with { Height = 104 };
        widgets[1] = widgets[1] with { Top = 747 };
        widgets[2] = widgets[2] with { Left = 1348, Top = overflowTop };
        var closed = VerticalCollisionResolver.Resolve("weather", widgets, homeTops, area, restingLefts: homeLefts);

        Assert.Collection(closed,
            move => Assert.Equal(new VerticalPushAdjustment("media", 640, false), move),
            move => Assert.Equal(new VerticalPushAdjustment("weather", 792, false) { NewLeft = 1640 }, move));
    }

    [Fact]
    public void VerticalCollisionResolver_ApproachesFromAdjacentColumnWhenMediaBlocksTheFullPath()
    {
        var workArea = new ScreenRect(0, 0, 1920, 1032);
        var weather = new WidgetRect("weather", 1640, 792, 280, 186);
        var overflow = weather with { Left = 1348, Top = 846 };
        var mediaAfterExpansion = new WidgetRect("media", 1640, 747, 280, 140);

        var approach = VerticalCollisionResolver.GetColumnAnimationStart(weather, overflow, workArea, [mediaAfterExpansion]);

        Assert.Equal(overflow with { Top = 810 }, approach);
        var path = VerticalCollisionResolver.GetMovementBounds(approach, overflow);
        Assert.True(path.Right <= mediaAfterExpansion.Left);
        Assert.True(path.Bottom <= workArea.Bottom);

        var mediaAfterCollapse = mediaAfterExpansion with { Top = 640 };
        Assert.Equal(overflow, VerticalCollisionResolver.GetColumnAnimationStart(overflow, weather, workArea, [mediaAfterCollapse]));

        var weatherAboveMixer = overflow with { Top = 694 };
        var mediaBesideMixer = mediaAfterExpansion with { Left = 1348, Top = 892 };
        var mixerApproach = VerticalCollisionResolver.GetColumnAnimationStart(overflow, weatherAboveMixer, workArea, [mediaBesideMixer]);
        Assert.Equal(weatherAboveMixer with { Top = 703 }, mixerApproach);
    }

    [Fact]
    public void VerticalCollisionResolver_FadesAtItsDestinationWhenNoApproachIsClear()
    {
        var workArea = new ScreenRect(0, 0, 600, 400);
        var target = new WidgetRect("weather", 0, 0, 280, 186);
        var current = target with { Left = 300, Top = 200 };
        var cardToTheRight = new WidgetRect("media", 280, 0, 280, 186);
        var cardBelow = new WidgetRect("other", 0, 186, 280, 186);

        Assert.Equal(target, VerticalCollisionResolver.GetColumnAnimationStart(current, target, workArea, [cardToTheRight, cardBelow]));
    }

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
    public void VerticalCollisionResolver_PullsContiguousCardsUpWhenUpperCardShrinksBelowRestingHeightAndRestoresOnExpand()
    {
        var workArea = new ScreenRect(0, 0, 1920, 1040);
        // User originally arranged layout while Calendar was in MinimalMonth (230px tall).
        // Battery sits 12px below Calendar (200 + 230 + 12 = 442), Weather sits 12px below Battery (442 + 112 + 12 = 566).
        // DistantCard sits deliberately far away at 860 (gap = 146px > 64px) and must NOT move.
        var restingTops = new Dictionary<string, double>
        {
            ["calendar"] = 200,
            ["battery"] = 442,
            ["weather"] = 566,
            ["distant"] = 860
        };
        var restingHeights = new Dictionary<string, double>
        {
            ["calendar"] = 230,
            ["battery"] = 112,
            ["weather"] = 148,
            ["distant"] = 110
        };

        // Calendar switches to CompactAgenda and shrinks from 230px -> 130px!
        var shrunkWidgets = new List<WidgetRect>
        {
            new("calendar", 1620, 200, 280, 130),
            new("battery", 1620, 442, 280, 112),
            new("weather", 1620, 566, 280, 148),
            new("distant", 1620, 860, 280, 110)
        };

        var pulled = VerticalCollisionResolver.Resolve(
            "calendar", shrunkWidgets, restingTops, workArea,
            verticalGap: 12,
            restingHeights: restingHeights);

        Assert.Equal(2, pulled.Count);
        Assert.Equal("battery", pulled[0].WidgetId);
        Assert.Equal(342, pulled[0].NewTop); // 200 + 130 + 12 (no empty gap!)
        Assert.False(pulled[0].WasPushed);

        Assert.Equal("weather", pulled[1].WidgetId);
        Assert.Equal(466, pulled[1].NewTop); // 342 + 112 + 12
        Assert.False(pulled[1].WasPushed);

        // Now Calendar switches BACK to MinimalMonth (230px) -> Battery & Weather smoothly return to restingTops!
        var restoredWidgets = new List<WidgetRect>
        {
            new("calendar", 1620, 200, 280, 230),
            new("battery", 1620, 342, 280, 112),
            new("weather", 1620, 466, 280, 148),
            new("distant", 1620, 860, 280, 110)
        };

        var restored = VerticalCollisionResolver.Resolve(
            "calendar", restoredWidgets, restingTops, workArea,
            verticalGap: 12,
            restingHeights: restingHeights);

        Assert.Equal(2, restored.Count);
        Assert.Equal("battery", restored[0].WidgetId);
        Assert.Equal(442, restored[0].NewTop);
        Assert.Equal("weather", restored[1].WidgetId);
        Assert.Equal(566, restored[1].NewTop);
    }

    [Fact]
    public void HorizontalExpandLayout_ExpandsInwardKeepingColumnEdgeAlignedAndClampsInsideScreen()
    {
        var workArea = new ScreenRect(0, 0, 1920, 1040);

        // Right-column card (Left=1620, Width=280, Right=1900) -> expands LEFT so Right stays pinned at 1900
        var expandLeft = HorizontalExpandLayout.ComputeExpandedBounds(
            baseLeft: 1620,
            baseWidth: 280,
            desiredDetailWidth: 236,
            workArea);
        Assert.True(expandLeft.ExpandsToLeft);
        Assert.Equal(516, expandLeft.ExpandedWidth);
        Assert.Equal(236, expandLeft.DetailWidth);
        Assert.Equal(1384, expandLeft.ExpandedLeft); // 1620 - 236
        Assert.Equal(1900, expandLeft.ExpandedLeft + expandLeft.ExpandedWidth); // right edge pinned!

        // Left-column card (Left=20, Width=280) -> expands RIGHT so Left stays pinned at 20
        var expandRight = HorizontalExpandLayout.ComputeExpandedBounds(
            baseLeft: 20,
            baseWidth: 280,
            desiredDetailWidth: 236,
            workArea);
        Assert.False(expandRight.ExpandsToLeft);
        Assert.Equal(516, expandRight.ExpandedWidth);
        Assert.Equal(236, expandRight.DetailWidth);
        Assert.Equal(20, expandRight.ExpandedLeft); // left edge pinned!

        // Ultra-narrow monitor clamps detail width so card never overflows workArea
        var narrowWorkArea = new ScreenRect(0, 0, 440, 800);
        var narrow = HorizontalExpandLayout.ComputeExpandedBounds(
            baseLeft: 140,
            baseWidth: 280,
            desiredDetailWidth: 236,
            narrowWorkArea,
            edgeMargin: 8);
        Assert.True(narrow.ExpandedLeft >= 8);
        Assert.True(narrow.ExpandedLeft + narrow.ExpandedWidth <= 432);
        Assert.Equal(424, narrow.ExpandedWidth); // 440 - 16
        Assert.Equal(144, narrow.DetailWidth);   // 424 - 280
    }

    [Fact]
    public void HorizontalExpandLayout_ComputeFlyoutBounds_OpensInwardWithGapAndNeverMovesAnchor()
    {
        var workArea = new ScreenRect(0, 0, 1920, 1040);

        // Right-column calendar (Left=1620, Width=280) -> flyout opens cleanly to LEFT with 10px gap
        var leftFlyout = HorizontalExpandLayout.ComputeFlyoutBounds(
            anchorLeft: 1620,
            anchorWidth: 280,
            desiredFlyoutWidth: 248,
            workArea,
            gap: 10);
        Assert.True(leftFlyout.OpensToLeft);
        Assert.Equal(248, leftFlyout.Width);
        Assert.Equal(1362, leftFlyout.Left); // 1620 - 10 - 248

        // Left-column calendar (Left=20, Width=280) -> flyout opens cleanly to RIGHT with 10px gap
        var rightFlyout = HorizontalExpandLayout.ComputeFlyoutBounds(
            anchorLeft: 20,
            anchorWidth: 280,
            desiredFlyoutWidth: 248,
            workArea,
            gap: 10);
        Assert.False(rightFlyout.OpensToLeft);
        Assert.Equal(248, rightFlyout.Width);
        Assert.Equal(310, rightFlyout.Left); // 20 + 280 + 10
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

    [Fact]
    public void DampedSpring_HorizontalMorphProfile_GlidesSmoothlyWithoutOvershootAndReversesMidFlight()
    {
        var spring = new DampedSpring(0.0) { Target = 1.0 };
        var maxVal = 0.0;

        // Expand profile (stiffness=220, damping=28.5) over 60fps
        for (var i = 0; i < 45; i++)
        {
            spring.Step(1.0 / 60.0, stiffness: 220.0, damping: 28.5);
            maxVal = Math.Max(maxVal, spring.Value);
            if (i == 5) // ~100ms in: clearly gliding, neither teleported nor stuck
            {
                Assert.InRange(spring.Value, 0.25, 0.70);
            }
        }

        Assert.True(maxVal <= 1.01, $"Expected critically damped expand without overshoot, got {maxVal}");
        Assert.True(spring.IsAtRest(epsilon: 0.002));

        // Mid-flight interruptible collapse (stiffness=270, damping=32.0)
        spring.Target = 0.0;
        var minVal = 1.0;
        for (var i = 0; i < 40; i++)
        {
            spring.Step(1.0 / 60.0, stiffness: 270.0, damping: 32.0);
            minVal = Math.Min(minVal, spring.Value);
        }

        Assert.True(minVal >= -0.01, $"Expected smooth collapse without negative overshoot, got {minVal}");
        Assert.True(spring.IsAtRest(epsilon: 0.002));
    }
}
