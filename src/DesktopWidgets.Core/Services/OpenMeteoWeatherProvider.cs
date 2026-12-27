using System.Globalization;
using System.Text.Json;
using DesktopWidgets.Core.Config;
using DesktopWidgets.Core.Logging;
using DesktopWidgets.Core.Models;
using DesktopWidgets.Core.Providers;

namespace DesktopWidgets.Core.Services;

public sealed class OpenMeteoWeatherProvider : IWeatherProvider
{
    private readonly HttpClient _http;
    private WeatherSnapshot? _cached;

    public OpenMeteoWeatherProvider(HttpClient? httpClient = null)
    {
        _http = httpClient ?? new HttpClient { Timeout = TimeSpan.FromSeconds(10) };
        if (!_http.DefaultRequestHeaders.UserAgent.Any())
        {
            _http.DefaultRequestHeaders.TryAddWithoutValidation("User-Agent", "DesktopWidgets/1.0");
        }
    }

    public static string BuildAuthorityWebsiteUrl(WeatherConfig config, AppLanguage language = AppLanguage.ZhCN)
    {
        var lat = config.Latitude.ToString("0.####", CultureInfo.InvariantCulture);
        var lon = config.Longitude.ToString("0.####", CultureInfo.InvariantCulture);

        return config.ClickTargetSite switch
        {
            WeatherSiteProvider.ChinaWeather => "https://www.weather.com.cn/",
            WeatherSiteProvider.Windy => $"https://www.windy.com/{lat}/{lon}",
            _ => language == AppLanguage.EnUS
                ? $"https://www.msn.com/en-us/weather/forecast/in-{lat},{lon}"
                : $"https://www.msn.cn/zh-cn/weather/forecast/in-{lat},{lon}"
        };
    }

    public async Task<WeatherSnapshot?> FetchAsync(WeatherConfig config, CancellationToken ct = default)
    {
        var primary = await TryFetchOpenMeteoAsync(config, ct).ConfigureAwait(false);
        if (primary is not null)
        {
            _cached = primary;
            return primary;
        }

        var backup = await TryFetchWttrAsync(config, ct).ConfigureAwait(false);
        if (backup is not null)
        {
            _cached = backup;
            return backup;
        }

        return _cached is not null ? _cached with { IsStale = true } : null;
    }

    private async Task<WeatherSnapshot?> TryFetchOpenMeteoAsync(WeatherConfig config, CancellationToken ct)
    {
        try
        {
            var lat = config.Latitude.ToString("0.####", CultureInfo.InvariantCulture);
            var lon = config.Longitude.ToString("0.####", CultureInfo.InvariantCulture);
            var url =
                $"https://api.open-meteo.com/v1/forecast?latitude={lat}&longitude={lon}" +
                "&current=temperature_2m,relative_humidity_2m,apparent_temperature,weather_code,wind_speed_10m" +
                "&hourly=temperature_2m,weather_code" +
                "&daily=temperature_2m_max,temperature_2m_min" +
                "&timezone=auto&forecast_days=2";

            using var resp = await _http.GetAsync(url, ct).ConfigureAwait(false);
            resp.EnsureSuccessStatusCode();
            await using var stream = await resp.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
            using var doc = await JsonDocument.ParseAsync(stream, cancellationToken: ct).ConfigureAwait(false);

            var root = doc.RootElement;
            var current = root.GetProperty("current");
            var temp = current.GetProperty("temperature_2m").GetDouble();
            var apparent = current.GetProperty("apparent_temperature").GetDouble();
            var humidity = (int)Math.Round(current.GetProperty("relative_humidity_2m").GetDouble());
            var wind = current.GetProperty("wind_speed_10m").GetDouble();
            var code = current.GetProperty("weather_code").GetInt32();
            var (condText, glyph) = WmoWeatherCodeMapper.Map(code);

            var daily = root.GetProperty("daily");
            var maxTemp = daily.GetProperty("temperature_2m_max")[0].GetDouble();
            var minTemp = daily.GetProperty("temperature_2m_min")[0].GetDouble();

            var upcoming = ParseUpcomingHours(root);

            return new WeatherSnapshot(
                CityName: config.CityName,
                TemperatureCelsius: temp,
                ApparentTemperatureCelsius: apparent,
                HumidityPercent: humidity,
                WindSpeedKmh: wind,
                TodayMaxCelsius: maxTemp,
                TodayMinCelsius: minTemp,
                WeatherCode: code,
                ConditionText: condText,
                IconGlyph: glyph,
                UpcomingHours: upcoming,
                UpdatedAtUtc: DateTimeOffset.UtcNow,
                IsStale: false);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            AppLogger.Warn($"OpenMeteo fetch failed for '{config.CityName}': {ex.Message}");
            return null;
        }
    }

