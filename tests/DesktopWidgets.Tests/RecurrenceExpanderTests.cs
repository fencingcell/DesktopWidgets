using DesktopWidgets.Core.Models;
using DesktopWidgets.Core.Services;
using Xunit;

namespace DesktopWidgets.Tests;

public sealed class RecurrenceExpanderTests
{
    private const string CalId = "cal-work";
    private const string CalName = "Work";
    private const string CalColor = "#4F8CFF";

    private static readonly TimeZoneInfo ShanghaiTz = ResolveTimeZone("Asia/Shanghai", "China Standard Time");
    private static readonly TimeZoneInfo NewYorkTz = ResolveTimeZone("America/New_York", "Eastern Standard Time");

    private static TimeZoneInfo ResolveTimeZone(string ianaId, string windowsId)
    {
        if (TimeZoneInfo.TryFindSystemTimeZoneById(ianaId, out var tz))
        {
            return tz;
        }

        return TimeZoneInfo.FindSystemTimeZoneById(windowsId);
    }

    private static ParsedVEvent MakeEvent(
        string uid,
        string summary,
        DateTimeOffset start,
        DateTimeOffset end,
        bool isAllDay = false,
        string? startTzId = null,
        string? rrule = null,
        IReadOnlyList<IcsDateValue>? exDates = null,
        IcsDateValue? recurrenceId = null,
        bool isCancelled = false,
        string? location = null,
        string? description = null,
        string? actionUrl = null,
        string? sourceHref = null,
        string? etag = null)
        => new(
            Uid: uid,
            Summary: summary,
            Start: start,
            End: end,
            IsAllDay: isAllDay,
            StartTzId: startTzId,
            RRule: rrule,
            ExDates: exDates ?? [],
            RecurrenceId: recurrenceId,
            IsCancelled: isCancelled,
            Location: location,
            Description: description,
            ActionUrl: actionUrl,
            SourceHref: sourceHref,
            ETag: etag);

    [Fact]
    public void Expand_SingleNonRecurringEvents_HandlesInsideOutsideBoundaryAndZeroDuration()
    {
        var windowStart = new DateOnly(2026, 12, 28);
        var windowEnd = new DateOnly(2026, 12, 30);

        var events = new[]
        {
            MakeEvent(
                "inside",
                "Inside Timed",
                new DateTimeOffset(2026, 12, 29, 9, 0, 0, TimeSpan.FromHours(8)),
                new DateTimeOffset(2026, 12, 29, 10, 0, 0, TimeSpan.FromHours(8)),
                startTzId: "Asia/Shanghai",
                location: "Room A",
                description: "Agenda",
                actionUrl: "https://meet.example.com/inside",
                sourceHref: "/cal/inside.ics",
                etag: "\"e1\""),
            MakeEvent(
                "before",
                "Before Window",
                new DateTimeOffset(2026, 12, 27, 23, 0, 0, TimeSpan.FromHours(8)),
                new DateTimeOffset(2026, 12, 28, 0, 0, 0, TimeSpan.FromHours(8))),
            MakeEvent(
                "after",
                "After Window",
                new DateTimeOffset(2026, 12, 31, 0, 0, 0, TimeSpan.FromHours(8)),
                new DateTimeOffset(2026, 12, 31, 1, 0, 0, TimeSpan.FromHours(8))),
            MakeEvent(
                "overlap-start",
                "Multi-Day Overlapping Start",
                new DateTimeOffset(2026, 12, 26, 0, 0, 0, TimeSpan.FromHours(8)),
                new DateTimeOffset(2026, 12, 29, 0, 0, 0, TimeSpan.FromHours(8)),
                isAllDay: true),
            MakeEvent(
                "overlap-end",
                "Multi-Day Overlapping End",
                new DateTimeOffset(2026, 12, 30, 22, 0, 0, TimeSpan.FromHours(8)),
                new DateTimeOffset(2026, 12, 31, 2, 0, 0, TimeSpan.FromHours(8))),
            MakeEvent(
                "zero-in",
                "Zero Duration In",
                new DateTimeOffset(2026, 12, 28, 0, 0, 0, TimeSpan.FromHours(8)),
                new DateTimeOffset(2026, 12, 28, 0, 0, 0, TimeSpan.FromHours(8))),
            MakeEvent(
                "zero-out",
                "Zero Duration At Exclusive End",
                new DateTimeOffset(2026, 12, 31, 0, 0, 0, TimeSpan.FromHours(8)),
                new DateTimeOffset(2026, 12, 31, 0, 0, 0, TimeSpan.FromHours(8)))
        };

        var result = RecurrenceExpander.Expand(events, CalId, CalName, CalColor, windowStart, windowEnd, ShanghaiTz);

        Assert.Equal(4, result.Count);
        Assert.Equal(
            ["overlap-start", "zero-in", "inside", "overlap-end"],
            result.Select(e => e.Uid).ToArray());

        var inside = result.Single(e => e.Uid == "inside");
        Assert.Equal(CalId, inside.CalendarId);
        Assert.Equal(CalName, inside.CalendarName);
        Assert.Equal(CalColor, inside.CalendarColorHex);
        Assert.Equal("Inside Timed", inside.Title);
        Assert.Equal("Room A", inside.Location);
        Assert.Equal("Agenda", inside.Description);
        Assert.Equal("https://meet.example.com/inside", inside.ActionUrl);
        Assert.Equal("/cal/inside.ics", inside.SourceHref);
        Assert.Equal("\"e1\"", inside.ETag);
    }

