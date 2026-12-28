using System.Diagnostics;
using System.Text.Json;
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
using DesktopWidgets.Win32.System;
using DesktopWidgets.Win32.Windowing;
using Microsoft.Win32;
using WpfApp = System.Windows.Application;

namespace DesktopWidgets.App.Services;

public enum SettingsSection
{
    Appearance,
    WeatherApi,
    Calendar,
    Wireless,
    Layout
}

public sealed class WidgetManager : IDisposable
{
    private readonly ConfigStore _configStore;
    private readonly DesktopPinGuard _pinGuard;
    private readonly DesktopBackdropService _backdropService;
    private readonly FullscreenDetector _fullscreenDetector;
    private readonly AdaptivePollingScheduler _scheduler;
    private readonly Win32SystemMetricsProvider _systemMetricsProvider;
    private readonly SmtcMediaProvider _mediaProvider;
    private readonly Win32CoreAudioProvider _audioProvider;
    private readonly BatteryAggregator _batteryAggregator;
    private readonly OpenMeteoWeatherProvider _weatherProvider;
    private readonly IpGeolocationService _ipGeolocationService;
    private readonly CustomApiClient _customApiClient;
    private readonly ICredentialProtector _credentialProtector;
    private readonly CalDavSyncService _calendarSyncService;
    private readonly CalendarCacheStore _calendarCacheStore;
    private readonly TrayController _tray;
    private readonly CancellationTokenSource _cts = new();

    private readonly DispatcherTimer _backdropTimer;
    private readonly DispatcherTimer _fullscreenTimer;
    private readonly DispatcherTimer _batteryTimer;
    private readonly DispatcherTimer _weatherTimer;
    private readonly DispatcherTimer _sunMoonTimer;
    private readonly DispatcherTimer _calendarSyncTimer;
    private readonly DispatcherTimer _calendarClockTimer;
    private readonly DispatcherTimer _audioSessionTimer;
    private readonly DispatcherTimer _customApiTimer;
    private readonly DispatcherTimer _deviceDebounceTimer;
    private readonly SemaphoreSlim _locationGate = new(1, 1);
    private readonly object _calendarWindowGate = new();
    private DateTimeOffset _lastAutoLocationUtc = DateTimeOffset.MinValue;
    private int _metricsIntervalSeconds = 1;

    private readonly Dictionary<string, CustomApiWidget> _customApiWidgets = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, DateTimeOffset> _customApiLastFetch = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, double> _restingTops = new(StringComparer.OrdinalIgnoreCase);

    private AppConfig _config;
    private SystemMonitorWidget? _systemWidget;
    private MediaWidget? _mediaWidget;
    private AudioWidget? _audioWidget;
    private BatteryWidget? _batteryWidget;
    private WeatherWidget? _weatherWidget;
    private SunMoonWidget? _sunMoonWidget;
    private CalendarWidget? _calendarWidget;
    private SettingsWindow? _settingsWindow;

    private IReadOnlyList<WirelessDeviceBattery> _lastBatteryDevices = [];
    private WeatherSnapshot? _lastWeather;
    private CalendarSnapshot? _lastCalendarSnapshot;
    private int _isQueryingBattery;
    private int _isQueryingWeather;
    private int _isSyncingCalendar;
    private int _calendarGeneration;
    private int _calendarPendingRefresh;
    private bool _calendarAuthPaused;
    private DateOnly _calendarWindowStart;
    private DateOnly _calendarWindowEnd;
    private bool _disposed;

    public AppConfig CurrentConfig => _config;
    public IReadOnlyList<WirelessDeviceBattery> LastBatteryDevices => _lastBatteryDevices;
    public CalendarSnapshot? LastCalendarSnapshot => _lastCalendarSnapshot;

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
        _audioProvider = new Win32CoreAudioProvider();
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
        _credentialProtector = new DpapiCredentialProtector();
        _calendarSyncService = new CalDavSyncService(_credentialProtector);
        _calendarCacheStore = new CalendarCacheStore();

        var initialToday = DateOnly.FromDateTime(DateTime.Now);
        _calendarWindowStart = initialToday.AddDays(-45);
        _calendarWindowEnd = initialToday.AddDays(95);

        _tray = new TrayController();
        _tray.ToggleLockRequested += ToggleLayoutLock;
        _tray.WidgetToggleRequested += ToggleBuiltInWidget;
        _tray.RefreshAllRequested += () => _ = RefreshAllDataAsync(forceCustomApis: true);
        _tray.ResetLayoutRequested += ResetRightStackLayout;
        _tray.OpenSettingsRequested += () => OpenSettings();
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

