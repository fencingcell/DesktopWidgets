using System.Globalization;
using DesktopWidgets.Core.Models;

namespace DesktopWidgets.Core.Services;

public static class RecurrenceExpander
{
    private const int MaxIterations = 5000;
    private const int MaxEmittedInstancesPerRule = 500;

    private enum RecurrenceFrequency
    {
        Daily,
        Weekly,
        Monthly,
        Yearly
    }

    private readonly record struct ByDayRule(int? Ordinal, DayOfWeek DayOfWeek);

    private sealed record ParsedRRule(
        RecurrenceFrequency Frequency,
        int Interval,
        int? Count,
        DateOnly? UntilDate,
        DateTime? UntilUtc,
        DateTime? UntilFloatingWall,
        IReadOnlyList<ByDayRule>? ByDay,
        IReadOnlyList<int>? ByMonthDay,
        IReadOnlyList<int>? ByMonth,
        DayOfWeek Wkst);

    private readonly record struct WindowBounds(
        DateOnly StartDate,
        DateOnly EndDate,
        DateTimeOffset StartLocal,
        DateTimeOffset EndExclusiveLocal,
        bool HasEndExclusive,
        TimeZoneInfo TargetTimeZone);

    private sealed class OverrideIndex
    {
        private readonly Dictionary<DateOnly, int> _byDate = [];
        private readonly Dictionary<DateTime, int> _byUtc = [];
        private readonly bool[] _consumed;
        private readonly bool[] _emitted;

        public IReadOnlyList<ParsedVEvent> Events { get; }

        public OverrideIndex(IReadOnlyList<ParsedVEvent> overrides)
        {
            Events = overrides;
            _consumed = new bool[overrides.Count];
            _emitted = new bool[overrides.Count];

            for (var i = 0; i < overrides.Count; i++)
            {
                var recId = overrides[i].RecurrenceId;
                if (recId is null)
                {
                    _consumed[i] = true;
                    continue;
                }

                if (recId.IsAllDay)
                {
                    var date = DateOnly.FromDateTime(recId.Value.Date);
                    if (_byDate.TryGetValue(date, out var previous))
                    {
                        _consumed[previous] = true;
                    }

                    _byDate[date] = i;
                }
                else
                {
                    var utc = recId.Value.UtcDateTime;
                    if (_byUtc.TryGetValue(utc, out var previous))
                    {
                        _consumed[previous] = true;
                    }

                    _byUtc[utc] = i;
                }
            }
        }

        public bool TryConsumeMatch(bool isAllDay, DateOnly occDate, DateTimeOffset occStartSource, out int index)
        {
            if (isAllDay)
            {
                if (_byDate.TryGetValue(occDate, out index))
                {
                    _consumed[index] = true;
                    return true;
                }

                index = -1;
                return false;
            }

            if (_byUtc.TryGetValue(occStartSource.UtcDateTime, out index) ||
                _byDate.TryGetValue(occDate, out index))
            {
                _consumed[index] = true;
                return true;
            }

            index = -1;
            return false;
        }

        public bool TryMarkEmitted(int index)
        {
            if (_emitted[index])
            {
                return false;
            }

            _emitted[index] = true;
            return true;
        }

        public bool IsConsumed(int index) => _consumed[index];
    }

    private sealed class ExDateSet
    {
        private readonly HashSet<DateOnly> _dates = [];
        private readonly HashSet<DateTime> _utcInstants = [];

        public ExDateSet(IReadOnlyList<IcsDateValue> exDates)
        {
            foreach (var exDate in exDates)
            {
                if (exDate.IsAllDay)
                {
                    _dates.Add(DateOnly.FromDateTime(exDate.Value.Date));
                }
                else
                {
                    _utcInstants.Add(exDate.Value.UtcDateTime);
                }
            }
        }

        public bool IsExcluded(bool isAllDay, DateOnly occDate, DateTimeOffset occStartSource)
        {
            if (isAllDay)
            {
                return _dates.Contains(occDate);
            }

            return _utcInstants.Contains(occStartSource.UtcDateTime) || _dates.Contains(occDate);
        }
    }

