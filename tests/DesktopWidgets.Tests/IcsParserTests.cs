using DesktopWidgets.Core.Services;
using Xunit;

namespace DesktopWidgets.Tests;

public sealed class IcsParserTests
{
    private static readonly TimeZoneInfo ShanghaiTz = ResolveShanghai();

    private static TimeZoneInfo ResolveShanghai()
    {
        if (TimeZoneInfo.TryFindSystemTimeZoneById("Asia/Shanghai", out var tz))
        {
            return tz;
        }

        return TimeZoneInfo.FindSystemTimeZoneById("China Standard Time");
    }

    [Fact]
    public void Parse_UnfoldsLinesUnescapesTextAndPreservesUtf8Chinese()
    {
        const string ics =
            "\uFEFFBEGIN:VCALENDAR\r\n" +
            "VERSION:2.0\r\n" +
            "BEGIN:VEVENT\r\n" +
            "UID:evt-utf8-1\r\n" +
            "DTSTART;VALUE=DATE:20261228\r\n" +
            "DTEND;VALUE=DATE:20261229\r\n" +
            "SUMMARY;ALTREP=\"https://example.com/a;b:c\":项目评审\\, 第一\r\n" +
            " 阶段\\; 最终版\n" +
            "LOCATION:上海\n" +
            "\t徐汇区\\\\会议室A\r\n" +
            "DESCRIPTION:议程：1. 回顾\\n2. 规划\\N3. 路径 C:\\\\docs\\\\nliteral\r\n" +
            "END:VEVENT\r\n" +
            "END:VCALENDAR\r\n";

        var events = IcsParser.Parse(ics, ShanghaiTz, sourceHref: "/cal/1.ics", etag: "\"etag-1\"");

        var ev = Assert.Single(events);
        Assert.Equal("evt-utf8-1", ev.Uid);
        Assert.Equal("项目评审, 第一阶段; 最终版", ev.Summary);
        Assert.Equal("上海徐汇区\\会议室A", ev.Location);
        Assert.Equal("议程：1. 回顾\n2. 规划\n3. 路径 C:\\docs\\nliteral", ev.Description);
        Assert.Equal("/cal/1.ics", ev.SourceHref);
        Assert.Equal("\"etag-1\"", ev.ETag);
    }

    [Fact]
    public void Parse_AllDayEventsHandleExplicitEndMissingEndAndZeroLengthFallback()
    {
        const string ics =
            "BEGIN:VCALENDAR\r\n" +
            "BEGIN:VEVENT\r\n" +
            "UID:allday-explicit\r\n" +
            "DTSTART;VALUE=DATE:20261228\r\n" +
            "DTEND;VALUE=DATE:20261229\r\n" +
            "SUMMARY:Explicit End\r\n" +
            "END:VEVENT\r\n" +
            "BEGIN:VEVENT\r\n" +
            "UID:allday-missing-end\r\n" +
            "DTSTART;VALUE=DATE:20261230\r\n" +
            "SUMMARY:Missing End\r\n" +
            "END:VEVENT\r\n" +
            "BEGIN:VEVENT\r\n" +
            "UID:allday-same-end\r\n" +
            "DTSTART:20261231\r\n" +
            "DTEND:20261231\r\n" +
            "SUMMARY:Inferred And Same End\r\n" +
            "END:VEVENT\r\n" +
            "END:VCALENDAR\r\n";

        var events = IcsParser.Parse(ics, ShanghaiTz);
        Assert.Equal(3, events.Count);

        Assert.True(events[0].IsAllDay);
        Assert.Null(events[0].StartTzId);
        Assert.Equal(new DateTimeOffset(2026, 12, 28, 0, 0, 0, TimeSpan.FromHours(8)), events[0].Start);
        Assert.Equal(new DateTimeOffset(2026, 12, 29, 0, 0, 0, TimeSpan.FromHours(8)), events[0].End);

        Assert.True(events[1].IsAllDay);
        Assert.Equal(new DateTimeOffset(2026, 12, 30, 0, 0, 0, TimeSpan.FromHours(8)), events[1].Start);
        Assert.Equal(new DateTimeOffset(2026, 12, 31, 0, 0, 0, TimeSpan.FromHours(8)), events[1].End);

        Assert.True(events[2].IsAllDay);
        Assert.Equal(new DateTimeOffset(2026, 12, 31, 0, 0, 0, TimeSpan.FromHours(8)), events[2].Start);
        Assert.Equal(new DateTimeOffset(2027, 1, 1, 0, 0, 0, TimeSpan.FromHours(8)), events[2].End);
    }