    [Fact]
    public void Expand_AllDayEventParsedInDifferentZone_NormalizesToTargetMidnight()
    {
        var ev = MakeEvent(
            "allday-utc",
            "All Day UTC Origin",
            new DateTimeOffset(2026, 12, 28, 0, 0, 0, TimeSpan.Zero),
            new DateTimeOffset(2026, 12, 29, 0, 0, 0, TimeSpan.Zero),
            isAllDay: true);

        var result = RecurrenceExpander.Expand(
            [ev],
            CalId,
            CalName,
            CalColor,
            new DateOnly(2026, 12, 28),
            new DateOnly(2026, 12, 28),
            ShanghaiTz);

        var item = Assert.Single(result);
        Assert.True(item.IsAllDay);
        Assert.Equal(new DateTimeOffset(2026, 12, 28, 0, 0, 0, TimeSpan.FromHours(8)), item.StartLocal);
        Assert.Equal(new DateTimeOffset(2026, 12, 29, 0, 0, 0, TimeSpan.FromHours(8)), item.EndLocal);
    }

    [Fact]
    public void Expand_DailyInterval2Count5_ProducesExactFiveOccurrences()
    {
        var ev = MakeEvent(
            "daily-1",
            "Every Other Day",
            new DateTimeOffset(2026, 12, 20, 9, 0, 0, TimeSpan.FromHours(8)),
            new DateTimeOffset(2026, 12, 20, 9, 30, 0, TimeSpan.FromHours(8)),
            startTzId: "Asia/Shanghai",
            rrule: "FREQ=DAILY;INTERVAL=2;COUNT=5");

        var result = RecurrenceExpander.Expand(
            [ev],
            CalId,
            CalName,
            CalColor,
            new DateOnly(2026, 12, 1),
            new DateOnly(2027, 1, 31),
            ShanghaiTz);

        Assert.Equal(
            [
                new DateOnly(2026, 12, 20),
                new DateOnly(2026, 12, 22),
                new DateOnly(2026, 12, 24),
                new DateOnly(2026, 12, 26),
                new DateOnly(2026, 12, 28)
            ],
            result.Select(e => DateOnly.FromDateTime(e.StartLocal.Date)).ToArray());
    }

    [Fact]
    public void Expand_WeeklyByDayUntil_AndWkstSuVsMo()
    {
        var monWedFri = MakeEvent(
            "mwf-su",
            "MWF SU",
            new DateTimeOffset(2026, 12, 21, 10, 0, 0, TimeSpan.Zero), // Mon
            new DateTimeOffset(2026, 12, 21, 11, 0, 0, TimeSpan.Zero),
            startTzId: "UTC",
            rrule: "FREQ=WEEKLY;BYDAY=MO,WE,FR;UNTIL=20261231T235959Z;WKST=SU");

        var monWedFriMo = monWedFri with
        {
            Uid = "mwf-mo",
            RRule = "FREQ=WEEKLY;BYDAY=MO,WE,FR;UNTIL=20261231T235959Z;WKST=MO"
        };

        var expectedMwf = new[]
        {
            new DateOnly(2026, 12, 21),
            new DateOnly(2026, 12, 23),
            new DateOnly(2026, 12, 25),
            new DateOnly(2026, 12, 28),
            new DateOnly(2026, 12, 30)
        };

        var suRes = RecurrenceExpander.Expand([monWedFri], CalId, CalName, CalColor, new DateOnly(2026, 12, 20), new DateOnly(2027, 1, 10), TimeZoneInfo.Utc);
        var moRes = RecurrenceExpander.Expand([monWedFriMo], CalId, CalName, CalColor, new DateOnly(2026, 12, 20), new DateOnly(2027, 1, 10), TimeZoneInfo.Utc);

        Assert.Equal(expectedMwf, suRes.Select(e => DateOnly.FromDateTime(e.StartLocal.Date)).ToArray());
        Assert.Equal(expectedMwf, moRes.Select(e => DateOnly.FromDateTime(e.StartLocal.Date)).ToArray());

        // With INTERVAL=2 and DTSTART=Tuesday 2026-12-29, WKST=SU vs WKST=MO shifts the Sunday occurrence.
        var biweeklySu = MakeEvent(
            "bw-su",
            "Biweekly SU",
            new DateTimeOffset(2026, 12, 29, 10, 0, 0, TimeSpan.Zero), // Tuesday
            new DateTimeOffset(2026, 12, 29, 10, 30, 0, TimeSpan.Zero),
            startTzId: "UTC",
            rrule: "FREQ=WEEKLY;INTERVAL=2;BYDAY=SU,TU;WKST=SU;COUNT=3");

        var biweeklyMo = biweeklySu with
        {
            Uid = "bw-mo",
            RRule = "FREQ=WEEKLY;INTERVAL=2;BYDAY=SU,TU;WKST=MO;COUNT=3"
        };

        var bwSuRes = RecurrenceExpander.Expand([biweeklySu], CalId, CalName, CalColor, new DateOnly(2026, 12, 27), new DateOnly(2027, 1, 31), TimeZoneInfo.Utc);
        var bwMoRes = RecurrenceExpander.Expand([biweeklyMo], CalId, CalName, CalColor, new DateOnly(2026, 12, 27), new DateOnly(2027, 1, 31), TimeZoneInfo.Utc);

        // WKST=SU: Week0=[Dec27..Jan2] -> Dec29; Week2=[Jan10..Jan16] -> Jan10, Jan12
        Assert.Equal(
            [new DateOnly(2026, 12, 29), new DateOnly(2027, 1, 10), new DateOnly(2027, 1, 12)],
            bwSuRes.Select(e => DateOnly.FromDateTime(e.StartLocal.Date)).ToArray());

        // WKST=MO: Week0=[Dec28..Jan3] -> Dec29, Jan3; Week2=[Jan11..Jan17] -> Jan12
        Assert.Equal(
            [new DateOnly(2026, 12, 29), new DateOnly(2027, 1, 3), new DateOnly(2027, 1, 12)],
            bwMoRes.Select(e => DateOnly.FromDateTime(e.StartLocal.Date)).ToArray());
    }