    public static IReadOnlyList<CalendarEventItem> Expand(
        IReadOnlyList<ParsedVEvent> rawEvents,
        string calendarId,
        string calendarName,
        string calendarColorHex,
        DateOnly windowStart,
        DateOnly windowEnd,
        TimeZoneInfo? targetTimeZone = null)
    {
        if (rawEvents.Count == 0 || windowEnd < windowStart)
        {
            return [];
        }

        var targetTz = targetTimeZone ?? TimeZoneInfo.Local;
        var hasEndExclusive = windowEnd < DateOnly.MaxValue;
        var window = new WindowBounds(
            StartDate: windowStart,
            EndDate: windowEnd,
            StartLocal: CreateDateTimeOffsetInZone(windowStart.ToDateTime(TimeOnly.MinValue), targetTz),
            EndExclusiveLocal: hasEndExclusive
                ? CreateDateTimeOffsetInZone(windowEnd.AddDays(1).ToDateTime(TimeOnly.MinValue), targetTz)
                : DateTimeOffset.MaxValue,
            HasEndExclusive: hasEndExclusive,
            TargetTimeZone: targetTz);

        var results = new List<CalendarEventItem>();
        var groupedByUid = new Dictionary<string, (List<ParsedVEvent> Masters, List<ParsedVEvent> Overrides)>(StringComparer.Ordinal);
        var unkeyedEvents = new List<ParsedVEvent>();

        foreach (var raw in rawEvents)
        {
            if (string.IsNullOrWhiteSpace(raw.Uid))
            {
                unkeyedEvents.Add(raw);
                continue;
            }

            if (!groupedByUid.TryGetValue(raw.Uid, out var bucket))
            {
                bucket = ([], []);
                groupedByUid[raw.Uid] = bucket;
            }

            if (raw.RecurrenceId is null)
            {
                bucket.Masters.Add(raw);
            }
            else
            {
                bucket.Overrides.Add(raw);
            }
        }

        foreach (var unkeyed in unkeyedEvents)
        {
            if (unkeyed.IsCancelled)
            {
                continue;
            }

            if (unkeyed.RecurrenceId is null)
            {
                ExpandMaster(unkeyed, overrideIndex: null, calendarId, calendarName, calendarColorHex, window, results);
            }
            else if (TryCreateItemIfOverlaps(unkeyed, calendarId, calendarName, calendarColorHex, window, out var orphanItem))
            {
                results.Add(orphanItem);
            }
        }

        foreach (var (_, (masters, overrides)) in groupedByUid)
        {
            var overrideIndex = overrides.Count > 0 ? new OverrideIndex(overrides) : null;
            var hasActiveMaster = false;

            foreach (var master in masters)
            {
                if (master.IsCancelled)
                {
                    continue;
                }

                hasActiveMaster = true;
                ExpandMaster(master, overrideIndex, calendarId, calendarName, calendarColorHex, window, results);
            }

            // Emit unconsumed non-cancelled overrides when either there is no master (orphan override)
            // or at least one active master exists (e.g., an occurrence originally outside the window was moved inside).
            if (overrideIndex is not null && (masters.Count == 0 || hasActiveMaster))
            {
                for (var i = 0; i < overrideIndex.Events.Count; i++)
                {
                    if (overrideIndex.IsConsumed(i))
                    {
                        continue;
                    }

                    var ov = overrideIndex.Events[i];
                    if (ov.IsCancelled || !overrideIndex.TryMarkEmitted(i))
                    {
                        continue;
                    }

                    if (TryCreateItemIfOverlaps(ov, calendarId, calendarName, calendarColorHex, window, out var orphanItem))
                    {
                        results.Add(orphanItem);
                    }
                }
            }
        }

        results.Sort(CompareCalendarItems);
        return results;
    }

    private static int CompareCalendarItems(CalendarEventItem a, CalendarEventItem b)
    {
        var cmp = a.StartLocal.CompareTo(b.StartLocal);
        if (cmp != 0)
        {
            return cmp;
        }

        cmp = a.EndLocal.CompareTo(b.EndLocal);
        if (cmp != 0)
        {
            return cmp;
        }

        cmp = b.IsAllDay.CompareTo(a.IsAllDay);
        if (cmp != 0)
        {
            return cmp;
        }

        cmp = string.Compare(a.Title, b.Title, StringComparison.Ordinal);
        if (cmp != 0)
        {
            return cmp;
        }

        return string.Compare(a.Uid, b.Uid, StringComparison.Ordinal);
    }

