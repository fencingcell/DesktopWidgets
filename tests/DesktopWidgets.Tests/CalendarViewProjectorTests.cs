using DesktopWidgets.Core.Models;
using DesktopWidgets.Core.Services;
using Xunit;

namespace DesktopWidgets.Tests;

public sealed class CalendarViewProjectorTests
{
    private static readonly TimeSpan LocalOffset = TimeSpan.FromHours(8);

    private static DateTimeOffset At(int year, int month, int day, int hour = 0, int minute = 0)
        => new(year, month, day, hour, minute, 0, LocalOffset);

    private static CalendarEventItem MakeEvent(
        string uid,
        string title,
        DateTimeOffset start,
        DateTimeOffset end,
        bool isAllDay = false,
        string colorHex = "#007AFF",
        string calendarId = "cal-1",
        string calendarName = "Work")
        => new(uid, calendarId, calendarName, colorHex, title, start, end, isAllDay);

    [Theory]
    [InlineData(2026, 2, 17, "正月初一")]
    [InlineData(2026, 2, 26, "正月初十")]
    [InlineData(2026, 2, 27, "正月十一")]
    [InlineData(2026, 3, 8, "正月二十")]
    [InlineData(2026, 3, 9, "正月廿一")]
    [InlineData(2026, 3, 18, "正月三十")]
    [InlineData(2026, 12, 28, "十一月二十")]
    [InlineData(2025, 6, 25, "六月初一")]
    [InlineData(2025, 7, 25, "闰六月初一")]
    [InlineData(2025, 8, 23, "七月初一")]
    public void LunarDateFormatter_FormatShort_ReturnsExpectedChineseLunarDate(
        int year, int month, int day, string expected)
    {
        var result = LunarDateFormatter.FormatShort(new DateOnly(year, month, day));
        Assert.Equal(expected, result);
    }

    [Theory]
    [InlineData(1800, 1, 1)]
    [InlineData(2200, 1, 1)]
    public void LunarDateFormatter_FormatShort_OutOfRangeReturnsEmpty(int year, int month, int day)
    {
        var result = LunarDateFormatter.FormatShort(new DateOnly(year, month, day));
        Assert.Equal(string.Empty, result);
    }

    [Theory]
    [InlineData("#34C759", 52, 199, 89)]
    [InlineData("FF3B30", 255, 59, 48)]
    [InlineData("#80007AFF", 0, 122, 255)]
    [InlineData("#F0A", 255, 0, 170)]
    public void ParseHexToRgb_ValidFormats_ReturnExpectedRgb(string hex, byte r, byte g, byte b)
    {
        var parsed = CalendarViewProjector.ParseHexToRgb(hex);
        Assert.Equal(new RgbColor(r, g, b), parsed);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("#12345")]
    [InlineData("#GGGGGG")]
    public void ParseHexToRgb_InvalidFormats_ReturnNull(string? hex)
    {
        Assert.Null(CalendarViewProjector.ParseHexToRgb(hex));
    }

    [Fact]
    public void BuildMonthGrid_MondayStartAndSundayStart_AlwaysReturn42CellsWithAccurateFlags()
    {
        // December 2026: 2026-12-01 is Tuesday.
        var today = new DateOnly(2026, 12, 28);
        var selected = new DateOnly(2026, 12, 31);

        var mondayGrid = CalendarViewProjector.BuildMonthGrid(
            2026, 12, today, selected, weekStartsOnMonday: true, []);

        Assert.Equal(2026, mondayGrid.Year);
        Assert.Equal(12, mondayGrid.Month);
        Assert.True(mondayGrid.WeekStartsOnMonday);
        Assert.Equal(42, mondayGrid.Cells.Count);
        Assert.Equal(new DateOnly(2026, 11, 30), mondayGrid.Cells[0].Date);
        Assert.Equal(new DateOnly(2027, 1, 10), mondayGrid.Cells[41].Date);
        Assert.False(mondayGrid.Cells[0].IsCurrentMonth);
        Assert.True(mondayGrid.Cells[1].IsCurrentMonth);
        Assert.Equal(new DateOnly(2026, 12, 1), mondayGrid.Cells[1].Date);
        Assert.True(mondayGrid.Cells.Single(c => c.Date == today).IsToday);
        Assert.Single(mondayGrid.Cells, c => c.IsToday);
        Assert.True(mondayGrid.Cells.Single(c => c.Date == selected).IsSelected);
        Assert.Single(mondayGrid.Cells, c => c.IsSelected);

        var sundayGrid = CalendarViewProjector.BuildMonthGrid(
            2026, 12, today, selected, weekStartsOnMonday: false, []);

        Assert.False(sundayGrid.WeekStartsOnMonday);
        Assert.Equal(42, sundayGrid.Cells.Count);
        Assert.Equal(new DateOnly(2026, 11, 29), sundayGrid.Cells[0].Date);
        Assert.Equal(new DateOnly(2027, 1, 9), sundayGrid.Cells[41].Date);
    }

