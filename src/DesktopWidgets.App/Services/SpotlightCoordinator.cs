using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using DesktopWidgets.App.Views;
using DesktopWidgets.Core.Config;
using DesktopWidgets.Core.Logging;
using DesktopWidgets.Core.Search;
using DesktopWidgets.Win32.Input;
using DesktopWidgets.Win32.Search;
using DesktopWidgets.Win32.Shell;
using WpfApp = System.Windows.Application;

namespace DesktopWidgets.App.Services;

/// <summary>
/// Coordinates pull-down mouse chord hook, optional global hotkey, lazy app catalog,
/// bounded LRU-64 frozen icon cache, usage store, and SpotlightOverlayWindow lifecycle.
/// Maintains zero background scanning and zero idle CPU/GPU overhead when Spotlight is closed.
/// </summary>
public sealed class SpotlightCoordinator : IDisposable
{
    private const int MaxIconCacheEntries = 64;
    private static readonly TimeSpan CatalogStaleInterval = TimeSpan.FromMinutes(10);

    private readonly DesktopBackdropService _backdropService;
    private readonly MouseChordGestureHook _mouseHook;
    private readonly GlobalHotkeyService _hotkeyService = new();
    private readonly WindowsAppCatalogProvider _catalogProvider = new();
    private readonly SearchUsageStore _usageStore;
    private readonly SpotlightOverlayWindow _overlay;

    // Bounded LRU-64 icon cache on UI thread only.
    private readonly Dictionary<string, LinkedListNode<(string Key, ImageSource? Icon)>> _iconMap = new(StringComparer.OrdinalIgnoreCase);
    private readonly LinkedList<(string Key, ImageSource? Icon)> _iconLru = new();

    private AppConfig _config;
    private IReadOnlyList<AppIndexEntry> _catalog = [];
    private DateTimeOffset _lastCatalogScanUtc = DateTimeOffset.MinValue;
    private int _isScanningCatalog;
    private string _activeQuery = string.Empty;
    private bool _systemPaused;
    private bool _disposed;

    public IBackdropTarget OverlayBackdropTarget => _overlay;
    public bool IsBackdropDemanded => _overlay.NeedsBackdrop;
    public int IndexedAppCount => _catalog.Count;
    public string? HotkeyConflictGesture { get; private set; }

    public event Action? BackdropDemandChanged;

    public SpotlightCoordinator(
        AppConfig initialConfig,
        string configFilePath,
        DesktopBackdropService backdropService,
        FullscreenDetector fullscreenDetector)
    {
        _config = initialConfig;
        _backdropService = backdropService;
        _usageStore = new SearchUsageStore(SearchUsageStore.ResolveDefaultPath(configFilePath));
        _usageStore.Load();

        _mouseHook = new MouseChordGestureHook(fullscreenDetector);
        _mouseHook.GestureUpdated += OnGestureUpdatedFromHook;
        _mouseHook.OutsideClickDetected += OnOutsideClickDetected;
        _hotkeyService.HotkeyPressed += OnHotkeyPressed;

        _overlay = new SpotlightOverlayWindow(_backdropService);
        _overlay.QueryChanged += OnOverlayQueryChanged;
        _overlay.ResultExecuted += OnOverlayResultExecuted;
        _overlay.Dismissed += OnOverlayDismissed;
        _overlay.BackdropDemandChanged += () => BackdropDemandChanged?.Invoke();
    }

    public void Start()
    {
        ApplyConfig(_config);
    }

    public void ApplyConfig(AppConfig config)
    {
        if (_disposed) return;
        _config = config;
        _overlay.ApplyPresentation(config.General, config.General.Language);

        if (!config.Search.Enabled)
        {
            _mouseHook.Stop();
            _hotkeyService.Unregister();
            HotkeyConflictGesture = null;
            _overlay.Dismiss(animate: false);
            ClearIconCache();
            return;
        }

        _mouseHook.UpdateSettings(
            config.Search.AllowGlobalTrigger,
            config.Search.TriggerDistancePx,
            config.Search.ExcludedProcesses);
        _mouseHook.SetSuspended(_systemPaused);
        _mouseHook.SetOverlayOpen(_overlay.IsOverlayOpen && !_overlay.IsPullPreviewActive, _overlay.WindowHandle);
        _mouseHook.Start();

        if (config.Search.EnableHotkey)
        {
            if (_hotkeyService.TryRegister(config.Search.HotkeyGesture, out _))
            {
                HotkeyConflictGesture = null;
            }
            else
            {
                HotkeyConflictGesture = config.Search.HotkeyGesture;
            }
        }
        else
        {
            _hotkeyService.Unregister();
            HotkeyConflictGesture = null;
        }
    }