    private static void ExpandMaster(
        ParsedVEvent master,
        OverrideIndex? overrideIndex,
        string calendarId,
        string calendarName,
        string calendarColorHex,
        WindowBounds window,
        List<CalendarEventItem> results)
    {
        var rule = !string.IsNullOrWhiteSpace(master.RRule) ? TryParseRRule(master.RRule) : null;
        if (rule is null)
        {
            ExpandSingleOccurrence(master, overrideIndex, calendarId, calendarName, calendarColorHex, window, results);
            return;
        }

        if (rule.Count is 0)
        {
            return;
        }

        var exDates = master.ExDates.Count > 0 ? new ExDateSet(master.ExDates) : null;
        var sourceTz = master.IsAllDay
            ? window.TargetTimeZone
            : ResolveSourceTimeZone(master.StartTzId, window.TargetTimeZone);

        DateOnly dtStartDate;
        TimeOnly dtStartTime;
        int allDaySpanDays;
        TimeSpan timedDuration;

        if (master.IsAllDay)
        {
            dtStartDate = DateOnly.FromDateTime(master.Start.Date);
            var dtEndDate = DateOnly.FromDateTime(master.End.Date);
            allDaySpanDays = dtEndDate > dtStartDate ? dtEndDate.DayNumber - dtStartDate.DayNumber : 1;
            dtStartTime = TimeOnly.MinValue;
            timedDuration = TimeSpan.Zero;
        }
        else
        {
            var startInSource = ConvertTimeClamped(master.Start, sourceTz);
            dtStartDate = DateOnly.FromDateTime(startInSource.DateTime);
            dtStartTime = TimeOnly.FromDateTime(startInSource.DateTime);
            allDaySpanDays = 0;
            timedDuration = master.End > master.Start ? master.End - master.Start : TimeSpan.Zero;
        }

        var lookbackDays = master.IsAllDay
            ? allDaySpanDays
            : (long)Math.Ceiling(Math.Max(0.0, timedDuration.TotalDays)) + 2L;
        var targetLowerDate = window.StartDate.DayNumber > lookbackDays
            ? DateOnly.FromDayNumber(window.StartDate.DayNumber - (int)lookbackDays)
            : DateOnly.MinValue;

        var firstWeekStart = StartOfWeek(dtStartDate, rule.Wkst);
        var startPeriod = rule.Count is null && targetLowerDate > dtStartDate
            ? ComputeFastForwardPeriod(rule, dtStartDate, firstWeekStart, targetLowerDate)
            : 0L;

        var periodStopDate = window.HasEndExclusive && window.EndDate.DayNumber <= DateOnly.MaxValue.DayNumber - 2
            ? window.EndDate.AddDays(2)
            : DateOnly.MaxValue;

        var generatedCount = 0;
        var emittedCount = 0;
        var iterations = 0;
        var stop = false;
        var candidateBuffer = new List<DateOnly>(32);

        for (var period = startPeriod; !stop && iterations < MaxIterations; period++, iterations++)
        {
            if (!TryGetPeriodStartDate(rule, dtStartDate, firstWeekStart, period, out var periodStartDate))
            {
                break;
            }

            if (periodStartDate > periodStopDate)
            {
                break;
            }

            if (IsPeriodPastUntil(rule, master.IsAllDay, periodStartDate))
            {
                break;
            }

            candidateBuffer.Clear();
            GeneratePeriodDates(rule, dtStartDate, firstWeekStart, period, candidateBuffer);

            foreach (var occDate in candidateBuffer)
            {
                if (occDate < dtStartDate)
                {
                    continue;
                }

                if (master.IsAllDay)
                {
                    if (IsPastUntilAllDay(rule, occDate))
                    {
                        stop = true;
                        break;
                    }

                    if (rule.Count.HasValue && generatedCount >= rule.Count.Value)
                    {
                        stop = true;
                        break;
                    }

                    generatedCount++;

                    if (occDate > window.EndDate)
                    {
                        stop = true;
                        break;
                    }

                    if (overrideIndex is not null &&
                        overrideIndex.TryConsumeMatch(isAllDay: true, occDate, default, out var ovIndex))
                    {
                        var ov = overrideIndex.Events[ovIndex];
                        if (!ov.IsCancelled &&
                            overrideIndex.TryMarkEmitted(ovIndex) &&
                            TryCreateItemIfOverlaps(ov, calendarId, calendarName, calendarColorHex, window, out var ovItem))
                        {
                            results.Add(ovItem);
                            emittedCount++;
                            if (emittedCount >= MaxEmittedInstancesPerRule)
                            {
                                stop = true;
                                break;
                            }
                        }

                        continue;
                    }

                    if (exDates is not null && exDates.IsExcluded(isAllDay: true, occDate, default))
                    {
                        continue;
                    }

                    var occEndDate = AddDaysClamped(occDate, allDaySpanDays);
                    if (occDate <= window.EndDate && occEndDate > window.StartDate)
                    {
                        var startLocal = CreateDateTimeOffsetInZone(occDate.ToDateTime(TimeOnly.MinValue), window.TargetTimeZone);
                        var endLocal = CreateDateTimeOffsetInZone(occEndDate.ToDateTime(TimeOnly.MinValue), window.TargetTimeZone);
                        results.Add(CreateItem(master, calendarId, calendarName, calendarColorHex, startLocal, endLocal));
                        emittedCount++;
                        if (emittedCount >= MaxEmittedInstancesPerRule)
                        {
                            stop = true;
                            break;
                        }
                    }
                }
                else
                {
                    var occWall = occDate.ToDateTime(dtStartTime);
                    var occStartSource = CreateDateTimeOffsetInZone(occWall, sourceTz);

                    if (IsPastUntilTimed(rule, occDate, occWall, occStartSource))
                    {
                        stop = true;
                        break;
                    }

                    if (rule.Count.HasValue && generatedCount >= rule.Count.Value)
                    {
                        stop = true;
                        break;
                    }

                    generatedCount++;

                    var occStartLocal = ConvertTimeClamped(occStartSource, window.TargetTimeZone);
                    if (window.HasEndExclusive && occStartLocal >= window.EndExclusiveLocal)
                    {
                        stop = true;
                        break;
                    }

                    if (overrideIndex is not null &&
                        overrideIndex.TryConsumeMatch(isAllDay: false, occDate, occStartSource, out var ovIndex))
                    {
                        var ov = overrideIndex.Events[ovIndex];
                        if (!ov.IsCancelled &&
                            overrideIndex.TryMarkEmitted(ovIndex) &&
                            TryCreateItemIfOverlaps(ov, calendarId, calendarName, calendarColorHex, window, out var ovItem))
                        {
                            results.Add(ovItem);
                            emittedCount++;
                            if (emittedCount >= MaxEmittedInstancesPerRule)
                            {
                                stop = true;
                                break;
                            }
                        }

                        continue;
                    }

                    if (exDates is not null && exDates.IsExcluded(isAllDay: false, occDate, occStartSource))
                    {
                        continue;
                    }

                    var occEndSource = AddDurationClamped(occStartSource, timedDuration);
                    var occEndLocal = ConvertTimeClamped(occEndSource, window.TargetTimeZone);
                    if (TimedOverlapsWindow(occStartLocal, occEndLocal, window))
                    {
                        results.Add(CreateItem(master, calendarId, calendarName, calendarColorHex, occStartLocal, occEndLocal));
                        emittedCount++;
                        if (emittedCount >= MaxEmittedInstancesPerRule)
                        {
                            stop = true;
                            break;
                        }
                    }
                }
            }
        }
    }

