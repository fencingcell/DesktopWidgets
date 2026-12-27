namespace DesktopWidgets.Core.Services;

public static class WmoWeatherCodeMapper
{
    public static (string ConditionText, string IconGlyph) Map(int code) => code switch
    {
        0 => ("晴朗", "☀"),
        1 => ("大部晴朗", "🌤"),
        2 => ("多云", "⛅"),
        3 => ("阴天", "☁"),
        45 or 48 => ("有雾", "🌫"),
        51 or 53 or 55 => ("毛毛雨", "🌦"),
        56 or 57 => ("冻毛毛雨", "🌧"),
        61 => ("小雨", "🌦"),
        63 => ("中雨", "🌧"),
        65 => ("大雨", "🌧"),
        66 or 67 => ("冻雨", "🌧"),
        71 => ("小雪", "🌨"),
        73 => ("中雪", "❄"),
        75 => ("大雪", "❄"),
        77 => ("雪粒", "🌨"),
        80 or 81 or 82 => ("阵雨", "🌦"),
        85 or 86 => ("阵雪", "🌨"),
        95 => ("雷暴", "⛈"),
        96 or 99 => ("雷暴伴冰雹", "⛈"),
        _ => ("未知", "☁")
    };
}