    [Fact]
    public void Parse_TimedEventsHandleUtcTzidCustomVtimezoneFloatingAndDurations()
    {
        const string ics =
            "BEGIN:VCALENDAR\r\n" +
            "BEGIN:VTIMEZONE\r\n" +
            "TZID:Custom/Plus0530\r\n" +
            "BEGIN:STANDARD\r\n" +
            "TZOFFSETFROM:+0530\r\n" +
            "TZOFFSETTO:+0530\r\n" +
            "END:STANDARD\r\n" +
            "END:VTIMEZONE\r\n" +
            "BEGIN:VTIMEZONE\r\n" +
            "TZID:Custom/Minus0330\r\n" +
            "BEGIN:STANDARD\r\n" +
            "TZOFFSETFROM:-0330\r\n" +
            "TZOFFSETTO:-0330\r\n" +
            "END:STANDARD\r\n" +
            "END:VTIMEZONE\r\n" +
            "BEGIN:VEVENT\r\n" +
            "UID:utc-evt\r\n" +
            "DTSTART:20261228T060000Z\r\n" +
            "DURATION:PT1H30M\r\n" +
            "SUMMARY:UTC Event\r\n" +
            "END:VEVENT\r\n" +
            "BEGIN:VEVENT\r\n" +
            "UID:shanghai-evt\r\n" +
            "DTSTART;TZID=Asia/Shanghai:20261228T090000\r\n" +
            "DTEND;TZID=Asia/Shanghai:20261228T101500\r\n" +
            "SUMMARY:Shanghai Event\r\n" +
            "END:VEVENT\r\n" +
            "BEGIN:VEVENT\r\n" +
            "UID:ny-evt\r\n" +
            "DTSTART;TZID=\"America/New_York\":20261228T090000\r\n" +
            "DTEND;TZID=\"America/New_York\":20261228T100000\r\n" +
            "SUMMARY:NY Event\r\n" +
            "END:VEVENT\r\n" +
            "BEGIN:VEVENT\r\n" +
            "UID:custom-pos\r\n" +
            "DTSTART;TZID=Custom/Plus0530:20261228T100000\r\n" +
            "DURATION:PT45M\r\n" +
            "SUMMARY:Custom Plus0530\r\n" +
            "END:VEVENT\r\n" +
            "BEGIN:VEVENT\r\n" +
            "UID:custom-neg\r\n" +
            "DTSTART;TZID=Custom/Minus0330:20261228T100000\r\n" +
            "DURATION:PT1H\r\n" +
            "SUMMARY:Custom Minus0330\r\n" +
            "END:VEVENT\r\n" +
            "BEGIN:VEVENT\r\n" +
            "UID:floating-evt\r\n" +
            "DTSTART:20261228T180000\r\n" +
            "SUMMARY:Floating\r\n" +
            "END:VEVENT\r\n" +
            "BEGIN:VEVENT\r\n" +
            "UID:allday-p2d\r\n" +
            "DTSTART;VALUE=DATE:20261228\r\n" +
            "DURATION:P2D\r\n" +
            "SUMMARY:Two Day Conference\r\n" +
            "END:VEVENT\r\n" +
            "END:VCALENDAR\r\n";

        var events = IcsParser.Parse(ics, ShanghaiTz);
        Assert.Equal(7, events.Count);

        var utc = events[0];
        Assert.False(utc.IsAllDay);
        Assert.Equal("UTC", utc.StartTzId);
        Assert.Equal(new DateTimeOffset(2026, 12, 28, 14, 0, 0, TimeSpan.FromHours(8)), utc.Start);
        Assert.Equal(new DateTimeOffset(2026, 12, 28, 15, 30, 0, TimeSpan.FromHours(8)), utc.End);

        var shanghai = events[1];
        Assert.Equal("Asia/Shanghai", shanghai.StartTzId);
        Assert.Equal(new DateTimeOffset(2026, 12, 28, 9, 0, 0, TimeSpan.FromHours(8)), shanghai.Start);
        Assert.Equal(new DateTimeOffset(2026, 12, 28, 10, 15, 0, TimeSpan.FromHours(8)), shanghai.End);

        var ny = events[2];
        Assert.Equal("America/New_York", ny.StartTzId);
        // 2026-12-28 09:00 EST (-05:00) == 22:00+08:00
        Assert.Equal(new DateTimeOffset(2026, 12, 28, 22, 0, 0, TimeSpan.FromHours(8)), ny.Start);
        Assert.Equal(new DateTimeOffset(2026, 12, 28, 23, 0, 0, TimeSpan.FromHours(8)), ny.End);

        var customPos = events[3];
        Assert.Equal("Custom/Plus0530", customPos.StartTzId);
        // 10:00+05:30 == 04:30Z == 12:30+08:00
        Assert.Equal(new DateTimeOffset(2026, 12, 28, 12, 30, 0, TimeSpan.FromHours(8)), customPos.Start);
        Assert.Equal(new DateTimeOffset(2026, 12, 28, 13, 15, 0, TimeSpan.FromHours(8)), customPos.End);

        var customNeg = events[4];
        Assert.Equal("Custom/Minus0330", customNeg.StartTzId);
        // 10:00-03:30 == 13:30Z == 21:30+08:00
        Assert.Equal(new DateTimeOffset(2026, 12, 28, 21, 30, 0, TimeSpan.FromHours(8)), customNeg.Start);
        Assert.Equal(new DateTimeOffset(2026, 12, 28, 22, 30, 0, TimeSpan.FromHours(8)), customNeg.End);

        var floating = events[5];
        Assert.Null(floating.StartTzId);
        Assert.Equal(new DateTimeOffset(2026, 12, 28, 18, 0, 0, TimeSpan.FromHours(8)), floating.Start);
        Assert.Equal(floating.Start, floating.End);

        var p2d = events[6];
        Assert.True(p2d.IsAllDay);
        Assert.Equal(new DateTimeOffset(2026, 12, 28, 0, 0, 0, TimeSpan.FromHours(8)), p2d.Start);
        Assert.Equal(new DateTimeOffset(2026, 12, 30, 0, 0, 0, TimeSpan.FromHours(8)), p2d.End);
    }

