using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using DesktopWidgets.App.Services;
using DesktopWidgets.Core.Config;
using DesktopWidgets.Core.Logging;
using DesktopWidgets.Core.Models;

namespace DesktopWidgets.App.Views;

public partial class SettingsWindow : Window
{
    private const int DWMWA_USE_IMMERSIVE_DARK_MODE = 20;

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
    }

    private readonly WidgetManager _manager;
    private readonly AppConfig _draft;
    private readonly ObservableCollection<CustomApiWidgetConfig> _apiItems;
    private IReadOnlyList<GeoCityResult> _cityMatches = [];
    private CustomApiWidgetConfig? _selectedApi;
    private DiagnosticRow? _selectedDiag;

    public SettingsWindow(WidgetManager manager)
    {
        _manager = manager;
        // Deep-clone current config via JSON so Cancel cleanly discards unsaved changes.
        var raw = JsonSerializer.Serialize(manager.CurrentConfig);
        _draft = JsonSerializer.Deserialize<AppConfig>(raw) ?? AppConfig.CreateDefault();
        _draft.Normalize();
        _apiItems = new ObservableCollection<CustomApiWidgetConfig>(_draft.CustomApis);

        InitializeComponent();
        SourceInitialized += (_, _) => ApplyDarkTitleBar();
        BindDraftToUi();
        Loaded += async (_, _) => await ScanWirelessAsync();
    }

    private void ApplyDarkTitleBar()
    {
        try
        {
            var hwnd = new WindowInteropHelper(this).Handle;
            var dark = 1;
            DwmSetWindowAttribute(hwnd, DWMWA_USE_IMMERSIVE_DARK_MODE, ref dark, sizeof(int));
        }
        catch { }
    }

    private void BindDraftToUi()
    {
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

        BatteryRefreshBox.Text = _draft.Battery.RefreshSeconds.ToString(CultureInfo.InvariantCulture);
        LowBatteryBox.Text = _draft.Battery.LowBatteryThreshold.ToString(CultureInfo.InvariantCulture);
        BatteryHideEmptyCheck.IsChecked = _draft.Battery.HideWhenEmpty;

        SysEnabledCheck.IsChecked = _draft.SystemMonitor.Enabled;
        SysClickThroughCheck.IsChecked = _draft.SystemMonitor.ClickThroughWhenLocked;
        MediaEnabledCheck.IsChecked = _draft.MediaWidget.Enabled;
        MediaClickThroughCheck.IsChecked = _draft.MediaWidget.ClickThroughWhenLocked;
        BatEnabledCheck.IsChecked = _draft.BatteryWidget.Enabled;
        BatClickThroughCheck.IsChecked = _draft.BatteryWidget.ClickThroughWhenLocked;
        WeatherEnabledCheck.IsChecked = _draft.WeatherWidget.Enabled;
        WeatherClickThroughCheck.IsChecked = _draft.WeatherWidget.ClickThroughWhenLocked;
        MediaHideIdleCheck.IsChecked = _draft.Media.HideWhenIdle;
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

    private void OnSlidersChanged(object sender, RoutedPropertyChangedEventArgs<double> e) => UpdateSliderLabels();

    private void OnAccentPresetClick(object sender, RoutedEventArgs e)
    {
        if (sender is System.Windows.Controls.Button btn && btn.Tag is string hex)
        {
            AccentHexBox.Text = hex;
        }
    }

    private async void OnDetectIpLocationClick(object sender, RoutedEventArgs e)
    {
        DetectIpButton.IsEnabled = false;
        StatusFooterText.Text = "正在根据本机公网 IP 自动识别所在城市...";
        try
        {
            var loc = await _manager.DetectCurrentIpLocationAsync();
            if (loc is null)
            {
                StatusFooterText.Text = "IP 定位暂时超时，请稍后再试或使用下方手动搜索。";
                return;
            }

            WeatherCityNameBox.Text = loc.Name;
            WeatherLatBox.Text = loc.Latitude.ToString("0.####", CultureInfo.InvariantCulture);
            WeatherLonBox.Text = loc.Longitude.ToString("0.####", CultureInfo.InvariantCulture);
            CitySearchBox.Text = loc.Name;
            StatusFooterText.Text = $"已识别当前位置：{loc.DisplayName} ({loc.Latitude:0.##}, {loc.Longitude:0.##})";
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
        StatusFooterText.Text = $"正在搜索城市 \"{query}\"...";
        try
        {
            _cityMatches = await _manager.SearchWeatherCityAsync(query);
            if (_cityMatches.Count == 0)
            {
                CitySearchResultsCombo.Visibility = Visibility.Collapsed;
                StatusFooterText.Text = "未找到匹配城市，请尝试英文或拼音名称（如 Beijing / Shanghai）。";
                return;
            }

            CitySearchResultsCombo.ItemsSource = _cityMatches.Select(c => c.DisplayName).ToList();
            CitySearchResultsCombo.Visibility = Visibility.Visible;
            CitySearchResultsCombo.SelectedIndex = 0;
            StatusFooterText.Text = $"找到 {_cityMatches.Count} 个匹配城市。";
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
        var item = new CustomApiWidgetConfig
        {
            Id = Guid.NewGuid().ToString("N")[..8],
            Title = $"自定义 API #{_apiItems.Count + 1}",
            Url = "https://api.github.com/zen",
            RefreshSeconds = 120,
            Fields = [new CustomApiFieldMapping { Label = "内容", JsonPath = "", Prefix = "", Suffix = "" }]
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
        StatusFooterText.Text = "已暂存当前自定义 API 修改（点击右下角“保存并立即生效”写入配置）。";
    }

    private async void OnTestCustomApiClick(object sender, RoutedEventArgs e)
    {
        if (_selectedApi is null) return;
        ApplyCurrentApiEditorToSelected();

        TestApiButton.IsEnabled = false;
        ApiTestOutputText.Text = "正在请求并解析 JSON...";
        try
        {
            var res = await _manager.TestCustomApiAsync(_selectedApi);
            if (!string.IsNullOrWhiteSpace(res.LastError))
            {
                ApiTestOutputText.Text = $"请求失败：{res.LastError}";
            }
            else
            {
                var summary = string.Join("  |  ", res.Values.Select(v => $"{v.Label}: {v.FormattedValue}"));
                ApiTestOutputText.Text = string.IsNullOrWhiteSpace(summary) ? "请求成功（未配置字段映射）" : $"解析成功 → {summary}";
            }
        }
        finally
        {
            TestApiButton.IsEnabled = true;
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
                    StatusSummary = d.IsCharging == true ? "实时电量可读 (充电中)" : "实时电量可读",
                    PercentDisplay = $"{d.Percentage}%"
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
                    PercentDisplay = item.Percentage.HasValue ? $"{item.Percentage}%" : "--"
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

        StatusFooterText.Text = $"已更新设备 \"{_selectedDiag.Name}\" 定制规则，请点击“保存并立即生效”。";
    }

    private void OnResetLayoutClick(object sender, RoutedEventArgs e)
    {
        _manager.ResetRightStackLayout();
        StatusFooterText.Text = "已按统一宽度重新沿右侧纵向对齐所有卡片。";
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

        if (int.TryParse(BatteryRefreshBox.Text.Trim(), out var bSec))
            _draft.Battery.RefreshSeconds = bSec;
        if (int.TryParse(LowBatteryBox.Text.Trim(), out var low))
            _draft.Battery.LowBatteryThreshold = low;
        _draft.Battery.HideWhenEmpty = BatteryHideEmptyCheck.IsChecked == true;

        _draft.SystemMonitor.Enabled = SysEnabledCheck.IsChecked == true;
        _draft.SystemMonitor.ClickThroughWhenLocked = SysClickThroughCheck.IsChecked == true;
        _draft.MediaWidget.Enabled = MediaEnabledCheck.IsChecked == true;
        _draft.MediaWidget.ClickThroughWhenLocked = MediaClickThroughCheck.IsChecked == true;
        _draft.BatteryWidget.Enabled = BatEnabledCheck.IsChecked == true;
        _draft.BatteryWidget.ClickThroughWhenLocked = BatClickThroughCheck.IsChecked == true;
        _draft.WeatherWidget.Enabled = WeatherEnabledCheck.IsChecked == true;
        _draft.WeatherWidget.ClickThroughWhenLocked = WeatherClickThroughCheck.IsChecked == true;
        _draft.Media.HideWhenIdle = MediaHideIdleCheck.IsChecked == true;

        _draft.CustomApis = _apiItems.ToList();

        _manager.ApplyConfig(_draft);
        Close();
    }
}