    private static void ExpandSingleOccurrence(
        ParsedVEvent master,
        OverrideIndex? overrideIndex,
        string calendarId,
        string calendarName,
        string calendarColorHex,
        WindowBounds window,
        List<CalendarEventItem> results)
    {
        if (overrideIndex is not null)
        {
            var sourceTz = master.IsAllDay
                ? window.TargetTimeZone
                : ResolveSourceTimeZone(master.StartTzId, window.TargetTimeZone);
            var startInSource = master.IsAllDay ? master.Start : ConvertTimeClamped(master.Start, sourceTz);
            var occDate = master.IsAllDay
                ? DateOnly.FromDateTime(master.Start.Date)
                : DateOnly.FromDateTime(startInSource.DateTime);

            if (overrideIndex.TryConsumeMatch(master.IsAllDay, occDate, startInSource, out var ovIndex))
            {
                var ov = overrideIndex.Events[ovIndex];
                if (!ov.IsCancelled &&
                    overrideIndex.TryMarkEmitted(ovIndex) &&
                    TryCreateItemIfOverlaps(ov, calendarId, calendarName, calendarColorHex, window, out var ovItem))
                {
                    results.Add(ovItem);
                }

                return;
            }
        }

        if (TryCreateItemIfOverlaps(master, calendarId, calendarName, calendarColorHex, window, out var item))
        {
            results.Add(item);
        }
    }

    private static bool TryCreateItemIfOverlaps(
        ParsedVEvent ev,
        string calendarId,
        string calendarName,
        string calendarColorHex,
        WindowBounds window,
        out CalendarEventItem item)
    {
        if (ev.IsAllDay)
        {
            var startDate = DateOnly.FromDateTime(ev.Start.Date);
            var rawEndDate = DateOnly.FromDateTime(ev.End.Date);
            var endDate = rawEndDate > startDate ? rawEndDate : AddDaysClamped(startDate, 1);

            if (startDate <= window.EndDate && endDate > window.StartDate)
            {
                var startLocal = CreateDateTimeOffsetInZone(startDate.ToDateTime(TimeOnly.MinValue), window.TargetTimeZone);
                var endLocal = CreateDateTimeOffsetInZone(endDate.ToDateTime(TimeOnly.MinValue), window.TargetTimeZone);
                item = CreateItem(ev, calendarId, calendarName, calendarColorHex, startLocal, endLocal);
                return true;
            }

            item = default!;
            return false;
        }

        var timedStartLocal = ConvertTimeClamped(ev.Start, window.TargetTimeZone);
        var timedEndSource = ev.End > ev.Start ? ev.End : ev.Start;
        var timedEndLocal = ConvertTimeClamped(timedEndSource, window.TargetTimeZone);
        if (TimedOverlapsWindow(timedStartLocal, timedEndLocal, window))
        {
            item = CreateItem(ev, calendarId, calendarName, calendarColorHex, timedStartLocal, timedEndLocal);
            return true;
        }

        item = default!;
        return false;
    }

    private static CalendarEventItem CreateItem(
        ParsedVEvent source,
        string calendarId,
        string calendarName,
        string calendarColorHex,
        DateTimeOffset startLocal,
        DateTimeOffset endLocal)
        => new(
            Uid: source.Uid,
            CalendarId: calendarId,
            CalendarName: calendarName,
            CalendarColorHex: calendarColorHex,
            Title: source.Summary,
            StartLocal: startLocal,
            EndLocal: endLocal,
            IsAllDay: source.IsAllDay,
            Location: source.Location,
            Description: source.Description,
            ActionUrl: source.ActionUrl,
            SourceHref: source.SourceHref,
            ETag: source.ETag);

    private static bool TimedOverlapsWindow(DateTimeOffset startLocal, DateTimeOffset endLocal, WindowBounds window)
    {
        if (endLocal <= startLocal)
        {
            return startLocal >= window.StartLocal && (!window.HasEndExclusive || startLocal < window.EndExclusiveLocal);
        }

        return (!window.HasEndExclusive || startLocal < window.EndExclusiveLocal) && endLocal > window.StartLocal;
    }

    private static long ComputeFastForwardPeriod(
        ParsedRRule rule,
        DateOnly dtStartDate,
        DateOnly firstWeekStart,
        DateOnly targetLowerDate)
    {
        switch (rule.Frequency)
        {
            case RecurrenceFrequency.Daily:
            {
                var dayDiff = (long)targetLowerDate.DayNumber - dtStartDate.DayNumber;
                return dayDiff > 0 ? dayDiff / rule.Interval : 0L;
            }
            case RecurrenceFrequency.Weekly:
            {
                var targetWeekStart = StartOfWeek(targetLowerDate, rule.Wkst);
                var dayDiff = (long)targetWeekStart.DayNumber - firstWeekStart.DayNumber;
                return dayDiff > 0 ? (dayDiff / 7L) / rule.Interval : 0L;
            }
            case RecurrenceFrequency.Monthly:
            {
                var monthDiff = (targetLowerDate.Year - dtStartDate.Year) * 12L + (targetLowerDate.Month - dtStartDate.Month);
                return monthDiff > 0 ? monthDiff / rule.Interval : 0L;
            }
            case RecurrenceFrequency.Yearly:
            {
                var yearDiff = (long)targetLowerDate.Year - dtStartDate.Year;
                return yearDiff > 0 ? yearDiff / rule.Interval : 0L;
            }
            default:
                return 0L;
        }
    }

