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
        _http = httpClient ?? new HttpClient { Timeout = TimeSpan.FromSeconds(6) };
    }

    public async Task<WeatherSnapshot?> FetchAsync(WeatherConfig config, CancellationToken ct = default)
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

            var snapshot = new WeatherSnapshot(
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

            _cached = snapshot;
            return snapshot;
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            AppLogger.Warn($"OpenMeteo fetch failed for '{config.CityName}': {ex.Message}");
            return _cached is not null ? _cached with { IsStale = true } : null;
        }
    }

    public async Task<IReadOnlyList<GeoCityResult>> SearchCityAsync(string query, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(query))
        {
            return [];
        }

        try
        {
            var encoded = Uri.EscapeDataString(query.Trim());
            var url = $"https://geocoding-api.open-meteo.com/v1/search?name={encoded}&count=6&language=zh&format=json";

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
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            AppLogger.Warn($"OpenMeteo geocoding failed for '{query}': {ex.Message}");
            return [];
        }
    }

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

            // Pick every 3 hours for a meaningful 12-hour forecast glance.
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