    [Fact]
    public void Expand_MonthlyOrdinalByDayAndNegativeByMonthDay_HandlesLeapYearFeb()
    {
        var secondMonday = MakeEvent(
            "m-2mo",
            "2nd Monday",
            new DateTimeOffset(2026, 1, 12, 14, 0, 0, TimeSpan.Zero),
            new DateTimeOffset(2026, 1, 12, 15, 0, 0, TimeSpan.Zero),
            startTzId: "UTC",
            rrule: "FREQ=MONTHLY;BYDAY=2MO");

        var lastFriday = MakeEvent(
            "m-last-fr",
            "Last Friday",
            new DateTimeOffset(2026, 1, 30, 16, 0, 0, TimeSpan.Zero),
            new DateTimeOffset(2026, 1, 30, 17, 0, 0, TimeSpan.Zero),
            startTzId: "UTC",
            rrule: "FREQ=MONTHLY;BYDAY=-1FR");

        var lastDay = MakeEvent(
            "m-last-day",
            "Last Day",
            new DateTimeOffset(2026, 1, 31, 0, 0, 0, TimeSpan.Zero),
            new DateTimeOffset(2026, 2, 1, 0, 0, 0, TimeSpan.Zero),
            isAllDay: true,
            rrule: "FREQ=MONTHLY;BYMONTHDAY=-1");

        var res2Mo = RecurrenceExpander.Expand([secondMonday], CalId, CalName, CalColor, new DateOnly(2026, 1, 1), new DateOnly(2026, 3, 31), TimeZoneInfo.Utc);
        Assert.Equal(
            [new DateOnly(2026, 1, 12), new DateOnly(2026, 2, 9), new DateOnly(2026, 3, 9)],
            res2Mo.Select(e => DateOnly.FromDateTime(e.StartLocal.Date)).ToArray());

        var resLastFr = RecurrenceExpander.Expand([lastFriday], CalId, CalName, CalColor, new DateOnly(2026, 1, 1), new DateOnly(2026, 3, 31), TimeZoneInfo.Utc);
        Assert.Equal(
            [new DateOnly(2026, 1, 30), new DateOnly(2026, 2, 27), new DateOnly(2026, 3, 27)],
            resLastFr.Select(e => DateOnly.FromDateTime(e.StartLocal.Date)).ToArray());

        var resLastDay2026 = RecurrenceExpander.Expand([lastDay], CalId, CalName, CalColor, new DateOnly(2026, 1, 1), new DateOnly(2026, 4, 30), TimeZoneInfo.Utc);
        Assert.Equal(
            [new DateOnly(2026, 1, 31), new DateOnly(2026, 2, 28), new DateOnly(2026, 3, 31), new DateOnly(2026, 4, 30)],
            resLastDay2026.Select(e => DateOnly.FromDateTime(e.StartLocal.Date)).ToArray());

        var resLastDayLeap2028 = RecurrenceExpander.Expand([lastDay], CalId, CalName, CalColor, new DateOnly(2028, 2, 1), new DateOnly(2028, 3, 31), TimeZoneInfo.Utc);
        Assert.Equal(
            [new DateOnly(2028, 2, 29), new DateOnly(2028, 3, 31)],
            resLastDayLeap2028.Select(e => DateOnly.FromDateTime(e.StartLocal.Date)).ToArray());
    }

