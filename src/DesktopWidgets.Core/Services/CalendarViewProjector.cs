using System.Globalization;
using DesktopWidgets.Core.Models;

namespace DesktopWidgets.Core.Services;

/// <summary>
/// Pure projection helpers that map raw <see cref="CalendarEventItem"/> collections into
/// 42-cell month grids and daily agenda summaries with imminent-event ambient glow hints.
/// </summary>
public static class CalendarViewProjector
{
    private const int MonthGridCellCount = 42;
    private const int MaxMicroBarsPerDay = 3;
    private const double MinGlowLuminance = 0.35;

    private static readonly TimeSpan ImminentLookahead = TimeSpan.FromMinutes(60);
    private static readonly TimeSpan HighUrgencyUpcomingWindow = TimeSpan.FromMinutes(15);

    public static CalendarMonthGrid BuildMonthGrid(
        int year,
        int month,
        DateOnly today,
        DateOnly selectedDate,
        bool weekStartsOnMonday,
        IReadOnlyList<CalendarEventItem> events)
    {
        var firstOfMonth = new DateOnly(year, month, 1);
        var leadingDays = weekStartsOnMonday
            ? ((int)firstOfMonth.DayOfWeek + 6) % 7
            : (int)firstOfMonth.DayOfWeek;
        var gridStart = firstOfMonth.AddDays(-leadingDays);

        var sourceEvents = events ?? [];
        var sortedEvents = sourceEvents.Count <= 1
            ? sourceEvents
            : [.. sourceEvents.OrderBy(e => e, DayEventPriorityComparer.Instance)];

        var cells = new List<CalendarMonthCell>(MonthGridCellCount);
        for (var i = 0; i < MonthGridCellCount; i++)
        {
            var cellDate = gridStart.AddDays(i);
            var eventCount = 0;
            var barColors = new List<string>(MaxMicroBarsPerDay);
            var seenColors = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            foreach (var ev in sortedEvents)
            {
                if (!EventCoversDate(ev, cellDate))
                {
                    continue;
                }

                eventCount++;
                if (barColors.Count >= MaxMicroBarsPerDay || string.IsNullOrWhiteSpace(ev.CalendarColorHex))
                {
                    continue;
                }

                var normalizedHex = ev.CalendarColorHex.Trim();
                if (seenColors.Add(normalizedHex))
                {
                    barColors.Add(normalizedHex);
                }
            }

            cells.Add(new CalendarMonthCell(
                Date: cellDate,
                IsCurrentMonth: cellDate.Year == year && cellDate.Month == month,
                IsToday: cellDate == today,
                IsSelected: cellDate == selectedDate,
                EventCount: eventCount,
                BarColorHexes: barColors));
        }

        return new CalendarMonthGrid(year, month, weekStartsOnMonday, cells);
    }

    public static CalendarAgendaProjection BuildAgenda(
        DateOnly targetDate,
        DateTimeOffset nowLocal,
        int upcomingDays,
        bool enableImminentGlow,
        IReadOnlyList<CalendarEventItem> events)
    {
        var sourceEvents = events ?? [];

        var dayEvents = sourceEvents
            .Where(ev => EventCoversDate(ev, targetDate))
            .OrderBy(ev => ev, DayEventPriorityComparer.Instance)
            .ToArray();

        CalendarEventItem? nextUpcoming = null;
        var upcomingAdditionalCount = 0;
        if (upcomingDays > 0)
        {
            var windowStart = targetDate.AddDays(1).ToDateTime(TimeOnly.MinValue);
            var windowEndExclusive = targetDate.AddDays(upcomingDays + 1).ToDateTime(TimeOnly.MinValue);

            var upcoming = sourceEvents
                .Where(ev => ev.StartLocal.DateTime >= windowStart && ev.StartLocal.DateTime < windowEndExclusive)
                .OrderBy(ev => ev.StartLocal)
                .ThenByDescending(ev => ev.IsAllDay)
                .ThenBy(ev => ev.EndLocal)
                .ThenBy(ev => ev.Title, StringComparer.OrdinalIgnoreCase)
                .ThenBy(ev => ev.Uid, StringComparer.Ordinal)
                .ToArray();

            if (upcoming.Length > 0)
            {
                nextUpcoming = upcoming[0];
                upcomingAdditionalCount = upcoming.Length - 1;
            }
        }

        var imminent = SelectImminentEvent(sourceEvents, nowLocal);
        var isImminentInProgress = imminent is not null &&
            imminent.StartLocal <= nowLocal &&
            imminent.EndLocal > nowLocal;
        TimeSpan? timeUntilImminent = imminent is null
            ? null
            : isImminentInProgress
                ? TimeSpan.Zero
                : imminent.StartLocal - nowLocal;

        RgbColor? glowColor = enableImminentGlow && imminent is not null
            ? LiftGlowColor(ParseHexToRgb(imminent.CalendarColorHex))
            : null;

        return new CalendarAgendaProjection(
            TargetDate: targetDate,
            DayEvents: dayEvents,
            NextUpcomingEvent: nextUpcoming,
            UpcomingAdditionalCount: upcomingAdditionalCount,
            ImminentEvent: imminent,
            IsImminentInProgress: isImminentInProgress,
            TimeUntilImminent: timeUntilImminent,
            ImminentGlowColor: glowColor);
    }