    [Fact]
    public void BuildMonthGrid_MultiDayAndMidnightExclusiveEvents_SpanOnlyCoveredDays()
    {
        var events = new[]
        {
            MakeEvent("multi", "Summit", At(2026, 12, 10, 0, 0), At(2026, 12, 13, 0, 0), isAllDay: true, colorHex: "#FF9500"),
            MakeEvent("late", "Late Work", At(2026, 12, 20, 22, 0), At(2026, 12, 21, 0, 0), isAllDay: false, colorHex: "#34C759"),
            MakeEvent("zero", "Milestone", At(2026, 12, 25, 14, 0), At(2026, 12, 25, 14, 0), isAllDay: false, colorHex: "#AF52DE")
        };

        var grid = CalendarViewProjector.BuildMonthGrid(
            2026, 12, new DateOnly(2026, 12, 1), new DateOnly(2026, 12, 1), true, events);

        Assert.Equal(0, grid.Cells.Single(c => c.Date == new DateOnly(2026, 12, 9)).EventCount);
        Assert.Equal(1, grid.Cells.Single(c => c.Date == new DateOnly(2026, 12, 10)).EventCount);
        Assert.Equal(1, grid.Cells.Single(c => c.Date == new DateOnly(2026, 12, 11)).EventCount);
        Assert.Equal(1, grid.Cells.Single(c => c.Date == new DateOnly(2026, 12, 12)).EventCount);
        // Exclusive midnight end (2026-12-13 00:00) must NOT bleed onto Dec 13.
        Assert.Equal(0, grid.Cells.Single(c => c.Date == new DateOnly(2026, 12, 13)).EventCount);

        // Timed event ending at 00:00 next day must NOT bleed onto Dec 21.
        Assert.Equal(1, grid.Cells.Single(c => c.Date == new DateOnly(2026, 12, 20)).EventCount);
        Assert.Equal(0, grid.Cells.Single(c => c.Date == new DateOnly(2026, 12, 21)).EventCount);

        // Zero-duration event covers its own date only.
        Assert.Equal(1, grid.Cells.Single(c => c.Date == new DateOnly(2026, 12, 25)).EventCount);
    }

    [Fact]
    public void BuildMonthGrid_BarColorHexes_DeduplicatesCapsAt3AndOrdersAllDayFirstThenChronological()
    {
        var day = new DateOnly(2026, 12, 15);
        var events = new[]
        {
            MakeEvent("e4", "Evening", At(2026, 12, 15, 19, 0), At(2026, 12, 15, 20, 0), isAllDay: false, colorHex: "#5856D6"),
            MakeEvent("e2", "Morning", At(2026, 12, 15, 9, 0), At(2026, 12, 15, 10, 0), isAllDay: false, colorHex: "#34C759"),
            MakeEvent("e3", "Afternoon Dup", At(2026, 12, 15, 14, 0), At(2026, 12, 15, 15, 0), isAllDay: false, colorHex: "#ff3b30"),
            MakeEvent("e5", "Midday", At(2026, 12, 15, 12, 0), At(2026, 12, 15, 13, 0), isAllDay: false, colorHex: "#FF9500"),
            MakeEvent("e1", "Holiday", At(2026, 12, 15, 0, 0), At(2026, 12, 16, 0, 0), isAllDay: true, colorHex: "#FF3B30")
        };

        var grid = CalendarViewProjector.BuildMonthGrid(2026, 12, day, day, true, events);
        var cell = grid.Cells.Single(c => c.Date == day);

        Assert.Equal(5, cell.EventCount);
        // Priority order: e1 (AllDay #FF3B30), e2 (09:00 #34C759), e5 (12:00 #FF9500).
        // e3 (#ff3b30) is deduplicated against e1; e4 (#5856D6) is capped beyond 3.
        Assert.Equal(new[] { "#FF3B30", "#34C759", "#FF9500" }, cell.BarColorHexes);
    }