    [Fact]
    public void Expand_YearlyChristmasAndOldBirthdayFastForward()
    {
        var christmas = MakeEvent(
            "xmas",
            "Christmas",
            new DateTimeOffset(2020, 12, 25, 0, 0, 0, TimeSpan.Zero),
            new DateTimeOffset(2020, 12, 26, 0, 0, 0, TimeSpan.Zero),
            isAllDay: true,
            rrule: "FREQ=YEARLY;BYMONTH=12;BYMONTHDAY=25");

        var oldBirthday = MakeEvent(
            "bday-1995",
            "Birthday",
            new DateTimeOffset(1995, 5, 10, 0, 0, 0, TimeSpan.Zero),
            new DateTimeOffset(1995, 5, 11, 0, 0, 0, TimeSpan.Zero),
            isAllDay: true,
            rrule: "FREQ=YEARLY");

        var xmasRes = RecurrenceExpander.Expand([christmas], CalId, CalName, CalColor, new DateOnly(2026, 12, 1), new DateOnly(2027, 1, 5), ShanghaiTz);
        var xmas = Assert.Single(xmasRes);
        Assert.Equal(new DateTimeOffset(2026, 12, 25, 0, 0, 0, TimeSpan.FromHours(8)), xmas.StartLocal);

        var bdayRes = RecurrenceExpander.Expand([oldBirthday], CalId, CalName, CalColor, new DateOnly(2026, 1, 1), new DateOnly(2026, 12, 31), ShanghaiTz);
        var bday = Assert.Single(bdayRes);
        Assert.Equal(new DateTimeOffset(2026, 5, 10, 0, 0, 0, TimeSpan.FromHours(8)), bday.StartLocal);
    }

    [Fact]
    public void Expand_OldDailyInterval2FastForward_PreservesParity()
    {
        // 1995-01-01 to 2026-12-28: compute exact day difference
        var dtStart = new DateOnly(1995, 1, 1);
        var expectedFirst = dtStart;
        var winStart = new DateOnly(2026, 12, 28);
        var diff = winStart.DayNumber - dtStart.DayNumber;
        expectedFirst = dtStart.AddDays(diff % 2 == 0 ? diff : diff + 1);

        var ev = MakeEvent(
            "old-daily-2",
            "Even Cadence",
            new DateTimeOffset(1995, 1, 1, 8, 0, 0, TimeSpan.Zero),
            new DateTimeOffset(1995, 1, 1, 9, 0, 0, TimeSpan.Zero),
            startTzId: "UTC",
            rrule: "FREQ=DAILY;INTERVAL=2");

        var result = RecurrenceExpander.Expand([ev], CalId, CalName, CalColor, winStart, new DateOnly(2027, 1, 2), TimeZoneInfo.Utc);

        Assert.NotEmpty(result);
        Assert.Equal(expectedFirst, DateOnly.FromDateTime(result[0].StartLocal.Date));
        foreach (var item in result)
        {
            var d = DateOnly.FromDateTime(item.StartLocal.Date);
            Assert.Equal(0, (d.DayNumber - dtStart.DayNumber) % 2);
        }
    }

    [Fact]
    public void Expand_ExDate_ExcludesTimedAllDayAndDateOnlyOnTimed()
    {
        var timedMaster = MakeEvent(
            "timed-ex",
            "Standup",
            new DateTimeOffset(2026, 12, 28, 9, 0, 0, TimeSpan.FromHours(8)),
            new DateTimeOffset(2026, 12, 28, 9, 30, 0, TimeSpan.FromHours(8)),
            startTzId: "Asia/Shanghai",
            rrule: "FREQ=DAILY;COUNT=5",
            exDates:
            [
                // Exact UTC match for 2026-12-29 09:00+08:00 (01:00Z)
                new IcsDateValue(new DateTimeOffset(2026, 12, 29, 1, 0, 0, TimeSpan.Zero), IsAllDay: false, IsFloating: false, TzId: "UTC"),
                // Date-only EXDATE tolerance for 2026-12-31
                new IcsDateValue(new DateTimeOffset(2026, 12, 31, 0, 0, 0, TimeSpan.Zero), IsAllDay: true, IsFloating: true, TzId: null)
            ]);

        var allDayMaster = MakeEvent(
            "allday-ex",
            "Holiday Shift",
            new DateTimeOffset(2026, 12, 28, 0, 0, 0, TimeSpan.FromHours(8)),
            new DateTimeOffset(2026, 12, 29, 0, 0, 0, TimeSpan.FromHours(8)),
            isAllDay: true,
            rrule: "FREQ=DAILY;COUNT=3",
            exDates:
            [
                new IcsDateValue(new DateTimeOffset(2026, 12, 29, 0, 0, 0, TimeSpan.Zero), IsAllDay: true, IsFloating: true, TzId: null)
            ]);

        var timedRes = RecurrenceExpander.Expand([timedMaster], CalId, CalName, CalColor, new DateOnly(2026, 12, 28), new DateOnly(2027, 1, 5), ShanghaiTz);
        Assert.Equal(
            [new DateOnly(2026, 12, 28), new DateOnly(2026, 12, 30), new DateOnly(2027, 1, 1)],
            timedRes.Select(e => DateOnly.FromDateTime(e.StartLocal.Date)).ToArray());

        var allDayRes = RecurrenceExpander.Expand([allDayMaster], CalId, CalName, CalColor, new DateOnly(2026, 12, 28), new DateOnly(2027, 1, 5), ShanghaiTz);
        Assert.Equal(
            [new DateOnly(2026, 12, 28), new DateOnly(2026, 12, 30)],
            allDayRes.Select(e => DateOnly.FromDateTime(e.StartLocal.Date)).ToArray());
    }