    public static RgbColor? ParseHexToRgb(string? hex)
    {
        if (string.IsNullOrWhiteSpace(hex))
        {
            return null;
        }

        var span = hex.AsSpan().Trim();
        if (span.StartsWith('#'))
        {
            span = span[1..];
        }

        if (span.Length is 3 or 4)
        {
            var rgbSpan = span.Length == 4 ? span[1..] : span;
            if (TryParseHexNibble(rgbSpan[0], out var r) &&
                TryParseHexNibble(rgbSpan[1], out var g) &&
                TryParseHexNibble(rgbSpan[2], out var b))
            {
                return new RgbColor((byte)(r * 17), (byte)(g * 17), (byte)(b * 17));
            }

            return null;
        }

        if (span.Length is 6 or 8)
        {
            var rgbSpan = span.Length == 8 ? span[2..] : span;
            if (byte.TryParse(rgbSpan[..2], NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var r) &&
                byte.TryParse(rgbSpan[2..4], NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var g) &&
                byte.TryParse(rgbSpan[4..6], NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var b))
            {
                return new RgbColor(r, g, b);
            }
        }

        return null;
    }

    private static bool EventCoversDate(CalendarEventItem ev, DateOnly date)
    {
        if (ev.EndLocal <= ev.StartLocal)
        {
            return DateOnly.FromDateTime(ev.StartLocal.DateTime) == date;
        }

        var dayStart = date.ToDateTime(TimeOnly.MinValue);
        var dayEnd = date.AddDays(1).ToDateTime(TimeOnly.MinValue);
        return ev.StartLocal.DateTime < dayEnd && ev.EndLocal.DateTime > dayStart;
    }

    /// <summary>
    /// Selects the highest-urgency non-all-day event relative to <paramref name="nowLocal"/>:
    /// 1) Upcoming event starting within &lt;= 15 minutes (soonest start first).
    /// 2) Currently in-progress event (ending soonest first).
    /// 3) Upcoming event starting in (15, 60] minutes (soonest start first).
    /// </summary>
    private static CalendarEventItem? SelectImminentEvent(
        IReadOnlyList<CalendarEventItem> events,
        DateTimeOffset nowLocal)
    {
        CalendarEventItem? urgentUpcoming = null;
        CalendarEventItem? inProgress = null;
        CalendarEventItem? laterUpcoming = null;

        foreach (var ev in events)
        {
            if (ev.IsAllDay)
            {
                continue;
            }

            if (ev.StartLocal <= nowLocal && ev.EndLocal > nowLocal)
            {
                if (inProgress is null || CompareInProgress(ev, inProgress) < 0)
                {
                    inProgress = ev;
                }

                continue;
            }

            if (ev.StartLocal > nowLocal)
            {
                var delta = ev.StartLocal - nowLocal;
                if (delta <= HighUrgencyUpcomingWindow)
                {
                    if (urgentUpcoming is null || CompareUpcoming(ev, urgentUpcoming) < 0)
                    {
                        urgentUpcoming = ev;
                    }
                }
                else if (delta <= ImminentLookahead)
                {
                    if (laterUpcoming is null || CompareUpcoming(ev, laterUpcoming) < 0)
                    {
                        laterUpcoming = ev;
                    }
                }
            }
        }

        return urgentUpcoming ?? inProgress ?? laterUpcoming;
    }