    private static bool TryGetPeriodStartDate(
        ParsedRRule rule,
        DateOnly dtStartDate,
        DateOnly firstWeekStart,
        long period,
        out DateOnly periodStartDate)
    {
        periodStartDate = default;
        switch (rule.Frequency)
        {
            case RecurrenceFrequency.Daily:
            {
                var remaining = (long)DateOnly.MaxValue.DayNumber - dtStartDate.DayNumber;
                if (period > remaining / rule.Interval)
                {
                    return false;
                }

                periodStartDate = DateOnly.FromDayNumber(dtStartDate.DayNumber + (int)(period * rule.Interval));
                return true;
            }
            case RecurrenceFrequency.Weekly:
            {
                var remaining = (long)DateOnly.MaxValue.DayNumber - firstWeekStart.DayNumber;
                var maxWeeks = remaining / 7L;
                if (period > maxWeeks / rule.Interval)
                {
                    return false;
                }

                periodStartDate = DateOnly.FromDayNumber(firstWeekStart.DayNumber + (int)(period * rule.Interval * 7L));
                return true;
            }
            case RecurrenceFrequency.Monthly:
            {
                const long maxMonthIndex = 9999L * 12L - 1L;
                var baseMonthIndex = (dtStartDate.Year - 1L) * 12L + (dtStartDate.Month - 1L);
                var remaining = maxMonthIndex - baseMonthIndex;
                if (period > remaining / rule.Interval)
                {
                    return false;
                }

                var monthIndex = baseMonthIndex + period * rule.Interval;
                var year = (int)(monthIndex / 12L) + 1;
                var month = (int)(monthIndex % 12L) + 1;
                periodStartDate = new DateOnly(year, month, 1);
                return true;
            }
            case RecurrenceFrequency.Yearly:
            {
                var remaining = 9999L - dtStartDate.Year;
                if (period > remaining / rule.Interval)
                {
                    return false;
                }

                var year = dtStartDate.Year + (int)(period * rule.Interval);
                periodStartDate = new DateOnly(year, 1, 1);
                return true;
            }
            default:
                return false;
        }
    }

    private static void GeneratePeriodDates(
        ParsedRRule rule,
        DateOnly dtStartDate,
        DateOnly firstWeekStart,
        long period,
        List<DateOnly> buffer)
    {
        switch (rule.Frequency)
        {
            case RecurrenceFrequency.Daily:
            {
                var date = DateOnly.FromDayNumber(dtStartDate.DayNumber + (int)(period * rule.Interval));
                if (rule.ByMonth is not null && !ContainsInt(rule.ByMonth, date.Month))
                {
                    return;
                }

                if (rule.ByMonthDay is not null && !MatchesByMonthDay(date, rule.ByMonthDay))
                {
                    return;
                }

                if (rule.ByDay is not null && !MatchesByDayUnordinal(date.DayOfWeek, rule.ByDay))
                {
                    return;
                }

                buffer.Add(date);
                return;
            }
            case RecurrenceFrequency.Weekly:
            {
                var weekStart = DateOnly.FromDayNumber(firstWeekStart.DayNumber + (int)(period * rule.Interval * 7L));
                var offsets = GetSortedWeekOffsets(rule, dtStartDate.DayOfWeek);
                foreach (var offset in offsets)
                {
                    if (weekStart.DayNumber > DateOnly.MaxValue.DayNumber - offset)
                    {
                        continue;
                    }

                    var date = DateOnly.FromDayNumber(weekStart.DayNumber + offset);
                    if (rule.ByMonth is not null && !ContainsInt(rule.ByMonth, date.Month))
                    {
                        continue;
                    }

                    if (rule.ByMonthDay is not null && !MatchesByMonthDay(date, rule.ByMonthDay))
                    {
                        continue;
                    }

                    buffer.Add(date);
                }

                return;
            }
            case RecurrenceFrequency.Monthly:
            {
                var monthIndex = (dtStartDate.Year - 1L) * 12L + (dtStartDate.Month - 1L) + period * rule.Interval;
                var year = (int)(monthIndex / 12L) + 1;
                var month = (int)(monthIndex % 12L) + 1;
                if (rule.ByMonth is not null && !ContainsInt(rule.ByMonth, month))
                {
                    return;
                }

                AppendMonthCandidates(year, month, dtStartDate.Day, rule, buffer);
                return;
            }
            case RecurrenceFrequency.Yearly:
            {
                var year = dtStartDate.Year + (int)(period * rule.Interval);
                if (rule.ByMonth is null && rule.ByMonthDay is null && rule.ByDay is not null)
                {
                    AppendYearByDayCandidates(year, rule.ByDay, buffer);
                    return;
                }

                if (rule.ByMonth is not null)
                {
                    foreach (var month in rule.ByMonth)
                    {
                        AppendMonthCandidates(year, month, dtStartDate.Day, rule, buffer);
                    }
                }
                else
                {
                    AppendMonthCandidates(year, dtStartDate.Month, dtStartDate.Day, rule, buffer);
                }

                return;
            }
        }
    }

    private static List<int> GetSortedWeekOffsets(ParsedRRule rule, DayOfWeek defaultDayOfWeek)
    {
        var offsets = new List<int>(7);
        if (rule.ByDay is null)
        {
            offsets.Add(((int)defaultDayOfWeek - (int)rule.Wkst + 7) % 7);
            return offsets;
        }

        foreach (var byDay in rule.ByDay)
        {
            var offset = ((int)byDay.DayOfWeek - (int)rule.Wkst + 7) % 7;
            if (!offsets.Contains(offset))
            {
                offsets.Add(offset);
            }
        }

        offsets.Sort();
        return offsets;
    }