    private async Task<WeatherSnapshot?> TryFetchWttrAsync(WeatherConfig config, CancellationToken ct)
    {
        try
        {
            var lat = config.Latitude.ToString("0.####", CultureInfo.InvariantCulture);
            var lon = config.Longitude.ToString("0.####", CultureInfo.InvariantCulture);
            var url = $"https://wttr.in/{lat},{lon}?format=j1&lang=zh";

            using var resp = await _http.GetAsync(url, ct).ConfigureAwait(false);
            resp.EnsureSuccessStatusCode();
            await using var stream = await resp.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
            using var doc = await JsonDocument.ParseAsync(stream, cancellationToken: ct).ConfigureAwait(false);

            var root = doc.RootElement;
            var cur = root.GetProperty("current_condition")[0];
            var temp = ParseDouble(cur, "temp_C");
            var feels = ParseDouble(cur, "FeelsLikeC");
            var humidity = (int)Math.Round(ParseDouble(cur, "humidity"));
            var wind = ParseDouble(cur, "windspeedKmph");
            var wwoCode = (int)Math.Round(ParseDouble(cur, "weatherCode"));
            var (condText, glyph) = MapWttrCode(wwoCode);

            var day0 = root.GetProperty("weather")[0];
            var maxTemp = ParseDouble(day0, "maxtempC");
            var minTemp = ParseDouble(day0, "mintempC");

            var upcoming = new List<HourlyWeatherPoint>(4);
            if (day0.TryGetProperty("hourly", out var hourly))
            {
                var today = DateTime.Today;
                var now = DateTime.Now;
                foreach (var h in hourly.EnumerateArray())
                {
                    var hhmm = (int)Math.Round(ParseDouble(h, "time"));
                    var dt = today.AddHours(hhmm / 100);
                    if (dt <= now) continue;
                    var hc = (int)Math.Round(ParseDouble(h, "weatherCode"));
                    var (ht, hg) = MapWttrCode(hc);
                    upcoming.Add(new HourlyWeatherPoint(new DateTimeOffset(dt), ParseDouble(h, "tempC"), hc, ht, hg));
                    if (upcoming.Count == 4) break;
                }
            }

            return new WeatherSnapshot(
                CityName: config.CityName,
                TemperatureCelsius: temp,
                ApparentTemperatureCelsius: feels,
                HumidityPercent: humidity,
                WindSpeedKmh: wind,
                TodayMaxCelsius: maxTemp,
                TodayMinCelsius: minTemp,
                WeatherCode: wwoCode,
                ConditionText: condText,
                IconGlyph: glyph,
                UpcomingHours: upcoming,
                UpdatedAtUtc: DateTimeOffset.UtcNow,
                IsStale: false);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            AppLogger.Warn($"wttr.in fallback failed for '{config.CityName}': {ex.Message}");
            return null;
        }
    }

    public async Task<IReadOnlyList<GeoCityResult>> SearchCityAsync(string query, CancellationToken ct = default)
        => await SearchCityAsync(query, AppLanguage.ZhCN, ct).ConfigureAwait(false);

    public async Task<IReadOnlyList<GeoCityResult>> SearchCityAsync(string query, AppLanguage language, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(query))
        {
            return [];
        }

