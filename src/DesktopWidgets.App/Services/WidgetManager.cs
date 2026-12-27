using System.Diagnostics;
using System.Windows;
using System.Windows.Threading;
using DesktopWidgets.App.Views;
using DesktopWidgets.Core.Config;
using DesktopWidgets.Core.Layout;
using DesktopWidgets.Core.Logging;
using DesktopWidgets.Core.Models;
using DesktopWidgets.Core.Providers;
using DesktopWidgets.Core.Services;
using DesktopWidgets.Win32.Providers;
using DesktopWidgets.Win32.Shell;
using DesktopWidgets.Win32.Windowing;
using Microsoft.Win32;
using WpfApp = System.Windows.Application;

namespace DesktopWidgets.App.Services;

public sealed class WidgetManager : IDisposable
{
    private readonly ConfigStore _configStore;
    private readonly DesktopPinGuard _pinGuard;
    private readonly DesktopBackdropService _backdropService;
    private readonly FullscreenDetector _fullscreenDetector;
    private readonly AdaptivePollingScheduler _scheduler;
    private readonly Win32SystemMetricsProvider _systemMetricsProvider;
    private readonly SmtcMediaProvider _mediaProvider;
    private readonly BatteryAggregator _batteryAggregator;
    private readonly OpenMeteoWeatherProvider _weatherProvider;
    private readonly IpGeolocationService _ipGeolocationService;
    private readonly CustomApiClient _customApiClient;
    private readonly TrayController _tray;
    private readonly CancellationTokenSource _cts = new();

    private readonly DispatcherTimer _backdropTimer;
    private readonly DispatcherTimer _fullscreenTimer;
    private readonly DispatcherTimer _batteryTimer;
    private readonly DispatcherTimer _weatherTimer;
    private readonly DispatcherTimer _customApiTimer;
    private readonly DispatcherTimer _deviceDebounceTimer;
    private int _metricsIntervalSeconds = 1;

    private readonly Dictionary<string, CustomApiWidget> _customApiWidgets = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, DateTimeOffset> _customApiLastFetch = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, double> _restingTops = new(StringComparer.OrdinalIgnoreCase);

    private AppConfig _config;
    private SystemMonitorWidget? _systemWidget;
    private MediaWidget? _mediaWidget;
    private BatteryWidget? _batteryWidget;
    private WeatherWidget? _weatherWidget;
    private SettingsWindow? _settingsWindow;

    private IReadOnlyList<WirelessDeviceBattery> _lastBatteryDevices = [];
    private WeatherSnapshot? _lastWeather;
    private int _isQueryingBattery;
    private int _isQueryingWeather;
    private bool _disposed;

    public AppConfig CurrentConfig => _config;
    public IReadOnlyList<WirelessDeviceBattery> LastBatteryDevices => _lastBatteryDevices;

    public WidgetManager()
    {
        _configStore = new ConfigStore();
        _config = _configStore.Load();

        _pinGuard = new DesktopPinGuard(action =>
        {
            if (!_disposed && WpfApp.Current?.Dispatcher is { HasShutdownStarted: false } disp)
            {
                disp.BeginInvoke(DispatcherPriority.Normal, action);
            }
        });
        _backdropService = new DesktopBackdropService();

        _fullscreenDetector = new FullscreenDetector();
        _scheduler = new AdaptivePollingScheduler(_config.General.PauseInFullscreen);
        _systemMetricsProvider = new Win32SystemMetricsProvider();
        _mediaProvider = new SmtcMediaProvider();
        _batteryAggregator = new BatteryAggregator(
        [
            new LogitechHidppBatteryProvider(),
            new AtkVxeBatteryProvider(),
            new GamepadBatteryProvider(),
            new BluetoothPnpBatteryProvider(),
            new BleGattBatteryProvider(),
            new GenericHidBatteryProvider()
        ]);
        _weatherProvider = new OpenMeteoWeatherProvider();
        _ipGeolocationService = new IpGeolocationService();
        _customApiClient = new CustomApiClient();

        _tray = new TrayController();
        _tray.ToggleLockRequested += ToggleLayoutLock;
        _tray.WidgetToggleRequested += ToggleBuiltInWidget;
        _tray.RefreshAllRequested += () => _ = RefreshAllDataAsync(forceCustomApis: true);
        _tray.ResetLayoutRequested += ResetRightStackLayout;
        _tray.OpenSettingsRequested += OpenSettings;
        _tray.ExitRequested += () => WpfApp.Current.Shutdown();

        _metricsIntervalSeconds = Math.Clamp(_config.General.SystemRefreshSeconds, 1, 10);

        // Adaptive live wallpaper backdrop sampler (14 FPS while hovering/dragging, ~8 FPS idle, 0 FPS fullscreen).
        _backdropTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(125) };
        _backdropTimer.Tick += OnBackdropTimerTick;

