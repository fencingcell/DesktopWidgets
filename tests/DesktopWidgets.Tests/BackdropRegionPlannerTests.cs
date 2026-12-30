using DesktopWidgets.Core.Layout;
using DesktopWidgets.Core.Services;
using Xunit;

namespace DesktopWidgets.Tests;

public sealed class BackdropRegionPlannerTests
{
    [Fact]
    public void CoalescesAlignedNeighborsWithoutJoiningColumns()
    {
        PixelRect a = new(10, 10, 100, 100);
        PixelRect b = new(90, 10, 100, 100);
        PixelRect c = new(500, 10, 100, 100);
        Assert.Empty(BackdropRegionPlanner.Group([]));
        var regions = BackdropRegionPlanner.Group([a, b, c, a]);
        Assert.Equal(2, regions.Length);
        Assert.Contains(new PixelRect(10, 10, 180, 100), regions);
        Assert.Contains(c, regions);
        Assert.Equal(28000, regions.Sum(r => r.Width * r.Height));
        Assert.Single(BackdropRegionPlanner.Group([a, new(10, 180, 100, 100), new(10, 90, 100, 100)]));
    }

    [Theory]
    [InlineData(1, 332)]
    [InlineData(1.25, 402)]
    [InlineData(1.5, 472)]
    public void PaddingIsPhysicalAndSourceRelative(double scale, int width)
    {
        var sample = BackdropRegionPlanner.Sample(-1800, 80, 280 * scale, 100, -1920, 0, 1920, 1080);
        Assert.Equal(new PixelRect(94, 54, width, 152), sample.Pixels);
    }

    [Fact]
    public void ClampsLikeTheOriginalBrushAndRoundsOutward()
    {
        var origin = BackdropRegionPlanner.Sample(0, 0, 280, 100, 0, 0, 1920, 1080);
        Assert.Equal(new PixelRect(0, 0, 332, 152), origin.Pixels);
        var edge = BackdropRegionPlanner.Sample(1800.5, 990.5, 280, 100, 0, 0, 1920, 1080);
        Assert.Equal(new PixelRect(1774, 964, 146, 116), edge.Pixels);
        Assert.Equal(1774.5, edge.X);
        Assert.Equal(145.5, edge.Width);
    }

    [Fact]
    public void CoverageNeedsEveryPixelAndOnlyAppliesToCoveredMonitor()
    {
        PixelRect first = new(-200, 50, 200, 100);
        PixelRect second = new(100, 50, 200, 100);
        PixelRect[] covers = [new(-250, 0, 150, 200), new(-100, 50, 150, 100)];
        Assert.True(BackdropRegionPlanner.IsCovered(first, covers));
        Assert.False(BackdropRegionPlanner.IsCovered(second, covers));
        covers[1] = new(-99, 50, 150, 100);
        Assert.False(BackdropRegionPlanner.IsCovered(first, covers));
        Assert.False(BackdropRegionPlanner.IsCovered(first, []));
    }

    [Fact]
    public void SeparateRowsAndOverlappingColumnsKeepEverySampleAccessible()
    {
        var random = new Random(42);
        for (int trial = 0; trial < 100; trial++)
        {
            var cards = Enumerable.Range(0, 12).Select(_ =>
                new PixelRect(random.Next(1800), random.Next(1200), random.Next(200, 540), random.Next(60, 290))).ToArray();
            var strips = BackdropRegionPlanner.Group(cards);
            Assert.All(cards, c => Assert.Contains(strips, r => BackdropRegionPlanner.Contains(r, c)));
            Assert.True(strips.Sum(s => s.Width * s.Height) <= cards.Sum(c => c.Width * c.Height));
        }
    }

    [Fact]
    public void OcclusionMatchesPerPixelReferenceEvenForOverlappingWindows()
    {
        var random = new Random(19);
        var card = new PixelRect(0, 0, 10, 10);
        for (int trial = 0; trial < 250; trial++)
        {
            var covers = Enumerable.Range(0, 8).Select(_ =>
                new PixelRect(random.Next(-6, 10), random.Next(-6, 10), random.Next(1, 15), random.Next(1, 15))).ToArray();
            bool expected = Enumerable.Range(0, 100).All(i => covers.Any(c =>
                BackdropRegionPlanner.Contains(c, new PixelRect(i % 10, i / 10, 1, 1))));
            Assert.Equal(expected, BackdropRegionPlanner.IsCovered(card, covers));
        }
    }
}