    [Fact]
    public void Parse_IgnoresNestedValarmFieldsAndResolvesVtimezoneDefinedAfterEvent()
    {
        const string ics =
            "BEGIN:VCALENDAR\r\n" +
            "BEGIN:VEVENT\r\n" +
            "UID:evt-alarm\r\n" +
            "DTSTART;TZID=Custom/LateTz:20261228T100000\r\n" +
            "SUMMARY:真实会议标题\r\n" +
            "DESCRIPTION:真实会议描述\r\n" +
            "DURATION:PT1H\r\n" +
            "BEGIN:VALARM\r\n" +
            "ACTION:DISPLAY\r\n" +
            "SUMMARY:Alarm Summary Should Be Ignored\r\n" +
            "DESCRIPTION:Alarm Description Should Be Ignored\r\n" +
            "DURATION:PT5M\r\n" +
            "REPEAT:3\r\n" +
            "TRIGGER:-PT15M\r\n" +
            "END:VALARM\r\n" +
            "END:VEVENT\r\n" +
            "BEGIN:VTIMEZONE\r\n" +
            "TZID:Custom/LateTz\r\n" +
            "BEGIN:STANDARD\r\n" +
            "TZOFFSETTO:+0600\r\n" +
            "END:STANDARD\r\n" +
            "END:VTIMEZONE\r\n" +
            "END:VCALENDAR\r\n";

        var ev = Assert.Single(IcsParser.Parse(ics, ShanghaiTz));
        Assert.Equal("真实会议标题", ev.Summary);
        Assert.Equal("真实会议描述", ev.Description);
        Assert.Equal(new DateTimeOffset(2026, 12, 28, 12, 0, 0, TimeSpan.FromHours(8)), ev.Start);
        Assert.Equal(new DateTimeOffset(2026, 12, 28, 13, 0, 0, TimeSpan.FromHours(8)), ev.End);
    }