    [Fact]
    public void Expand_RecurrenceId_ReplacesModifiedCancelsSingleAndEmitsOrphans()
    {
        var master = MakeEvent(
            "series-1",
            "Daily Sync",
            new DateTimeOffset(2026, 12, 28, 9, 0, 0, TimeSpan.FromHours(8)),
            new DateTimeOffset(2026, 12, 28, 9, 30, 0, TimeSpan.FromHours(8)),
            startTzId: "Asia/Shanghai",
            rrule: "FREQ=DAILY;COUNT=4");

        // Replace Dec 29 with updated title and time (14:00-15:00)
        var modified = MakeEvent(
            "series-1",
            "Daily Sync (Moved)",
            new DateTimeOffset(2026, 12, 29, 14, 0, 0, TimeSpan.FromHours(8)),
            new DateTimeOffset(2026, 12, 29, 15, 0, 0, TimeSpan.FromHours(8)),
            startTzId: "Asia/Shanghai",
            recurrenceId: new IcsDateValue(
                new DateTimeOffset(2026, 12, 29, 1, 0, 0, TimeSpan.Zero),
                IsAllDay: false,
                IsFloating: false,
                TzId: "UTC"));

        // Cancel Dec 30 only
        var cancelledOcc = MakeEvent(
            "series-1",
            "Daily Sync (Cancelled)",
            new DateTimeOffset(2026, 12, 30, 9, 0, 0, TimeSpan.FromHours(8)),
            new DateTimeOffset(2026, 12, 30, 9, 30, 0, TimeSpan.FromHours(8)),
            startTzId: "Asia/Shanghai",
            recurrenceId: new IcsDateValue(
                new DateTimeOffset(2026, 12, 30, 9, 0, 0, TimeSpan.FromHours(8)),
                IsAllDay: false,
                IsFloating: false,
                TzId: "Asia/Shanghai"),
            isCancelled: true);

        // Orphan non-cancelled override inside window (no master)
        var orphanActive = MakeEvent(
            "orphan-1",
            "Orphan Occurrence",
            new DateTimeOffset(2026, 12, 29, 16, 0, 0, TimeSpan.FromHours(8)),
            new DateTimeOffset(2026, 12, 29, 17, 0, 0, TimeSpan.FromHours(8)),
            recurrenceId: new IcsDateValue(
                new DateTimeOffset(2026, 12, 29, 15, 0, 0, TimeSpan.FromHours(8)),
                IsAllDay: false,
                IsFloating: false,
                TzId: "Asia/Shanghai"));

        // Orphan cancelled override (must not emit)
        var orphanCancelled = MakeEvent(
            "orphan-2",
            "Orphan Cancelled",
            new DateTimeOffset(2026, 12, 29, 18, 0, 0, TimeSpan.FromHours(8)),
            new DateTimeOffset(2026, 12, 29, 19, 0, 0, TimeSpan.FromHours(8)),
            recurrenceId: new IcsDateValue(
                new DateTimeOffset(2026, 12, 29, 18, 0, 0, TimeSpan.FromHours(8)),
                IsAllDay: false,
                IsFloating: false,
                TzId: "Asia/Shanghai"),
            isCancelled: true);

        var result = RecurrenceExpander.Expand(
            [master, modified, cancelledOcc, orphanActive, orphanCancelled],
            CalId,
            CalName,
            CalColor,
            new DateOnly(2026, 12, 28),
            new DateOnly(2027, 1, 2),
            ShanghaiTz);

        Assert.Equal(4, result.Count);
        Assert.Equal("Daily Sync", result[0].Title);
        Assert.Equal(new DateTimeOffset(2026, 12, 28, 9, 0, 0, TimeSpan.FromHours(8)), result[0].StartLocal);

        Assert.Equal("Daily Sync (Moved)", result[1].Title);
        Assert.Equal(new DateTimeOffset(2026, 12, 29, 14, 0, 0, TimeSpan.FromHours(8)), result[1].StartLocal);
        Assert.Equal(new DateTimeOffset(2026, 12, 29, 15, 0, 0, TimeSpan.FromHours(8)), result[1].EndLocal);

        Assert.Equal("Orphan Occurrence", result[2].Title);
        Assert.Equal("orphan-1", result[2].Uid);

        Assert.Equal("Daily Sync", result[3].Title);
        Assert.Equal(new DateTimeOffset(2026, 12, 31, 9, 0, 0, TimeSpan.FromHours(8)), result[3].StartLocal);
    }