    private static void AppendMonthCandidates(
        int year,
        int month,
        int defaultDay,
        ParsedRRule rule,
        List<DateOnly> buffer)
    {
        var daysInMonth = DateTime.DaysInMonth(year, month);
        var hasByMonthDay = rule.ByMonthDay is not null;
        var hasByDay = rule.ByDay is not null;

        if (!hasByMonthDay && !hasByDay)
        {
            if (defaultDay <= daysInMonth)
            {
                buffer.Add(new DateOnly(year, month, defaultDay));
            }

            return;
        }

        var localStart = buffer.Count;
        if (hasByMonthDay && !hasByDay)
        {
            foreach (var md in rule.ByMonthDay!)
            {
                var day = ResolveMonthDay(md, daysInMonth);
                if (day >= 1)
                {
                    buffer.Add(new DateOnly(year, month, day));
                }
            }
        }
        else if (!hasByMonthDay && hasByDay)
        {
            foreach (var byDay in rule.ByDay!)
            {
                AppendMonthByDayCandidates(year, month, daysInMonth, byDay, buffer);
            }
        }
        else
        {
            var allowedByDay = new HashSet<DateOnly>();
            var tmp = new List<DateOnly>();
            foreach (var byDay in rule.ByDay!)
            {
                tmp.Clear();
                AppendMonthByDayCandidates(year, month, daysInMonth, byDay, tmp);
                foreach (var d in tmp)
                {
                    allowedByDay.Add(d);
                }
            }

            foreach (var md in rule.ByMonthDay!)
            {
                var day = ResolveMonthDay(md, daysInMonth);
                if (day >= 1)
                {
                    var date = new DateOnly(year, month, day);
                    if (allowedByDay.Contains(date))
                    {
                        buffer.Add(date);
                    }
                }
            }
        }

        SortAndDeduplicateRange(buffer, localStart);
    }

    private static void AppendMonthByDayCandidates(
        int year,
        int month,
        int daysInMonth,
        ByDayRule rule,
        List<DateOnly> target)
    {
        var firstOfMonth = new DateOnly(year, month, 1);
        var firstOffset = ((int)rule.DayOfWeek - (int)firstOfMonth.DayOfWeek + 7) % 7;

        if (rule.Ordinal is null)
        {
            for (var day = 1 + firstOffset; day <= daysInMonth; day += 7)
            {
                target.Add(new DateOnly(year, month, day));
            }

            return;
        }

        var ordinal = rule.Ordinal.Value;
        if (ordinal > 0)
        {
            var day = 1 + firstOffset + (ordinal - 1) * 7;
            if (day >= 1 && day <= daysInMonth)
            {
                target.Add(new DateOnly(year, month, day));
            }
        }
        else
        {
            var lastOfMonth = new DateOnly(year, month, daysInMonth);
            var backOffset = ((int)lastOfMonth.DayOfWeek - (int)rule.DayOfWeek + 7) % 7;
            var day = daysInMonth - backOffset + (ordinal + 1) * 7;
            if (day >= 1 && day <= daysInMonth)
            {
                target.Add(new DateOnly(year, month, day));
            }
        }
    }

    private static void AppendYearByDayCandidates(int year, IReadOnlyList<ByDayRule> byDayRules, List<DateOnly> buffer)
    {
        var localStart = buffer.Count;
        var jan1 = new DateOnly(year, 1, 1);
        var dec31 = new DateOnly(year, 12, 31);
        var daysInYear = dec31.DayNumber - jan1.DayNumber + 1;

        foreach (var rule in byDayRules)
        {
            var firstOffset = ((int)rule.DayOfWeek - (int)jan1.DayOfWeek + 7) % 7;
            if (rule.Ordinal is null)
            {
                for (var dayIdx = firstOffset; dayIdx < daysInYear; dayIdx += 7)
                {
                    buffer.Add(DateOnly.FromDayNumber(jan1.DayNumber + dayIdx));
                }

                continue;
            }

            var ordinal = rule.Ordinal.Value;
            if (ordinal > 0)
            {
                var dayIdx = firstOffset + (ordinal - 1) * 7;
                if (dayIdx >= 0 && dayIdx < daysInYear)
                {
                    buffer.Add(DateOnly.FromDayNumber(jan1.DayNumber + dayIdx));
                }
            }
            else
            {
                var backOffset = ((int)dec31.DayOfWeek - (int)rule.DayOfWeek + 7) % 7;
                var dayIdx = (daysInYear - 1) - backOffset + (ordinal + 1) * 7;
                if (dayIdx >= 0 && dayIdx < daysInYear)
                {
                    buffer.Add(DateOnly.FromDayNumber(jan1.DayNumber + dayIdx));
                }
            }
        }

        SortAndDeduplicateRange(buffer, localStart);
    }

    private static void SortAndDeduplicateRange(List<DateOnly> list, int startIndex)
    {
        var count = list.Count - startIndex;
        if (count <= 1)
        {
            return;
        }

        list.Sort(startIndex, count, Comparer<DateOnly>.Default);
        var writeIdx = startIndex + 1;
        for (var readIdx = startIndex + 1; readIdx < list.Count; readIdx++)
        {
            if (list[readIdx] != list[writeIdx - 1])
            {
                list[writeIdx++] = list[readIdx];
            }
        }

        if (writeIdx < list.Count)
        {
            list.RemoveRange(writeIdx, list.Count - writeIdx);
        }
    }

    private static int ResolveMonthDay(int monthDay, int daysInMonth)
    {
        if (monthDay > 0)
        {
            return monthDay <= daysInMonth ? monthDay : -1;
        }

        if (monthDay < 0)
        {
            var resolved = daysInMonth + 1 + monthDay;
            return resolved >= 1 && resolved <= daysInMonth ? resolved : -1;
        }

        return -1;
    }

    private static bool MatchesByMonthDay(DateOnly date, IReadOnlyList<int> byMonthDay)
    {
        var daysInMonth = DateTime.DaysInMonth(date.Year, date.Month);
        foreach (var md in byMonthDay)
        {
            if (ResolveMonthDay(md, daysInMonth) == date.Day)
            {
                return true;
            }
        }

        return false;
    }