        try
        {
            var encoded = Uri.EscapeDataString(query.Trim());
            var langParam = language == AppLanguage.EnUS ? "en" : "zh";
            var url = $"https://geocoding-api.open-meteo.com/v1/search?name={encoded}&count=6&language={langParam}&format=json";

            using var resp = await _http.GetAsync(url, ct).ConfigureAwait(false);
            resp.EnsureSuccessStatusCode();
            await using var stream = await resp.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
            using var doc = await JsonDocument.ParseAsync(stream, cancellationToken: ct).ConfigureAwait(false);

            if (!doc.RootElement.TryGetProperty("results", out var results) || results.ValueKind != JsonValueKind.Array)
            {
                return [];
            }

            var list = new List<GeoCityResult>();
            foreach (var item in results.EnumerateArray())
            {
                var name = item.TryGetProperty("name", out var n) ? n.GetString() ?? "" : "";
                var country = item.TryGetProperty("country", out var c) ? c.GetString() ?? "" : "";
                var admin1 = item.TryGetProperty("admin1", out var a) ? a.GetString() ?? "" : "";
                var lat = item.GetProperty("latitude").GetDouble();
                var lon = item.GetProperty("longitude").GetDouble();

                var parts = new[] { name, admin1, country }.Where(s => !string.IsNullOrWhiteSpace(s)).Distinct();
                list.Add(new GeoCityResult(string.Join(", ", parts), name, country, admin1, lat, lon));
            }

            return list;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            AppLogger.Warn($"OpenMeteo geocoding failed for '{query}': {ex.Message}");
            return [];
        }
    }

    private static double ParseDouble(JsonElement el, string prop)
    {
        if (!el.TryGetProperty(prop, out var v)) return 0;
        if (v.ValueKind == JsonValueKind.Number) return v.GetDouble();
        return double.TryParse(v.GetString(), NumberStyles.Float, CultureInfo.InvariantCulture, out var d) ? d : 0;
    }

    private static (string Text, string Glyph) MapWttrCode(int code) => code switch
    {
        113 => ("晴朗", "☀"),
        116 => ("多云", "⛅"),
        119 or 122 => ("阴天", "☁"),
        143 or 248 or 260 => ("有雾", "🌫"),
        176 or 263 or 266 or 293 or 296 or 353 => ("小雨", "🌦"),
        299 or 302 or 305 or 308 or 356 or 359 => ("中大雨", "🌧"),
        200 or 386 or 389 => ("雷雨", "⛈"),
        179 or 227 or 323 or 326 or 329 or 332 or 335 or 338 => ("降雪", "❄"),
        _ => ("多云", "⛅")
    };

    private static IReadOnlyList<HourlyWeatherPoint> ParseUpcomingHours(JsonElement root)
    {
        var list = new List<HourlyWeatherPoint>(4);
        if (!root.TryGetProperty("hourly", out var hourly))
        {
            return list;
        }

        var times = hourly.GetProperty("time");
        var temps = hourly.GetProperty("temperature_2m");
        var codes = hourly.GetProperty("weather_code");

        var nowLocal = DateTime.Now;
        var count = Math.Min(times.GetArrayLength(), Math.Min(temps.GetArrayLength(), codes.GetArrayLength()));
        var step = 0;

        for (var i = 0; i < count && list.Count < 4; i++)
        {
            var rawTime = times[i].GetString();
            if (!DateTime.TryParse(rawTime, CultureInfo.InvariantCulture, DateTimeStyles.AssumeLocal, out var dt))
            {
                continue;
            }

            if (dt <= nowLocal)
            {
                continue;
            }

            if (step % 3 == 0)
            {
                var c = codes[i].GetInt32();
                var (text, glyph) = WmoWeatherCodeMapper.Map(c);
                list.Add(new HourlyWeatherPoint(new DateTimeOffset(dt), temps[i].GetDouble(), c, text, glyph));
            }

            step++;
        }

        return list;
    }
}