    [Fact]
    public void Expand_StandaloneCancelledEvent_IsExcluded()
    {
        var cancelled = MakeEvent(
            "cancelled-1",
            "Cancelled Event",
            new DateTimeOffset(2026, 12, 29, 10, 0, 0, TimeSpan.FromHours(8)),
            new DateTimeOffset(2026, 12, 29, 11, 0, 0, TimeSpan.FromHours(8)),
            isCancelled: true);

        var result = RecurrenceExpander.Expand(
            [cancelled],
            CalId,
            CalName,
            CalColor,
            new DateOnly(2026, 12, 28),
            new DateOnly(2026, 12, 30),
            ShanghaiTz);

        Assert.Empty(result);
    }

    [Fact]
    public void Expand_PreservesWallClockAcrossDstInSourceZone()
    {
        // US DST spring-forward 2026-03-08 02:00 EST -> 03:00 EDT
        var master = MakeEvent(
            "ny-dst",
            "NY Morning Call",
            new DateTimeOffset(2026, 3, 7, 9, 0, 0, TimeSpan.FromHours(-5)),
            new DateTimeOffset(2026, 3, 7, 10, 0, 0, TimeSpan.FromHours(-5)),
            startTzId: "America/New_York",
            rrule: "FREQ=DAILY;COUNT=3");

        var inNy = RecurrenceExpander.Expand(
            [master],
            CalId,
            CalName,
            CalColor,
            new DateOnly(2026, 3, 7),
            new DateOnly(2026, 3, 10),
            NewYorkTz);

        Assert.Equal(3, inNy.Count);
        Assert.Equal(new DateTimeOffset(2026, 3, 7, 9, 0, 0, TimeSpan.FromHours(-5)), inNy[0].StartLocal);
        Assert.Equal(new DateTimeOffset(2026, 3, 8, 9, 0, 0, TimeSpan.FromHours(-4)), inNy[1].StartLocal);
        Assert.Equal(new DateTimeOffset(2026, 3, 9, 9, 0, 0, TimeSpan.FromHours(-4)), inNy[2].StartLocal);

        var inShanghai = RecurrenceExpander.Expand(
            [master],
            CalId,
            CalName,
            CalColor,
            new DateOnly(2026, 3, 7),
            new DateOnly(2026, 3, 10),
            ShanghaiTz);

        Assert.Equal(3, inShanghai.Count);
        // 09:00 EST (-05:00) == 22:00+08:00; 09:00 EDT (-04:00) == 21:00+08:00
        Assert.Equal(new DateTimeOffset(2026, 3, 7, 22, 0, 0, TimeSpan.FromHours(8)), inShanghai[0].StartLocal);
        Assert.Equal(new DateTimeOffset(2026, 3, 8, 21, 0, 0, TimeSpan.FromHours(8)), inShanghai[1].StartLocal);
        Assert.Equal(new DateTimeOffset(2026, 3, 9, 21, 0, 0, TimeSpan.FromHours(8)), inShanghai[2].StartLocal);
    }

    [Fact]
    public void Expand_PathologicalAndMalformedRules_TerminateWithinSafetyCaps()
    {
        var from1900 = MakeEvent(
            "path-1900",
            "Daily Since 1900",
            new DateTimeOffset(1900, 1, 1, 9, 0, 0, TimeSpan.Zero),
            new DateTimeOffset(1900, 1, 1, 10, 0, 0, TimeSpan.Zero),
            startTzId: "UTC",
            rrule: "FREQ=DAILY;INTERVAL=1");

        var wideWindow = RecurrenceExpander.Expand(
            [from1900],
            CalId,
            CalName,
            CalColor,
            new DateOnly(1900, 1, 1),
            new DateOnly(2030, 12, 31),
            TimeZoneInfo.Utc);
        Assert.Equal(500, wideWindow.Count);

        var recentWindow = RecurrenceExpander.Expand(
            [from1900],
            CalId,
            CalName,
            CalColor,
            new DateOnly(2026, 12, 28),
            new DateOnly(2026, 12, 30),
            TimeZoneInfo.Utc);
        Assert.Equal(3, recentWindow.Count);

        var impossibleRule = MakeEvent(
            "path-feb30",
            "Feb 30 Forever",
            new DateTimeOffset(2000, 1, 1, 9, 0, 0, TimeSpan.Zero),
            new DateTimeOffset(2000, 1, 1, 10, 0, 0, TimeSpan.Zero),
            startTzId: "UTC",
            rrule: "FREQ=YEARLY;BYMONTH=2;BYMONTHDAY=30");
        Assert.Empty(RecurrenceExpander.Expand(
            [impossibleRule],
            CalId,
            CalName,
            CalColor,
            new DateOnly(2020, 1, 1),
            new DateOnly(9999, 12, 31),
            TimeZoneInfo.Utc));

        var hugeCount = MakeEvent(
            "path-count",
            "Huge Count From 1900",
            new DateTimeOffset(1900, 1, 1, 9, 0, 0, TimeSpan.Zero),
            new DateTimeOffset(1900, 1, 1, 10, 0, 0, TimeSpan.Zero),
            startTzId: "UTC",
            rrule: "FREQ=DAILY;COUNT=100000");
        Assert.Empty(RecurrenceExpander.Expand(
            [hugeCount],
            CalId,
            CalName,
            CalColor,
            new DateOnly(2026, 12, 28),
            new DateOnly(2026, 12, 30),
            TimeZoneInfo.Utc));

        var zeroInterval = MakeEvent(
            "path-interval-0",
            "Zero Interval",
            new DateTimeOffset(2026, 12, 28, 9, 0, 0, TimeSpan.Zero),
            new DateTimeOffset(2026, 12, 28, 9, 30, 0, TimeSpan.Zero),
            startTzId: "UTC",
            rrule: "FREQ=DAILY;INTERVAL=0;COUNT=2");
        Assert.Equal(2, RecurrenceExpander.Expand(
            [zeroInterval],
            CalId,
            CalName,
            CalColor,
            new DateOnly(2026, 12, 28),
            new DateOnly(2026, 12, 31),
            TimeZoneInfo.Utc).Count);

        var minValueByDay = MakeEvent(
            "path-byday-minvalue",
            "MinValue ByDay",
            new DateTimeOffset(2026, 12, 28, 9, 0, 0, TimeSpan.Zero),
            new DateTimeOffset(2026, 12, 28, 9, 30, 0, TimeSpan.Zero),
            startTzId: "UTC",
            rrule: "FREQ=MONTHLY;BYDAY=-2147483648MO;COUNT=1");
        Assert.Single(RecurrenceExpander.Expand(
            [minValueByDay],
            CalId,
            CalName,
            CalColor,
            new DateOnly(2026, 12, 28),
            new DateOnly(2026, 12, 31),
            TimeZoneInfo.Utc));

        var minValueByMonthDay = MakeEvent(
            "path-bymonthday-minvalue",
            "MinValue ByMonthDay",
            new DateTimeOffset(2026, 12, 28, 9, 0, 0, TimeSpan.Zero),
            new DateTimeOffset(2026, 12, 28, 9, 30, 0, TimeSpan.Zero),
            startTzId: "UTC",
            rrule: "FREQ=MONTHLY;BYMONTHDAY=-2147483648;COUNT=1");
        Assert.Single(RecurrenceExpander.Expand(
            [minValueByMonthDay],
            CalId,
            CalName,
            CalColor,
            new DateOnly(2026, 12, 28),
            new DateOnly(2026, 12, 31),
            TimeZoneInfo.Utc));
    }