        _fullscreenTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2) };
        _fullscreenTimer.Tick += OnFullscreenTimerTick;

        _batteryTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(_config.Battery.RefreshSeconds) };
        _batteryTimer.Tick += (_, _) => _ = RefreshBatteryAsync();

        _weatherTimer = new DispatcherTimer { Interval = TimeSpan.FromMinutes(_config.Weather.RefreshMinutes) };
        _weatherTimer.Tick += (_, _) => _ = RefreshWeatherAsync();

        _customApiTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(5) };
        _customApiTimer.Tick += (_, _) => _ = RefreshDueCustomApisAsync(forceAll: false);

        _deviceDebounceTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(1200) };
        _deviceDebounceTimer.Tick += (_, _) =>
        {
            _deviceDebounceTimer.Stop();
            _ = RefreshBatteryAsync();
        };

        _mediaProvider.SessionChanged += OnMediaSessionChanged;
        _scheduler.PauseStateChanged += (_, paused) => _systemMetricsProvider.SetPaused(paused);
        SystemEvents.DisplaySettingsChanged += OnDisplaySettingsChanged;
    }

    public void Start()
    {
        AppLogger.Info($"DesktopWidgets starting. Config path: {_configStore.ConfigPath}");
        ThemeManager.ApplyToResources(WpfApp.Current.Resources, _config.General);
        _pinGuard.Start();
        _backdropService.EnsureStaticFallbackLoaded();

        ReconcileAllWidgets(forceDefaultStackIfUnset: true);
        _tray.SyncState(_config);

        _ = Task.Run(() => RunSteadyMetricsLoopAsync(_cts.Token));
        _backdropTimer.Start();
        _fullscreenTimer.Start();
        _batteryTimer.Start();
        _weatherTimer.Start();
        _customApiTimer.Start();

        _ = InitializeAsyncProvidersAsync();
    }

    private async Task InitializeAsyncProvidersAsync()
    {
        try
        {
            await _mediaProvider.InitializeAsync(_cts.Token).ConfigureAwait(false);
            await RefreshAllDataAsync(forceCustomApis: true).ConfigureAwait(false);
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            AppLogger.Error("Initial async provider startup failed", ex);
        }
    }

    public async Task RefreshAllDataAsync(bool forceCustomApis = false)
    {
        SampleAndPushSystemMetrics();
        await Task.WhenAll(
            RefreshBatteryAsync(),
            RefreshWeatherAsync(),
            RefreshDueCustomApisAsync(forceCustomApis)).ConfigureAwait(false);
    }

    public void ApplyConfig(AppConfig updated)
    {
        updated.Normalize();
        _config = updated;
        _configStore.Save(_config);

        ThemeManager.ApplyToResources(WpfApp.Current.Resources, _config.General);
        _scheduler.SetPauseInFullscreen(_config.General.PauseInFullscreen);
        StartupRegistryManager.SetEnabled(_config.General.LaunchAtStartup);

        _batteryTimer.Interval = TimeSpan.FromSeconds(_config.Battery.RefreshSeconds);
        _weatherTimer.Interval = TimeSpan.FromMinutes(_config.Weather.RefreshMinutes);
        Volatile.Write(ref _metricsIntervalSeconds, Math.Clamp(_config.General.SystemRefreshSeconds, 1, 10));

        ReconcileAllWidgets(forceDefaultStackIfUnset: true);
        _tray.SyncState(_config);

        _ = RefreshAllDataAsync(forceCustomApis: true);
    }

    public void ToggleLayoutLock()
    {
        _config.General.LayoutLocked = !_config.General.LayoutLocked;
        _configStore.Save(_config);

        ApplyPresentationToAllOpenWidgets();
        _tray.SyncState(_config);
    }

    public void ResetRightStackLayout()
    {
        _config.SystemMonitor.Left = null;
        _config.SystemMonitor.Top = null;
        _config.MediaWidget.Left = null;
        _config.MediaWidget.Top = null;
        _config.BatteryWidget.Left = null;
        _config.BatteryWidget.Top = null;
        _config.WeatherWidget.Left = null;
        _config.WeatherWidget.Top = null;
        foreach (var api in _config.CustomApis)
        {
            api.Placement.Left = null;
            api.Placement.Top = null;
        }

        ReconcileAllWidgets(forceDefaultStackIfUnset: true);
        _configStore.Save(_config);
    }

    public void OpenSettings()
    {
        if (_settingsWindow is not null)
        {
            if (_settingsWindow.WindowState == WindowState.Minimized)
            {
                _settingsWindow.WindowState = WindowState.Normal;
            }
            _settingsWindow.Activate();
            return;
        }

        _settingsWindow = new SettingsWindow(this);
        _settingsWindow.Closed += (_, _) => _settingsWindow = null;
        _settingsWindow.Show();
    }

    public Task<IReadOnlyList<WirelessDiagnosticEntry>> DiagnoseWirelessAsync(CancellationToken ct = default)
        => _batteryAggregator.DiagnoseAllAsync(ct);

    public Task<IReadOnlyList<GeoCityResult>> SearchWeatherCityAsync(string query, AppLanguage language, CancellationToken ct = default)
        => _weatherProvider.SearchCityAsync(query, language, ct);

    public Task<GeoCityResult?> DetectCurrentIpLocationAsync(AppLanguage language, CancellationToken ct = default)
        => _ipGeolocationService.DetectCurrentLocationAsync(language, ct);

    public void ApplyLanguageLive(AppLanguage language)
    {
        _config.General.Language = language;
        _configStore.Save(_config);
        ApplyLanguageToAllOpenWidgets(language);
        _tray.SyncState(_config);
        _ = RefreshWeatherAsync();
    }

    public Task<CustomApiSnapshot> TestCustomApiAsync(CustomApiWidgetConfig cfg, CancellationToken ct = default)
        => _customApiClient.TestFetchAsync(cfg, ct);

    private void ToggleBuiltInWidget(string widgetId, bool enabled)
    {
        switch (widgetId)
        {
            case "system": _config.SystemMonitor.Enabled = enabled; break;
            case "media": _config.MediaWidget.Enabled = enabled; break;
            case "battery": _config.BatteryWidget.Enabled = enabled; break;
            case "weather": _config.WeatherWidget.Enabled = enabled; break;
        }

        _configStore.Save(_config);
        ReconcileAllWidgets(forceDefaultStackIfUnset: true);
        _tray.SyncState(_config);
    }

    private void ReconcileAllWidgets(bool forceDefaultStackIfUnset)
    {
        // System monitor
        if (_config.SystemMonitor.Enabled)
        {
            _systemWidget ??= CreateWidget(() => new SystemMonitorWidget());
            _systemWidget.ApplyLanguage(_config.General.Language);
            _systemWidget.ApplyPresentation(_config.General, _config.SystemMonitor);
            if (!_systemWidget.IsVisible) _systemWidget.Show();
        }
        else if (_systemWidget is not null)
        {
            _systemWidget.Close();
            _systemWidget = null;
        }

        // Media widget
        if (_config.MediaWidget.Enabled)
        {
            if (_mediaWidget is null)
            {
                _mediaWidget = CreateWidget(() => new MediaWidget());
                _mediaWidget.PreviousRequested += () => _mediaProvider.PreviousTrackAsync(_cts.Token);
                _mediaWidget.PlayPauseRequested += () => _mediaProvider.TogglePlayPauseAsync(_cts.Token);
                _mediaWidget.NextRequested += () => _mediaProvider.NextTrackAsync(_cts.Token);
            }
            _mediaWidget.ApplyLanguage(_config.General.Language);
            _mediaWidget.ApplyPresentation(_config.General, _config.MediaWidget);
            _mediaWidget.SetHideWhenIdle(_config.Media.HideWhenIdle);
            _mediaWidget.UpdateSnapshot(_mediaProvider.Current);
            if (!_mediaWidget.IsVisible) _mediaWidget.Show();
        }
        else if (_mediaWidget is not null)
        {
            _mediaWidget.Close();
            _mediaWidget = null;
        }

        // Battery widget
        if (_config.BatteryWidget.Enabled)
        {
            _batteryWidget ??= CreateWidget(() => new BatteryWidget());
            _batteryWidget.ApplyLanguage(_config.General.Language);
            _batteryWidget.ApplyPresentation(_config.General, _config.BatteryWidget);
            _batteryWidget.UpdateDevices(_lastBatteryDevices, _config.Battery.LowBatteryThreshold, _config.Battery.HideWhenEmpty);
            if (!_batteryWidget.IsVisible) _batteryWidget.Show();
        }
        else if (_batteryWidget is not null)
        {
            _batteryWidget.Close();
            _batteryWidget = null;
        }

        // Weather widget
        if (_config.WeatherWidget.Enabled)
        {
            if (_weatherWidget is null)
            {
                _weatherWidget = CreateWidget(() => new WeatherWidget());
                _weatherWidget.OpenWeatherSiteRequested += OpenAuthorityWeatherWebsite;
            }
            _weatherWidget.ApplyLanguage(_config.General.Language);
            _weatherWidget.ApplyPresentation(_config.General, _config.WeatherWidget);
            _weatherWidget.UpdateSnapshot(_lastWeather, _config.Weather.CityName);
            if (!_weatherWidget.IsVisible) _weatherWidget.Show();
        }
        else if (_weatherWidget is not null)
        {
            _weatherWidget.Close();
            _weatherWidget = null;
        }

        // Custom API widgets
        var activeIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var apiCfg in _config.CustomApis)
        {
            if (!apiCfg.Placement.Enabled) continue;
            activeIds.Add(apiCfg.Id);

            if (!_customApiWidgets.TryGetValue(apiCfg.Id, out var win))
            {
                win = CreateWidget(() => new CustomApiWidget(apiCfg.Id, apiCfg.Title));
                _customApiWidgets[apiCfg.Id] = win;
            }
            win.ApplyLanguage(_config.General.Language);
            win.ApplyPresentation(_config.General, apiCfg.Placement);
            if (!win.IsVisible) win.Show();
        }

        foreach (var staleId in _customApiWidgets.Keys.Where(k => !activeIds.Contains(k)).ToList())
        {
            _customApiWidgets[staleId].Close();
            _customApiWidgets.Remove(staleId);
            _customApiLastFetch.Remove(staleId);
        }

        ApplySavedOrDefaultPositions(forceDefaultStackIfUnset);
    }

    private void ApplySavedOrDefaultPositions(bool computeDefaultsForUnset)
    {
        var openWidgets = GetAllOpenWidgets();
        if (openWidgets.Count == 0) return;

        var (_, primary) = openWidgets[0].GetScreenWorkAreasDip();

        var needDefaults = new List<(string Id, double EstimatedHeight)>();
        foreach (var w in openWidgets)
        {
            var placement = GetPlacementForWidget(w.WidgetId);
            if (placement is null) continue;

            if (placement.Left.HasValue && placement.Top.HasValue)
            {
                w.MoveClamped(placement.Left.Value, placement.Top.Value);
                _restingTops[w.WidgetId] = w.Top;
            }
            else if (computeDefaultsForUnset)
            {
                var h = w.ActualHeight > 20 ? w.ActualHeight : EstimateDefaultHeight(w.WidgetId);
                needDefaults.Add((w.WidgetId, h));
            }
        }

        if (needDefaults.Count > 0)
        {
            var stack = SnapAlignmentCalculator.BuildDefaultRightStack(primary, _config.General.CardWidth, needDefaults);
            foreach (var w in openWidgets)
            {
                if (!stack.TryGetValue(w.WidgetId, out var pos)) continue;
                w.MoveClamped(pos.Left, pos.Top);
                _restingTops[w.WidgetId] = w.Top;
                var placement = GetPlacementForWidget(w.WidgetId);
                if (placement is not null)
                {
                    placement.Left = Math.Round(w.Left);
                    placement.Top = Math.Round(w.Top);
                }
            }
            _configStore.Save(_config);
        }
    }

    private void ApplyPresentationToAllOpenWidgets()
    {
        foreach (var w in GetAllOpenWidgets())
        {
            var placement = GetPlacementForWidget(w.WidgetId);
            if (placement is not null)
            {
                w.ApplyPresentation(_config.General, placement);
            }
        }
    }

    private T CreateWidget<T>(Func<T> factory) where T : WidgetWindowBase
    {
        var widget = factory();
        widget.AttachServices(_pinGuard, _backdropService, () => GetAllOpenWidgets().Select(w => w.GetCurrentRect()).ToList());
        widget.PositionCommitted += OnWidgetPositionCommitted;
        widget.CardHeightChanged += OnWidgetHeightChanged;
        widget.DeviceHardwareChanged += OnDeviceHardwareChanged;
        return widget;
    }

    private void OnWidgetPositionCommitted(string widgetId, double left, double top)
    {
        var placement = GetPlacementForWidget(widgetId);
        if (placement is null) return;

        placement.Left = left;
        placement.Top = top;
        _restingTops[widgetId] = top;
        _configStore.Save(_config);
    }

    private void OnWidgetHeightChanged(string widgetId, double newHeight)
    {
        if (_disposed) return;
        var openWidgets = GetAllOpenWidgets();
        if (openWidgets.Count < 2) return;
        if (openWidgets.Any(w => w.IsUserDragging)) return;

        var (_, primary) = openWidgets[0].GetScreenWorkAreasDip();
        var rects = openWidgets.Select(w => w.GetCurrentRect()).ToList();

        // Ensure every open widget has a resting Top anchor.
        foreach (var r in rects)
        {
            _restingTops.TryAdd(r.Id, r.Top);
        }

        var adjustments = VerticalCollisionResolver.Resolve(widgetId, rects, _restingTops, primary);
        foreach (var adj in adjustments)
        {
            var target = openWidgets.FirstOrDefault(w =>
                string.Equals(w.WidgetId, adj.WidgetId, StringComparison.OrdinalIgnoreCase));
            target?.AnimateTopTo(adj.NewTop);
        }
    }

    private void OnBackdropTimerTick(object? sender, EventArgs e)
    {
        if (_disposed || _scheduler.IsPaused) return;
        if (_config.General.BackdropMode != GlassBackdropMode.CrystalLiquid) return;

        var anyInteractive = GetAllOpenWidgets().Any(w => w.IsInteractiveActive);
        var desiredMs = anyInteractive ? 66 : 125;
        if ((int)_backdropTimer.Interval.TotalMilliseconds != desiredMs)
        {
            _backdropTimer.Interval = TimeSpan.FromMilliseconds(desiredMs);
        }

        _backdropService.RequestCaptureAsync(action =>
        {
            if (!_disposed && WpfApp.Current?.Dispatcher is { HasShutdownStarted: false } disp)
            {
                disp.BeginInvoke(DispatcherPriority.Background, action);
            }
        });
    }

    private void OnDeviceHardwareChanged()
    {
        if (_disposed) return;
        _deviceDebounceTimer.Stop();
        _deviceDebounceTimer.Start();
    }

    /// <summary>
    /// Metronome-steady 1-second background heartbeat using PeriodicTimer.
    /// Decoupled from WPF Background dispatcher queue and GPU driver wake latency.
    /// </summary>
    private async Task RunSteadyMetricsLoopAsync(CancellationToken ct)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(1));
        var tickCounter = 0;

        try
        {
            while (await timer.WaitForNextTickAsync(ct).ConfigureAwait(false))
            {
                if (_scheduler.IsPaused) continue;

                tickCounter++;
                var interval = Math.Clamp(Volatile.Read(ref _metricsIntervalSeconds), 1, 10);
                var sampleSystemNow = (tickCounter % interval) == 0;

                SystemMetricsSnapshot? snap = null;
                if (sampleSystemNow && _systemWidget is not null)
                {
                    try
                    {
                        snap = _systemMetricsProvider.Sample();
                    }
                    catch (Exception ex)
                    {
                        AppLogger.Warn($"System metrics sample failed: {ex.Message}");
                    }
                }

                if (!_disposed && WpfApp.Current?.Dispatcher is { HasShutdownStarted: false } disp)
                {
                    _ = disp.BeginInvoke(DispatcherPriority.Normal, () =>
                    {
                        if (snap is not null)
                        {
                            _systemWidget?.UpdateSnapshot(snap);
                        }
                        _mediaWidget?.TickInterpolatedProgress();
                    });
                }
            }
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            AppLogger.Error("Steady metrics loop terminated unexpectedly", ex);
        }
    }

    private void OnFullscreenTimerTick(object? sender, EventArgs e)
    {
        var isFull = _fullscreenDetector.IsFullscreenActive();
        _scheduler.UpdateFullscreenState(isFull);
    }

    private void SampleAndPushSystemMetrics()
    {
        if (_systemWidget is null) return;
        _ = Task.Run(() =>
        {
            try
            {
                var snap = _systemMetricsProvider.Sample();
                WpfApp.Current?.Dispatcher.BeginInvoke(DispatcherPriority.Normal, () => _systemWidget?.UpdateSnapshot(snap));
            }
            catch (Exception ex)
            {
                AppLogger.Warn($"System metrics manual sample failed: {ex.Message}");
            }
        });
    }

    private void OnMediaSessionChanged(object? sender, MediaSessionSnapshot snapshot)
    {
        if (_disposed) return;
        WpfApp.Current?.Dispatcher.BeginInvoke(() => _mediaWidget?.UpdateSnapshot(snapshot));
    }

    private async Task RefreshBatteryAsync()
    {
        if (_disposed || _scheduler.IsPaused) return;
        if (Interlocked.CompareExchange(ref _isQueryingBattery, 1, 0) != 0) return;

        try
        {
            var devices = await _batteryAggregator.QueryAllAsync(_config.Battery, _cts.Token).ConfigureAwait(false);
            _lastBatteryDevices = devices;
            WpfApp.Current?.Dispatcher.BeginInvoke(() =>
                _batteryWidget?.UpdateDevices(devices, _config.Battery.LowBatteryThreshold, _config.Battery.HideWhenEmpty));
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            AppLogger.Warn($"Battery refresh failed: {ex.Message}");
        }
        finally
        {
            Interlocked.Exchange(ref _isQueryingBattery, 0);
        }
    }

    private void ApplyLanguageToAllOpenWidgets(AppLanguage language)
    {
        _systemWidget?.ApplyLanguage(language);
        _mediaWidget?.ApplyLanguage(language);
        _batteryWidget?.ApplyLanguage(language);
        _weatherWidget?.ApplyLanguage(language);
        foreach (var api in _customApiWidgets.Values)
        {
            api.ApplyLanguage(language);
        }
    }

    private void OpenAuthorityWeatherWebsite()
    {
        try
        {
            var url = OpenMeteoWeatherProvider.BuildAuthorityWebsiteUrl(_config.Weather, _config.General.Language);
            Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            AppLogger.Warn($"Open weather website failed: {ex.Message}");
        }
    }

    private async Task RefreshWeatherAsync()
    {
        if (_disposed || _weatherWidget is null) return;
        if (Interlocked.CompareExchange(ref _isQueryingWeather, 1, 0) != 0) return;

        try
        {
            if (_config.Weather.AutoDetectLocation)
            {
                var detected = await _ipGeolocationService.DetectCurrentLocationAsync(_config.General.Language, _cts.Token).ConfigureAwait(false);
                if (detected is not null)
                {
                    var changed = !string.Equals(_config.Weather.CityName, detected.Name, StringComparison.Ordinal) ||
                                  Math.Abs(_config.Weather.Latitude - detected.Latitude) > 0.05 ||
                                  Math.Abs(_config.Weather.Longitude - detected.Longitude) > 0.05;
                    if (changed)
                    {
                        _config.Weather.CityName = detected.Name;
                        _config.Weather.Latitude = detected.Latitude;
                        _config.Weather.Longitude = detected.Longitude;
                        _configStore.Save(_config);
                        AppLogger.Info($"Auto-detected weather location via IP: {detected.DisplayName} ({detected.Latitude:0.###}, {detected.Longitude:0.###})");
                    }
                }
            }

            var snap = await _weatherProvider.FetchAsync(_config.Weather, _cts.Token).ConfigureAwait(false);
            if (snap is not null)
            {
                _lastWeather = snap;
            }
            WpfApp.Current?.Dispatcher.BeginInvoke(() =>
                _weatherWidget?.UpdateSnapshot(_lastWeather, _config.Weather.CityName));
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            AppLogger.Warn($"Weather refresh failed: {ex.Message}");
        }
        finally
        {
            Interlocked.Exchange(ref _isQueryingWeather, 0);
        }
    }

    private async Task RefreshDueCustomApisAsync(bool forceAll)
    {
        if (_disposed || (_scheduler.IsPaused && !forceAll)) return;

        var now = DateTimeOffset.UtcNow;
        var tasks = new List<Task>();

        foreach (var apiCfg in _config.CustomApis.ToList())
        {
            if (!apiCfg.Placement.Enabled) continue;
            if (!forceAll && _customApiLastFetch.TryGetValue(apiCfg.Id, out var last) &&
                (now - last).TotalSeconds < apiCfg.RefreshSeconds)
            {
                continue;
            }

            _customApiLastFetch[apiCfg.Id] = now;
            tasks.Add(Task.Run(async () =>
            {
                try
                {
                    var snap = await _customApiClient.FetchAsync(apiCfg, _cts.Token).ConfigureAwait(false);
                    WpfApp.Current?.Dispatcher.BeginInvoke(() =>
                    {
                        if (_customApiWidgets.TryGetValue(apiCfg.Id, out var win))
                        {
                            win.UpdateSnapshot(snap);
                        }
                    });
                }
                catch (OperationCanceledException) { }
                catch (Exception ex)
                {
                    AppLogger.Warn($"CustomApi widget '{apiCfg.Title}' refresh error: {ex.Message}");
                }
            }));
        }

        if (tasks.Count > 0)
        {
            await Task.WhenAll(tasks).ConfigureAwait(false);
        }
    }

    private void OnDisplaySettingsChanged(object? sender, EventArgs e)
    {
        if (_disposed) return;
        WpfApp.Current?.Dispatcher.BeginInvoke(() =>
        {
            ApplySavedOrDefaultPositions(computeDefaultsForUnset: false);
            _pinGuard.ReassertAll();
        });
    }

    private List<WidgetWindowBase> GetAllOpenWidgets()
    {
        var list = new List<WidgetWindowBase>(4 + _customApiWidgets.Count);
        if (_systemWidget is not null) list.Add(_systemWidget);
        if (_mediaWidget is not null) list.Add(_mediaWidget);
        if (_batteryWidget is not null) list.Add(_batteryWidget);
        if (_weatherWidget is not null) list.Add(_weatherWidget);
        list.AddRange(_customApiWidgets.Values);
        return list;
    }

    private WidgetPlacement? GetPlacementForWidget(string widgetId)
    {
        if (widgetId == "system") return _config.SystemMonitor;
        if (widgetId == "media") return _config.MediaWidget;
        if (widgetId == "battery") return _config.BatteryWidget;
        if (widgetId == "weather") return _config.WeatherWidget;
        if (widgetId.StartsWith("api:", StringComparison.OrdinalIgnoreCase))
        {
            var id = widgetId[4..];
            return _config.CustomApis.FirstOrDefault(a => string.Equals(a.Id, id, StringComparison.OrdinalIgnoreCase))?.Placement;
        }
        return null;
    }

    private static double EstimateDefaultHeight(string widgetId) => widgetId switch
    {
        "system" => 158,
        "media" => 96,
        "battery" => 112,
        "weather" => 148,
        _ => 120
    };

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;

        SystemEvents.DisplaySettingsChanged -= OnDisplaySettingsChanged;
        _cts.Cancel();

        _backdropTimer.Stop();
        _fullscreenTimer.Stop();
        _batteryTimer.Stop();
        _weatherTimer.Stop();
        _customApiTimer.Stop();
        _deviceDebounceTimer.Stop();

        _settingsWindow?.Close();
        foreach (var w in GetAllOpenWidgets())
        {
            w.Close();
        }

        _tray.Dispose();
        _pinGuard.Dispose();
        _backdropService.Dispose();
        _mediaProvider.Dispose();
        _systemMetricsProvider.Dispose();
        _cts.Dispose();
        AppLogger.Info("DesktopWidgets cleanly shut down.");
    }
}