    private static bool MatchesByDayUnordinal(DayOfWeek dayOfWeek, IReadOnlyList<ByDayRule> byDay)
    {
        foreach (var rule in byDay)
        {
            if (rule.DayOfWeek == dayOfWeek)
            {
                return true;
            }
        }

        return false;
    }

    private static bool ContainsInt(IReadOnlyList<int> list, int value)
    {
        foreach (var item in list)
        {
            if (item == value)
            {
                return true;
            }
        }

        return false;
    }

    private static bool IsPeriodPastUntil(ParsedRRule rule, bool isAllDay, DateOnly periodStartDate)
    {
        if (rule.UntilDate is { } untilDate)
        {
            return periodStartDate > untilDate;
        }

        if (rule.UntilUtc is { } untilUtc)
        {
            var untilDay = DateOnly.FromDateTime(untilUtc);
            return isAllDay
                ? periodStartDate > untilDay
                : periodStartDate.DayNumber > untilDay.DayNumber + 1;
        }

        if (rule.UntilFloatingWall is { } untilWall)
        {
            return periodStartDate > DateOnly.FromDateTime(untilWall);
        }

        return false;
    }

    private static bool IsPastUntilAllDay(ParsedRRule rule, DateOnly occDate)
    {
        if (rule.UntilDate is { } untilDate)
        {
            return occDate > untilDate;
        }

        if (rule.UntilUtc is { } untilUtc)
        {
            return occDate > DateOnly.FromDateTime(untilUtc);
        }

        if (rule.UntilFloatingWall is { } untilWall)
        {
            return occDate > DateOnly.FromDateTime(untilWall);
        }

        return false;
    }

    private static bool IsPastUntilTimed(ParsedRRule rule, DateOnly occDate, DateTime occWall, DateTimeOffset occStartSource)
    {
        if (rule.UntilDate is { } untilDate)
        {
            return occDate > untilDate;
        }

        if (rule.UntilUtc is { } untilUtc)
        {
            return occStartSource.UtcDateTime > untilUtc;
        }

        if (rule.UntilFloatingWall is { } untilWall)
        {
            return occWall > untilWall;
        }

        return false;
    }

    private static DateOnly StartOfWeek(DateOnly date, DayOfWeek wkst)
    {
        var diff = ((int)date.DayOfWeek - (int)wkst + 7) % 7;
        return date.DayNumber >= diff ? DateOnly.FromDayNumber(date.DayNumber - diff) : DateOnly.MinValue;
    }

    private static DateOnly AddDaysClamped(DateOnly date, int days)
    {
        if (days <= 0)
        {
            return date;
        }

        return date.DayNumber <= DateOnly.MaxValue.DayNumber - days
            ? date.AddDays(days)
            : DateOnly.MaxValue;
    }

    private static DateTimeOffset AddDurationClamped(DateTimeOffset start, TimeSpan duration)
    {
        if (duration <= TimeSpan.Zero)
        {
            return start;
        }

        return DateTimeOffset.MaxValue - start >= duration ? start.Add(duration) : DateTimeOffset.MaxValue;
    }

    private static TimeZoneInfo ResolveSourceTimeZone(string? tzid, TimeZoneInfo targetTz)
    {
        if (string.IsNullOrWhiteSpace(tzid))
        {
            return targetTz;
        }

        if (string.Equals(tzid, "UTC", StringComparison.OrdinalIgnoreCase))
        {
            return TimeZoneInfo.Utc;
        }

        return TimeZoneInfo.TryFindSystemTimeZoneById(tzid, out var resolved)
            ? resolved
            : targetTz;
    }

    private static DateTimeOffset ConvertTimeClamped(DateTimeOffset value, TimeZoneInfo targetTz)
    {
        try
        {
            return TimeZoneInfo.ConvertTime(value, targetTz);
        }
        catch (ArgumentOutOfRangeException)
        {
            return value;
        }
    }

    private static DateTimeOffset CreateDateTimeOffsetInZone(DateTime unspecifiedLocal, TimeZoneInfo tz)
    {
        var dt = DateTime.SpecifyKind(unspecifiedLocal, DateTimeKind.Unspecified);
        if (tz.IsInvalidTime(dt))
        {
            var probe = dt;
            for (var step = 0; step < 12 && tz.IsInvalidTime(probe); step++)
            {
                if (probe > DateTime.MaxValue.AddMinutes(-15))
                {
                    break;
                }

                probe = probe.AddMinutes(15);
            }

            dt = probe;
        }

        var offset = tz.GetUtcOffset(dt);
        try
        {
            return new DateTimeOffset(dt, offset);
        }
        catch (ArgumentOutOfRangeException)
        {
            return offset > TimeSpan.Zero ? DateTimeOffset.MinValue : DateTimeOffset.MaxValue;
        }
    }