    public void ApplyLanguage(AppLanguage language)
    {
        if (_disposed) return;
        _overlay.ApplyPresentation(_config.General, language);
        if (_overlay.IsOverlayOpen && !_overlay.IsPullPreviewActive && !string.IsNullOrEmpty(_activeQuery))
        {
            RenderQuery(_activeQuery);
        }
    }

    public void SetSystemPaused(bool paused)
    {
        if (_disposed) return;
        _systemPaused = paused;
        if (paused)
        {
            _mouseHook.SetSuspended(true);
            DispatchUi(() => _overlay.Dismiss(animate: false));
        }
        else
        {
            _mouseHook.SetSuspended(false);
            _mouseHook.SetOverlayOpen(_overlay.IsOverlayOpen && !_overlay.IsPullPreviewActive, _overlay.WindowHandle);
        }
    }

    public void OnForegroundWindowChanged(IntPtr foregroundHwnd)
    {
        if (_disposed || foregroundHwnd == IntPtr.Zero) return;
        DispatchUi(() =>
        {
            if (_disposed || !_overlay.IsOverlayOpen || _overlay.IsPullPreviewActive) return;
            if (Environment.TickCount64 < _overlay.ActivationGraceUntilMs) return;
            if (foregroundHwnd != _overlay.WindowHandle)
            {
                _overlay.Dismiss(animate: true);
            }
        });
    }

    public void OpenManually()
    {
        if (_disposed) return;
        DispatchUi(() =>
        {
            var (workDip, dpiScale, onDesktop) = MouseChordGestureHook.QueryCursorContext();
            OpenActiveOverlay(onDesktop, workDip, dpiScale);
        });
    }

    public async Task<int> RefreshCatalogAsync(CancellationToken ct = default)
    {
        if (_disposed) return _catalog.Count;
        if (Interlocked.CompareExchange(ref _isScanningCatalog, 1, 0) != 0)
        {
            return _catalog.Count;
        }

        try
        {
            var scanned = await _catalogProvider.ScanAsync(ct).ConfigureAwait(false);
            if (_disposed) return 0;

            _catalog = scanned;
            _lastCatalogScanUtc = DateTimeOffset.UtcNow;
            AppLogger.Info($"Spotlight app catalog indexed {scanned.Count} entries.");

            DispatchUi(() =>
            {
                if (_overlay.IsOverlayOpen && !_overlay.IsPullPreviewActive && !string.IsNullOrWhiteSpace(_activeQuery))
                {
                    RenderQuery(_activeQuery);
                }
            });

            return scanned.Count;
        }
        catch (OperationCanceledException)
        {
            return _catalog.Count;
        }
        finally
        {
            Interlocked.Exchange(ref _isScanningCatalog, 0);
        }
    }

    private void OnGestureUpdatedFromHook(PullGestureDispatchState state)
    {
        if (_disposed || !_config.Search.Enabled || _systemPaused) return;
        DispatchUi(() =>
        {
            if (_disposed || !_config.Search.Enabled || _systemPaused) return;

            switch (state.Action)
            {
                case PullGestureAction.PullUpdated:
                    EnsureCatalogWarmInBackground();
                    _overlay.UpdatePullPreview(state);
                    break;

                case PullGestureAction.Commit:
                    OpenActiveOverlay(state.TriggeredOnDesktop, state.MonitorWorkDip, state.MonitorDpiScale);
                    break;

                case PullGestureAction.Cancel:
                    _overlay.CancelPullPreview();
                    break;
            }
        });
    }

    private void OnHotkeyPressed()
    {
        if (_disposed || !_config.Search.Enabled || _systemPaused) return;
        DispatchUi(() =>
        {
            if (_overlay.IsOverlayOpen && !_overlay.IsPullPreviewActive)
            {
                _overlay.Dismiss(animate: true);
                return;
            }
            var (workDip, dpiScale, onDesktop) = MouseChordGestureHook.QueryCursorContext();
            OpenActiveOverlay(onDesktop, workDip, dpiScale);
        });
    }

    private void OpenActiveOverlay(bool triggeredOnDesktop, MonitorBoundsDip workDip, double dpiScale)
    {
        _activeQuery = string.Empty;
        EnsureCatalogWarmInBackground();

        var defaultBadge = SearchQueryRouter.GetDefaultEngineBadge(_config.Search.DefaultEngine, _config.General.Language);
        _overlay.ApplyPresentation(_config.General, _config.General.Language);
        _overlay.ActivateAndFocus(triggeredOnDesktop, workDip, dpiScale, defaultBadge);
        _mouseHook.SetOverlayOpen(true, _overlay.WindowHandle);
    }