    [Fact]
    public void Parse_HandlesSpringForwardInvalidLocalTimeWithoutThrowing()
    {
        const string ics =
            "BEGIN:VCALENDAR\r\n" +
            "BEGIN:VEVENT\r\n" +
            "UID:dst-gap\r\n" +
            "DTSTART;TZID=America/New_York:20260308T023000\r\n" +
            "DURATION:PT30M\r\n" +
            "SUMMARY:DST Gap\r\n" +
            "END:VEVENT\r\n" +
            "END:VCALENDAR\r\n";

        var ev = Assert.Single(IcsParser.Parse(ics, ShanghaiTz));
        Assert.Equal("America/New_York", ev.StartTzId);
        Assert.Equal(TimeSpan.FromMinutes(30), ev.End - ev.Start);
    }

    [Fact]
    public void ExtractSafeActionUrl_AcceptsHttpHttpsTrimsPunctuationAndRejectsDangerousSchemes()
    {
        Assert.Equal(
            "https://meet.example.com/abc",
            IcsParser.ExtractSafeActionUrl("https://meet.example.com/abc", null, null));

        Assert.Equal(
            "https://meet.example.com/abc",
            IcsParser.ExtractSafeActionUrl(null, null, "Join meeting (https://meet.example.com/abc)."));

        Assert.Equal(
            "https://meet.example.com/zh",
            IcsParser.ExtractSafeActionUrl(null, "线上会议（https://meet.example.com/zh）。", null));

        Assert.Equal(
            "https://en.wikipedia.org/wiki/Foo_(bar)",
            IcsParser.ExtractSafeActionUrl(null, null, "Docs: https://en.wikipedia.org/wiki/Foo_(bar)."));

        Assert.Equal(
            "http://intranet.local:8080/room?id=7",
            IcsParser.ExtractSafeActionUrl("file:///C:/Windows/cmd.exe", "http://intranet.local:8080/room?id=7", null));

        Assert.Null(IcsParser.ExtractSafeActionUrl("file:///C:/Windows/cmd.exe", null, null));
        Assert.Null(IcsParser.ExtractSafeActionUrl("javascript:alert(1)", null, null));
        Assert.Null(IcsParser.ExtractSafeActionUrl("cmd://evil", "file:///etc/passwd", "javascript:void(0)"));
        Assert.Null(IcsParser.ExtractSafeActionUrl(null, "Room 101", "No links here"));
    }