    private static ParsedRRule? TryParseRRule(string raw)
    {
        RecurrenceFrequency? frequency = null;
        var interval = 1;
        int? count = null;
        DateOnly? untilDate = null;
        DateTime? untilUtc = null;
        DateTime? untilFloatingWall = null;
        List<ByDayRule>? byDay = null;
        List<int>? byMonthDay = null;
        List<int>? byMonth = null;
        var wkst = DayOfWeek.Monday;

        var parts = raw.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        foreach (var part in parts)
        {
            var eqIdx = part.IndexOf('=');
            if (eqIdx <= 0 || eqIdx == part.Length - 1)
            {
                continue;
            }

            var key = part[..eqIdx].Trim().ToUpperInvariant();
            var value = part[(eqIdx + 1)..].Trim();

            switch (key)
            {
                case "FREQ":
                    frequency = value.ToUpperInvariant() switch
                    {
                        "DAILY" => RecurrenceFrequency.Daily,
                        "WEEKLY" => RecurrenceFrequency.Weekly,
                        "MONTHLY" => RecurrenceFrequency.Monthly,
                        "YEARLY" => RecurrenceFrequency.Yearly,
                        _ => null
                    };
                    break;
                case "INTERVAL":
                    if (int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsedInterval))
                    {
                        interval = Math.Max(1, parsedInterval);
                    }

                    break;
                case "COUNT":
                    if (int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsedCount))
                    {
                        count = Math.Max(0, parsedCount);
                    }

                    break;
                case "UNTIL":
                    ParseUntil(value, ref untilDate, ref untilUtc, ref untilFloatingWall);
                    break;
                case "BYDAY":
                    byDay = ParseByDay(value);
                    break;
                case "BYMONTHDAY":
                    byMonthDay = ParseIntList(value, allowNegative: true, minAbs: 1, maxAbs: 31, sort: false);
                    break;
                case "BYMONTH":
                    byMonth = ParseIntList(value, allowNegative: false, minAbs: 1, maxAbs: 12, sort: true);
                    break;
                case "WKST":
                    if (TryParseDayOfWeek(value, out var parsedWkst))
                    {
                        wkst = parsedWkst;
                    }

                    break;
            }
        }

        if (frequency is null)
        {
            return null;
        }

        return new ParsedRRule(
            Frequency: frequency.Value,
            Interval: interval,
            Count: count,
            UntilDate: untilDate,
            UntilUtc: untilUtc,
            UntilFloatingWall: untilFloatingWall,
            ByDay: byDay is { Count: > 0 } ? byDay : null,
            ByMonthDay: byMonthDay is { Count: > 0 } ? byMonthDay : null,
            ByMonth: byMonth is { Count: > 0 } ? byMonth : null,
            Wkst: wkst);
    }

    private static void ParseUntil(
        string value,
        ref DateOnly? untilDate,
        ref DateTime? untilUtc,
        ref DateTime? untilFloatingWall)
    {
        if (value.Length == 8 &&
            DateOnly.TryParseExact(value, "yyyyMMdd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var parsedDate))
        {
            untilDate = parsedDate;
            untilUtc = null;
            untilFloatingWall = null;
            return;
        }

        if (value.EndsWith('Z') || value.EndsWith('z'))
        {
            var normalized = value[..^1].ToUpperInvariant();
            if (DateTime.TryParseExact(normalized, "yyyyMMdd'T'HHmmss", CultureInfo.InvariantCulture, DateTimeStyles.None, out var parsedUtcWall))
            {
                untilUtc = DateTime.SpecifyKind(parsedUtcWall, DateTimeKind.Utc);
                untilDate = null;
                untilFloatingWall = null;
            }

            return;
        }

        if (DateTime.TryParseExact(value.ToUpperInvariant(), "yyyyMMdd'T'HHmmss", CultureInfo.InvariantCulture, DateTimeStyles.None, out var parsedFloating))
        {
            untilFloatingWall = DateTime.SpecifyKind(parsedFloating, DateTimeKind.Unspecified);
            untilDate = null;
            untilUtc = null;
        }
    }

    private static List<ByDayRule>? ParseByDay(string value)
    {
        List<ByDayRule>? list = null;
        var tokens = value.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        foreach (var token in tokens)
        {
            if (token.Length < 2)
            {
                continue;
            }

            var dayCode = token[^2..];
            if (!TryParseDayOfWeek(dayCode, out var dow))
            {
                continue;
            }

            int? ordinal = null;
            if (token.Length > 2)
            {
                var ordText = token[..^2];
                if (!int.TryParse(ordText, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var parsedOrd) ||
                    parsedOrd is 0 or < -53 or > 53)
                {
                    continue;
                }

                ordinal = parsedOrd;
            }

            list ??= [];
            list.Add(new ByDayRule(ordinal, dow));
        }

        return list;
    }

    private static List<int>? ParseIntList(string value, bool allowNegative, int minAbs, int maxAbs, bool sort)
    {
        List<int>? list = null;
        var styles = allowNegative ? NumberStyles.AllowLeadingSign : NumberStyles.None;
        var tokens = value.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        foreach (var token in tokens)
        {
            if (!int.TryParse(token, styles, CultureInfo.InvariantCulture, out var num))
            {
                continue;
            }

            if (allowNegative)
            {
                if (num < -maxAbs || num > maxAbs || (num > -minAbs && num < minAbs))
                {
                    continue;
                }
            }
            else if (num < minAbs || num > maxAbs)
            {
                continue;
            }

            list ??= [];
            if (!list.Contains(num))
            {
                list.Add(num);
            }
        }

        if (sort && list is { Count: > 1 })
        {
            list.Sort();
        }

        return list;
    }

    private static bool TryParseDayOfWeek(string code, out DayOfWeek dayOfWeek)
    {
        switch (code.ToUpperInvariant())
        {
            case "SU":
                dayOfWeek = DayOfWeek.Sunday;
                return true;
            case "MO":
                dayOfWeek = DayOfWeek.Monday;
                return true;
            case "TU":
                dayOfWeek = DayOfWeek.Tuesday;
                return true;
            case "WE":
                dayOfWeek = DayOfWeek.Wednesday;
                return true;
            case "TH":
                dayOfWeek = DayOfWeek.Thursday;
                return true;
            case "FR":
                dayOfWeek = DayOfWeek.Friday;
                return true;
            case "SA":
                dayOfWeek = DayOfWeek.Saturday;
                return true;
            default:
                dayOfWeek = default;
                return false;
        }
    }
}