    [Fact]
    public void Expand_ComposesWithIcsParserEndToEnd()
    {
        const string ics =
            "BEGIN:VCALENDAR\r\n" +
            "VERSION:2.0\r\n" +
            "BEGIN:VEVENT\r\n" +
            "UID:e2e-standup\r\n" +
            "DTSTART;TZID=America/New_York:20260307T090000\r\n" +
            "DURATION:PT30M\r\n" +
            "RRULE:FREQ=DAILY;COUNT=4\r\n" +
            "EXDATE;TZID=America/New_York:20260309T090000\r\n" +
            "SUMMARY:Cross-TZ Standup\r\n" +
            "URL:https://meet.example.com/standup\r\n" +
            "END:VEVENT\r\n" +
            "BEGIN:VEVENT\r\n" +
            "UID:e2e-standup\r\n" +
            "RECURRENCE-ID;TZID=America/New_York:20260310T090000\r\n" +
            "DTSTART;TZID=America/New_York:20260310T103000\r\n" +
            "DURATION:PT45M\r\n" +
            "SUMMARY:Cross-TZ Standup (Shifted)\r\n" +
            "END:VEVENT\r\n" +
            "BEGIN:VEVENT\r\n" +
            "UID:e2e-allday\r\n" +
            "DTSTART;VALUE=DATE:20260308\r\n" +
            "SUMMARY:All Day Marker\r\n" +
            "END:VEVENT\r\n" +
            "END:VCALENDAR\r\n";

        var parsed = IcsParser.Parse(ics, ShanghaiTz, sourceHref: "/cal/e2e.ics", etag: "\"e2e-1\"");
        var expanded = RecurrenceExpander.Expand(
            parsed,
            CalId,
            CalName,
            CalColor,
            new DateOnly(2026, 3, 7),
            new DateOnly(2026, 3, 11),
            ShanghaiTz);

        Assert.Equal(4, expanded.Count);

        Assert.Equal("Cross-TZ Standup", expanded[0].Title);
        Assert.Equal(new DateTimeOffset(2026, 3, 7, 22, 0, 0, TimeSpan.FromHours(8)), expanded[0].StartLocal);
        Assert.Equal("https://meet.example.com/standup", expanded[0].ActionUrl);

        Assert.True(expanded[1].IsAllDay);
        Assert.Equal("All Day Marker", expanded[1].Title);
        Assert.Equal(new DateTimeOffset(2026, 3, 8, 0, 0, 0, TimeSpan.FromHours(8)), expanded[1].StartLocal);

        // 2026-03-08 09:00 EDT == 2026-03-08 21:00+08:00
        Assert.Equal("Cross-TZ Standup", expanded[2].Title);
        Assert.Equal(new DateTimeOffset(2026, 3, 8, 21, 0, 0, TimeSpan.FromHours(8)), expanded[2].StartLocal);

        // 2026-03-09 excluded by EXDATE; 2026-03-10 replaced by RECURRENCE-ID override (10:30 EDT == 22:30+08:00)
        Assert.Equal("Cross-TZ Standup (Shifted)", expanded[3].Title);
        Assert.Equal(new DateTimeOffset(2026, 3, 10, 22, 30, 0, TimeSpan.FromHours(8)), expanded[3].StartLocal);
        Assert.Equal(TimeSpan.FromMinutes(45), expanded[3].EndLocal - expanded[3].StartLocal);
    }

