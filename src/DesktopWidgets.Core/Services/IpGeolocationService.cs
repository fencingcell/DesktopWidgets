using System.Globalization;
using System.Text.Json;
using DesktopWidgets.Core.Config;
using DesktopWidgets.Core.Logging;
using DesktopWidgets.Core.Models;

namespace DesktopWidgets.Core.Services;

/// <summary>
/// Resolves approximate user city and coordinates from public IP address with multi-provider resilience.
/// </summary>
public sealed class IpGeolocationService
{
    private readonly HttpClient _http;

    public IpGeolocationService(HttpClient? httpClient = null)
    {
        _http = httpClient ?? new HttpClient { Timeout = TimeSpan.FromSeconds(8) };
        if (!_http.DefaultRequestHeaders.UserAgent.Any())
        {
            _http.DefaultRequestHeaders.TryAddWithoutValidation("User-Agent", "DesktopWidgets/1.0");
        }
    }

    public async Task<GeoCityResult?> DetectCurrentLocationAsync(AppLanguage language = AppLanguage.ZhCN, CancellationToken ct = default)
    {
        return await TryIpApiAsync(language, ct).ConfigureAwait(false)
            ?? await TryIpWhoIsAsync(language, ct).ConfigureAwait(false)
            ?? await TryGeoJsAsync(ct).ConfigureAwait(false);
    }

    private async Task<GeoCityResult?> TryIpApiAsync(AppLanguage language, CancellationToken ct)
    {
        try
        {
            var langParam = language == AppLanguage.EnUS ? "en" : "zh-CN";
            using var resp = await _http.GetAsync(
                $"http://ip-api.com/json/?lang={langParam}&fields=status,country,regionName,city,lat,lon",
                ct).ConfigureAwait(false);
            resp.EnsureSuccessStatusCode();
            await using var stream = await resp.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
            using var doc = await JsonDocument.ParseAsync(stream, cancellationToken: ct).ConfigureAwait(false);

            var root = doc.RootElement;
            if (!root.TryGetProperty("status", out var st) || !string.Equals(st.GetString(), "success", StringComparison.OrdinalIgnoreCase))
            {
                return null;
            }

            var city = root.TryGetProperty("city", out var c) ? c.GetString() ?? "" : "";
            var region = root.TryGetProperty("regionName", out var r) ? r.GetString() ?? "" : "";
            var country = root.TryGetProperty("country", out var co) ? co.GetString() ?? "" : "";
            var lat = root.GetProperty("lat").GetDouble();
            var lon = root.GetProperty("lon").GetDouble();

            var name = !string.IsNullOrWhiteSpace(city) ? city : region;
            if (string.IsNullOrWhiteSpace(name)) return null;

            return new GeoCityResult($"{name}, {country}", name, country, region, lat, lon);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            AppLogger.Warn($"IP geolocation (ip-api) failed: {ex.Message}");
            return null;
        }
    }

    private async Task<GeoCityResult?> TryIpWhoIsAsync(AppLanguage language, CancellationToken ct)
    {
        try
        {
            var langParam = language == AppLanguage.EnUS ? "en" : "zh-CN";
            using var resp = await _http.GetAsync($"https://ipwho.is/?lang={langParam}", ct).ConfigureAwait(false);
            resp.EnsureSuccessStatusCode();
            await using var stream = await resp.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
            using var doc = await JsonDocument.ParseAsync(stream, cancellationToken: ct).ConfigureAwait(false);

            var root = doc.RootElement;
            if (root.TryGetProperty("success", out var ok) && !ok.GetBoolean()) return null;

            var city = root.TryGetProperty("city", out var c) ? c.GetString() ?? "" : "";
            var region = root.TryGetProperty("region", out var r) ? r.GetString() ?? "" : "";
            var country = root.TryGetProperty("country", out var co) ? co.GetString() ?? "" : "";
            var lat = root.GetProperty("latitude").GetDouble();
            var lon = root.GetProperty("longitude").GetDouble();

            var name = !string.IsNullOrWhiteSpace(city) ? city : region;
            if (string.IsNullOrWhiteSpace(name)) return null;

            return new GeoCityResult($"{name}, {country}", name, country, region, lat, lon);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            AppLogger.Warn($"IP geolocation (ipwho.is) failed: {ex.Message}");
            return null;
        }
    }

    private async Task<GeoCityResult?> TryGeoJsAsync(CancellationToken ct)
    {
        try
        {
            using var resp = await _http.GetAsync("https://get.geojs.io/v1/ip/geo.json", ct).ConfigureAwait(false);
            resp.EnsureSuccessStatusCode();
            await using var stream = await resp.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
            using var doc = await JsonDocument.ParseAsync(stream, cancellationToken: ct).ConfigureAwait(false);

            var root = doc.RootElement;
            var city = root.TryGetProperty("city", out var c) ? c.GetString() ?? "" : "";
            var region = root.TryGetProperty("region", out var r) ? r.GetString() ?? "" : "";
            var country = root.TryGetProperty("country", out var co) ? co.GetString() ?? "" : "";
            var latStr = root.TryGetProperty("latitude", out var la) ? la.GetString() : null;
            var lonStr = root.TryGetProperty("longitude", out var lo) ? lo.GetString() : null;

            if (!double.TryParse(latStr, NumberStyles.Float, CultureInfo.InvariantCulture, out var lat) ||
                !double.TryParse(lonStr, NumberStyles.Float, CultureInfo.InvariantCulture, out var lon))
            {
                return null;
            }

            var name = !string.IsNullOrWhiteSpace(city) ? city : region;
            if (string.IsNullOrWhiteSpace(name)) return null;

            return new GeoCityResult($"{name}, {country}", name, country, region, lat, lon);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            AppLogger.Warn($"IP geolocation (geojs) failed: {ex.Message}");
            return null;
        }
    }
}
