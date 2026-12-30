using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using DesktopWidgets.App.Services;
using DesktopWidgets.Core.Config;
using DesktopWidgets.Core.Layout;
using DesktopWidgets.Core.Localization;
using FormsScreen = System.Windows.Forms.Screen;

namespace DesktopWidgets.App.Views;

public partial class SettingsWindow
{
    private sealed record GalleryEntry(
        string Key,
        SettingsSection Section,
        System.Windows.Controls.RadioButton NavButton,
        Func<LocalizedStrings, string> TitleSelector,
        string SearchKeywords,
        Func<AppConfig, bool> IsEnabledSelector,
        Action<AppConfig, bool> SetEnabledAction,
        Func<SettingsWindow, System.Windows.Controls.CheckBox?> EnabledCheckSelector);

    private readonly Dictionary<string, WidgetPreviewCard> _galleryCards = new(StringComparer.OrdinalIgnoreCase);
    private bool _hasTransientFooterStatus;
    private IReadOnlyList<GalleryEntry>? _galleryEntries;

    private IReadOnlyList<GalleryEntry> GalleryEntries => _galleryEntries ??=
    [
        new("system", SettingsSection.SystemMonitor, NavSystemRadio, s => s.NavSystem,
            "system cpu gpu memory network temp power 系统 监测 硬件 温度 功耗 网速 内存",
            c => c.SystemMonitor.Enabled, (c, v) => c.SystemMonitor.Enabled = v, w => w.SysEnabledCheck),
        new("media", SettingsSection.Media, NavMediaRadio, s => s.NavMedia,
            "media music lyrics apple spotify lrclib musixmatch 音乐 媒体 歌词 播放",
            c => c.MediaWidget.Enabled, (c, v) => c.MediaWidget.Enabled = v, w => w.MediaEnabledCheck),
        new("audio", SettingsSection.Audio, NavAudioRadio, s => s.NavAudio,
            "audio volume mixer mic speaker headphone 音频 音量 混音 麦克风 耳机",
            c => c.AudioWidget.Enabled, (c, v) => c.AudioWidget.Enabled = v, w => w.AudioEnabledCheck),
        new("battery", SettingsSection.Wireless, NavWirelessRadio, s => s.NavWireless,
            "battery wireless bluetooth mouse keyboard gamepad 无线 电量 电池 蓝牙 鼠标 手柄",
            c => c.BatteryWidget.Enabled, (c, v) => c.BatteryWidget.Enabled = v, w => w.BatEnabledCheck),
        new("weather", SettingsSection.Weather, NavWeatherRadio, s => s.NavWeather,
            "weather temperature forecast city ip 天气 温度 预报 湿度 定位",
            c => c.WeatherWidget.Enabled, (c, v) => c.WeatherWidget.Enabled = v, w => w.WeatherEnabledCheck),
        new("sunmoon", SettingsSection.SunMoon, NavSunMoonRadio, s => s.NavSunMoon,
            "sun moon sunrise sunset phase arc 日月 轨迹 日出 日落 月相 天文",
            c => c.SunMoonWidget.Enabled, (c, v) => c.SunMoonWidget.Enabled = v, w => w.SunMoonEnabledCheck),
        new("calendar", SettingsSection.Calendar, NavCalendarRadio, s => s.NavCalendar,
            "calendar icloud ics agenda schedule lunar 日历 日程 农历 订阅",
            c => c.CalendarWidget.Enabled, (c, v) => c.CalendarWidget.Enabled = v, w => w.CalendarEnabledCheck),
        new("customapi", SettingsSection.CustomApi, NavCustomApiRadio, s => s.NavCustomApi,
            "api json rest http custom 自定义 接口 卡片",
            c => c.CustomApis.Any(a => a.Placement.Enabled), (_, _) => { }, _ => null)
    ];