    [Fact]
    public void BuildAgenda_SortsDayEventsAndProjectsUpcomingPreviewWithinWindow()
    {
        var targetDate = new DateOnly(2026, 12, 28);
        var nowLocal = At(2026, 12, 28, 8, 0);

        var events = new[]
        {
            MakeEvent("d2", "Standup B", At(2026, 12, 28, 10, 0), At(2026, 12, 28, 10, 30)),
            MakeEvent("d3", "Standup A", At(2026, 12, 28, 10, 0), At(2026, 12, 28, 10, 30)),
            MakeEvent("d1", "Release Freeze", At(2026, 12, 28, 0, 0), At(2026, 12, 29, 0, 0), isAllDay: true),
            MakeEvent("d4", "Breakfast", At(2026, 12, 28, 8, 30), At(2026, 12, 28, 9, 0)),
            // Multi-day event starting on targetDate continuing into tomorrow should NOT become NextUpcomingEvent.
            MakeEvent("d0", "MultiDay", At(2026, 12, 28, 0, 0), At(2026, 12, 30, 0, 0), isAllDay: true),
            // Upcoming within 3 days (Dec 29..Dec 31):
            MakeEvent("u2", "Design Review", At(2026, 12, 30, 14, 0), At(2026, 12, 30, 15, 0)),
            MakeEvent("u1", "Client Call", At(2026, 12, 29, 10, 0), At(2026, 12, 29, 11, 0)),
            MakeEvent("u3", "Year End", At(2026, 12, 31, 16, 0), At(2026, 12, 31, 17, 0)),
            // Beyond upcomingDays = 3 (Jan 1):
            MakeEvent("u4", "New Year", At(2027, 1, 1, 0, 0), At(2027, 1, 2, 0, 0), isAllDay: true)
        };

        var agenda = CalendarViewProjector.BuildAgenda(targetDate, nowLocal, upcomingDays: 3, enableImminentGlow: true, events);

        Assert.Equal(targetDate, agenda.TargetDate);
        Assert.Equal(new[] { "d1", "d0", "d4", "d3", "d2" }, agenda.DayEvents.Select(e => e.Uid));
        Assert.NotNull(agenda.NextUpcomingEvent);
        Assert.Equal("u1", agenda.NextUpcomingEvent!.Uid);
        Assert.Equal(2, agenda.UpcomingAdditionalCount);
    }

