using System.Diagnostics;
using System.IO;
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
    AllWidgets,
    SystemMonitor,
    Media,
    Audio,
    Wireless,
    Weather,
    SunMoon,
    Calendar,
    CustomApi,
    Search,
    General,
    // Legacy aliases preserved for compatibility
    Appearance = General,
    WeatherApi = Weather,
    Layout = General
}

public sealed class WidgetManager : IDisposable
{
    private readonly ConfigStore _configStore;
    private readonly DesktopPinGuard _pinGuard;
    private readonly DesktopBackdropService _backdropService;
    private readonly FullscreenDetector _fullscreenDetector;
    private readonly AdaptivePollingScheduler _scheduler;
    private readonly Win32SystemMetricsProvider _systemMetricsProvider;
    private SmtcMediaProvider? _mediaProvider;
    private Win32CoreAudioProvider? _audioProvider;
    private readonly BatteryAggregator _batteryAggregator;
    private readonly OpenMeteoWeatherProvider _weatherProvider;
    private readonly IpGeolocationService _ipGeolocationService;
    private readonly CustomApiClient _customApiClient;
    private readonly LyricsLookup _lyricsLookup = new(clientVersion: typeof(WidgetManager).Assembly.GetName().Version!.ToString(3),
        toSimplifiedChinese: ChineseTextMapper.ToSimplified, toTraditionalChinese: ChineseTextMapper.ToTraditional);
    private readonly ICredentialProtector _credentialProtector;
    private readonly CalDavSyncService _calendarSyncService;
    private readonly CalendarCacheStore _calendarCacheStore;
    private readonly TrayController _tray;
    private readonly SpotlightCoordinator _spotlightCoordinator;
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
    private readonly DispatcherTimer _visibilityTimer = new() { Interval = TimeSpan.FromMilliseconds(65) };
    private volatile bool _sampleMetrics;
    private volatile bool _tickProgress;
    private bool _batteryDue, _calendarDue, _weatherDue;
    private bool _batteryPending;
    private int _metricsIntervalSeconds = 1;

    private readonly Dictionary<string, CustomApiWidget> _customApiWidgets = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, DateTimeOffset> _customApiLastFetch = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, double> _restingLefts = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, double> _restingTops = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, double> _restingHeights = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _legacyHeightUnseededIds = new(StringComparer.OrdinalIgnoreCase);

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
    private bool _isQueryingBattery;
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
    public WeatherSnapshot? LastWeather => _lastWeather;
    public CalendarSnapshot? LastCalendarSnapshot => _lastCalendarSnapshot;
    public string? SpotlightHotkeyConflict => _spotlightCoordinator.HotkeyConflictGesture;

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
        _systemMetricsProvider = new Win32SystemMetricsProvider(startPaused: !_config.SystemMonitor.Enabled);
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
        _tray.OpenSearchRequested += OpenSpotlightSearch;
        _tray.SearchToggleRequested += ToggleSpotlightSearch;
        _tray.WidgetToggleRequested += ToggleBuiltInWidget;
        _tray.RefreshAllRequested += () => _ = RefreshAllDataAsync(forceCustomApis: true);
        _tray.ResetLayoutRequested += ResetRightStackLayout;
        _tray.OpenSettingsRequested += () => OpenSettings();
        _tray.ExitRequested += () => WpfApp.Current.Shutdown();

        _spotlightCoordinator = new SpotlightCoordinator(_config, _configStore.ConfigPath, _backdropService, _fullscreenDetector);
        _spotlightCoordinator.BackdropDemandChanged += RefreshVisibility;

        _metricsIntervalSeconds = Math.Clamp(_config.General.SystemRefreshSeconds, 1, 10);