    private void OnOutsideClickDetected()
    {
        if (_disposed) return;
        DispatchUi(() =>
        {
            if (!_disposed && _overlay.IsOverlayOpen && !_overlay.IsPullPreviewActive)
            {
                _overlay.Dismiss(animate: true);
            }
        });
    }

    private void EnsureCatalogWarmInBackground()
    {
        var stale = _catalog.Count == 0 || (DateTimeOffset.UtcNow - _lastCatalogScanUtc) >= CatalogStaleInterval;
        if (stale && Volatile.Read(ref _isScanningCatalog) == 0)
        {
            _ = RefreshCatalogAsync();
        }
    }

    private void OnOverlayQueryChanged(string query)
    {
        _activeQuery = query;
        RenderQuery(query);
    }

    private void RenderQuery(string query)
    {
        var output = SearchQueryRouter.BuildResults(
            query,
            _config.Search,
            _catalog,
            _usageStore.GetSnapshot(),
            DateTimeOffset.UtcNow,
            _config.General.Language);
        _overlay.RenderResults(output, ResolveOrExtractIcon);
    }

    private void OnOverlayResultExecuted(SearchResultItem item)
    {
        switch (item.Kind)
        {
            case SearchResultKind.Calculator:
                try
                {
                    System.Windows.Clipboard.SetText(item.ExecutionValue);
                }
                catch (Exception ex)
                {
                    AppLogger.Warn($"Spotlight clipboard copy failed: {ex.Message}");
                }
                _overlay.ShowCopiedFeedbackAndDismiss();
                break;

            case SearchResultKind.App when item.AppEntry is not null:
                _overlay.Dismiss(animate: false);
                if (WindowsAppCatalogProvider.TryLaunchApp(item.AppEntry, out _))
                {
                    _usageStore.RecordLaunch(item.AppEntry.AppKey, DateTimeOffset.UtcNow);
                }
                break;

            case SearchResultKind.Url:
            case SearchResultKind.WebSearch:
                _overlay.Dismiss(animate: false);
                WindowsAppCatalogProvider.TryOpenUrl(item.ExecutionValue, out _);
                break;
        }
    }

    private void OnOverlayDismissed()
    {
        _activeQuery = string.Empty;
        if (!_disposed)
        {
            _mouseHook.SetOverlayOpen(false);
        }
    }

    private ImageSource? ResolveOrExtractIcon(AppIndexEntry entry)
    {
        if (_iconMap.TryGetValue(entry.AppKey, out var node))
        {
            _iconLru.Remove(node);
            _iconLru.AddFirst(node);
            return node.Value.Icon;
        }

        ImageSource? icon = null;
        var pixelData = ShellIconExtractor.TryExtractIcon(entry, sizePx: 32);
        if (pixelData is not null)
        {
            try
            {
                var bmp = BitmapSource.Create(
                    pixelData.Width,
                    pixelData.Height,
                    96,
                    96,
                    PixelFormats.Bgra32,
                    null,
                    pixelData.BgraPixels,
                    pixelData.Stride);
                bmp.Freeze();
                icon = bmp;
            }
            catch
            {
                icon = null;
            }
        }

        var added = _iconLru.AddFirst((entry.AppKey, icon));
        _iconMap[entry.AppKey] = added;

        while (_iconLru.Count > MaxIconCacheEntries && _iconLru.Last is { } oldest)
        {
            _iconMap.Remove(oldest.Value.Key);
            _iconLru.RemoveLast();
        }

        return icon;
    }

    private void ClearIconCache()
    {
        _iconMap.Clear();
        _iconLru.Clear();
    }

    private void DispatchUi(Action action)
    {
        var disp = WpfApp.Current?.Dispatcher;
        if (disp is null || disp.HasShutdownStarted) return;
        if (disp.CheckAccess())
        {
            action();
        }
        else
        {
            disp.BeginInvoke(DispatcherPriority.Normal, action);
        }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;

        _mouseHook.GestureUpdated -= OnGestureUpdatedFromHook;
        _mouseHook.OutsideClickDetected -= OnOutsideClickDetected;
        _hotkeyService.HotkeyPressed -= OnHotkeyPressed;
        _mouseHook.Dispose();
        _hotkeyService.Dispose();
        ClearIconCache();

        DispatchUi(() =>
        {
            try { _overlay.Close(); } catch { }
        });
    }
}