    [Fact]
    public void Parse_PopulatesActionUrlFromEventFields()
    {
        const string ics =
            "BEGIN:VCALENDAR\r\n" +
            "BEGIN:VEVENT\r\n" +
            "UID:url-explicit\r\n" +
            "DTSTART:20261228T060000Z\r\n" +
            "SUMMARY:Explicit URL\r\n" +
            "URL:https://meet.example.com/abc\r\n" +
            "END:VEVENT\r\n" +
            "BEGIN:VEVENT\r\n" +
            "UID:url-desc\r\n" +
            "DTSTART:20261228T070000Z\r\n" +
            "SUMMARY:Desc URL\r\n" +
            "URL:javascript:alert(1)\r\n" +
            "DESCRIPTION:请点击 (https://meet.example.com/join).\r\n" +
            "END:VEVENT\r\n" +
            "BEGIN:VEVENT\r\n" +
            "UID:url-blocked\r\n" +
            "DTSTART:20261228T080000Z\r\n" +
            "SUMMARY:Blocked URL\r\n" +
            "URL:cmd://evil\r\n" +
            "DESCRIPTION:Open file:///C:/Windows/cmd.exe\r\n" +
            "END:VEVENT\r\n" +
            "END:VCALENDAR\r\n";

        var events = IcsParser.Parse(ics, ShanghaiTz);
        Assert.Equal("https://meet.example.com/abc", events[0].ActionUrl);
        Assert.Equal("https://meet.example.com/join", events[1].ActionUrl);
        Assert.Null(events[2].ActionUrl);
    }

    [Fact]
    public void Parse_ParsesRRuleMultipleAndCommaSeparatedExDatesRecurrenceIdAndCancelledStatus()
    {
        const string ics =
            "BEGIN:VCALENDAR\r\n" +
            "BEGIN:VEVENT\r\n" +
            "UID:series-1\r\n" +
            "DTSTART;TZID=Asia/Shanghai:20261228T090000\r\n" +
            "DURATION:PT30M\r\n" +
            "RRULE:FREQ=DAILY;COUNT=10\r\n" +
            "EXDATE;TZID=Asia/Shanghai:20261229T090000,20261230T090000\r\n" +
            "EXDATE:20261231T010000Z\r\n" +
            "EXDATE;VALUE=DATE:20270101,20270102\r\n" +
            "SUMMARY:Daily Standup\r\n" +
            "END:VEVENT\r\n" +
            "BEGIN:VEVENT\r\n" +
            "UID:series-1\r\n" +
            "RECURRENCE-ID;TZID=America/New_York:20261230T200000\r\n" +
            "DTSTART;TZID=Asia/Shanghai:20261231T110000\r\n" +
            "DURATION:PT45M\r\n" +
            "STATUS:cancelled\r\n" +
            "SUMMARY:Standup Override\r\n" +
            "END:VEVENT\r\n" +
            "BEGIN:VEVENT\r\n" +
            "UID:allday-series\r\n" +
            "RECURRENCE-ID;VALUE=DATE:20270105\r\n" +
            "DTSTART;VALUE=DATE:20270106\r\n" +
            "SUMMARY:All-Day Override\r\n" +
            "END:VEVENT\r\n" +
            "END:VCALENDAR\r\n";

        var events = IcsParser.Parse(ics, ShanghaiTz);
        Assert.Equal(3, events.Count);

        var master = events[0];
        Assert.Equal("FREQ=DAILY;COUNT=10", master.RRule);
        Assert.False(master.IsCancelled);
        Assert.Null(master.RecurrenceId);
        Assert.Equal(5, master.ExDates.Count);
        Assert.Equal(new DateTimeOffset(2026, 12, 29, 9, 0, 0, TimeSpan.FromHours(8)), master.ExDates[0].Value);
        Assert.Equal("Asia/Shanghai", master.ExDates[0].TzId);
        Assert.False(master.ExDates[0].IsAllDay);
        Assert.Equal(new DateTimeOffset(2026, 12, 30, 9, 0, 0, TimeSpan.FromHours(8)), master.ExDates[1].Value);
        Assert.Equal(new DateTimeOffset(2026, 12, 31, 9, 0, 0, TimeSpan.FromHours(8)), master.ExDates[2].Value);
        Assert.Equal("UTC", master.ExDates[2].TzId);
        Assert.True(master.ExDates[3].IsAllDay);
        Assert.True(master.ExDates[3].IsFloating);
        Assert.Null(master.ExDates[3].TzId);
        Assert.Equal(new DateTimeOffset(2027, 1, 1, 0, 0, 0, TimeSpan.FromHours(8)), master.ExDates[3].Value);
        Assert.Equal(new DateTimeOffset(2027, 1, 2, 0, 0, 0, TimeSpan.FromHours(8)), master.ExDates[4].Value);

        var timedOverride = events[1];
        Assert.True(timedOverride.IsCancelled);
        Assert.NotNull(timedOverride.RecurrenceId);
        Assert.False(timedOverride.RecurrenceId!.IsAllDay);
        Assert.False(timedOverride.RecurrenceId.IsFloating);
        Assert.Equal("America/New_York", timedOverride.RecurrenceId.TzId);
        Assert.Equal(new DateTimeOffset(2026, 12, 31, 9, 0, 0, TimeSpan.FromHours(8)), timedOverride.RecurrenceId.Value);

        var allDayOverride = events[2];
        Assert.NotNull(allDayOverride.RecurrenceId);
        Assert.True(allDayOverride.RecurrenceId!.IsAllDay);
        Assert.True(allDayOverride.RecurrenceId.IsFloating);
        Assert.Equal(new DateTimeOffset(2027, 1, 5, 0, 0, 0, TimeSpan.FromHours(8)), allDayOverride.RecurrenceId.Value);
    }