        _sunMoonTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(30) };
        _sunMoonTimer.Tick += (_, _) =>
        {
            if (!_scheduler.IsPaused)
            {
                RefreshSunMoonDisplay();
            }
        };

        _calendarSyncTimer = new DispatcherTimer { Interval = TimeSpan.FromMinutes(_config.Calendar.RefreshMinutes) };
        _calendarSyncTimer.Tick += (_, _) => _ = RefreshCalendarAsync(forceRefresh: false);

        _calendarClockTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(60) };
        _calendarClockTimer.Tick += (_, _) =>
        {
            if (!_scheduler.IsPaused)
            {
                _calendarWidget?.RefreshClock(DateTimeOffset.Now);
            }
        };

        _audioSessionTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(1500) };
        _audioSessionTimer.Tick += (_, _) =>
        {
            if (!_scheduler.IsPaused && _audioWidget is { IsMixerExpanded: true })
            {
                _audioProvider.RefreshAll(includeSessions: true);
            }
        };

        _customApiTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(5) };
        _customApiTimer.Tick += (_, _) => _ = RefreshDueCustomApisAsync(forceAll: false);

        _deviceDebounceTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(1200) };
        _deviceDebounceTimer.Tick += (_, _) =>
        {
            _deviceDebounceTimer.Stop();
            _ = RefreshBatteryAsync();
        };

        _mediaProvider.SessionChanged += OnMediaSessionChanged;
        _audioProvider.StateChanged += OnAudioStateChanged;
        _scheduler.PauseStateChanged += (_, paused) => _systemMetricsProvider.SetPaused(paused);
        SystemEvents.DisplaySettingsChanged += OnDisplaySettingsChanged;
    }

    public void Start()
    {
        AppLogger.Info($"DesktopWidgets starting. Config path: {_configStore.ConfigPath}");
        ThemeManager.ApplyToResources(WpfApp.Current.Resources, _config.General);
        _pinGuard.Start();
        _backdropService.EnsureStaticFallbackLoaded();
        _audioProvider.Initialize(DesktopWidgets.Core.Localization.AppStrings.For(_config.General.Language).AudioSystemSounds);

        var today = DateOnly.FromDateTime(DateTime.Now);
        lock (_calendarWindowGate)
        {
            _calendarWindowStart = today.AddDays(-45);
            _calendarWindowEnd = today.AddDays(95);
        }
        _lastCalendarSnapshot = _calendarCacheStore.Load();

        ReconcileAllWidgets(forceDefaultStackIfUnset: true);
        _tray.SyncState(_config);

        _ = Task.Run(() => RunSteadyMetricsLoopAsync(_cts.Token));
        _backdropTimer.Start();
        _fullscreenTimer.Start();
        _batteryTimer.Start();
        _weatherTimer.Start();
        _sunMoonTimer.Start();
        _calendarSyncTimer.Start();
        _calendarClockTimer.Start();
        _audioSessionTimer.Start();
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
        RefreshSunMoonDisplay();
        _audioProvider.RefreshAll(_audioWidget?.IsMixerExpanded == true);
        await Task.WhenAll(
            RefreshBatteryAsync(),
            RefreshWeatherAsync(),
            RefreshSunMoonLocationAsync(),
            RefreshCalendarAsync(forceRefresh: forceCustomApis),
            RefreshDueCustomApisAsync(forceCustomApis)).ConfigureAwait(false);
    }

    public void ApplyConfig(AppConfig updated)
    {
        updated.Normalize();
        var prevIcloud = _config.Calendar.Icloud;
        var nextIcloud = updated.Calendar.Icloud;
        var appleIdChanged = !string.Equals(
            prevIcloud.AppleId?.Trim() ?? string.Empty,
            nextIcloud.AppleId?.Trim() ?? string.Empty,
            StringComparison.OrdinalIgnoreCase);
        var icloudDisabled = prevIcloud.Enabled && !nextIcloud.Enabled;
        var passwordCleared =
            !string.IsNullOrWhiteSpace(prevIcloud.ProtectedAppPasswordBase64) &&
            string.IsNullOrWhiteSpace(nextIcloud.ProtectedAppPasswordBase64);

        Volatile.Write(ref _calendarAuthPaused, false);
        Interlocked.Increment(ref _calendarGeneration);

        if (appleIdChanged || icloudDisabled || passwordCleared)
        {
            ScrubIcloudFromCalendarSnapshot();
        }

        _config = updated;
        _configStore.Save(_config);

        ThemeManager.ApplyToResources(WpfApp.Current.Resources, _config.General);
        _scheduler.SetPauseInFullscreen(_config.General.PauseInFullscreen);
        StartupRegistryManager.SetEnabled(_config.General.LaunchAtStartup);

        _batteryTimer.Interval = TimeSpan.FromSeconds(_config.Battery.RefreshSeconds);
        _weatherTimer.Interval = TimeSpan.FromMinutes(_config.Weather.RefreshMinutes);
        _calendarSyncTimer.Interval = TimeSpan.FromMinutes(_config.Calendar.RefreshMinutes);
        Volatile.Write(ref _metricsIntervalSeconds, Math.Clamp(_config.General.SystemRefreshSeconds, 1, 10));
        _lastAutoLocationUtc = DateTimeOffset.MinValue;

        ReconcileAllWidgets(forceDefaultStackIfUnset: true);
        _tray.SyncState(_config);

        _ = RefreshAllDataAsync(forceCustomApis: true);
    }

    private void ScrubIcloudFromCalendarSnapshot()
    {
        var current = _lastCalendarSnapshot;
        if (current is null)
        {
            return;
        }

        var icloudIds = new HashSet<string>(
            current.Sources
                .Where(s => s.ProviderKind == CalendarProviderKind.IcloudCalDav)
                .Select(s => s.Id),
            StringComparer.OrdinalIgnoreCase);
        var icsIds = new HashSet<string>(
            current.Sources
                .Where(s => s.ProviderKind == CalendarProviderKind.IcsSubscription)
                .Select(s => s.Id),
            StringComparer.OrdinalIgnoreCase);

        var hasIcloudData =
            icloudIds.Count > 0 ||
            current.Events.Any(e => !icsIds.Contains(e.CalendarId)) ||
            !string.IsNullOrWhiteSpace(current.DiscoveredPrincipalUrl) ||
            !string.IsNullOrWhiteSpace(current.DiscoveredCalendarHomeUrl);

        if (!hasIcloudData)
        {
            return;
        }

        var remainingSources = current.Sources
            .Where(s => s.ProviderKind != CalendarProviderKind.IcloudCalDav)
            .ToList();
        var remainingEvents = current.Events
            .Where(e => icsIds.Contains(e.CalendarId))
            .ToList();
        var isEmpty = remainingSources.Count == 0 && remainingEvents.Count == 0;

        var scrubbed = current with
        {
            SyncState = isEmpty ? CalendarSyncState.Unconfigured : current.SyncState,
            StatusMessage = isEmpty ? null : current.StatusMessage,
            LastSyncedUtc = isEmpty ? null : current.LastSyncedUtc,
            Sources = remainingSources,
            Events = remainingEvents,
            DiscoveredPrincipalUrl = null,
            DiscoveredCalendarHomeUrl = null
        };

        _lastCalendarSnapshot = scrubbed;
        try
        {
            _calendarCacheStore.Save(scrubbed);
        }
        catch (Exception ex)
        {
            AppLogger.Warn($"Calendar cache scrub save failed: {ex.Message}");
        }

        _calendarWidget?.UpdateSnapshot(scrubbed);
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
        _config.AudioWidget.Left = null;
        _config.AudioWidget.Top = null;
        _config.BatteryWidget.Left = null;
        _config.BatteryWidget.Top = null;
        _config.WeatherWidget.Left = null;
        _config.WeatherWidget.Top = null;
        _config.SunMoonWidget.Left = null;
        _config.SunMoonWidget.Top = null;
        _config.CalendarWidget.Left = null;
        _config.CalendarWidget.Top = null;
        foreach (var api in _config.CustomApis)
        {
            api.Placement.Left = null;
            api.Placement.Top = null;
        }

        ReconcileAllWidgets(forceDefaultStackIfUnset: true);
        _configStore.Save(_config);
    }

    public void OpenSettings(SettingsSection initialSection = SettingsSection.Appearance)
    {
        if (_settingsWindow is not null)
        {
            if (_settingsWindow.WindowState == WindowState.Minimized)
            {
                _settingsWindow.WindowState = WindowState.Normal;
            }
            _settingsWindow.SelectSection(initialSection);
            _settingsWindow.Activate();
            return;
        }

        _settingsWindow = new SettingsWindow(this, initialSection);
        _settingsWindow.Closed += (_, _) => _settingsWindow = null;
        _settingsWindow.Show();
    }

    public string ProtectCalendarPassword(string plaintext)
        => _credentialProtector.Protect(plaintext);

    public Task<CalendarDiscoveryResult> TestIcloudCalendarAsync(
        string appleId,
        string? plainPasswordOverride,
        string? protectedPasswordFallback,
        CancellationToken ct = default)
    {
        var trimmedAppleId = appleId?.Trim() ?? string.Empty;
        if (string.IsNullOrWhiteSpace(trimmedAppleId))
        {
            return Task.FromResult(new CalendarDiscoveryResult(
                Success: false,
                ErrorMessage: "Apple ID is required.",
                IsAuthError: true,
                PrincipalUrl: null,
                CalendarHomeUrl: null,
                Calendars: []));
        }

        string? resolvedPassword;
        if (!string.IsNullOrWhiteSpace(plainPasswordOverride))
        {
            resolvedPassword = plainPasswordOverride.Trim();
        }
        else if (!string.IsNullOrWhiteSpace(protectedPasswordFallback))
        {
            resolvedPassword = _credentialProtector.Unprotect(protectedPasswordFallback);
            if (string.IsNullOrWhiteSpace(resolvedPassword))
            {
                return Task.FromResult(new CalendarDiscoveryResult(
                    Success: false,
                    ErrorMessage: "Unable to decrypt saved iCloud password.",
                    IsAuthError: true,
                    PrincipalUrl: null,
                    CalendarHomeUrl: null,
                    Calendars: []));
            }
        }
        else
        {
            return Task.FromResult(new CalendarDiscoveryResult(
                Success: false,
                ErrorMessage: "App-Specific Password is required.",
                IsAuthError: true,
                PrincipalUrl: null,
                CalendarHomeUrl: null,
                Calendars: []));
        }

        return _calendarSyncService.TestAndDiscoverIcloudAsync(trimmedAppleId, resolvedPassword, ct);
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
        _lastAutoLocationUtc = DateTimeOffset.MinValue;
        ApplyLanguageToAllOpenWidgets(language);
        _tray.SyncState(_config);
        _ = RefreshWeatherAsync();
        _ = RefreshSunMoonLocationAsync();
    }

    public Task<CustomApiSnapshot> TestCustomApiAsync(CustomApiWidgetConfig cfg, CancellationToken ct = default)
        => _customApiClient.TestFetchAsync(cfg, ct);

    private void ToggleBuiltInWidget(string widgetId, bool enabled)
    {
        var wasCalendarOpen = _calendarWidget is not null;
        switch (widgetId)
        {
            case "system": _config.SystemMonitor.Enabled = enabled; break;
            case "media": _config.MediaWidget.Enabled = enabled; break;
            case "audio": _config.AudioWidget.Enabled = enabled; break;
            case "battery": _config.BatteryWidget.Enabled = enabled; break;
            case "weather": _config.WeatherWidget.Enabled = enabled; break;
            case "sunmoon": _config.SunMoonWidget.Enabled = enabled; break;
            case "calendar": _config.CalendarWidget.Enabled = enabled; break;
        }

        _configStore.Save(_config);
        ReconcileAllWidgets(forceDefaultStackIfUnset: true);
        _tray.SyncState(_config);

        if (widgetId == "calendar" && !wasCalendarOpen && _calendarWidget is not null)
        {
            _ = RefreshCalendarAsync(forceRefresh: false);
        }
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
            if (!_mediaWidget.IsVisible && !_mediaWidget.IsAutoHidden) _mediaWidget.Show();
        }
        else if (_mediaWidget is not null)
        {
            _mediaWidget.Close();
            _mediaWidget = null;
        }

        // Audio Control Center widget
        if (_config.AudioWidget.Enabled)
        {
            if (_audioWidget is null)
            {
                _audioWidget = CreateWidget(() => new AudioWidget());
                _audioWidget.MasterVolumeChanged += _audioProvider.SetMasterVolume;
                _audioWidget.MasterMuteSetRequested += _audioProvider.SetMasterMute;
                _audioWidget.MasterMuteToggleRequested += _audioProvider.ToggleMasterMute;
                _audioWidget.MicrophoneMuteToggleRequested += _audioProvider.ToggleMicrophoneMute;
                _audioWidget.OutputDeviceSelected += _audioProvider.SwitchOutputDevice;
                _audioWidget.AppVolumeChanged += _audioProvider.SetAppGroupVolume;
                _audioWidget.AppMuteSetRequested += _audioProvider.SetAppGroupMute;
                _audioWidget.AppMuteToggleRequested += _audioProvider.ToggleAppGroupMute;
                _audioWidget.MixerDrawerChanged += expanded => _audioProvider.RefreshAll(includeSessions: expanded);
            }
            _audioWidget.ApplyLanguage(_config.General.Language);
            _audioWidget.ApplyPresentation(_config.General, _config.AudioWidget);
            _audioWidget.UpdateSnapshot(_audioProvider.Current);
            if (!_audioWidget.IsVisible) _audioWidget.Show();
        }
        else if (_audioWidget is not null)
        {
            _audioWidget.Close();
            _audioWidget = null;
        }

        // Battery widget
        if (_config.BatteryWidget.Enabled)
        {
            _batteryWidget ??= CreateWidget(() => new BatteryWidget());
            _batteryWidget.ApplyLanguage(_config.General.Language);
            _batteryWidget.ApplyPresentation(_config.General, _config.BatteryWidget);
            _batteryWidget.UpdateDevices(_lastBatteryDevices, _config.Battery.LowBatteryThreshold, _config.Battery.HideWhenEmpty);
            if (!_batteryWidget.IsVisible && !_batteryWidget.IsAutoHidden) _batteryWidget.Show();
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

        // Sun & Moon Arc widget
        if (_config.SunMoonWidget.Enabled)
        {
            _sunMoonWidget ??= CreateWidget(() => new SunMoonWidget());
            _sunMoonWidget.ApplyLanguage(_config.General.Language);
            _sunMoonWidget.ApplyPresentation(_config.General, _config.SunMoonWidget);
            _sunMoonWidget.UpdateSnapshot(BuildCurrentSunMoonSnapshot());
            if (!_sunMoonWidget.IsVisible) _sunMoonWidget.Show();
        }
        else if (_sunMoonWidget is not null)
        {
            _sunMoonWidget.Close();
            _sunMoonWidget = null;
        }

        // Calendar Sync widget
        if (_config.CalendarWidget.Enabled)
        {
            if (_calendarWidget is null)
            {
                _calendarWidget = CreateWidget(() => new CalendarWidget());
                _calendarWidget.RefreshRequested += () => _ = RefreshCalendarAsync(forceRefresh: true);
                _calendarWidget.OpenSettingsRequested += () => OpenSettings(SettingsSection.Calendar);
                _calendarWidget.ViewModeChanged += OnCalendarViewModeChanged;
                _calendarWidget.DateRangeNeeded += OnCalendarDateRangeNeeded;
            }
            _calendarWidget.ApplyLanguage(_config.General.Language);
            _calendarWidget.ApplyCalendarConfig(_config.Calendar);
            _calendarWidget.ApplyPresentation(_config.General, _config.CalendarWidget);
            _calendarWidget.UpdateSnapshot(_lastCalendarSnapshot ?? BuildUnconfiguredCalendarSnapshot());
            if (!_calendarWidget.IsVisible) _calendarWidget.Show();
        }
        else if (_calendarWidget is not null)
        {
            _calendarWidget.Close();
            _calendarWidget = null;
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

        // Collapse any auto-hidden slots immediately for loaded windows, and re-verify once initial layout heights settle.
        ReflowAllColumns(animate: false);
        if (WpfApp.Current?.Dispatcher is { HasShutdownStarted: false } disp)
        {
            _ = disp.BeginInvoke(DispatcherPriority.Loaded, () => ReflowAllColumns(animate: false));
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
        widget.AttachServices(
            _pinGuard,
            _backdropService,
            () => GetAllOpenWidgets().Where(w => !w.IsAutoHidden).Select(w => w.GetCurrentRect()).ToList());
        widget.PositionCommitted += OnWidgetPositionCommitted;
        widget.CardHeightChanged += OnWidgetHeightChanged;
        widget.AutoHiddenChanged += OnWidgetAutoHiddenChanged;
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
        => ReflowColumnFor(widgetId, animate: true);

    private void OnWidgetAutoHiddenChanged(string widgetId, bool isAutoHidden)
        => ReflowColumnFor(widgetId, animate: true);

    private void ReflowAllColumns(bool animate)
    {
        if (_disposed) return;
        var openWidgets = GetAllOpenWidgets();
        if (openWidgets.Count < 2) return;
        if (openWidgets.Any(w => w.IsUserDragging)) return;

        var visited = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var w in openWidgets)
        {
            if (!visited.Add(w.WidgetId)) continue;
            var rect = w.GetLayoutRect(EstimateDefaultHeight(w.WidgetId));
            foreach (var other in openWidgets)
            {
                if (VerticalCollisionResolver.AreInSameColumn(rect, other.GetLayoutRect(EstimateDefaultHeight(other.WidgetId))))
                {
                    visited.Add(other.WidgetId);
                }
            }
            ReflowColumnFor(w.WidgetId, animate);
        }
    }

    private void ReflowColumnFor(string anchorWidgetId, bool animate)
    {
        if (_disposed) return;
        var openWidgets = GetAllOpenWidgets();
        if (openWidgets.Count < 2) return;
        if (openWidgets.Any(w => w.IsUserDragging)) return;

        var (_, primary) = openWidgets[0].GetScreenWorkAreasDip();
        var rects = new List<WidgetRect>(openWidgets.Count);
        var hiddenIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var restingHeights = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);

        foreach (var w in openWidgets)
        {
            var estH = EstimateDefaultHeight(w.WidgetId);
            var rect = w.GetLayoutRect(estH);
            rects.Add(rect);
            _restingTops.TryAdd(w.WidgetId, rect.Top);

            if (w.IsAutoHidden)
            {
                hiddenIds.Add(w.WidgetId);
                restingHeights[w.WidgetId] = w.LastVisibleHeight > 20 ? w.LastVisibleHeight : estH;
            }
            else
            {
                restingHeights[w.WidgetId] = rect.Height;
            }
        }

        var adjustments = VerticalCollisionResolver.Resolve(
            anchorWidgetId,
            rects,
            _restingTops,
            primary,
            hiddenWidgetIds: hiddenIds,
            restingHeights: restingHeights);

        foreach (var adj in adjustments)
        {
            var target = openWidgets.FirstOrDefault(w =>
                string.Equals(w.WidgetId, adj.WidgetId, StringComparison.OrdinalIgnoreCase));
            if (target is null) continue;

            if (animate && target.IsVisible)
            {
                target.AnimateTopTo(adj.NewTop);
            }
            else
            {
                target.MoveClamped(target.Left, adj.NewTop);
            }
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

    private void OnAudioStateChanged(object? sender, AudioStateSnapshot snapshot)
    {
        if (_disposed) return;
        WpfApp.Current?.Dispatcher.BeginInvoke(() => _audioWidget?.UpdateSnapshot(snapshot));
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
        _audioProvider.SetSystemSoundsLabel(DesktopWidgets.Core.Localization.AppStrings.For(language).AudioSystemSounds);
        _audioWidget?.ApplyLanguage(language);
        _batteryWidget?.ApplyLanguage(language);
        _weatherWidget?.ApplyLanguage(language);
        _sunMoonWidget?.ApplyLanguage(language);
        _calendarWidget?.ApplyLanguage(language);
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

    private SunMoonSnapshot BuildCurrentSunMoonSnapshot()
        => SunMoonCalculator.Calculate(
            _config.Weather.Latitude,
            _config.Weather.Longitude,
            DateTimeOffset.Now,
            _config.Weather.CityName);

    private void RefreshSunMoonDisplay()
    {
        if (_disposed || _sunMoonWidget is null) return;
        var snap = BuildCurrentSunMoonSnapshot();
        if (WpfApp.Current?.Dispatcher is { HasShutdownStarted: false } disp)
        {
            if (disp.CheckAccess())
            {
                _sunMoonWidget?.UpdateSnapshot(snap);
            }
            else
            {
                _ = disp.BeginInvoke(() => _sunMoonWidget?.UpdateSnapshot(snap));
            }
        }
    }

    private async Task EnsureAutoLocationUpdatedAsync()
    {
        if (_disposed || !_config.Weather.AutoDetectLocation) return;

        await _locationGate.WaitAsync(_cts.Token).ConfigureAwait(false);
        try
        {
            if (_disposed || !_config.Weather.AutoDetectLocation) return;
            if ((DateTimeOffset.UtcNow - _lastAutoLocationUtc).TotalMinutes < 5)
            {
                return;
            }

            var detected = await _ipGeolocationService.DetectCurrentLocationAsync(_config.General.Language, _cts.Token).ConfigureAwait(false);
            if (detected is null)
            {
                return;
            }

            _lastAutoLocationUtc = DateTimeOffset.UtcNow;
            var changed = !string.Equals(_config.Weather.CityName, detected.Name, StringComparison.Ordinal) ||
                          Math.Abs(_config.Weather.Latitude - detected.Latitude) > 0.05 ||
                          Math.Abs(_config.Weather.Longitude - detected.Longitude) > 0.05;
            if (changed)
            {
                _config.Weather.CityName = detected.Name;
                _config.Weather.Latitude = detected.Latitude;
                _config.Weather.Longitude = detected.Longitude;
                _configStore.Save(_config);
                AppLogger.Info($"Auto-detected shared location via IP: {detected.DisplayName} ({detected.Latitude:0.###}, {detected.Longitude:0.###})");
                RefreshSunMoonDisplay();
            }
        }
        finally
        {
            _locationGate.Release();
        }
    }

    private async Task RefreshSunMoonLocationAsync()
    {
        if (_disposed || _sunMoonWidget is null) return;
        try
        {
            await EnsureAutoLocationUpdatedAsync().ConfigureAwait(false);
            RefreshSunMoonDisplay();
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            AppLogger.Warn($"SunMoon location refresh failed: {ex.Message}");
        }
    }

    private async Task RefreshWeatherAsync()
    {
        if (_disposed || _weatherWidget is null) return;
        if (Interlocked.CompareExchange(ref _isQueryingWeather, 1, 0) != 0) return;

        try
        {
            await EnsureAutoLocationUpdatedAsync().ConfigureAwait(false);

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

    private void OnCalendarViewModeChanged(CalendarViewMode mode)
    {
        if (_config.Calendar.DefaultViewMode == mode) return;
        _config.Calendar.DefaultViewMode = mode;
        _configStore.Save(_config);
    }

    private void OnCalendarDateRangeNeeded(DateOnly start, DateOnly end)
    {
        var today = DateOnly.FromDateTime(DateTime.Now);
        var minAllowed = today.AddDays(-365);
        var maxAllowed = today.AddDays(365);
        var clampedStart = start < minAllowed ? minAllowed : start;
        var clampedEnd = end > maxAllowed ? maxAllowed : end;

        var expanded = false;
        lock (_calendarWindowGate)
        {
            if (clampedStart < _calendarWindowStart)
            {
                _calendarWindowStart = clampedStart;
                expanded = true;
            }
            if (clampedEnd > _calendarWindowEnd)
            {
                _calendarWindowEnd = clampedEnd;
                expanded = true;
            }
        }

        if (expanded)
        {
            _ = RefreshCalendarAsync(forceRefresh: false);
        }
    }

    private CalendarSnapshot BuildUnconfiguredCalendarSnapshot()
    {
        DateOnly start, end;
        lock (_calendarWindowGate)
        {
            start = _calendarWindowStart;
            end = _calendarWindowEnd;
        }

        return new CalendarSnapshot(
            SyncState: CalendarSyncState.Unconfigured,
            StatusMessage: null,
            LastSyncedUtc: null,
            WindowStart: start,
            WindowEnd: end,
            Sources: [],
            Events: []);
    }

    private CalendarConfig CloneCalendarConfig(CalendarConfig source)
    {
        var json = JsonSerializer.Serialize(source);
        return JsonSerializer.Deserialize<CalendarConfig>(json) ?? new CalendarConfig();
    }

    private void MarkCalendarPendingRefresh(bool forceRefresh)
    {
        var desired = forceRefresh ? 2 : 1;
        while (true)
        {
            var current = Volatile.Read(ref _calendarPendingRefresh);
            if (current >= desired) return;
            if (Interlocked.CompareExchange(ref _calendarPendingRefresh, desired, current) == current) return;
        }
    }

    private async Task RefreshCalendarAsync(bool forceRefresh)
    {
        if (_disposed || _calendarWidget is null) return;
        if (!forceRefresh && (_scheduler.IsPaused || Volatile.Read(ref _calendarAuthPaused)))
        {
            return;
        }

        if (Interlocked.CompareExchange(ref _isSyncingCalendar, 1, 0) != 0)
        {
            MarkCalendarPendingRefresh(forceRefresh);
            return;
        }

        var nextForce = forceRefresh;
        try
        {
            while (!_disposed && _calendarWidget is not null)
            {
                if (!nextForce && (_scheduler.IsPaused || Volatile.Read(ref _calendarAuthPaused)))
                {
                    break;
                }

                var runGen = Volatile.Read(ref _calendarGeneration);
                var disp = WpfApp.Current?.Dispatcher;
                if (disp is null || disp.HasShutdownStarted)
                {
                    break;
                }

                CalendarConfig configSnapshot;
                try
                {
                    configSnapshot = disp.CheckAccess()
                        ? CloneCalendarConfig(_config.Calendar)
                        : await disp.InvokeAsync(() => CloneCalendarConfig(_config.Calendar));
                }
                catch (OperationCanceledException) { break; }

                DateOnly windowStart, windowEnd;
                lock (_calendarWindowGate)
                {
                    windowStart = _calendarWindowStart;
                    windowEnd = _calendarWindowEnd;
                }

                var previousSnapshot = _lastCalendarSnapshot;

                if (!_disposed && WpfApp.Current?.Dispatcher is { HasShutdownStarted: false } startDisp)
                {
                    _ = startDisp.BeginInvoke(() => _calendarWidget?.SetSyncing(true));
                }

                CalendarSnapshot? snapshot = null;
                try
                {
                    snapshot = await _calendarSyncService.SyncAsync(
                        configSnapshot,
                        windowStart,
                        windowEnd,
                        previousSnapshot,
                        nextForce,
                        _cts.Token).ConfigureAwait(false);
                }
                catch (OperationCanceledException) { break; }
                catch (Exception ex)
                {
                    AppLogger.Warn($"Calendar sync failed: {ex.Message}");
                }

                if (snapshot is not null && !_disposed && runGen == Volatile.Read(ref _calendarGeneration))
                {
                    var appliedSnapshot = snapshot;
                    var applied = false;
                    void ApplySnapshotOnUi()
                    {
                        if (_disposed || runGen != Volatile.Read(ref _calendarGeneration))
                        {
                            return;
                        }

                        applied = true;
                        if (appliedSnapshot.SyncState == CalendarSyncState.AuthFailed)
                        {
                            Volatile.Write(ref _calendarAuthPaused, true);
                        }
                        else if (appliedSnapshot.SyncState is CalendarSyncState.Synced or CalendarSyncState.Unconfigured)
                        {
                            Volatile.Write(ref _calendarAuthPaused, false);
                        }

                        _lastCalendarSnapshot = appliedSnapshot;

                        var icloud = _config.Calendar.Icloud;
                        if (icloud.Enabled && string.Equals(icloud.AppleId, configSnapshot.Icloud.AppleId, StringComparison.OrdinalIgnoreCase))
                        {
                            var urlsChanged = false;
                            if (!string.IsNullOrWhiteSpace(appliedSnapshot.DiscoveredPrincipalUrl) &&
                                !string.Equals(icloud.CachedPrincipalUrl, appliedSnapshot.DiscoveredPrincipalUrl, StringComparison.Ordinal))
                            {
                                icloud.CachedPrincipalUrl = appliedSnapshot.DiscoveredPrincipalUrl;
                                urlsChanged = true;
                            }
                            if (!string.IsNullOrWhiteSpace(appliedSnapshot.DiscoveredCalendarHomeUrl) &&
                                !string.Equals(icloud.CachedCalendarHomeUrl, appliedSnapshot.DiscoveredCalendarHomeUrl, StringComparison.Ordinal))
                            {
                                icloud.CachedCalendarHomeUrl = appliedSnapshot.DiscoveredCalendarHomeUrl;
                                urlsChanged = true;
                            }
                            if (urlsChanged)
                            {
                                _configStore.Save(_config);
                            }
                        }

                        _calendarWidget?.UpdateSnapshot(appliedSnapshot);
                    }

                    if (WpfApp.Current?.Dispatcher is { HasShutdownStarted: false } updateDisp)
                    {
                        try
                        {
                            if (updateDisp.CheckAccess())
                            {
                                ApplySnapshotOnUi();
                            }
                            else
                            {
                                await updateDisp.InvokeAsync(ApplySnapshotOnUi);
                            }
                        }
                        catch (OperationCanceledException) { break; }
                    }

                    var wasAlreadyEmptyUnconfigured =
                        previousSnapshot is { SyncState: CalendarSyncState.Unconfigured, Sources.Count: 0, Events.Count: 0 };
                    var isEmptyUnconfigured =
                        appliedSnapshot is { SyncState: CalendarSyncState.Unconfigured, Sources.Count: 0, Events.Count: 0 };
                    var shouldSaveCache =
                        appliedSnapshot.SyncState is CalendarSyncState.Synced or CalendarSyncState.OfflineCached ||
                        (appliedSnapshot.SyncState == CalendarSyncState.Unconfigured && !(wasAlreadyEmptyUnconfigured && isEmptyUnconfigured));

                    if (applied && !_disposed && runGen == Volatile.Read(ref _calendarGeneration) && shouldSaveCache)
                    {
                        try
                        {
                            _calendarCacheStore.Save(appliedSnapshot);
                        }
                        catch (Exception ex)
                        {
                            AppLogger.Warn($"Calendar cache save failed: {ex.Message}");
                        }
                    }
                }

                var pending = Interlocked.Exchange(ref _calendarPendingRefresh, 0);
                if (pending == 0)
                {
                    break;
                }
                nextForce = pending >= 2;
            }
        }
        finally
        {
            if (!_disposed && WpfApp.Current?.Dispatcher is { HasShutdownStarted: false } stopDisp)
            {
                _ = stopDisp.BeginInvoke(() => _calendarWidget?.SetSyncing(false));
            }
            Interlocked.Exchange(ref _isSyncingCalendar, 0);

            if (!_disposed)
            {
                var trailing = Interlocked.Exchange(ref _calendarPendingRefresh, 0);
                if (trailing > 0)
                {
                    _ = RefreshCalendarAsync(forceRefresh: trailing >= 2);
                }
            }
        }
    }

    private List<WidgetWindowBase> GetAllOpenWidgets()
    {
        var list = new List<WidgetWindowBase>(7 + _customApiWidgets.Count);
        if (_systemWidget is not null) list.Add(_systemWidget);
        if (_mediaWidget is not null) list.Add(_mediaWidget);
        if (_audioWidget is not null) list.Add(_audioWidget);
        if (_batteryWidget is not null) list.Add(_batteryWidget);
        if (_weatherWidget is not null) list.Add(_weatherWidget);
        if (_sunMoonWidget is not null) list.Add(_sunMoonWidget);
        if (_calendarWidget is not null) list.Add(_calendarWidget);
        list.AddRange(_customApiWidgets.Values);
        return list;
    }

    private WidgetPlacement? GetPlacementForWidget(string widgetId)
    {
        if (widgetId == "system") return _config.SystemMonitor;
        if (widgetId == "media") return _config.MediaWidget;
        if (widgetId == "audio") return _config.AudioWidget;
        if (widgetId == "battery") return _config.BatteryWidget;
        if (widgetId == "weather") return _config.WeatherWidget;
        if (widgetId == "sunmoon") return _config.SunMoonWidget;
        if (widgetId == "calendar") return _config.CalendarWidget;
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
        "audio" => 112,
        "battery" => 112,
        "weather" => 148,
        "sunmoon" => 148,
        "calendar" => 196,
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
        _sunMoonTimer.Stop();
        _calendarSyncTimer.Stop();
        _calendarClockTimer.Stop();
        _audioSessionTimer.Stop();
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
        _audioProvider.Dispose();
        _systemMetricsProvider.Dispose();
        _calendarSyncService.Dispose();
        _locationGate.Dispose();
        _cts.Dispose();
        AppLogger.Info("DesktopWidgets cleanly shut down.");
    }
}
