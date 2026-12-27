using DesktopWidgets.Core.Config;

namespace DesktopWidgets.Core.Services;

public static class WmoWeatherCodeMapper
{
    public static (string ConditionText, string IconGlyph) Map(int code, AppLanguage language = AppLanguage.ZhCN)
    {
        if (language == AppLanguage.EnUS)
        {
            return code switch
            {
                0 or 113 => ("Clear", "☀"),
                1 => ("Mostly Clear", "🌤"),
                2 or 116 => ("Partly Cloudy", "⛅"),
                3 or 119 or 122 => ("Overcast", "☁"),
                45 or 48 or 143 or 248 or 260 => ("Fog", "🌫"),
                51 or 53 or 55 => ("Drizzle", "🌦"),
                56 or 57 => ("Freezing Drizzle", "🌧"),
                61 or 176 or 263 or 266 or 293 or 296 or 353 => ("Light Rain", "🌦"),
                63 or 299 or 302 or 356 => ("Moderate Rain", "🌧"),
                65 or 305 or 308 or 359 => ("Heavy Rain", "🌧"),
                66 or 67 => ("Freezing Rain", "🌧"),
                71 or 179 or 323 or 326 => ("Light Snow", "🌨"),
                73 or 227 or 329 or 332 => ("Snow", "❄"),
                75 or 335 or 338 => ("Heavy Snow", "❄"),
                77 => ("Snow Grains", "🌨"),
                80 or 81 or 82 => ("Rain Showers", "🌦"),
                85 or 86 => ("Snow Showers", "🌨"),
                95 or 200 or 386 or 389 => ("Thunderstorm", "⛈"),
                96 or 99 => ("Thunderstorm & Hail", "⛈"),
                _ => ("Cloudy", "☁")
            };
        }

        return code switch
        {
            0 or 113 => ("晴朗", "☀"),
            1 => ("大部晴朗", "🌤"),
            2 or 116 => ("多云", "⛅"),
            3 or 119 or 122 => ("阴天", "☁"),
            45 or 48 or 143 or 248 or 260 => ("有雾", "🌫"),
            51 or 53 or 55 => ("毛毛雨", "🌦"),
            56 or 57 => ("冻毛毛雨", "🌧"),
            61 or 176 or 263 or 266 or 293 or 296 or 353 => ("小雨", "🌦"),
            63 or 299 or 302 or 356 => ("中雨", "🌧"),
            65 or 305 or 308 or 359 => ("大雨", "🌧"),
            66 or 67 => ("冻雨", "🌧"),
            71 or 179 or 323 or 326 => ("小雪", "🌨"),
            73 or 227 or 329 or 332 => ("中雪", "❄"),
            75 or 335 or 338 => ("大雪", "❄"),
            77 => ("雪粒", "🌨"),
            80 or 81 or 82 => ("阵雨", "🌦"),
            85 or 86 => ("阵雪", "🌨"),
            95 or 200 or 386 or 389 => ("雷暴", "⛈"),
            96 or 99 => ("雷暴伴冰雹", "⛈"),
            _ => ("未知", "☁")
        };
    }
}