    [Fact]
    public void Parse_MalformedAndTruncatedInputReturnsPartialValidEventsWithoutThrowing()
    {
        Assert.Empty(IcsParser.Parse("", ShanghaiTz));
        Assert.Empty(IcsParser.Parse("   \r\n  ", ShanghaiTz));
        Assert.Empty(IcsParser.Parse("NOT AN ICS FILE\r\nRANDOM:LINE\r\nEND:VEVENT", ShanghaiTz));

        const string truncatedWithOneValid =
            "BEGIN:VCALENDAR\r\n" +
            "BEGIN:VTIMEZONE\r\n" +
            "TZID:Custom/BadOffset\r\n" +
            "BEGIN:STANDARD\r\n" +
            "TZOFFSETTO:+9900\r\n" +
            "END:STANDARD\r\n" +
            "END:VTIMEZONE\r\n" +
            "MALFORMED_NO_COLON\r\n" +
            "BEGIN:VEVENT\r\n" +
            "UID:missing-dtstart\r\n" +
            "SUMMARY:Should Skip\r\n" +
            "END:VEVENT\r\n" +
            "BEGIN:VEVENT\r\n" +
            "UID:valid-one\r\n" +
            "DTSTART;TZID=Custom/BadOffset:20261228T090000\r\n" +
            "DURATION:P99999999999999D\r\n" +
            "ORGANIZER;CN=\"Unclosed quote\r\n" +
            "SUMMARY:Valid Partial\r\n" +
            "EXDATE:BADDATE,20261229T090000\r\n" +
            "RECURRENCE-ID:NOTADATE\r\n" +
            "BEGIN:VALARM\r\n" +
            "DESCRIPTION:Unclosed alarm\r\n" +
            "END:VEVENT\r\n" +
            "BEGIN:VEVENT\r\n" +
            "UID:truncated\r\n" +
            "DTSTART:20261229T100000Z\r\n" +
            "SUMMARY:Never Closed";

        var events = IcsParser.Parse(truncatedWithOneValid, ShanghaiTz);
        var ev = Assert.Single(events);
        Assert.Equal("valid-one", ev.Uid);
        Assert.Equal("Valid Partial", ev.Summary);
        // Bad offset falls back to target timezone (+08:00), overflowing duration falls back to start.
        Assert.Equal(new DateTimeOffset(2026, 12, 28, 9, 0, 0, TimeSpan.FromHours(8)), ev.Start);
        Assert.Equal(ev.Start, ev.End);
        Assert.Null(ev.RecurrenceId);
        Assert.Single(ev.ExDates);
    }