    private void RebuildGalleryAndHeroPreviews()
    {
        var s = L;
        var weather = _manager.LastWeather;
        var batteries = _manager.LastBatteryDevices;
        var apiCount = _apiItems.Count;
        var lat = _draft.Weather.Latitude;
        var lon = _draft.Weather.Longitude;

        GalleryWrapPanel.Children.Clear();
        _galleryCards.Clear();

        var query = (SearchBox.Text ?? string.Empty).Trim();
        var visibleCount = 0;

        foreach (var entry in GalleryEntries)
        {
            var title = entry.TitleSelector(s);
            var matches = string.IsNullOrEmpty(query) ||
                          title.Contains(query, StringComparison.OrdinalIgnoreCase) ||
                          entry.SearchKeywords.Contains(query, StringComparison.OrdinalIgnoreCase);

            entry.NavButton.Visibility = matches ? Visibility.Visible : Visibility.Collapsed;
            if (!matches) continue;

            visibleCount++;
            var enabled = entry.IsEnabledSelector(_draft);
            var isCustomApi = entry.Key == "customapi";
            var subtitle = isCustomApi
                ? string.Format(CultureInfo.CurrentCulture, s.GalleryCustomApiCountFormat, apiCount)
                : (enabled ? $"✓ {s.GalleryAddedBadge}" : s.GalleryClickOrDragBadge);

            var card = new WidgetPreviewCard
            {
                Margin = new Thickness(0, 0, 16, 18),
                SupportsDragToDesktop = !isCustomApi
            };
            card.Configure(
                entry.Key,
                title,
                subtitle,
                enabled,
                showCaption: true,
                showQuickToggle: !isCustomApi,
                tileWidth: 210,
                tileHeight: 132,
                _draft.General.Language,
                weather,
                batteries,
                apiCount,
                lat,
                lon);
            card.CardClicked += OnGalleryCardClicked;
            card.QuickToggleRequested += OnGalleryQuickToggle;
            card.DragStateChanged += OnPreviewDragStateChanged;
            card.DroppedAtScreenDip += OnPreviewDroppedAtScreenDip;

            _galleryCards[entry.Key] = card;
            GalleryWrapPanel.Children.Add(card);
        }

        GalleryEmptyText.Visibility = visibleCount == 0 ? Visibility.Visible : Visibility.Collapsed;
        var searchNavMatches = string.IsNullOrEmpty(query) ||
            s.NavSearch.Contains(query, StringComparison.OrdinalIgnoreCase) ||
            "search spotlight middle hotkey engine calc 搜索 中键 下拉 快捷键 引擎 计算".Contains(query, StringComparison.OrdinalIgnoreCase);
        NavSearchRadio.Visibility = searchNavMatches ? Visibility.Visible : Visibility.Collapsed;
        ConfigureHeroPreviews(s, weather, batteries, apiCount, lat, lon);
    }

    private void ConfigureHeroPreviews(
        LocalizedStrings s,
        Core.Models.WeatherSnapshot? weather,
        IReadOnlyList<Core.Models.WirelessDeviceBattery> batteries,
        int apiCount,
        double lat,
        double lon)
    {
        (string Key, WidgetPreviewCard Card, string Title, bool Enabled, bool Draggable)[] heroes =
        [
            ("system", HeroSystemPreview, s.NavSystem, _draft.SystemMonitor.Enabled, true),
            ("media", HeroMediaPreview, s.NavMedia, _draft.MediaWidget.Enabled, true),
            ("audio", HeroAudioPreview, s.NavAudio, _draft.AudioWidget.Enabled, true),
            ("battery", HeroWirelessPreview, s.NavWireless, _draft.BatteryWidget.Enabled, true),
            ("weather", HeroWeatherPreview, s.NavWeather, _draft.WeatherWidget.Enabled, true),
            ("sunmoon", HeroSunMoonPreview, s.NavSunMoon, _draft.SunMoonWidget.Enabled, true),
            ("calendar", HeroCalendarPreview, s.NavCalendar, _draft.CalendarWidget.Enabled, true),
            ("customapi", HeroCustomApiPreview, s.NavCustomApi, _apiItems.Any(a => a.Placement.Enabled), false)
        ];

        foreach (var (key, card, title, enabled, draggable) in heroes)
        {
            card.SupportsDragToDesktop = draggable;
            card.Configure(
                key,
                title,
                string.Empty,
                enabled,
                showCaption: false,
                showQuickToggle: false,
                tileWidth: 236,
                tileHeight: 142,
                _draft.General.Language,
                weather,
                batteries,
                apiCount,
                lat,
                lon);
            card.DragStateChanged -= OnPreviewDragStateChanged;
            card.DroppedAtScreenDip -= OnPreviewDroppedAtScreenDip;
            card.DragStateChanged += OnPreviewDragStateChanged;
            card.DroppedAtScreenDip += OnPreviewDroppedAtScreenDip;
        }
    }

    private void OnGalleryCardClicked(string widgetKey)
    {
        var entry = GalleryEntries.FirstOrDefault(e => e.Key == widgetKey);
        if (entry is not null)
        {
            SelectSection(entry.Section);
        }
    }

    private void OnGalleryQuickToggle(string widgetKey)
    {
        var entry = GalleryEntries.FirstOrDefault(e => e.Key == widgetKey);
        if (entry is null || widgetKey == "customapi") return;

        var next = !entry.IsEnabledSelector(_draft);
        entry.SetEnabledAction(_draft, next);
        if (entry.EnabledCheckSelector(this) is { } check)
        {
            check.IsChecked = next;
        }
        SyncGalleryBadge(widgetKey, next);
    }

    private void OnWidgetEnabledToggleChanged(object sender, RoutedEventArgs e)
    {
        if (_isInitializing) return;

        foreach (var entry in GalleryEntries)
        {
            if (ReferenceEquals(entry.EnabledCheckSelector(this), sender))
            {
                var enabled = ((System.Windows.Controls.CheckBox)sender).IsChecked == true;
                entry.SetEnabledAction(_draft, enabled);
                SyncGalleryBadge(entry.Key, enabled);
                break;
            }
        }
    }

