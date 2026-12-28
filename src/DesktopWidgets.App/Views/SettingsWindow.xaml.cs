using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Shapes;
using DesktopWidgets.App.Services;
using DesktopWidgets.Core.Config;
using DesktopWidgets.Core.Localization;
using DesktopWidgets.Core.Logging;
using DesktopWidgets.Core.Models;
using MediaColor = System.Windows.Media.Color;
using MediaColorConverter = System.Windows.Media.ColorConverter;
using Path = System.IO.Path;

namespace DesktopWidgets.App.Views;

public partial class SettingsWindow : Window
{
    private const int DWMWA_USE_IMMERSIVE_DARK_MODE = 20;
    private const int DWMWA_BORDER_COLOR = 34;
    private const int DWMWA_CAPTION_COLOR = 35;

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int attrValue, int attrSize);

    private sealed class DiagnosticRow
    {
        public string DeviceId { get; init; } = string.Empty;
        public string SourceProvider { get; init; } = string.Empty;
        public string Name { get; init; } = string.Empty;
        public string VidPid { get; init; } = string.Empty;
        public string StatusSummary { get; init; } = string.Empty;
        public string PercentDisplay { get; init; } = "--";
        public bool IsLiveBattery { get; init; }
        public bool IsCharging { get; init; }
    }

    private enum IcloudTestState
    {
        None,
        Testing,
        Success,
        AuthFailed,
        Error
    }

    private readonly WidgetManager _manager;
    private readonly AppConfig _draft;
    private readonly ObservableCollection<CustomApiWidgetConfig> _apiItems;
    private readonly ObservableCollection<IcsSubscriptionConfig> _icsItems;
    private readonly CancellationTokenSource _testCts = new();
    private List<CalendarSourceInfo> _discoveredCalendars = [];
    private IReadOnlyList<GeoCityResult> _cityMatches = [];
    private CustomApiWidgetConfig? _selectedApi;
    private IcsSubscriptionConfig? _selectedIcs;
    private DiagnosticRow? _selectedDiag;
    private IcloudTestState _icloudTestState = IcloudTestState.None;
    private int _icloudTestCount;
    private string? _icloudTestError;
    private string? _testedAppleId;
    private string? _testedPrincipalUrl;
    private string? _testedCalendarHomeUrl;
    private bool _isUpdatingIcsEditor;
    private bool _isInitializing = true;

    public SettingsWindow(WidgetManager manager, SettingsSection initialSection = SettingsSection.Appearance)
    {
        _manager = manager;
        // Deep-clone current config via JSON so Cancel cleanly discards unsaved changes.
        var raw = JsonSerializer.Serialize(manager.CurrentConfig);
        _draft = JsonSerializer.Deserialize<AppConfig>(raw) ?? AppConfig.CreateDefault();
        _draft.Normalize();
        _apiItems = new ObservableCollection<CustomApiWidgetConfig>(_draft.CustomApis);
        _icsItems = new ObservableCollection<IcsSubscriptionConfig>(_draft.Calendar.Subscriptions);
        _discoveredCalendars = _manager.LastCalendarSnapshot?.Sources
            .Where(s => s.ProviderKind == CalendarProviderKind.IcloudCalDav)
            .ToList() ?? [];

        InitializeComponent();
        SourceInitialized += (_, _) => ApplyDarkWindowChrome();
        Closed += (_, _) =>
        {
            _testCts.Cancel();
            _testCts.Dispose();
        };
        BindDraftToUi();
        ApplyLanguageToUi();
        SelectSection(initialSection);
        _isInitializing = false;

        Loaded += async (_, _) => await ScanWirelessAsync();
    }

    public void SelectSection(SettingsSection section)
    {
        var target = section switch
        {
            SettingsSection.Appearance => NavAppearanceRadio,
            SettingsSection.WeatherApi => NavWeatherApiRadio,
            SettingsSection.Calendar => NavCalendarRadio,
            SettingsSection.Wireless => NavWirelessRadio,
            SettingsSection.Layout => NavLayoutRadio,
            _ => NavAppearanceRadio
        };
        target.IsChecked = true;
    }

    private LocalizedStrings L => AppStrings.For(_draft.General.Language);

    private void ApplyDarkWindowChrome()
    {
        try
        {
            var hwnd = new WindowInteropHelper(this).Handle;
            var dark = 1;
            DwmSetWindowAttribute(hwnd, DWMWA_USE_IMMERSIVE_DARK_MODE, ref dark, sizeof(int));

            // Match #0C1018 caption (BGR COLORREF = 0x0018100C) and #222B3D subtle border.
            var captionColor = 0x0018100C;
            DwmSetWindowAttribute(hwnd, DWMWA_CAPTION_COLOR, ref captionColor, sizeof(int));
            var borderColor = 0x003D2B22;
            DwmSetWindowAttribute(hwnd, DWMWA_BORDER_COLOR, ref borderColor, sizeof(int));
        }
        catch { }
    }

    private void BindDraftToUi()
    {
        LangZhRadio.IsChecked = _draft.General.Language == AppLanguage.ZhCN;
        LangEnRadio.IsChecked = _draft.General.Language == AppLanguage.EnUS;

        BackdropModeCombo.SelectedIndex = _draft.General.BackdropMode switch
        {
            GlassBackdropMode.CrystalLiquid => 0,
            GlassBackdropMode.SoftBlur => 1,
            GlassBackdropMode.HeavyAcrylic => 2,
            _ => 0
        };
        ThemeCombo.SelectedIndex = _draft.General.Theme switch
        {
            WidgetTheme.LiquidGlass => 0,
            WidgetTheme.DarkFrost => 1,
            WidgetTheme.LightFrost => 2,
            _ => 0
        };
        AccentHexBox.Text = _draft.General.AccentHex;
        UpdateAccentPreviewDot(_draft.General.AccentHex);
        CardWidthSlider.Value = _draft.General.CardWidth;
        OpacitySlider.Value = _draft.General.Opacity;
        UpdateSliderLabels();

        SystemRefreshCombo.SelectedIndex = _draft.General.SystemRefreshSeconds switch
        {
            1 => 0,
            2 => 1,
            3 => 2,
            >= 5 => 3,
            _ => 0
        };
        PauseFullscreenCheck.IsChecked = _draft.General.PauseInFullscreen;
        LaunchAtStartupCheck.IsChecked = _draft.General.LaunchAtStartup;
        LayoutLockedCheck.IsChecked = _draft.General.LayoutLocked;

        AutoDetectLocationCheck.IsChecked = _draft.Weather.AutoDetectLocation;
        WeatherSiteCombo.SelectedIndex = _draft.Weather.ClickTargetSite switch
        {
            WeatherSiteProvider.MsnWeather => 0,
            WeatherSiteProvider.ChinaWeather => 1,
            WeatherSiteProvider.Windy => 2,
            _ => 0
        };
        CitySearchBox.Text = _draft.Weather.CityName;
        WeatherCityNameBox.Text = _draft.Weather.CityName;
        WeatherLatBox.Text = _draft.Weather.Latitude.ToString("0.####", CultureInfo.InvariantCulture);
        WeatherLonBox.Text = _draft.Weather.Longitude.ToString("0.####", CultureInfo.InvariantCulture);
        WeatherRefreshBox.Text = _draft.Weather.RefreshMinutes.ToString(CultureInfo.InvariantCulture);

        CustomApiListBox.ItemsSource = _apiItems;
        if (_apiItems.Count > 0)
        {
            CustomApiListBox.SelectedIndex = 0;
        }

        IcloudEnabledCheck.IsChecked = _draft.Calendar.Icloud.Enabled;
        IcloudAppleIdBox.Text = _draft.Calendar.Icloud.AppleId;
        IcloudPasswordSavedHintText.Visibility = !string.IsNullOrWhiteSpace(_draft.Calendar.Icloud.ProtectedAppPasswordBase64)
            ? Visibility.Visible
            : Visibility.Collapsed;
        RenderDiscoveredCalendars();

        IcsSubListBox.ItemsSource = _icsItems;
        if (_icsItems.Count > 0)
        {
            IcsSubListBox.SelectedIndex = 0;
        }

        CalendarDefaultViewCombo.SelectedIndex = _draft.Calendar.DefaultViewMode switch
        {
            CalendarViewMode.MinimalMonth => 0,
            CalendarViewMode.CompactAgenda => 1,
            CalendarViewMode.ExpandedMonthAgenda => 2,
            _ => 0
        };
        CalendarRefreshBox.Text = _draft.Calendar.RefreshMinutes.ToString(CultureInfo.InvariantCulture);
        CalendarUpcomingDaysBox.Text = _draft.Calendar.UpcomingDays.ToString(CultureInfo.InvariantCulture);
        CalendarWeekMonCheck.IsChecked = _draft.Calendar.WeekStartsOnMonday;
        CalendarLunarCheck.IsChecked = _draft.Calendar.ShowLunarDate;
        CalendarImminentGlowCheck.IsChecked = _draft.Calendar.EnableImminentGlow;

        BatteryRefreshBox.Text = _draft.Battery.RefreshSeconds.ToString(CultureInfo.InvariantCulture);
        LowBatteryBox.Text = _draft.Battery.LowBatteryThreshold.ToString(CultureInfo.InvariantCulture);
        BatteryHideEmptyCheck.IsChecked = _draft.Battery.HideWhenEmpty;

        SysEnabledCheck.IsChecked = _draft.SystemMonitor.Enabled;
        SysClickThroughCheck.IsChecked = _draft.SystemMonitor.ClickThroughWhenLocked;
        MediaEnabledCheck.IsChecked = _draft.MediaWidget.Enabled;
        MediaClickThroughCheck.IsChecked = _draft.MediaWidget.ClickThroughWhenLocked;
        AudioEnabledCheck.IsChecked = _draft.AudioWidget.Enabled;
        AudioClickThroughCheck.IsChecked = _draft.AudioWidget.ClickThroughWhenLocked;
        BatEnabledCheck.IsChecked = _draft.BatteryWidget.Enabled;
        BatClickThroughCheck.IsChecked = _draft.BatteryWidget.ClickThroughWhenLocked;
        WeatherEnabledCheck.IsChecked = _draft.WeatherWidget.Enabled;
        WeatherClickThroughCheck.IsChecked = _draft.WeatherWidget.ClickThroughWhenLocked;
        SunMoonEnabledCheck.IsChecked = _draft.SunMoonWidget.Enabled;
        SunMoonClickThroughCheck.IsChecked = _draft.SunMoonWidget.ClickThroughWhenLocked;
        CalendarEnabledCheck.IsChecked = _draft.CalendarWidget.Enabled;
        CalendarClickThroughCheck.IsChecked = _draft.CalendarWidget.ClickThroughWhenLocked;
        MediaHideIdleCheck.IsChecked = _draft.Media.HideWhenIdle;
    }

    private void ApplyLanguageToUi()
    {
        var s = L;

        Title = s.SettingsWindowTitle;
        SidebarSubtitleText.Text = s.SidebarSubtitle;
        NavAppearanceLabel.Text = s.NavAppearance;
        NavWeatherApiLabel.Text = s.NavWeatherApi;
        NavCalendarLabel.Text = s.NavCalendar;
        NavWirelessLabel.Text = s.NavWireless;
        NavLayoutLabel.Text = s.NavLayout;

        // Page titles
        Page1TitleText.Text = s.NavAppearance;
        Page2TitleText.Text = s.NavWeatherApi;
        PageCalendarTitleText.Text = s.PageCalendarTitle;
        Page4TitleText.Text = s.NavLayout;

        // Page 1: Appearance & General
        SecGlassLookText.Text = s.SecGlassLook;
        SecGlassLookDescText.Text = s.SecGlassLookDesc;
        LblBackdropModeText.Text = s.LblBackdropMode;
        UpdateComboLabels(BackdropModeCombo,
            (OptCrystalLiquidItem, s.OptCrystalLiquid),
            (OptSoftBlurItem, s.OptSoftBlur),
            (OptHeavyAcrylicItem, s.OptHeavyAcrylic));

        LblColorThemeText.Text = s.LblColorTheme;
        UpdateComboLabels(ThemeCombo,
            (OptThemeLiquidItem, s.OptThemeLiquid),
            (OptThemeDarkItem, s.OptThemeDark),
            (OptThemeLightItem, s.OptThemeLight));

        LblAccentColorText.Text = s.LblAccentColor;
        LblCardWidthText.Text = s.LblCardWidth;
        LblGlassTintOpacityText.Text = s.LblGlassTintOpacity;

        SecPerfSystemText.Text = s.SecPerfSystem;
        SecPerfSystemDescText.Text = s.SecPerfSystemDesc;
        LblSysRefreshRateText.Text = s.LblSysRefreshRate;
        UpdateComboLabels(SystemRefreshCombo,
            (OptRefresh1sItem, s.OptRefresh1s),
            (OptRefresh2sItem, s.OptRefresh2s),
            (OptRefresh3sItem, s.OptRefresh3s),
            (OptRefresh5sItem, s.OptRefresh5s));

        LblPauseFullscreenText.Text = s.LblPauseFullscreen;
        LblPauseFullscreenDescText.Text = s.LblPauseFullscreenDesc;
        LblLaunchAtStartupText.Text = s.LblLaunchAtStartup;
        LblLaunchAtStartupDescText.Text = s.LblLaunchAtStartupDesc;
        LblLockLayoutText.Text = s.LblLockLayout;
        LblLockLayoutDescText.Text = s.LblLockLayoutDesc;

        // Page 2: Weather & Custom API
        SecWeatherText.Text = s.SecWeather;
        SecWeatherDescText.Text = s.SecWeatherDesc;
        AutoDetectLocationCheck.Content = s.LblAutoIpLocation;
        DetectIpButton.Content = s.BtnDetectIpNow;
        LblManualSearchText.Text = s.LblManualSearch;
        SearchCityButton.Content = s.BtnSearchCity;
        LblCurrentCityText.Text = s.LblCurrentCity;
        LblLatitudeText.Text = s.LblLatitude;
        LblLongitudeText.Text = s.LblLongitude;
        LblWeatherSiteText.Text = s.LblWeatherSite;
        UpdateComboLabels(WeatherSiteCombo,
            (OptSiteMsnItem, s.OptSiteMsn),
            (OptSiteChinaWeatherItem, s.OptSiteChinaWeather),
            (OptSiteWindyItem, s.OptSiteWindy));
        LblRefreshMinutesText.Text = s.LblRefreshMinutes;

        SecCustomApiText.Text = s.SecCustomApi;
        SecCustomApiDescText.Text = s.SecCustomApiDesc;
        AddApiCardButton.Content = s.BtnAddApiCard;
        DeleteApiCardButton.Content = s.Delete;
        LblApiTitleText.Text = s.LblApiTitle;
        LblApiIntervalSecText.Text = s.LblApiIntervalSec;
        LblApiFieldsHintText.Text = s.LblApiFieldsHint;
        LblApiHeadersHintText.Text = s.LblApiHeadersHint;
        ApiEnabledCheck.Content = s.Enable;
        ApplyApiDraftButton.Content = s.BtnApplyApiDraft;
        TestApiButton.Content = s.BtnTestApiParse;

        // Page 2B: Calendar Sync
        SecIcloudCalDavText.Text = s.SecIcloudCalDav;
        SecIcloudCalDavDescText.Text = s.SecIcloudCalDavDesc;
        IcloudEnabledCheck.Content = s.LblIcloudEnable;
        LblAppleIdText.Text = s.LblAppleId;
        LblAppPasswordText.Text = s.LblAppPassword;
        IcloudPasswordSavedHintText.Text = s.LblAppPasswordSavedHint;
        LblAppPasswordGuideText.Text = s.LblAppPasswordGuide;
        OpenAppleIdButton.Content = s.BtnOpenAppleId;
        TestIcloudButton.Content = s.BtnTestIcloud;
        LblDiscoveredCalendarsText.Text = s.LblDiscoveredCalendars;
        NoCalendarsHintText.Text = s.LblNoCalendarsHint;
        UpdateIcloudTestStatusText();

        SecIcsSubscriptionsText.Text = s.SecIcsSubscriptions;
        SecIcsSubscriptionsDescText.Text = s.SecIcsSubscriptionsDesc;
        AddIcsButton.Content = s.BtnAddIcs;
        RemoveIcsButton.Content = s.BtnRemoveIcs;
        LblIcsNameText.Text = s.LblIcsName;
        LblIcsUrlText.Text = s.LblIcsUrl;
        LblIcsColorText.Text = s.LblIcsColor;
        IcsEnabledCheck.Content = s.Enable;

        SecCalendarDisplayText.Text = s.SecCalendarDisplay;
        SecCalendarDisplayDescText.Text = s.SecCalendarDisplayDesc;
        LblCalendarDefaultViewText.Text = s.LblCalendarDefaultView;
        UpdateComboLabels(CalendarDefaultViewCombo,
            (OptViewMinimalMonthItem, s.OptViewMinimalMonth),
            (OptViewCompactAgendaItem, s.OptViewCompactAgenda),
            (OptViewExpandedItem, s.OptViewExpanded));
        LblCalendarRefreshMinText.Text = s.LblCalendarRefreshMin;
        LblCalendarUpcomingDaysText.Text = s.LblCalendarUpcomingDays;
        LblWeekStartsMondayText.Text = s.LblWeekStartsMonday;
        LblShowLunarText.Text = s.LblShowLunar;
        LblEnableImminentGlowText.Text = s.LblEnableImminentGlow;

        // Page 3: Wireless Diagnostics
        SecWirelessDiagText.Text = s.SecWirelessDiag;
        SecWirelessDiagDescText.Text = s.SecWirelessDiagDesc;
        ScanWirelessButton.Content = s.BtnScanWireless;
        LblRefreshSecText.Text = s.LblRefreshSec;
        LblLowBatteryPctText.Text = s.LblLowBatteryPct;
        BatteryHideEmptyCheck.Content = s.LblHideWhenEmpty;
        ColProvider.Header = s.ColProvider;
        ColDeviceName.Header = s.ColDeviceName;
        ColBattery.Header = s.ColBattery;
        ColVidPidAddr.Header = s.ColVidPidAddr;
        ColStatus.Header = s.ColStatus;
        SecDeviceCustomizeText.Text = s.SecDeviceCustomize;
        LblShortAliasText.Text = s.LblShortAlias;
        DeviceHiddenCheck.Content = s.LblHideInCard;
        UpdateDeviceButton.Content = s.BtnUpdateDevice;

        // Re-localize live status cells in diagnostics table if already populated
        if (WirelessDiagGrid.ItemsSource is IEnumerable<DiagnosticRow> existingRows)
        {
            var refreshed = existingRows.Select(r => r.IsLiveBattery
                ? new DiagnosticRow
                {
                    DeviceId = r.DeviceId,
                    SourceProvider = r.SourceProvider,
                    Name = r.Name,
                    VidPid = r.VidPid,
                    PercentDisplay = r.PercentDisplay,
                    IsLiveBattery = true,
                    IsCharging = r.IsCharging,
                    StatusSummary = r.IsCharging ? s.StatusLiveBatteryCharging : s.StatusLiveBattery
                }
                : r).ToList();
            WirelessDiagGrid.ItemsSource = refreshed;
        }

        // Page 4: Cards & Layout
        SecCardsVisibilityText.Text = s.SecCardsVisibility;
        SecCardsVisibilityDescText.Text = s.SecCardsVisibilityDesc;
        RowSysNameText.Text = s.TraySysMonitor;
        RowMediaNameText.Text = s.TrayMedia;
        RowAudioNameText.Text = s.TrayAudio;
        RowBatteryNameText.Text = s.TrayBattery;
        RowWeatherNameText.Text = s.TrayWeather;
        RowSunMoonNameText.Text = s.TraySunMoon;
        RowCalendarNameText.Text = s.RowCalendarName;
        SysEnabledCheck.Content = s.Enable;
        MediaEnabledCheck.Content = s.Enable;
        AudioEnabledCheck.Content = s.Enable;
        BatEnabledCheck.Content = s.Enable;
        WeatherEnabledCheck.Content = s.Enable;
        SunMoonEnabledCheck.Content = s.Enable;
        CalendarEnabledCheck.Content = s.Enable;
        SysClickThroughCheck.Content = s.LblClickThroughShort;
        MediaClickThroughCheck.Content = s.LblClickThroughShort;
        AudioClickThroughCheck.Content = s.LblClickThroughShort;
        BatClickThroughCheck.Content = s.LblClickThroughShort;
        WeatherClickThroughCheck.Content = s.LblClickThroughShort;
        SunMoonClickThroughCheck.Content = s.LblClickThroughShort;
        CalendarClickThroughCheck.Content = s.LblClickThroughShort;
        LblMediaHideIdleText.Text = s.LblMediaHideIdle;
        LblMediaHideIdleDescText.Text = s.LblMediaHideIdleDesc;
        SecQuickToolsText.Text = s.SecQuickTools;
        ResetLayoutButton.Content = s.BtnResetRightStack;
        OpenDataFolderButton.Content = s.BtnOpenDataFolder;

        // Footer
        StatusFooterText.Text = s.FooterHint;
        CancelButton.Content = s.Cancel;
        SaveButton.Content = s.SaveAndApply;
    }

    private static void UpdateComboLabels(
        System.Windows.Controls.ComboBox combo,
        params (ComboBoxItem Item, string Text)[] updates)
    {
        var savedIdx = combo.SelectedIndex;
        combo.SelectedIndex = -1;
        foreach (var (item, text) in updates)
        {
            item.Content = text;
        }
        combo.SelectedIndex = savedIdx;
    }

    private void OnNavChecked(object sender, RoutedEventArgs e)
    {
        if (AppearancePage is null || WeatherApiPage is null || CalendarPage is null || WirelessPage is null || LayoutPage is null)
        {
            return;
        }

        AppearancePage.Visibility = NavAppearanceRadio.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
        WeatherApiPage.Visibility = NavWeatherApiRadio.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
        CalendarPage.Visibility = NavCalendarRadio.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
        WirelessPage.Visibility = NavWirelessRadio.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
        LayoutPage.Visibility = NavLayoutRadio.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
    }

    private void OnLanguageRadioChecked(object sender, RoutedEventArgs e)
    {
        if (_isInitializing) return;

        var chosen = LangEnRadio.IsChecked == true ? AppLanguage.EnUS : AppLanguage.ZhCN;
        if (_draft.General.Language == chosen) return;

        _draft.General.Language = chosen;
        ApplyLanguageToUi();
        _manager.ApplyLanguageLive(chosen);
    }

    private void UpdateSliderLabels()
    {
        if (CardWidthLabel is not null)
        {
            CardWidthLabel.Text = $"{Math.Round(CardWidthSlider.Value):0} px";
        }
        if (OpacityLabel is not null)
        {
            OpacityLabel.Text = $"{Math.Round(OpacitySlider.Value * 100):0}%";
        }
    }

    private void UpdateAccentPreviewDot(string? hex)
    {
        if (AccentPreviewDot is null || string.IsNullOrWhiteSpace(hex)) return;
        try
        {
            var color = (MediaColor)MediaColorConverter.ConvertFromString(hex.Trim());
            AccentPreviewDot.Fill = new SolidColorBrush(color);
        }
        catch { }
    }

    private void OnSlidersChanged(object sender, RoutedPropertyChangedEventArgs<double> e) => UpdateSliderLabels();

    private void OnAccentHexChanged(object sender, TextChangedEventArgs e) => UpdateAccentPreviewDot(AccentHexBox.Text);

    private void OnAccentPresetClick(object sender, RoutedEventArgs e)
    {
        if (sender is System.Windows.Controls.Button btn && btn.Tag is string hex)
        {
            AccentHexBox.Text = hex;
            UpdateAccentPreviewDot(hex);
        }
    }

    private async void OnDetectIpLocationClick(object sender, RoutedEventArgs e)
    {
        DetectIpButton.IsEnabled = false;
        StatusFooterText.Text = L.MsgDetectingIp;
        try
        {
            var loc = await _manager.DetectCurrentIpLocationAsync(_draft.General.Language);
            if (loc is null)
            {
                StatusFooterText.Text = L.MsgDetectIpFailed;
                return;
            }

            WeatherCityNameBox.Text = loc.Name;
            WeatherLatBox.Text = loc.Latitude.ToString("0.####", CultureInfo.InvariantCulture);
            WeatherLonBox.Text = loc.Longitude.ToString("0.####", CultureInfo.InvariantCulture);
            CitySearchBox.Text = loc.Name;
            StatusFooterText.Text = string.Format(
                CultureInfo.CurrentCulture,
                L.MsgDetectIpSuccessFormat,
                loc.DisplayName,
                loc.Latitude,
                loc.Longitude);
        }
        finally
        {
            DetectIpButton.IsEnabled = true;
        }
    }

    private async void OnSearchCityClick(object sender, RoutedEventArgs e)
    {
        var query = CitySearchBox.Text.Trim();
        if (string.IsNullOrWhiteSpace(query)) return;

        SearchCityButton.IsEnabled = false;
        StatusFooterText.Text = string.Format(CultureInfo.CurrentCulture, L.MsgSearchingCityFormat, query);
        try
        {
            _cityMatches = await _manager.SearchWeatherCityAsync(query, _draft.General.Language);
            if (_cityMatches.Count == 0)
            {
                CitySearchResultsCombo.Visibility = Visibility.Collapsed;
                StatusFooterText.Text = L.MsgNoCityMatch;
                return;
            }

            CitySearchResultsCombo.ItemsSource = _cityMatches.Select(c => c.DisplayName).ToList();
            CitySearchResultsCombo.Visibility = Visibility.Visible;
            CitySearchResultsCombo.SelectedIndex = 0;
            StatusFooterText.Text = string.Format(CultureInfo.CurrentCulture, L.MsgCityMatchesFormat, _cityMatches.Count);
        }
        finally
        {
            SearchCityButton.IsEnabled = true;
        }
    }

    private void OnCityResultSelected(object sender, SelectionChangedEventArgs e)
    {
        var idx = CitySearchResultsCombo.SelectedIndex;
        if (idx < 0 || idx >= _cityMatches.Count) return;

        var chosen = _cityMatches[idx];
        WeatherCityNameBox.Text = chosen.Name;
        WeatherLatBox.Text = chosen.Latitude.ToString("0.####", CultureInfo.InvariantCulture);
        WeatherLonBox.Text = chosen.Longitude.ToString("0.####", CultureInfo.InvariantCulture);
    }

    private void OnAddCustomApiClick(object sender, RoutedEventArgs e)
    {
        var isEn = _draft.General.Language == AppLanguage.EnUS;
        var item = new CustomApiWidgetConfig
        {
            Id = Guid.NewGuid().ToString("N")[..8],
            Title = isEn ? $"Custom API #{_apiItems.Count + 1}" : $"自定义 API #{_apiItems.Count + 1}",
            Url = "https://api.github.com/zen",
            RefreshSeconds = 120,
            Fields = [new CustomApiFieldMapping { Label = isEn ? "Value" : "内容", JsonPath = "", Prefix = "", Suffix = "" }]
        };
        _apiItems.Add(item);
        CustomApiListBox.SelectedItem = item;
    }

    private void OnDeleteCustomApiClick(object sender, RoutedEventArgs e)
    {
        if (_selectedApi is null) return;
        _apiItems.Remove(_selectedApi);
        _selectedApi = null;
        CustomApiEditorPanel.IsEnabled = false;
    }

    private void OnCustomApiSelected(object sender, SelectionChangedEventArgs e)
    {
        _selectedApi = CustomApiListBox.SelectedItem as CustomApiWidgetConfig;
        CustomApiEditorPanel.IsEnabled = _selectedApi is not null;
        ApiTestOutputText.Text = string.Empty;

        if (_selectedApi is null) return;

        ApiTitleBox.Text = _selectedApi.Title;
        ApiUrlBox.Text = _selectedApi.Url;
        ApiRefreshBox.Text = _selectedApi.RefreshSeconds.ToString(CultureInfo.InvariantCulture);
        ApiEnabledCheck.IsChecked = _selectedApi.Placement.Enabled;

        ApiFieldsBox.Text = string.Join(Environment.NewLine, _selectedApi.Fields.Select(f =>
            $"{f.Label} | {f.JsonPath} | {f.Prefix} | {f.Suffix}"));

        ApiHeadersBox.Text = string.Join(Environment.NewLine, _selectedApi.Headers.Select(kv =>
            $"{kv.Key}: {kv.Value}"));
    }

    private void ApplyCurrentApiEditorToSelected()
    {
        if (_selectedApi is null) return;

        _selectedApi.Title = string.IsNullOrWhiteSpace(ApiTitleBox.Text) ? "Custom API" : ApiTitleBox.Text.Trim();
        _selectedApi.Url = ApiUrlBox.Text.Trim();
        if (int.TryParse(ApiRefreshBox.Text.Trim(), out var sec))
        {
            _selectedApi.RefreshSeconds = Math.Clamp(sec, 10, 86400);
        }
        _selectedApi.Placement.Enabled = ApiEnabledCheck.IsChecked == true;

        var fields = new List<CustomApiFieldMapping>();
        foreach (var rawLine in ApiFieldsBox.Text.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries))
        {
            var parts = rawLine.Split('|');
            if (parts.Length == 0) continue;
            fields.Add(new CustomApiFieldMapping
            {
                Label = parts[0].Trim(),
                JsonPath = parts.Length > 1 ? parts[1].Trim() : string.Empty,
                Prefix = parts.Length > 2 ? parts[2].Trim() : string.Empty,
                Suffix = parts.Length > 3 ? parts[3].Trim() : string.Empty
            });
        }
        _selectedApi.Fields = fields;

        var headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var rawLine in ApiHeadersBox.Text.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries))
        {
            var colon = rawLine.IndexOf(':');
            if (colon <= 0) continue;
            var k = rawLine[..colon].Trim();
            var v = rawLine[(colon + 1)..].Trim();
            if (!string.IsNullOrWhiteSpace(k)) headers[k] = v;
        }
        _selectedApi.Headers = headers;

        CustomApiListBox.Items.Refresh();
    }

    private void OnApplyApiDraftClick(object sender, RoutedEventArgs e)
    {
        ApplyCurrentApiEditorToSelected();
        StatusFooterText.Text = L.MsgApiDraftSaved;
    }

    private async void OnTestCustomApiClick(object sender, RoutedEventArgs e)
    {
        if (_selectedApi is null) return;
        ApplyCurrentApiEditorToSelected();

        TestApiButton.IsEnabled = false;
        ApiTestOutputText.Text = L.MsgApiTesting;
        try
        {
            var res = await _manager.TestCustomApiAsync(_selectedApi);
            if (!string.IsNullOrWhiteSpace(res.LastError))
            {
                ApiTestOutputText.Text = string.Format(CultureInfo.CurrentCulture, L.MsgApiTestFailFormat, res.LastError);
            }
            else
            {
                var summary = string.Join("  |  ", res.Values.Select(v => $"{v.Label}: {v.FormattedValue}"));
                ApiTestOutputText.Text = string.IsNullOrWhiteSpace(summary)
                    ? L.MsgApiTestOkNoFields
                    : string.Format(CultureInfo.CurrentCulture, L.MsgApiTestOkFormat, summary);
            }
        }
        finally
        {
            TestApiButton.IsEnabled = true;
        }
    }

    private void OnOpenAppleIdClick(object sender, RoutedEventArgs e)
    {
        try
        {
            Process.Start(new ProcessStartInfo("https://account.apple.com") { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            AppLogger.Warn($"Open Apple ID portal failed: {ex.Message}");
        }
    }

    private void UpdateIcloudTestStatusText()
    {
        if (IcloudTestStatusText is null) return;
        var s = L;
        switch (_icloudTestState)
        {
            case IcloudTestState.None:
                IcloudTestStatusText.Text = string.Empty;
                break;
            case IcloudTestState.Testing:
                IcloudTestStatusText.Text = s.CalendarTestTesting;
                IcloudTestStatusText.Foreground = new SolidColorBrush(MediaColor.FromRgb(0x7D, 0xD3, 0xFC));
                break;
            case IcloudTestState.Success:
                IcloudTestStatusText.Text = string.Format(CultureInfo.CurrentCulture, s.CalendarTestSuccessFormat, _icloudTestCount);
                IcloudTestStatusText.Foreground = new SolidColorBrush(MediaColor.FromRgb(0x4A, 0xDE, 0x80));
                break;
            case IcloudTestState.AuthFailed:
                IcloudTestStatusText.Text = s.CalendarTestAuthFailed;
                IcloudTestStatusText.Foreground = new SolidColorBrush(MediaColor.FromRgb(0xFB, 0x71, 0x85));
                break;
            case IcloudTestState.Error:
                IcloudTestStatusText.Text = string.Format(CultureInfo.CurrentCulture, s.CalendarTestErrorFormat, _icloudTestError ?? "Unknown error");
                IcloudTestStatusText.Foreground = new SolidColorBrush(MediaColor.FromRgb(0xFB, 0x71, 0x85));
                break;
        }
    }

    private async void OnTestIcloudClick(object sender, RoutedEventArgs e)
    {
        var appleId = IcloudAppleIdBox.Text.Trim();
        var plainOverride = string.IsNullOrWhiteSpace(IcloudPasswordBox.Password)
            ? null
            : IcloudPasswordBox.Password.Trim();
        var originalAppleId = _manager.CurrentConfig.Calendar.Icloud.AppleId?.Trim() ?? string.Empty;
        var protectedFallback = string.Equals(appleId, originalAppleId, StringComparison.OrdinalIgnoreCase)
            ? _draft.Calendar.Icloud.ProtectedAppPasswordBase64
            : null;

        if (string.IsNullOrWhiteSpace(appleId) ||
            (plainOverride is null && string.IsNullOrWhiteSpace(protectedFallback)))
        {
            _icloudTestState = IcloudTestState.AuthFailed;
            _icloudTestError = null;
            UpdateIcloudTestStatusText();
            return;
        }

        var ct = _testCts.Token;
        TestIcloudButton.IsEnabled = false;
        _icloudTestState = IcloudTestState.Testing;
        _icloudTestError = null;
        UpdateIcloudTestStatusText();

        try
        {
            var result = await _manager.TestIcloudCalendarAsync(appleId, plainOverride, protectedFallback, ct);
            if (ct.IsCancellationRequested) return;

            if (result.Success)
            {
                _testedAppleId = appleId;
                _testedPrincipalUrl = result.PrincipalUrl ?? string.Empty;
                _testedCalendarHomeUrl = result.CalendarHomeUrl ?? string.Empty;

                _discoveredCalendars = result.Calendars.ToList();
                RenderDiscoveredCalendars();

                _icloudTestState = IcloudTestState.Success;
                _icloudTestCount = result.Calendars.Count;
            }
            else if (result.IsAuthError)
            {
                _icloudTestState = IcloudTestState.AuthFailed;
            }
            else
            {
                _icloudTestState = IcloudTestState.Error;
                _icloudTestError = result.ErrorMessage;
            }
            UpdateIcloudTestStatusText();
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            if (!ct.IsCancellationRequested)
            {
                _icloudTestState = IcloudTestState.Error;
                _icloudTestError = ex.Message;
                UpdateIcloudTestStatusText();
            }
        }
        finally
        {
            if (!ct.IsCancellationRequested)
            {
                TestIcloudButton.IsEnabled = true;
            }
        }
    }

    private void RenderDiscoveredCalendars()
    {
        if (DiscoveredCalendarsPanel is null || NoCalendarsHintText is null) return;
        DiscoveredCalendarsPanel.Children.Clear();

        if (_discoveredCalendars.Count == 0)
        {
            NoCalendarsHintText.Visibility = Visibility.Visible;
            return;
        }

        NoCalendarsHintText.Visibility = Visibility.Collapsed;
        var toggleStyle = TryFindResource("ToggleSwitchStyle") as Style;
        var disabledSet = new HashSet<string>(_draft.Calendar.Icloud.DisabledCalendarIds, StringComparer.OrdinalIgnoreCase);

        for (var i = 0; i < _discoveredCalendars.Count; i++)
        {
            var cal = _discoveredCalendars[i];
            if (i > 0)
            {
                DiscoveredCalendarsPanel.Children.Add(new Border
                {
                    Height = 1,
                    Background = new SolidColorBrush(MediaColor.FromRgb(0x1D, 0x26, 0x38)),
                    Margin = new Thickness(0, 7, 0, 7)
                });
            }

            var row = new Grid();
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var dotColor = TryParseColor(cal.ColorHex, MediaColor.FromRgb(0x38, 0xBD, 0xF8));
            var dot = new Ellipse
            {
                Width = 10,
                Height = 10,
                Fill = new SolidColorBrush(dotColor),
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(0, 0, 10, 0)
            };
            Grid.SetColumn(dot, 0);

            var nameText = new TextBlock
            {
                Text = cal.Name,
                Foreground = new SolidColorBrush(MediaColor.FromRgb(0xEE, 0xF3, 0xFA)),
                VerticalAlignment = VerticalAlignment.Center,
                TextTrimming = TextTrimming.CharacterEllipsis,
                Margin = new Thickness(0, 0, 12, 0)
            };
            Grid.SetColumn(nameText, 1);

            var toggle = new System.Windows.Controls.CheckBox
            {
                Style = toggleStyle,
                IsChecked = !disabledSet.Contains(cal.Id),
                VerticalAlignment = VerticalAlignment.Center
            };
            var calId = cal.Id;
            toggle.Checked += (_, _) =>
                _draft.Calendar.Icloud.DisabledCalendarIds.RemoveAll(id => string.Equals(id, calId, StringComparison.OrdinalIgnoreCase));
            toggle.Unchecked += (_, _) =>
            {
                if (!_draft.Calendar.Icloud.DisabledCalendarIds.Any(id => string.Equals(id, calId, StringComparison.OrdinalIgnoreCase)))
                {
                    _draft.Calendar.Icloud.DisabledCalendarIds.Add(calId);
                }
            };
            Grid.SetColumn(toggle, 2);

            row.Children.Add(dot);
            row.Children.Add(nameText);
            row.Children.Add(toggle);
            DiscoveredCalendarsPanel.Children.Add(row);
        }
    }

    private void OnAddIcsClick(object sender, RoutedEventArgs e)
    {
        var isEn = _draft.General.Language == AppLanguage.EnUS;
        var item = new IcsSubscriptionConfig
        {
            Id = Guid.NewGuid().ToString("N")[..8],
            Name = isEn ? $"Calendar #{_icsItems.Count + 1}" : $"订阅日历 #{_icsItems.Count + 1}",
            Url = string.Empty,
            ColorHex = "#38BDF8",
            Enabled = true
        };
        _icsItems.Add(item);
        IcsSubListBox.SelectedItem = item;
        IcsNameBox.Focus();
    }

    private void OnRemoveIcsClick(object sender, RoutedEventArgs e)
    {
        if (_selectedIcs is null) return;
        _icsItems.Remove(_selectedIcs);
        _selectedIcs = null;
        IcsEditorPanel.IsEnabled = false;
        _isUpdatingIcsEditor = true;
        try
        {
            IcsNameBox.Text = string.Empty;
            IcsUrlBox.Text = string.Empty;
            IcsColorBox.Text = "#38BDF8";
            UpdateIcsColorPreviewDot("#38BDF8");
            IcsEnabledCheck.IsChecked = false;
        }
        finally
        {
            _isUpdatingIcsEditor = false;
        }
    }

    private void OnIcsSubSelected(object sender, SelectionChangedEventArgs e)
    {
        _selectedIcs = IcsSubListBox.SelectedItem as IcsSubscriptionConfig;
        IcsEditorPanel.IsEnabled = _selectedIcs is not null;

        _isUpdatingIcsEditor = true;
        try
        {
            if (_selectedIcs is null)
            {
                IcsNameBox.Text = string.Empty;
                IcsUrlBox.Text = string.Empty;
                IcsColorBox.Text = "#38BDF8";
                UpdateIcsColorPreviewDot("#38BDF8");
                IcsEnabledCheck.IsChecked = false;
                return;
            }

            IcsNameBox.Text = _selectedIcs.Name;
            IcsUrlBox.Text = _selectedIcs.Url;
            IcsColorBox.Text = _selectedIcs.ColorHex;
            UpdateIcsColorPreviewDot(_selectedIcs.ColorHex);
            IcsEnabledCheck.IsChecked = _selectedIcs.Enabled;
        }
        finally
        {
            _isUpdatingIcsEditor = false;
        }
    }

    private void OnIcsFieldChanged(object sender, TextChangedEventArgs e)
    {
        if (_isUpdatingIcsEditor || _selectedIcs is null) return;
        _selectedIcs.Name = string.IsNullOrWhiteSpace(IcsNameBox.Text) ? "ICS Calendar" : IcsNameBox.Text.Trim();
        _selectedIcs.Url = IcsUrlBox.Text.Trim();
        if (ReferenceEquals(sender, IcsNameBox))
        {
            IcsSubListBox.Items.Refresh();
        }
    }

    private void OnIcsColorTextChanged(object sender, TextChangedEventArgs e)
    {
        UpdateIcsColorPreviewDot(IcsColorBox.Text);
        if (_isUpdatingIcsEditor || _selectedIcs is null) return;
        _selectedIcs.ColorHex = IcsColorBox.Text.Trim();
    }

    private void OnIcsColorPresetClick(object sender, RoutedEventArgs e)
    {
        if (sender is System.Windows.Controls.Button btn && btn.Tag is string hex)
        {
            IcsColorBox.Text = hex;
            UpdateIcsColorPreviewDot(hex);
            if (_selectedIcs is not null)
            {
                _selectedIcs.ColorHex = hex;
            }
        }
    }

    private void OnIcsEnabledChanged(object sender, RoutedEventArgs e)
    {
        if (_isUpdatingIcsEditor || _selectedIcs is null) return;
        _selectedIcs.Enabled = IcsEnabledCheck.IsChecked == true;
    }

    private void UpdateIcsColorPreviewDot(string? hex)
    {
        if (IcsColorPreviewDot is null || string.IsNullOrWhiteSpace(hex)) return;
        IcsColorPreviewDot.Fill = new SolidColorBrush(TryParseColor(hex, MediaColor.FromRgb(0x38, 0xBD, 0xF8)));
    }

    private static MediaColor TryParseColor(string? hex, MediaColor fallback)
    {
        if (string.IsNullOrWhiteSpace(hex)) return fallback;
        try
        {
            return (MediaColor)MediaColorConverter.ConvertFromString(hex.Trim());
        }
        catch
        {
            return fallback;
        }
    }

    private async void OnScanWirelessClick(object sender, RoutedEventArgs e) => await ScanWirelessAsync();

    private async Task ScanWirelessAsync()
    {
        ScanWirelessButton.IsEnabled = false;
        try
        {
            var diag = await _manager.DiagnoseWirelessAsync();
            var liveDevices = _manager.LastBatteryDevices;
            var s = L;

            var rows = new List<DiagnosticRow>();
            var seenIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            foreach (var d in liveDevices)
            {
                seenIds.Add(d.DeviceId);
                rows.Add(new DiagnosticRow
                {
                    DeviceId = d.DeviceId,
                    SourceProvider = d.SourceProvider,
                    Name = d.Name,
                    VidPid = d.HardwareKey ?? "-",
                    StatusSummary = d.IsCharging == true ? s.StatusLiveBatteryCharging : s.StatusLiveBattery,
                    PercentDisplay = $"{d.Percentage}%",
                    IsLiveBattery = true,
                    IsCharging = d.IsCharging == true
                });
            }

            foreach (var item in diag)
            {
                if (!seenIds.Add(item.DeviceId)) continue;
                rows.Add(new DiagnosticRow
                {
                    DeviceId = item.DeviceId,
                    SourceProvider = item.SourceProvider,
                    Name = item.Name,
                    VidPid = item.VidPid ?? "-",
                    StatusSummary = item.StatusSummary,
                    PercentDisplay = item.Percentage.HasValue ? $"{item.Percentage}%" : "--",
                    IsLiveBattery = false,
                    IsCharging = false
                });
            }

            WirelessDiagGrid.ItemsSource = rows;
        }
        finally
        {
            ScanWirelessButton.IsEnabled = true;
        }
    }

    private void OnWirelessRowSelected(object sender, SelectionChangedEventArgs e)
    {
        _selectedDiag = WirelessDiagGrid.SelectedItem as DiagnosticRow;
        if (_selectedDiag is null)
        {
            DeviceAliasBox.Text = string.Empty;
            DeviceHiddenCheck.IsChecked = false;
            return;
        }

        DeviceAliasBox.Text = _draft.Battery.DeviceAliases.TryGetValue(_selectedDiag.DeviceId, out var alias)
            ? alias
            : _selectedDiag.Name;
        DeviceHiddenCheck.IsChecked = _draft.Battery.HiddenDeviceIds.Contains(_selectedDiag.DeviceId, StringComparer.OrdinalIgnoreCase);
    }

    private void OnUpdateDeviceOverrideClick(object sender, RoutedEventArgs e)
    {
        if (_selectedDiag is null) return;

        var alias = DeviceAliasBox.Text.Trim();
        if (string.IsNullOrWhiteSpace(alias) || string.Equals(alias, _selectedDiag.Name, StringComparison.Ordinal))
        {
            _draft.Battery.DeviceAliases.Remove(_selectedDiag.DeviceId);
        }
        else
        {
            _draft.Battery.DeviceAliases[_selectedDiag.DeviceId] = alias;
        }

        var hide = DeviceHiddenCheck.IsChecked == true;
        _draft.Battery.HiddenDeviceIds.RemoveAll(id => string.Equals(id, _selectedDiag.DeviceId, StringComparison.OrdinalIgnoreCase));
        if (hide)
        {
            _draft.Battery.HiddenDeviceIds.Add(_selectedDiag.DeviceId);
        }

        StatusFooterText.Text = string.Format(CultureInfo.CurrentCulture, L.MsgDeviceUpdatedFormat, _selectedDiag.Name);
    }

    private void OnResetLayoutClick(object sender, RoutedEventArgs e)
    {
        _manager.ResetRightStackLayout();
        StatusFooterText.Text = L.MsgLayoutResetDone;
    }

    private void OnOpenDataFolderClick(object sender, RoutedEventArgs e)
    {
        try
        {
            var dir = Path.GetDirectoryName(ConfigStore.ResolveDefaultPath()) ?? AppContext.BaseDirectory;
            Directory.CreateDirectory(dir);
            Process.Start(new ProcessStartInfo("explorer.exe", dir) { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            AppLogger.Warn($"Open data folder failed: {ex.Message}");
        }
    }

    private void OnCancelClick(object sender, RoutedEventArgs e) => Close();

    private void OnSaveClick(object sender, RoutedEventArgs e)
    {
        ApplyCurrentApiEditorToSelected();

        _draft.General.Language = LangEnRadio.IsChecked == true ? AppLanguage.EnUS : AppLanguage.ZhCN;
        _draft.General.BackdropMode = BackdropModeCombo.SelectedIndex switch
        {
            0 => GlassBackdropMode.CrystalLiquid,
            1 => GlassBackdropMode.SoftBlur,
            2 => GlassBackdropMode.HeavyAcrylic,
            _ => GlassBackdropMode.CrystalLiquid
        };
        _draft.General.EnableBackdropBlur = _draft.General.BackdropMode != GlassBackdropMode.CrystalLiquid;
        _draft.General.Theme = ThemeCombo.SelectedIndex switch
        {
            0 => WidgetTheme.LiquidGlass,
            1 => WidgetTheme.DarkFrost,
            2 => WidgetTheme.LightFrost,
            _ => WidgetTheme.LiquidGlass
        };
        _draft.General.AccentHex = AccentHexBox.Text.Trim();
        _draft.General.CardWidth = Math.Round(CardWidthSlider.Value);
        _draft.General.Opacity = Math.Round(OpacitySlider.Value, 2);
        _draft.General.SystemRefreshSeconds = SystemRefreshCombo.SelectedIndex switch
        {
            0 => 1,
            1 => 2,
            2 => 3,
            3 => 5,
            _ => 1
        };
        _draft.General.PauseInFullscreen = PauseFullscreenCheck.IsChecked == true;
        _draft.General.LaunchAtStartup = LaunchAtStartupCheck.IsChecked == true;
        _draft.General.LayoutLocked = LayoutLockedCheck.IsChecked == true;

        _draft.Weather.AutoDetectLocation = AutoDetectLocationCheck.IsChecked == true;
        _draft.Weather.ClickTargetSite = WeatherSiteCombo.SelectedIndex switch
        {
            0 => WeatherSiteProvider.MsnWeather,
            1 => WeatherSiteProvider.ChinaWeather,
            2 => WeatherSiteProvider.Windy,
            _ => WeatherSiteProvider.MsnWeather
        };
        _draft.Weather.CityName = WeatherCityNameBox.Text.Trim();
        if (double.TryParse(WeatherLatBox.Text.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out var lat))
            _draft.Weather.Latitude = lat;
        if (double.TryParse(WeatherLonBox.Text.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out var lon))
            _draft.Weather.Longitude = lon;
        if (int.TryParse(WeatherRefreshBox.Text.Trim(), out var wMin))
            _draft.Weather.RefreshMinutes = wMin;

        _draft.Calendar.Icloud.Enabled = IcloudEnabledCheck.IsChecked == true;
        var originalAppleId = _manager.CurrentConfig.Calendar.Icloud.AppleId?.Trim() ?? string.Empty;
        var newAppleId = IcloudAppleIdBox.Text.Trim();
        var appleIdChanged = !string.Equals(newAppleId, originalAppleId, StringComparison.OrdinalIgnoreCase);
        var matchesTestedAccount =
            !string.IsNullOrEmpty(_testedAppleId) &&
            string.Equals(newAppleId, _testedAppleId, StringComparison.OrdinalIgnoreCase);
        _draft.Calendar.Icloud.AppleId = newAppleId;
        if (appleIdChanged)
        {
            if (matchesTestedAccount)
            {
                var discoveredIds = new HashSet<string>(
                    _discoveredCalendars.Select(c => c.Id),
                    StringComparer.OrdinalIgnoreCase);
                _draft.Calendar.Icloud.DisabledCalendarIds.RemoveAll(id => !discoveredIds.Contains(id));
                _draft.Calendar.Icloud.CachedPrincipalUrl = _testedPrincipalUrl ?? string.Empty;
                _draft.Calendar.Icloud.CachedCalendarHomeUrl = _testedCalendarHomeUrl ?? string.Empty;
            }
            else
            {
                _draft.Calendar.Icloud.CachedPrincipalUrl = string.Empty;
                _draft.Calendar.Icloud.CachedCalendarHomeUrl = string.Empty;
                _draft.Calendar.Icloud.DisabledCalendarIds.Clear();
            }
        }
        else if (matchesTestedAccount)
        {
            _draft.Calendar.Icloud.CachedPrincipalUrl = _testedPrincipalUrl ?? string.Empty;
            _draft.Calendar.Icloud.CachedCalendarHomeUrl = _testedCalendarHomeUrl ?? string.Empty;
        }
        if (!string.IsNullOrWhiteSpace(IcloudPasswordBox.Password))
        {
            try
            {
                _draft.Calendar.Icloud.ProtectedAppPasswordBase64 =
                    _manager.ProtectCalendarPassword(IcloudPasswordBox.Password.Trim());
            }
            catch (Exception ex)
            {
                AppLogger.Warn($"Failed to protect iCloud App-Specific Password: {ex.Message}");
                StatusFooterText.Text = string.Format(CultureInfo.CurrentCulture, L.CalendarTestErrorFormat, ex.Message);
                return;
            }
        }
        else if (appleIdChanged)
        {
            _draft.Calendar.Icloud.ProtectedAppPasswordBase64 = string.Empty;
        }

        _draft.Calendar.Subscriptions = _icsItems.ToList();
        _draft.Calendar.DefaultViewMode = CalendarDefaultViewCombo.SelectedIndex switch
        {
            0 => CalendarViewMode.MinimalMonth,
            1 => CalendarViewMode.CompactAgenda,
            2 => CalendarViewMode.ExpandedMonthAgenda,
            _ => CalendarViewMode.MinimalMonth
        };
        if (int.TryParse(CalendarRefreshBox.Text.Trim(), out var cMin))
            _draft.Calendar.RefreshMinutes = cMin;
        if (int.TryParse(CalendarUpcomingDaysBox.Text.Trim(), out var cDays))
            _draft.Calendar.UpcomingDays = cDays;
        _draft.Calendar.WeekStartsOnMonday = CalendarWeekMonCheck.IsChecked == true;
        _draft.Calendar.ShowLunarDate = CalendarLunarCheck.IsChecked == true;
        _draft.Calendar.EnableImminentGlow = CalendarImminentGlowCheck.IsChecked == true;

        if (int.TryParse(BatteryRefreshBox.Text.Trim(), out var bSec))
            _draft.Battery.RefreshSeconds = bSec;
        if (int.TryParse(LowBatteryBox.Text.Trim(), out var low))
            _draft.Battery.LowBatteryThreshold = low;
        _draft.Battery.HideWhenEmpty = BatteryHideEmptyCheck.IsChecked == true;

        _draft.SystemMonitor.Enabled = SysEnabledCheck.IsChecked == true;
        _draft.SystemMonitor.ClickThroughWhenLocked = SysClickThroughCheck.IsChecked == true;
        _draft.MediaWidget.Enabled = MediaEnabledCheck.IsChecked == true;
        _draft.MediaWidget.ClickThroughWhenLocked = MediaClickThroughCheck.IsChecked == true;
        _draft.AudioWidget.Enabled = AudioEnabledCheck.IsChecked == true;
        _draft.AudioWidget.ClickThroughWhenLocked = AudioClickThroughCheck.IsChecked == true;
        _draft.BatteryWidget.Enabled = BatEnabledCheck.IsChecked == true;
        _draft.BatteryWidget.ClickThroughWhenLocked = BatClickThroughCheck.IsChecked == true;
        _draft.WeatherWidget.Enabled = WeatherEnabledCheck.IsChecked == true;
        _draft.WeatherWidget.ClickThroughWhenLocked = WeatherClickThroughCheck.IsChecked == true;
        _draft.SunMoonWidget.Enabled = SunMoonEnabledCheck.IsChecked == true;
        _draft.SunMoonWidget.ClickThroughWhenLocked = SunMoonClickThroughCheck.IsChecked == true;
        _draft.CalendarWidget.Enabled = CalendarEnabledCheck.IsChecked == true;
        _draft.CalendarWidget.ClickThroughWhenLocked = CalendarClickThroughCheck.IsChecked == true;
        _draft.Media.HideWhenIdle = MediaHideIdleCheck.IsChecked == true;

        _draft.CustomApis = _apiItems.ToList();

        _manager.ApplyConfig(_draft);
        Close();
    }
}