    [Fact]
    public void Parse_ExtremeSentinelDatesAndHugeDuration_DoNotThrowAndPreserveValidEvents()
    {
        var utcMinus5 = TimeZoneInfo.CreateCustomTimeZone("Test-UTC-5", TimeSpan.FromHours(-5), "Test-UTC-5", "Test-UTC-5");
        const string ics =
            "BEGIN:VCALENDAR\r\n" +
            "BEGIN:VTIMEZONE\r\n" +
            "TZID:Custom/Plus0530\r\n" +
            "BEGIN:STANDARD\r\n" +
            "TZOFFSETTO:+0530\r\n" +
            "END:STANDARD\r\n" +
            "END:VTIMEZONE\r\n" +
            "BEGIN:VTIMEZONE\r\n" +
            "TZID:Custom/Minus0500\r\n" +
            "BEGIN:STANDARD\r\n" +
            "TZOFFSETTO:-0500\r\n" +
            "END:STANDARD\r\n" +
            "END:VTIMEZONE\r\n" +
            "BEGIN:VEVENT\r\n" +
            "UID:extreme-max-date\r\n" +
            "DTSTART;VALUE=DATE:99991231\r\n" +
            "SUMMARY:Sentinel Max Date\r\n" +
            "END:VEVENT\r\n" +
            "BEGIN:VEVENT\r\n" +
            "UID:extreme-min-utc\r\n" +
            "DTSTART:00010101T000000Z\r\n" +
            "SUMMARY:Sentinel Min UTC\r\n" +
            "END:VEVENT\r\n" +
            "BEGIN:VEVENT\r\n" +
            "UID:extreme-duration\r\n" +
            "DTSTART;VALUE=DATE:20261228\r\n" +
            "DURATION:P3000000D\r\n" +
            "SUMMARY:Huge AllDay Duration\r\n" +
            "END:VEVENT\r\n" +
            "BEGIN:VEVENT\r\n" +
            "UID:extreme-tz-underflow\r\n" +
            "DTSTART;TZID=Custom/Plus0530:00010101T000000\r\n" +
            "SUMMARY:TZ Underflow\r\n" +
            "END:VEVENT\r\n" +
            "BEGIN:VEVENT\r\n" +
            "UID:extreme-tz-overflow\r\n" +
            "DTSTART;TZID=Custom/Minus0500:99991231T230000\r\n" +
            "SUMMARY:TZ Overflow\r\n" +
            "END:VEVENT\r\n" +
            "BEGIN:VEVENT\r\n" +
            "UID:valid-event\r\n" +
            "DTSTART:20261228T120000Z\r\n" +
            "DTEND:20261228T130000Z\r\n" +
            "SUMMARY:Still Valid\r\n" +
            "END:VEVENT\r\n" +
            "END:VCALENDAR\r\n";

        var eventsNegOffset = IcsParser.Parse(ics, utcMinus5);
        Assert.Contains(eventsNegOffset, e => e.Uid == "valid-event" && e.Summary == "Still Valid");
        Assert.DoesNotContain(eventsNegOffset, e => e.Uid == "extreme-tz-underflow");
        Assert.DoesNotContain(eventsNegOffset, e => e.Uid == "extreme-tz-overflow");
        var minNeg = eventsNegOffset.SingleOrDefault(e => e.Uid == "extreme-min-utc");
        if (minNeg is not null)
        {
            Assert.Equal(DateTimeOffset.MinValue, minNeg.Start);
        }

        var eventsPosOffset = IcsParser.Parse(ics, ShanghaiTz);
        Assert.Contains(eventsPosOffset, e => e.Uid == "valid-event" && e.Summary == "Still Valid");
        Assert.DoesNotContain(eventsPosOffset, e => e.Uid == "extreme-tz-underflow");
        Assert.DoesNotContain(eventsPosOffset, e => e.Uid == "extreme-tz-overflow");
    }
}