    [Fact]
    public void BuildAgenda_ImminentDetection_HandlesInProgressUpcomingBoundaryAllDayAndToggle()
    {
        var today = new DateOnly(2026, 12, 28);
        var now = At(2026, 12, 28, 10, 0);

        // 1. In-progress event with dark calendar color gets lifted glow.
        var inProgress = MakeEvent("cur", "Deep Work", At(2026, 12, 28, 9, 30), At(2026, 12, 28, 11, 0), colorHex: "#101830");
        var resInProgress = CalendarViewProjector.BuildAgenda(today, now, 3, enableImminentGlow: true, [inProgress]);
        Assert.Equal("cur", resInProgress.ImminentEvent?.Uid);
        Assert.True(resInProgress.IsImminentInProgress);
        Assert.Equal(TimeSpan.Zero, resInProgress.TimeUntilImminent);
        Assert.NotNull(resInProgress.ImminentGlowColor);
        var lum = (0.2126 * resInProgress.ImminentGlowColor!.Value.R
                 + 0.7152 * resInProgress.ImminentGlowColor!.Value.G
                 + 0.0722 * resInProgress.ImminentGlowColor!.Value.B) / 255.0;
        Assert.True(lum >= 0.34, $"Expected lifted luminance >= 0.34, got {lum:F3}");

        // 2. Upcoming <= 15 min beats in-progress; upcoming > 15 min yields to in-progress.
        var soon10 = MakeEvent("soon10", "Quick Sync", At(2026, 12, 28, 10, 10), At(2026, 12, 28, 10, 30), colorHex: "#34C759");
        var resSoon10 = CalendarViewProjector.BuildAgenda(today, now, 3, enableImminentGlow: true, [inProgress, soon10]);
        Assert.Equal("soon10", resSoon10.ImminentEvent?.Uid);
        Assert.False(resSoon10.IsImminentInProgress);
        Assert.Equal(TimeSpan.FromMinutes(10), resSoon10.TimeUntilImminent);
        Assert.Equal(new RgbColor(52, 199, 89), resSoon10.ImminentGlowColor);

        var later30 = MakeEvent("later30", "Lunch Prep", At(2026, 12, 28, 10, 30), At(2026, 12, 28, 11, 0), colorHex: "#34C759");
        var resLater30 = CalendarViewProjector.BuildAgenda(today, now, 3, enableImminentGlow: true, [inProgress, later30]);
        Assert.Equal("cur", resLater30.ImminentEvent?.Uid);
        Assert.True(resLater30.IsImminentInProgress);

        // 3. Upcoming at exact 60 min boundary triggers; 61 min does NOT trigger.
        var at60 = MakeEvent("at60", "At 60", At(2026, 12, 28, 11, 0), At(2026, 12, 28, 12, 0), colorHex: "#007AFF");
        var res60 = CalendarViewProjector.BuildAgenda(today, now, 3, enableImminentGlow: true, [at60]);
        Assert.Equal("at60", res60.ImminentEvent?.Uid);
        Assert.Equal(TimeSpan.FromMinutes(60), res60.TimeUntilImminent);
        Assert.NotNull(res60.ImminentGlowColor);

        var at61 = MakeEvent("at61", "At 61", At(2026, 12, 28, 11, 1), At(2026, 12, 28, 12, 0), colorHex: "#007AFF");
        var res61 = CalendarViewProjector.BuildAgenda(today, now, 3, enableImminentGlow: true, [at61]);
        Assert.Null(res61.ImminentEvent);
        Assert.Null(res61.TimeUntilImminent);
        Assert.Null(res61.ImminentGlowColor);

        // 4. All-day events are ignored for imminent countdown glow.
        var allDay = MakeEvent("allday", "Holiday", At(2026, 12, 28, 0, 0), At(2026, 12, 29, 0, 0), isAllDay: true, colorHex: "#FF3B30");
        var resAllDay = CalendarViewProjector.BuildAgenda(today, now, 3, enableImminentGlow: true, [allDay]);
        Assert.Null(resAllDay.ImminentEvent);
        Assert.Null(resAllDay.ImminentGlowColor);

        // 5. enableImminentGlow == false suppresses ImminentGlowColor.
        var resDisabled = CalendarViewProjector.BuildAgenda(today, now, 3, enableImminentGlow: false, [at60]);
        Assert.Null(resDisabled.ImminentGlowColor);

        // 6. Pure black and saturated dark primaries are lifted cleanly while keeping hue.
        var pureBlack = MakeEvent("blk", "Night", At(2026, 12, 28, 10, 5), At(2026, 12, 28, 10, 30), colorHex: "#000000");
        var resBlack = CalendarViewProjector.BuildAgenda(today, now, 0, enableImminentGlow: true, [pureBlack]);
        Assert.NotNull(resBlack.ImminentGlowColor);
        Assert.True(resBlack.ImminentGlowColor!.Value.R >= 88);
        Assert.Equal(0, resBlack.UpcomingAdditionalCount);
        Assert.Null(resBlack.NextUpcomingEvent);

        var darkBlue = MakeEvent("blu", "Navy", At(2026, 12, 28, 10, 5), At(2026, 12, 28, 10, 30), colorHex: "#000080");
        var resBlue = CalendarViewProjector.BuildAgenda(today, now, 3, enableImminentGlow: true, [darkBlue]);
        Assert.NotNull(resBlue.ImminentGlowColor);
        var blueLum = (0.2126 * resBlue.ImminentGlowColor!.Value.R
                     + 0.7152 * resBlue.ImminentGlowColor!.Value.G
                     + 0.0722 * resBlue.ImminentGlowColor!.Value.B) / 255.0;
        Assert.True(blueLum >= 0.34, $"Expected lifted blue luminance >= 0.34, got {blueLum:F3}");
        Assert.True(resBlue.ImminentGlowColor!.Value.B > resBlue.ImminentGlowColor!.Value.R);
    }
}
