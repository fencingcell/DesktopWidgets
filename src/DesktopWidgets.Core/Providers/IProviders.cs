using DesktopWidgets.Core.Config;
using DesktopWidgets.Core.Models;

namespace DesktopWidgets.Core.Providers;

public interface ISystemMetricsProvider : IDisposable
{
    SystemMetricsSnapshot Sample();
}

public interface IMediaProvider : IDisposable
{
    event EventHandler<MediaSessionSnapshot>? SessionChanged;
    MediaSessionSnapshot Current { get; }
    Task InitializeAsync(CancellationToken ct = default);
    Task TogglePlayPauseAsync(CancellationToken ct = default);
    Task NextTrackAsync(CancellationToken ct = default);
    Task PreviousTrackAsync(CancellationToken ct = default);
}

public interface IBatteryProvider
{
    string ProviderName { get; }
    int Priority { get; }
    Task<IReadOnlyList<WirelessDeviceBattery>> QueryAsync(CancellationToken ct = default);
    Task<IReadOnlyList<WirelessDiagnosticEntry>> DiagnoseAsync(CancellationToken ct = default)
        => Task.FromResult<IReadOnlyList<WirelessDiagnosticEntry>>([]);
}

public interface IWeatherProvider
{
    Task<WeatherSnapshot?> FetchAsync(WeatherConfig config, CancellationToken ct = default);
    Task<IReadOnlyList<GeoCityResult>> SearchCityAsync(string query, CancellationToken ct = default);
}

public interface ICustomApiClient
{
    Task<CustomApiSnapshot> FetchAsync(CustomApiWidgetConfig config, CancellationToken ct = default);
}