    private static int CompareUpcoming(CalendarEventItem left, CalendarEventItem right)
    {
        var cmp = left.StartLocal.CompareTo(right.StartLocal);
        if (cmp != 0) return cmp;
        cmp = left.EndLocal.CompareTo(right.EndLocal);
        if (cmp != 0) return cmp;
        cmp = StringComparer.OrdinalIgnoreCase.Compare(left.Title, right.Title);
        return cmp != 0 ? cmp : StringComparer.Ordinal.Compare(left.Uid, right.Uid);
    }

    private static int CompareInProgress(CalendarEventItem left, CalendarEventItem right)
    {
        var cmp = left.EndLocal.CompareTo(right.EndLocal);
        if (cmp != 0) return cmp;
        cmp = right.StartLocal.CompareTo(left.StartLocal);
        if (cmp != 0) return cmp;
        cmp = StringComparer.OrdinalIgnoreCase.Compare(left.Title, right.Title);
        return cmp != 0 ? cmp : StringComparer.Ordinal.Compare(left.Uid, right.Uid);
    }

    private static RgbColor? LiftGlowColor(RgbColor? color)
    {
        if (color is null)
        {
            return null;
        }

        var c = color.Value;
        var luminance = ComputeLuminance(c.R, c.G, c.B);
        if (luminance >= MinGlowLuminance)
        {
            return c;
        }

        var maxChannel = Math.Max(c.R, Math.Max(c.G, c.B));
        if (maxChannel == 0 || luminance < 0.005)
        {
            var gray = (byte)Math.Round(MinGlowLuminance * 255.0);
            return new RgbColor(gray, gray, gray);
        }

        var targetScale = MinGlowLuminance / luminance;
        var maxScale = 255.0 / maxChannel;
        if (targetScale <= maxScale)
        {
            return new RgbColor(
                ClampByte(c.R * targetScale),
                ClampByte(c.G * targetScale),
                ClampByte(c.B * targetScale));
        }

        // First maximize chroma along the hue ray, then tint slightly toward white so
        // highly saturated dark primaries (e.g. #000080) also meet MinGlowLuminance.
        var rMax = c.R * maxScale;
        var gMax = c.G * maxScale;
        var bMax = c.B * maxScale;
        var maxLum = ComputeLuminance(rMax, gMax, bMax);
        var tint = Math.Clamp((MinGlowLuminance - maxLum) / Math.Max(1e-6, 1.0 - maxLum), 0.0, 1.0);

        return new RgbColor(
            ClampByte(rMax + (255.0 - rMax) * tint),
            ClampByte(gMax + (255.0 - gMax) * tint),
            ClampByte(bMax + (255.0 - bMax) * tint));
    }

    private static double ComputeLuminance(double r, double g, double b)
        => (0.2126 * r + 0.7152 * g + 0.0722 * b) / 255.0;

    private static byte ClampByte(double value)
        => (byte)Math.Clamp((int)Math.Round(value), 0, 255);

    private static bool TryParseHexNibble(char ch, out int value)
    {
        if (ch is >= '0' and <= '9')
        {
            value = ch - '0';
            return true;
        }

        if (ch is >= 'a' and <= 'f')
        {
            value = ch - 'a' + 10;
            return true;
        }

        if (ch is >= 'A' and <= 'F')
        {
            value = ch - 'A' + 10;
            return true;
        }

        value = 0;
        return false;
    }

    private sealed class DayEventPriorityComparer : IComparer<CalendarEventItem>
    {
        public static readonly DayEventPriorityComparer Instance = new();

        public int Compare(CalendarEventItem? x, CalendarEventItem? y)
        {
            if (ReferenceEquals(x, y)) return 0;
            if (x is null) return -1;
            if (y is null) return 1;

            var cmp = y.IsAllDay.CompareTo(x.IsAllDay);
            if (cmp != 0) return cmp;
            cmp = x.StartLocal.CompareTo(y.StartLocal);
            if (cmp != 0) return cmp;
            cmp = x.EndLocal.CompareTo(y.EndLocal);
            if (cmp != 0) return cmp;
            cmp = StringComparer.OrdinalIgnoreCase.Compare(x.Title, y.Title);
            return cmp != 0 ? cmp : StringComparer.Ordinal.Compare(x.Uid, y.Uid);
        }
    }
}