    [Fact]
    public void Expand_MonthlyByMonthDayAndByDayIntersection_AndEmptyWindow()
    {
        var friday13 = MakeEvent(
            "fri-13",
            "Friday the 13th",
            new DateTimeOffset(2026, 2, 13, 0, 0, 0, TimeSpan.Zero),
            new DateTimeOffset(2026, 2, 14, 0, 0, 0, TimeSpan.Zero),
            isAllDay: true,
            rrule: "FREQ=MONTHLY;BYMONTHDAY=13;BYDAY=FR");

        var res = RecurrenceExpander.Expand(
            [friday13],
            CalId,
            CalName,
            CalColor,
            new DateOnly(2026, 1, 1),
            new DateOnly(2026, 12, 31),
            TimeZoneInfo.Utc);

        Assert.Equal(
            [new DateOnly(2026, 2, 13), new DateOnly(2026, 3, 13), new DateOnly(2026, 11, 13)],
            res.Select(e => DateOnly.FromDateTime(e.StartLocal.Date)).ToArray());

        Assert.Empty(RecurrenceExpander.Expand([], CalId, CalName, CalColor, new DateOnly(2026, 1, 1), new DateOnly(2026, 1, 10)));
        Assert.Empty(RecurrenceExpander.Expand([friday13], CalId, CalName, CalColor, new DateOnly(2026, 1, 10), new DateOnly(2026, 1, 1)));
    }

    [Fact]
    public void Expand_ExtremeWindowBoundsWithNonUtcOffsets_DoNotThrow()
    {
        var minEvent = MakeEvent(
            "min-allday",
            "Epoch AllDay",
            new DateTimeOffset(1, 1, 1, 0, 0, 0, TimeSpan.Zero),
            new DateTimeOffset(1, 1, 2, 0, 0, 0, TimeSpan.Zero),
            isAllDay: true);

        var maxEvent = MakeEvent(
            "max-allday",
            "Far Future AllDay",
            new DateTimeOffset(9999, 12, 30, 0, 0, 0, TimeSpan.Zero),
            new DateTimeOffset(9999, 12, 31, 0, 0, 0, TimeSpan.Zero),
            isAllDay: true);

        var minRes = RecurrenceExpander.Expand(
            [minEvent],
            CalId,
            CalName,
            CalColor,
            DateOnly.MinValue,
            new DateOnly(1, 1, 5),
            ShanghaiTz);
        Assert.Single(minRes);
        Assert.Equal(DateTimeOffset.MinValue, minRes[0].StartLocal);

        var maxRes = RecurrenceExpander.Expand(
            [maxEvent],
            CalId,
            CalName,
            CalColor,
            new DateOnly(9999, 12, 28),
            new DateOnly(9999, 12, 30),
            NewYorkTz);
        Assert.Single(maxRes);
        Assert.Equal(new DateTimeOffset(9999, 12, 30, 0, 0, 0, TimeSpan.FromHours(-5)), maxRes[0].StartLocal);
        Assert.Equal(new DateTimeOffset(9999, 12, 31, 0, 0, 0, TimeSpan.FromHours(-5)), maxRes[0].EndLocal);

        var fullMaxRes = RecurrenceExpander.Expand(
            [maxEvent],
            CalId,
            CalName,
            CalColor,
            new DateOnly(9999, 12, 28),
            DateOnly.MaxValue,
            NewYorkTz);
        Assert.Single(fullMaxRes);
        Assert.Equal(new DateTimeOffset(9999, 12, 30, 0, 0, 0, TimeSpan.FromHours(-5)), fullMaxRes[0].StartLocal);
        Assert.Equal(new DateTimeOffset(9999, 12, 31, 0, 0, 0, TimeSpan.FromHours(-5)), fullMaxRes[0].EndLocal);

        var lateOverflowRecurring = MakeEvent(
            "max-timed-overflow",
            "Late Overflow",
            new DateTimeOffset(9999, 12, 30, 22, 0, 0, TimeSpan.FromHours(-5)),
            new DateTimeOffset(9999, 12, 30, 23, 0, 0, TimeSpan.FromHours(-5)),
            startTzId: NewYorkTz.Id,
            rrule: "FREQ=DAILY;COUNT=2");

        var overflowRes = RecurrenceExpander.Expand(
            [lateOverflowRecurring],
            CalId,
            CalName,
            CalColor,
            new DateOnly(9999, 12, 30),
            DateOnly.MaxValue,
            NewYorkTz);
        Assert.Equal(2, overflowRes.Count);
        Assert.Equal(DateTimeOffset.MaxValue, overflowRes[1].StartLocal);
    }
}
