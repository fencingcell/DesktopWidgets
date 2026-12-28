using System.Globalization;

namespace DesktopWidgets.Core.Services;

/// <summary>
/// Formats Gregorian dates into concise offline Chinese lunar dates (e.g., "正月初一", "闰六月初一")
/// using .NET's built-in <see cref="ChineseLunisolarCalendar"/>.
/// </summary>
public static class LunarDateFormatter
{
    private static readonly ChineseLunisolarCalendar LunarCalendar = new();

    private static readonly string[] MonthNames =
    [
        "正月", "二月", "三月", "四月", "五月", "六月",
        "七月", "八月", "九月", "十月", "十一月", "腊月"
    ];

    private static readonly string[] DayDigits =
    [
        string.Empty, "一", "二", "三", "四", "五", "六", "七", "八", "九"
    ];

    public static string FormatShort(DateOnly date)
    {
        var dt = date.ToDateTime(TimeOnly.MinValue);
        if (dt < LunarCalendar.MinSupportedDateTime || dt > LunarCalendar.MaxSupportedDateTime)
        {
            return string.Empty;
        }

        try
        {
            var lunarYear = LunarCalendar.GetYear(dt);
            var rawMonth = LunarCalendar.GetMonth(dt);
            var lunarDay = LunarCalendar.GetDayOfMonth(dt);
            var leapMonth = LunarCalendar.GetLeapMonth(lunarYear);

            var monthLabel = FormatMonth(rawMonth, leapMonth);
            var dayLabel = FormatDay(lunarDay);
            return monthLabel + dayLabel;
        }
        catch (ArgumentOutOfRangeException)
        {
            return string.Empty;
        }
    }

    private static string FormatMonth(int rawMonth, int leapMonth)
    {
        if (leapMonth > 0)
        {
            if (rawMonth == leapMonth)
            {
                var baseIndex = Math.Clamp(rawMonth - 2, 0, MonthNames.Length - 1);
                return "闰" + MonthNames[baseIndex];
            }

            if (rawMonth > leapMonth)
            {
                var shiftedIndex = Math.Clamp(rawMonth - 2, 0, MonthNames.Length - 1);
                return MonthNames[shiftedIndex];
            }
        }

        var index = Math.Clamp(rawMonth - 1, 0, MonthNames.Length - 1);
        return MonthNames[index];
    }

    private static string FormatDay(int lunarDay)
    {
        return lunarDay switch
        {
            10 => "初十",
            20 => "二十",
            30 => "三十",
            _ => ((lunarDay / 10) switch
            {
                0 => "初",
                1 => "十",
                2 => "廿",
                _ => "三"
            }) + DayDigits[Math.Clamp(lunarDay % 10, 0, 9)]
        };
    }
}