        // Adaptive live wallpaper backdrop sampler (14 FPS while hovering/dragging, ~8 FPS idle, 0 FPS fullscreen).
        _backdropTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(125) };
        _backdropTimer.Tick += OnBackdropTimerTick;

        _fullscreenTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2) };
        _fullscreenTimer.Tick += OnFullscreenTimerTick;

        _batteryTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(_config.Battery.RefreshSeconds) };
        _batteryTimer.Tick += (_, _) => _ = RefreshBatteryAsync();

        _weatherTimer = new DispatcherTimer { Interval = TimeSpan.FromMinutes(_config.Weather.RefreshMinutes) };
        _weatherTimer.Tick += (_, _) => _ = _weatherWidget is null ? RefreshSunMoonLocationAsync() : RefreshWeatherAsync();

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
                _audioProvider?.RefreshAll(includeSessions: true);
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

        _visibilityTimer.Tick += (_, _) =>
        {
            _visibilityTimer.Stop();
            RefreshVisibility();
        };
        _pinGuard.VisibilityChanged += ScheduleVisibilityCheck;
        _pinGuard.ForegroundWindowChanged += _spotlightCoordinator.OnForegroundWindowChanged;
        _scheduler.PauseStateChanged += OnPauseChanged;
        SystemEvents.SessionSwitch += OnSessionSwitch;
        SystemEvents.DisplaySettingsChanged += OnDisplaySettingsChanged;
    }

    public void Start()
    {
        AppLogger.Info($"DesktopWidgets starting. Config path: {_configStore.ConfigPath}");
        ThemeManager.ApplyToResources(WpfApp.Current.Resources, _config.General);
        _pinGuard.Start();
        _backdropService.EnsureStaticFallbackLoaded();

        var today = DateOnly.FromDateTime(DateTime.Now);
        lock (_calendarWindowGate)
        {
            _calendarWindowStart = today.AddDays(-45);
            _calendarWindowEnd = today.AddDays(95);
        }
        _lastCalendarSnapshot = _calendarCacheStore.Load();

        ReconcileAllWidgets(forceDefaultStackIfUnset: true);
        _spotlightCoordinator.Start();
        _tray.SyncState(_config);

        _ = Task.Run(() => RunSteadyMetricsLoopAsync(_cts.Token));
        _fullscreenTimer.Start();
        _ = RefreshDueCustomApisAsync(forceAll: true);
    }

    public async Task RefreshAllDataAsync(bool forceCustomApis = false)
    {
        SampleAndPushSystemMetrics();
        RefreshSunMoonDisplay();
        _audioProvider?.RefreshAll(_audioWidget?.IsMixerExpanded == true);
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
        updated.Media.ShowLyrics = _config.Media.ShowLyrics;
        var lyricsKeyChanged = updated.Media.ProtectedLyricsApiKeyBase64 != _config.Media.ProtectedLyricsApiKeyBase64;
        var changes = RefreshChanges.Compare(_config, updated);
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

        if (changes.Calendar)
        {
            Volatile.Write(ref _calendarAuthPaused, false);
            Interlocked.Increment(ref _calendarGeneration);
        }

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
        if (changes.Weather) _lastAutoLocationUtc = DateTimeOffset.MinValue;

        ReconcileAllWidgets(forceDefaultStackIfUnset: true, changes);
        _spotlightCoordinator.ApplyConfig(_config);
        if (lyricsKeyChanged) _mediaWidget?.RefreshLyrics(force: true);
        _tray.SyncState(_config);
        if (changes.CustomApis) _ = RefreshDueCustomApisAsync(forceAll: true);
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
        _calendarWidget?.CollapseSideDetail();

        _config.SystemMonitor.Left = null;
        _config.SystemMonitor.Top = null;
        _config.SystemMonitor.RestingHeight = null;
        _config.MediaWidget.Left = null;
        _config.MediaWidget.Top = null;
        _config.MediaWidget.RestingHeight = null;
        _config.AudioWidget.Left = null;
        _config.AudioWidget.Top = null;
        _config.AudioWidget.RestingHeight = null;
        _config.BatteryWidget.Left = null;
        _config.BatteryWidget.Top = null;
        _config.BatteryWidget.RestingHeight = null;
        _config.WeatherWidget.Left = null;
        _config.WeatherWidget.Top = null;
        _config.WeatherWidget.RestingHeight = null;
        _config.SunMoonWidget.Left = null;
        _config.SunMoonWidget.Top = null;
        _config.SunMoonWidget.RestingHeight = null;
        _config.CalendarWidget.Left = null;
        _config.CalendarWidget.Top = null;
        _config.CalendarWidget.RestingHeight = null;
        foreach (var api in _config.CustomApis)
        {
            api.Placement.Left = null;
            api.Placement.Top = null;
            api.Placement.RestingHeight = null;
        }

        _restingLefts.Clear();
        _restingTops.Clear();
        _restingHeights.Clear();
        _legacyHeightUnseededIds.Clear();

        ReconcileAllWidgets(forceDefaultStackIfUnset: true);
        _configStore.Save(_config);
    }

    public void OpenSettings(SettingsSection initialSection = SettingsSection.AllWidgets)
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

    public (double Left, double Top)? PlaceWidgetAt(
        string widgetId,
        double targetLeftDip,
        double targetTopDip,
        IReadOnlyList<ScreenRect> screens,
        ScreenRect primary)
    {
        var placement = GetPlacementForWidget(widgetId);
        if (placement is null) return null;

        var estHeight = EstimateDefaultHeight(widgetId);
        var (clampedLeft, clampedTop) = WindowBoundsClamper.Clamp(
            targetLeftDip,
            targetTopDip,
            _config.General.CardWidth,
            estHeight,
            screens,
            primary);

        clampedLeft = Math.Round(clampedLeft);
        clampedTop = Math.Round(clampedTop);
        placement.Enabled = true;
        placement.Left = clampedLeft;
        placement.Top = clampedTop;
        _restingLefts[widgetId] = clampedLeft;
        _restingTops[widgetId] = clampedTop;

        ReconcileAllWidgets(forceDefaultStackIfUnset: false);
        _tray.SyncState(_config);
        _configStore.Save(_config);
        return (clampedLeft, clampedTop);
    }

    public string ProtectCredential(string plaintext)
        => _credentialProtector.Protect(plaintext);

    private Task<LyricsResult> FindLyricsAsync(LyricsTrack track, CancellationToken ct)
    {
        var dataFolder = Path.GetDirectoryName(_configStore.ConfigPath) ?? AppContext.BaseDirectory;
        var protectedKey = _config.Media.ProtectedLyricsApiKeyBase64;
        return Task.Run(() =>
        {
            var key = string.IsNullOrWhiteSpace(protectedKey) ? null : _credentialProtector.Unprotect(protectedKey);
            return _lyricsLookup.FindAsync(track, Path.Combine(dataFolder, "lyrics"), key, ct);
        }, ct);
    }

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
        => Task.Run(() => _batteryAggregator.DiagnoseAllAsync(ct), ct);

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

    public void OpenSpotlightSearch() => _spotlightCoordinator.OpenManually();

    public Task<int> RefreshSpotlightCatalogAsync(CancellationToken ct = default)
        => _spotlightCoordinator.RefreshCatalogAsync(ct);

    private void ToggleSpotlightSearch(bool enabled)
    {
        _config.Search.Enabled = enabled;
        _configStore.Save(_config);
        _spotlightCoordinator.ApplyConfig(_config);
        _tray.SyncState(_config);
    }

    private void ToggleBuiltInWidget(string widgetId, bool enabled)
    {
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
        _spotlightCoordinator.Start();
        _tray.SyncState(_config);
    }

    private void ReconcileAllWidgets(bool forceDefaultStackIfUnset, RefreshChanges changes = default)
    {
        _backdropService.Invalidate();
        var newBattery = _batteryWidget is null;
        var newWeather = _weatherWidget is null;
        var newArc = _sunMoonWidget is null;
        var newCalendar = _calendarWidget is null;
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
            if (_mediaProvider is null)
            {
                _mediaProvider = new SmtcMediaProvider();
                _mediaProvider.SessionChanged += OnMediaSessionChanged;
                _ = _mediaProvider.InitializeAsync(_cts.Token);
            }
            var media = _mediaProvider;
            if (_mediaWidget is null)
            {
                _mediaWidget = CreateWidget(() => new MediaWidget(FindLyricsAsync));
                _mediaWidget.PreviousRequested += () => media.PreviousTrackAsync(_cts.Token);
                _mediaWidget.PlayPauseRequested += () => media.TogglePlayPauseAsync(_cts.Token);
                _mediaWidget.NextRequested += () => media.NextTrackAsync(_cts.Token);
                _mediaWidget.LyricsViewChanged += showLyrics =>
                {
                    _config.Media.ShowLyrics = showLyrics;
                    _configStore.Save(_config);
                };
                _mediaWidget.LyricsSettingsRequested += () =>
                {
                    OpenSettings(SettingsSection.Media);
                    _settingsWindow?.RevealLyricsSettings();
                };
            }
            _mediaWidget.ApplyLanguage(_config.General.Language);
            _mediaWidget.ApplyPresentation(_config.General, _config.MediaWidget);
            _mediaWidget.SetHideWhenIdle(_config.Media.HideWhenIdle);
            _mediaWidget.ApplyLyricsView(_config.Media.ShowLyrics);
            _mediaWidget.UpdateSnapshot(_mediaProvider.Current);
            if (!_mediaWidget.IsVisible && !_mediaWidget.IsAutoHidden) _mediaWidget.Show();
        }
        else if (_mediaWidget is not null)
        {
            _mediaWidget.Close();
            _mediaWidget = null;
            if (_mediaProvider is not null)
            {
                _mediaProvider.SessionChanged -= OnMediaSessionChanged;
                _mediaProvider.Dispose();
                _mediaProvider = null;
            }
        }

        // Audio Control Center widget
        if (_config.AudioWidget.Enabled)
        {
            var label = DesktopWidgets.Core.Localization.AppStrings.For(_config.General.Language).AudioSystemSounds;
            if (_audioProvider is null)
            {
                _audioProvider = new Win32CoreAudioProvider();
                _audioProvider.StateChanged += OnAudioStateChanged;
                _audioProvider.Initialize(label);
            }
            else _audioProvider.SetSystemSoundsLabel(label);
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
                _audioWidget.MixerDrawerChanged += _ => UpdateMixerTimer();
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
            if (_audioProvider is not null)
            {
                _audioProvider.StateChanged -= OnAudioStateChanged;
                _audioProvider.Dispose();
                _audioProvider = null;
            }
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
                _calendarWidget.AttachCompanionServices(_pinGuard, _backdropService);
                _calendarWidget.RefreshRequested += () => _ = RefreshCalendarAsync(forceRefresh: true);
                _calendarWidget.OpenSettingsRequested += () => OpenSettings(SettingsSection.Calendar);
                _calendarWidget.ViewModeChanged += OnCalendarViewModeChanged;
                _calendarWidget.DateRangeNeeded += OnCalendarDateRangeNeeded;
                _calendarWidget.CompanionVisibilityChanged += RefreshVisibility;
            }
            _calendarWidget.ApplyLanguage(_config.General.Language);
            _calendarWidget.ApplyCalendarConfig(_config.Calendar);
            _calendarWidget.ApplyPresentation(_config.General, _config.CalendarWidget);
            _calendarWidget.ApplyCompanionPresentation(_config.General);
            _calendarWidget.UpdateSnapshot(_lastCalendarSnapshot ?? BuildUnconfiguredCalendarSnapshot());
            if (!_calendarWidget.IsVisible) _calendarWidget.Show();
        }
        else if (_calendarWidget is not null)
        {
            _calendarWidget.Close();
            _calendarWidget = null;
            Interlocked.Increment(ref _calendarGeneration);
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
        _batteryTimer.IsEnabled = _batteryWidget is not null;
        if (!_batteryTimer.IsEnabled) _deviceDebounceTimer.Stop();
        _weatherTimer.IsEnabled = _weatherWidget is not null || _sunMoonWidget is not null && _config.Weather.AutoDetectLocation;
        _calendarSyncTimer.IsEnabled = _calendarWidget is not null &&
            (_config.Calendar.Icloud.Enabled || _config.Calendar.Subscriptions.Any(c => c.Enabled));
        _customApiTimer.IsEnabled = _customApiWidgets.Count > 0;
        RefreshVisibility();
        if ((newBattery || changes.Battery) && _batteryWidget is not null) _ = RefreshBatteryAsync();
        if ((newWeather || changes.Weather) && _weatherWidget is not null) _ = RefreshWeatherAsync();
        if ((newArc || changes.Weather) && _sunMoonWidget is not null) _ = RefreshSunMoonLocationAsync();
        if ((newCalendar || changes.Calendar) && _calendarWidget is not null)
            _ = RefreshCalendarAsync(forceRefresh: changes.Calendar);
    }

    private void ApplySavedOrDefaultPositions(bool computeDefaultsForUnset)
    {
        var openWidgets = GetAllOpenWidgets();
        if (openWidgets.Count == 0) return;

        var (_, primary) = openWidgets[0].GetScreenWorkAreasDip();

        var needDefaults = new List<(string Id, double EstimatedHeight)>();
        var defaultHeights = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);
        foreach (var w in openWidgets)
        {
            var placement = GetPlacementForWidget(w.WidgetId);
            if (placement is null) continue;

            if (placement.Left.HasValue && placement.Top.HasValue)
            {
                w.MoveClamped(placement.Left.Value, placement.Top.Value);
                _restingLefts[w.WidgetId] = w.AnchorLeft;
                _restingTops[w.WidgetId] = w.Top;
                if (placement.RestingHeight is > 20)
                {
                    _restingHeights[w.WidgetId] = placement.RestingHeight.Value;
                    _legacyHeightUnseededIds.Remove(w.WidgetId);
                }
                else
                {
                    _legacyHeightUnseededIds.Add(w.WidgetId);
                }
            }
            else if (computeDefaultsForUnset)
            {
                var h = w.ActualHeight > 20 ? w.ActualHeight : EstimateDefaultHeight(w.WidgetId);
                needDefaults.Add((w.WidgetId, h));
                defaultHeights[w.WidgetId] = Math.Round(h);
            }
        }

        if (needDefaults.Count > 0)
        {
            var stack = SnapAlignmentCalculator.BuildDefaultRightStack(primary, _config.General.CardWidth, needDefaults);
            foreach (var w in openWidgets)
            {
                if (!stack.TryGetValue(w.WidgetId, out var pos)) continue;
                w.MoveClamped(pos.Left, pos.Top);
                _restingLefts[w.WidgetId] = w.AnchorLeft;
                _restingTops[w.WidgetId] = w.Top;
                var placement = GetPlacementForWidget(w.WidgetId);
                if (placement is not null)
                {
                    placement.Left = Math.Round(w.AnchorLeft);
                    placement.Top = Math.Round(w.Top);
                    if (defaultHeights.TryGetValue(w.WidgetId, out var estH))
                    {
                        placement.RestingHeight = estH;
                        _restingHeights[w.WidgetId] = estH;
                        _legacyHeightUnseededIds.Remove(w.WidgetId);
                    }
                }
            }
            _configStore.Save(_config);
        }

        // Collapse any auto-hidden or shrunk slots immediately for loaded windows, and re-verify once initial layout heights settle.
        ReflowAllColumns(animate: false);
        if (WpfApp.Current?.Dispatcher is { HasShutdownStarted: false } disp)
        {
            _ = disp.BeginInvoke(DispatcherPriority.Loaded, () =>
            {
                SeedLegacyRestingHeightsIfNeeded();
                ReflowAllColumns(animate: false);
            });
        }
    }

    private void SeedLegacyRestingHeightsIfNeeded()
    {
        if (_disposed || _legacyHeightUnseededIds.Count == 0) return;

        var openWidgets = GetAllOpenWidgets();
        if (openWidgets.Count == 0) return;

        var rects = openWidgets.ToDictionary(
            w => w.WidgetId,
            w => w.GetLayoutRect(EstimateDefaultHeight(w.WidgetId)),
            StringComparer.OrdinalIgnoreCase);

        var configDirty = false;
        foreach (var w in openWidgets)
        {
            if (!_legacyHeightUnseededIds.Contains(w.WidgetId) || w.IsAutoHidden || w.ActualHeight <= 20)
            {
                continue;
            }

            var roundedH = Math.Round(w.ActualHeight);
            _restingHeights[w.WidgetId] = roundedH;

            var myRect = rects[w.WidgetId];
            var myRestingTop = _restingTops.TryGetValue(w.WidgetId, out var rt) ? rt : myRect.Top;
            var nextCardGap = FindGapToNextRestingCardBelow(w.WidgetId, myRect, myRestingTop + roundedH, rects);

            // Persist immediately unless this legacy card already sits far above the next card in the same column
            // (for example, a Calendar card launched in CompactAgenda while Battery stayed at its old Month-view Top).
            if (!nextCardGap.HasValue || nextCardGap.Value <= VerticalCollisionResolver.DefaultMaxContiguousStackGap)
            {
                var placement = GetPlacementForWidget(w.WidgetId);
                if (placement is not null)
                {
                    placement.RestingHeight = roundedH;
                    configDirty = true;
                }
                _legacyHeightUnseededIds.Remove(w.WidgetId);
            }
        }

        if (configDirty)
        {
            _configStore.Save(_config);
        }
    }

    private double? FindGapToNextRestingCardBelow(
        string widgetId,
        WidgetRect myRect,
        double candidateBottom,
        IReadOnlyDictionary<string, WidgetRect> allRects)
    {
        var myRestingTop = _restingTops.TryGetValue(widgetId, out var rt) ? rt : myRect.Top;
        double? nearestNextTop = null;

        foreach (var kv in allRects)
        {
            if (string.Equals(kv.Key, widgetId, StringComparison.OrdinalIgnoreCase)) continue;
            if (!VerticalCollisionResolver.AreInSameColumn(myRect, kv.Value)) continue;

            var otherRestingTop = _restingTops.TryGetValue(kv.Key, out var ort) ? ort : kv.Value.Top;
            if (otherRestingTop <= myRestingTop + 1.0) continue;

            if (!nearestNextTop.HasValue || otherRestingTop < nearestNextTop.Value)
            {
                nearestNextTop = otherRestingTop;
            }
        }

        return nearestNextTop.HasValue ? nearestNextTop.Value - candidateBottom : null;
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
        _calendarWidget?.ApplyCompanionPresentation(_config.General);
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
        widget.DisplayOffChanged += off => _scheduler.SetDisplayOff(off);
        widget.IsVisibleChanged += (_, _) => ScheduleVisibilityCheck();
        widget.LocationChanged += (_, _) => ScheduleVisibilityCheck();
        widget.SizeChanged += (_, _) => ScheduleVisibilityCheck();
        return widget;
    }

    private void OnWidgetPositionCommitted(string widgetId, double left, double top)
    {
        var placement = GetPlacementForWidget(widgetId);
        if (placement is null) return;

        placement.Left = left;
        placement.Top = top;
        _restingLefts[widgetId] = left;
        _restingTops[widgetId] = top;

        var openWidgets = GetAllOpenWidgets();
        var movedWidget = openWidgets.FirstOrDefault(w =>
            string.Equals(w.WidgetId, widgetId, StringComparison.OrdinalIgnoreCase));
        if (movedWidget is not null)
        {
            var movedRect = movedWidget.GetLayoutRect(EstimateDefaultHeight(widgetId));
            foreach (var w in openWidgets)
            {
                if (w.IsAutoHidden || w.ActualHeight <= 20) continue;
                var isMoved = ReferenceEquals(w, movedWidget);
                var rect = isMoved ? movedRect : w.GetLayoutRect(EstimateDefaultHeight(w.WidgetId));
                if (!isMoved && !VerticalCollisionResolver.AreInSameColumn(movedRect, rect)) continue;

                var h = Math.Round(w.ActualHeight);
                _restingHeights[w.WidgetId] = h;
                _legacyHeightUnseededIds.Remove(w.WidgetId);
                var targetPlacement = GetPlacementForWidget(w.WidgetId);
                if (targetPlacement is not null)
                {
                    targetPlacement.RestingHeight = h;
                }
            }
        }

        _configStore.Save(_config);
    }

    private void OnWidgetHeightChanged(string widgetId, double newHeight)
    {
        if (newHeight > 20)
        {
            var roundedH = Math.Round(newHeight);
            if (!_restingHeights.TryGetValue(widgetId, out var prevResting) || prevResting <= 20)
            {
                _restingHeights[widgetId] = roundedH;
            }
            else if (_legacyHeightUnseededIds.Contains(widgetId) && roundedH > prevResting + 0.5)
            {
                var openWidgets = GetAllOpenWidgets();
                var rects = openWidgets.ToDictionary(
                    w => w.WidgetId,
                    w => w.GetLayoutRect(EstimateDefaultHeight(w.WidgetId)),
                    StringComparer.OrdinalIgnoreCase);

                if (rects.TryGetValue(widgetId, out var myRect))
                {
                    var myRestingTop = _restingTops.TryGetValue(widgetId, out var rt) ? rt : myRect.Top;
                    var gap = FindGapToNextRestingCardBelow(widgetId, myRect, myRestingTop + roundedH, rects);
                    if (gap.HasValue && gap.Value >= -1.0 && gap.Value <= VerticalCollisionResolver.DefaultMaxContiguousStackGap)
                    {
                        _restingHeights[widgetId] = roundedH;
                        _legacyHeightUnseededIds.Remove(widgetId);
                        var placement = GetPlacementForWidget(widgetId);
                        if (placement is not null)
                        {
                            placement.RestingHeight = roundedH;
                            _configStore.Save(_config);
                        }
                    }
                }
            }
        }

        ReflowAllColumns(animate: true);
    }

    private void OnWidgetAutoHiddenChanged(string widgetId, bool isAutoHidden)
        => ReflowAllColumns(animate: true);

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
            var rect = GetRestingColumnRect(w);
            foreach (var other in openWidgets)
            {
                if (VerticalCollisionResolver.AreInSameColumn(rect, GetRestingColumnRect(other)))
                {
                    visited.Add(other.WidgetId);
                }
            }
            ReflowColumnFor(w, openWidgets, animate);
        }
    }

    private WidgetRect GetRestingColumnRect(WidgetWindowBase widget)
    {
        var rect = widget.GetLayoutRect(EstimateDefaultHeight(widget.WidgetId));
        return rect with { Left = _restingLefts.GetValueOrDefault(rect.Id, rect.Left) };
    }

    private void ReflowColumnFor(WidgetWindowBase anchor, IReadOnlyList<WidgetWindowBase> openWidgets, bool animate)
    {
        var (screens, primary) = anchor.GetScreenWorkAreasDip();
        var home = GetRestingColumnRect(anchor);
        var homeX = home.Left + home.Width / 2;
        var homeTop = _restingTops.GetValueOrDefault(home.Id, home.Top);
        var workArea = screens.FirstOrDefault(screen =>
            homeX >= screen.Left && homeX < screen.Right && homeTop >= screen.Top && homeTop < screen.Bottom, primary);
        var rects = new List<WidgetRect>(openWidgets.Count);
        var hiddenIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var restingHeights = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);

        foreach (var w in openWidgets)
        {
            var estH = EstimateDefaultHeight(w.WidgetId);
            var rect = w.GetLayoutRect(estH);
            rects.Add(rect);
            _restingLefts.TryAdd(w.WidgetId, rect.Left);
            _restingTops.TryAdd(w.WidgetId, rect.Top);

            if (w.IsAutoHidden)
            {
                hiddenIds.Add(w.WidgetId);
                restingHeights[w.WidgetId] = _restingHeights.TryGetValue(w.WidgetId, out var savedHiddenH) && savedHiddenH > 20
                    ? savedHiddenH
                    : (w.LastVisibleHeight > 20 ? w.LastVisibleHeight : estH);
            }
            else
            {
                restingHeights[w.WidgetId] = _restingHeights.TryGetValue(w.WidgetId, out var savedVisibleH) && savedVisibleH > 20
                    ? savedVisibleH
                    : rect.Height;
            }
        }

        var adjustments = VerticalCollisionResolver.Resolve(
            anchor.WidgetId,
            rects,
            _restingTops,
            workArea,
            hiddenWidgetIds: hiddenIds,
            restingHeights: restingHeights,
            restingLefts: _restingLefts);

        animate &= SystemParameters.ClientAreaAnimation;
        var changesColumn = adjustments.Any(adjustment => adjustment.NewLeft.HasValue);
        var occupied = new List<WidgetRect>();
        if (animate && changesColumn)
        {
            var destinations = adjustments.ToDictionary(adjustment => adjustment.WidgetId, StringComparer.OrdinalIgnoreCase);
            foreach (var rect in rects.Where(rect => !hiddenIds.Contains(rect.Id)))
            {
                occupied.Add(destinations.TryGetValue(rect.Id, out var destination)
                    ? rect with { Left = destination.NewLeft ?? rect.Left, Top = destination.NewTop }
                    : rect);
            }
        }

        foreach (var adj in adjustments)
        {
            var target = openWidgets.FirstOrDefault(w =>
                string.Equals(w.WidgetId, adj.WidgetId, StringComparison.OrdinalIgnoreCase));
            if (target is null) continue;

            var layout = target.GetLayoutRect();
            var left = adj.NewLeft ?? layout.Left;
            var inOverflowColumn = Math.Abs(left - _restingLefts.GetValueOrDefault(layout.Id, left)) >= 0.5;
            if (animate && target.IsVisible && (adj.NewLeft.HasValue || changesColumn && inOverflowColumn))
            {
                var current = target.GetCurrentRect();
                var destination = current with { Left = left, Top = adj.NewTop };
                var neighbors = occupied.Where(rect => !string.Equals(rect.Id, current.Id, StringComparison.OrdinalIgnoreCase)).ToArray();
                var start = VerticalCollisionResolver.GetColumnAnimationStart(current, destination, workArea, neighbors);
                occupied.Add(VerticalCollisionResolver.GetMovementBounds(start, destination));
                target.AnimateColumnMove(start, destination, useShortApproach: start != current);
            }
            else if (animate && !changesColumn && target.IsVisible)
            {
                target.AnimateTopTo(adj.NewTop);
            }
            else
            {
                target.MoveClamped(left, adj.NewTop);
            }
        }
    }

    private void ScheduleVisibilityCheck()
    {
        // WinEvent callbacks run on the thread that installed the hook (our dispatcher).
        if (!_disposed && !_visibilityTimer.IsEnabled) _visibilityTimer.Start();
    }

    private void OnSessionSwitch(object sender, SessionSwitchEventArgs e)
    {
        if (_disposed || e.Reason is not (SessionSwitchReason.SessionLock or SessionSwitchReason.SessionUnlock)) return;
        WpfApp.Current?.Dispatcher.BeginInvoke(() =>
        {
            if (!_disposed) _scheduler.SetSessionLocked(e.Reason == SessionSwitchReason.SessionLock);
        });
    }

    private void OnPauseChanged(object? sender, bool paused)
    {
        _spotlightCoordinator.SetSystemPaused(paused);
        RefreshVisibility();
        if (paused || _disposed) return;
        if (_batteryDue) _ = RefreshBatteryAsync();
        if (_weatherDue) _ = _weatherWidget is null ? RefreshSunMoonLocationAsync() : RefreshWeatherAsync();
        if (_calendarDue) _ = RefreshCalendarAsync(false);
        if (_customApiTimer.IsEnabled) _ = RefreshDueCustomApisAsync(false);
        _batteryDue = _weatherDue = _calendarDue = false;
    }

    private void UpdateMixerTimer()
    {
        var active = !_scheduler.IsPaused && _audioWidget is { IsMixerExpanded: true, IsOccluded: false, IsVisible: true };
        if (_audioSessionTimer.IsEnabled == active) return;
        _audioSessionTimer.IsEnabled = active;
        _audioProvider?.RefreshAll(active);
    }

    private void RefreshVisibility()
    {
        if (_disposed) return;
        var cards = GetAllOpenWidgets();
        if (_calendarWidget is not null && !_calendarWidget.SideDetailWindow.IsAutoHidden && _calendarWidget.SideDetailWindow.IsVisible)
        {
            cards.Add(_calendarWidget.SideDetailWindow);
        }
        var paused = _scheduler.IsPaused;
        var covered = paused ? [] : WidgetOcclusionDetector.FindCovered(
            cards.Where(w => w.IsVisible && !w.IsAutoHidden).Select(w => w.WindowHandle));
        bool changed = false;
        foreach (var card in cards)
        {
            var hidden = paused || (!card.IsUserDragging && covered.Contains(card.WindowHandle));
            if (card.IsOccluded == hidden) continue;
            changed = true;
            card.SetOccluded(hidden);
            if (hidden) continue;
            if (card == _mediaWidget && _mediaProvider is not null)
            {
                _mediaWidget.UpdateSnapshot(_mediaProvider.Current);
                _mediaWidget.TickInterpolatedProgress();
            }
            if (card == _audioWidget && _audioProvider is not null) _audioWidget.UpdateSnapshot(_audioProvider.Current);
            if (card == _batteryWidget)
                _batteryWidget.UpdateDevices(_lastBatteryDevices, _config.Battery.LowBatteryThreshold, _config.Battery.HideWhenEmpty);
            if (card == _calendarWidget) _calendarWidget.RefreshClock(DateTimeOffset.Now);
            if (card == _sunMoonWidget) RefreshSunMoonDisplay();
        }

        bool sample = _systemWidget is { IsVisible: true, IsOccluded: false };
        var startSample = sample && !_sampleMetrics;
        _sampleMetrics = sample;
        _systemMetricsProvider.SetPaused(!sample);
        if (startSample) SampleAndPushSystemMetrics();
        _tickProgress = _mediaWidget is { IsVisible: true, IsOccluded: false };
        _mediaWidget?.UpdateLyricsClock();
        _calendarClockTimer.IsEnabled = _calendarWidget is { IsVisible: true, IsOccluded: false };
        _sunMoonTimer.IsEnabled = _sunMoonWidget is { IsVisible: true, IsOccluded: false };
        UpdateMixerTimer();

        var run = !paused && _config.General.BackdropMode == GlassBackdropMode.CrystalLiquid &&
            (cards.Any(w => w.NeedsBackdrop) || _spotlightCoordinator.IsBackdropDemanded);
        if (changed || run != _backdropTimer.IsEnabled)
        {
            _backdropService.Invalidate();
            _backdropTimer.IsEnabled = run;
            if (run) OnBackdropTimerTick(this, EventArgs.Empty);
        }
    }

    private void OnBackdropTimerTick(object? sender, EventArgs e)
    {
        if (_disposed || _scheduler.IsPaused || _config.General.BackdropMode != GlassBackdropMode.CrystalLiquid) return;
        var cards = GetAllOpenWidgets();
        if (_calendarWidget is not null && !_calendarWidget.SideDetailWindow.IsAutoHidden && _calendarWidget.SideDetailWindow.IsVisible)
        {
            cards.Add(_calendarWidget.SideDetailWindow);
        }
        cards.RemoveAll(w => !w.NeedsBackdrop);

        var targets = new List<IBackdropTarget>(cards.Count + 1);
        targets.AddRange(cards);
        if (_spotlightCoordinator.IsBackdropDemanded)
        {
            targets.Add(_spotlightCoordinator.OverlayBackdropTarget);
        }
        if (targets.Count == 0) return;

        var interactive = cards.Any(w => w.IsInteractiveActive) || _spotlightCoordinator.OverlayBackdropTarget.IsBackdropMoving;
        var desiredMs = interactive ? 66 : 125;
        if ((int)_backdropTimer.Interval.TotalMilliseconds != desiredMs)
            _backdropTimer.Interval = TimeSpan.FromMilliseconds(desiredMs);
        _ = _backdropService.RequestCaptureAsync(targets);
    }

    private void OnDeviceHardwareChanged()
    {
        if (_disposed || _batteryWidget is null) return;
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
                if (_scheduler.IsPaused || (!_sampleMetrics && !_tickProgress)) continue;

                tickCounter++;
                var interval = Math.Clamp(Volatile.Read(ref _metricsIntervalSeconds), 1, 10);
                var sampleSystemNow = (tickCounter % interval) == 0;

                SystemMetricsSnapshot? snap = null;
                if (sampleSystemNow && _sampleMetrics)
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
                        if (snap is not null && _sampleMetrics)
                        {
                            _systemWidget?.UpdateSnapshot(snap);
                        }
                        if (_tickProgress) _mediaWidget?.TickInterpolatedProgress();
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
        if (!_scheduler.UpdateFullscreenState(isFull)) RefreshVisibility();
    }

    private void SampleAndPushSystemMetrics()
    {
        if (!_sampleMetrics) return;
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
        WpfApp.Current?.Dispatcher.BeginInvoke(() =>
        {
            if (!ReferenceEquals(sender, _mediaProvider) || _mediaWidget is null || _scheduler.IsPaused) return;
            var shouldHide = _config.Media.HideWhenIdle && !snapshot.HasSession;
            if (!_mediaWidget.IsOccluded || _mediaWidget.IsAutoHidden != shouldHide)
                _mediaWidget.UpdateSnapshot(snapshot);
        });
    }

    private void OnAudioStateChanged(object? sender, AudioStateSnapshot snapshot)
    {
        if (_disposed) return;
        WpfApp.Current?.Dispatcher.BeginInvoke(() =>
        {
            if (ReferenceEquals(sender, _audioProvider) && !_scheduler.IsPaused && _audioWidget?.IsOccluded == false)
                _audioWidget.UpdateSnapshot(snapshot);
        });
    }

    private async Task RefreshBatteryAsync()
    {
        if (_disposed || _batteryWidget is null) return;
        if (_scheduler.IsPaused) { _batteryDue = true; return; }
        if (_isQueryingBattery) { _batteryPending = true; return; }
        _isQueryingBattery = true;

        try
        {
            // Several HID/PnP providers scan synchronously before returning a Task.
            var config = _config.Battery;
            var token = _cts.Token;
            var devices = await Task.Run(() => _batteryAggregator.QueryAllAsync(config, token), token);
            if (_disposed || _batteryWidget is null || _batteryPending) return;
            _lastBatteryDevices = devices;
            var shouldHide = _config.Battery.HideWhenEmpty && devices.Count == 0;
            if (!_batteryWidget.IsOccluded || _batteryWidget.IsAutoHidden != shouldHide)
                _batteryWidget.UpdateDevices(devices, _config.Battery.LowBatteryThreshold, _config.Battery.HideWhenEmpty);
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            AppLogger.Warn($"Battery refresh failed: {ex.Message}");
        }
        finally
        {
            _isQueryingBattery = false;
            if (_batteryPending)
            {
                _batteryPending = false;
                _ = RefreshBatteryAsync();
            }
        }
    }

    private void ApplyLanguageToAllOpenWidgets(AppLanguage language)
    {
        _systemWidget?.ApplyLanguage(language);
        _mediaWidget?.ApplyLanguage(language);
        _audioProvider?.SetSystemSoundsLabel(DesktopWidgets.Core.Localization.AppStrings.For(language).AudioSystemSounds);
        _audioWidget?.ApplyLanguage(language);
        _batteryWidget?.ApplyLanguage(language);
        _weatherWidget?.ApplyLanguage(language);
        _sunMoonWidget?.ApplyLanguage(language);
        _calendarWidget?.ApplyLanguage(language);
        _spotlightCoordinator.ApplyLanguage(language);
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
        if (_scheduler.IsPaused) { _weatherDue = true; return; }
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
        if (_scheduler.IsPaused) { _weatherDue = true; return; }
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
            _backdropService.Invalidate();
            RefreshVisibility();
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
        if (!forceRefresh && _scheduler.IsPaused) { _calendarDue = true; return; }
        if (!forceRefresh && Volatile.Read(ref _calendarAuthPaused))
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

    private double EstimateDefaultHeight(string widgetId) => widgetId switch
    {
        "system" => 158,
        "media" => _config.Media.ShowLyrics ? 270 : 96,
        "audio" => 112,
        "battery" => 112,
        "weather" => 148,
        "sunmoon" => 148,
        "calendar" => _config.Calendar.DefaultViewMode == CalendarViewMode.CompactAgenda ? 148 : 272,
        _ => 120
    };

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;

        SystemEvents.DisplaySettingsChanged -= OnDisplaySettingsChanged;
        SystemEvents.SessionSwitch -= OnSessionSwitch;
        _pinGuard.VisibilityChanged -= ScheduleVisibilityCheck;
        _pinGuard.ForegroundWindowChanged -= _spotlightCoordinator.OnForegroundWindowChanged;
        _scheduler.PauseStateChanged -= OnPauseChanged;
        _visibilityTimer.Stop();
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
        _spotlightCoordinator.Dispose();
        _pinGuard.Dispose();
        _backdropService.Dispose();
        _mediaProvider?.Dispose();
        _audioProvider?.Dispose();
        _systemMetricsProvider.Dispose();
        _calendarSyncService.Dispose();
        _locationGate.Dispose();
        _cts.Dispose();
        AppLogger.Info("DesktopWidgets cleanly shut down.");
    }
}