    private void SyncGalleryBadge(string widgetKey, bool enabled)
    {
        if (_galleryCards.TryGetValue(widgetKey, out var card))
        {
            var s = L;
            card.UpdateEnabledState(enabled, enabled ? $"✓ {s.GalleryAddedBadge}" : s.GalleryClickOrDragBadge);
        }
    }

    private void OnPreviewDragStateChanged(string widgetKey, bool dragging)
    {
        var entry = GalleryEntries.FirstOrDefault(e => e.Key == widgetKey);
        if (entry is null) return;
        if (dragging)
        {
            SetTransientFooterStatus(string.Format(CultureInfo.CurrentCulture, L.GalleryDropToPlace, entry.TitleSelector(L)));
        }
        else if (!_hasTransientFooterStatus)
        {
            ResetFooterToDefaultHint();
        }
    }

    private void OnPreviewDroppedAtScreenDip(string widgetKey, double dropXDip, double dropYDip)
    {
        var entry = GalleryEntries.FirstOrDefault(e => e.Key == widgetKey);
        if (entry is null || widgetKey == "customapi") return;

        var insideWindow = dropXDip >= Left && dropXDip <= Left + ActualWidth &&
                           dropYDip >= Top && dropYDip <= Top + ActualHeight;
        if (insideWindow)
        {
            ResetFooterToDefaultHint();
            return;
        }

        var (screens, primary) = GetScreenWorkAreasDip();
        var targetLeft = dropXDip - _draft.General.CardWidth / 2.0;
        var targetTop = dropYDip - 52.0;
        var placed = _manager.PlaceWidgetAt(widgetKey, targetLeft, targetTop, screens, primary);
        if (placed is not { } pos) return;

        entry.SetEnabledAction(_draft, true);
        var draftPlacement = GetDraftPlacement(widgetKey);
        if (draftPlacement is not null)
        {
            draftPlacement.Enabled = true;
            draftPlacement.Left = pos.Left;
            draftPlacement.Top = pos.Top;
        }
        if (entry.EnabledCheckSelector(this) is { } check)
        {
            check.IsChecked = true;
        }
        SyncGalleryBadge(widgetKey, true);
        SetTransientFooterStatus(string.Format(CultureInfo.CurrentCulture, L.GalleryPlacedFormat, entry.TitleSelector(L)));
    }

    private WidgetPlacement? GetDraftPlacement(string widgetKey) => widgetKey switch
    {
        "system" => _draft.SystemMonitor,
        "media" => _draft.MediaWidget,
        "audio" => _draft.AudioWidget,
        "battery" => _draft.BatteryWidget,
        "weather" => _draft.WeatherWidget,
        "sunmoon" => _draft.SunMoonWidget,
        "calendar" => _draft.CalendarWidget,
        _ => null
    };

    private (IReadOnlyList<ScreenRect> Screens, ScreenRect Primary) GetScreenWorkAreasDip()
    {
        var source = PresentationSource.FromVisual(this);
        var transform = source?.CompositionTarget?.TransformFromDevice ?? Matrix.Identity;

        var list = new List<ScreenRect>();
        var primary = new ScreenRect(0, 0, SystemParameters.WorkArea.Width, SystemParameters.WorkArea.Height);
        foreach (var screen in FormsScreen.AllScreens)
        {
            var wa = screen.WorkingArea;
            var tl = transform.Transform(new System.Windows.Point(wa.Left, wa.Top));
            var br = transform.Transform(new System.Windows.Point(wa.Right, wa.Bottom));
            var rect = new ScreenRect(tl.X, tl.Y, Math.Max(200, br.X - tl.X), Math.Max(200, br.Y - tl.Y));
            list.Add(rect);
            if (screen.Primary) primary = rect;
        }
        return (list, primary);
    }

    private void OnSearchTextChanged(object sender, TextChangedEventArgs e)
    {
        var hasText = !string.IsNullOrWhiteSpace(SearchBox.Text);
        SearchPlaceholderText.Visibility = hasText ? Visibility.Collapsed : Visibility.Visible;
        ClearSearchButton.Visibility = hasText ? Visibility.Visible : Visibility.Collapsed;

        if (!_isInitializing)
        {
            if (hasText && NavAllWidgetsRadio.IsChecked != true)
            {
                NavAllWidgetsRadio.IsChecked = true;
            }
            RebuildGalleryAndHeroPreviews();
        }
    }

    private void OnClearSearchClick(object sender, RoutedEventArgs e)
    {
        SearchBox.Text = string.Empty;
        SearchBox.Focus();
    }

    private void OnJumpToWeatherClick(object sender, RoutedEventArgs e) => SelectSection(SettingsSection.Weather);

    private void SetTransientFooterStatus(string text)
    {
        _hasTransientFooterStatus = true;
        StatusFooterText.Text = text;
    }

    private void ResetFooterToDefaultHint()
    {
        _hasTransientFooterStatus = false;
        StatusFooterText.Text = L.GalleryDragHint;
    }
}
