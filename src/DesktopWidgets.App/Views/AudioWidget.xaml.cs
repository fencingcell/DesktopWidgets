using System.Drawing;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
using DesktopWidgets.Core.Config;
using DesktopWidgets.Core.Localization;
using DesktopWidgets.Core.Models;
using DesktopWidgets.Core.Services;
using WpfBrushes = System.Windows.Media.Brushes;
using WpfButton = System.Windows.Controls.Button;
using WpfColor = System.Windows.Media.Color;
using WpfImage = System.Windows.Controls.Image;
using WpfPath = System.Windows.Shapes.Path;

namespace DesktopWidgets.App.Views;

public partial class AudioWidget : WidgetWindowBase
{
    private enum DrawerMode
    {
        None,
        Devices,
        Mixer
    }

    private sealed class AppRowControls
    {
        public required Border RootBorder { get; init; }
        public required WpfButton MuteButton { get; init; }
        public required WpfImage IconImage { get; init; }
        public required WpfPath FallbackIconPath { get; init; }
        public required WpfPath MuteBadgeSlash { get; init; }
        public required TextBlock NameText { get; init; }
        public required TextBlock PercentText { get; init; }
        public required LiquidVolumeSlider Slider { get; init; }
        public string GroupKey { get; set; } = string.Empty;
        public string? LoadedExePath { get; set; }
    }

    // Crisp vector icon geometries (avoiding monochrome emoji fallback)
    private static readonly Geometry SpeakerHighGeo = Geometry.Parse("M 0,4.5 L 3,4.5 L 6.8,1.2 L 6.8,11.8 L 3,8.5 L 0,8.5 Z M 9.4,3.6 C 10.6,4.7 10.6,8.3 9.4,9.4 L 8.5,8.5 C 9.3,7.7 9.3,5.3 8.5,4.5 Z M 11.4,1.6 C 13.5,3.7 13.5,9.3 11.4,11.4 L 10.5,10.5 C 12.2,8.8 12.2,4.2 10.5,2.5 Z");
    private static readonly Geometry SpeakerLowGeo = Geometry.Parse("M 0,4.5 L 3,4.5 L 6.8,1.2 L 6.8,11.8 L 3,8.5 L 0,8.5 Z M 9.4,3.8 C 10.5,4.9 10.5,8.1 9.4,9.2 L 8.5,8.3 C 9.2,7.6 9.2,5.4 8.5,4.7 Z");
    private static readonly Geometry SpeakerMutedGeo = Geometry.Parse("M 0,4.5 L 3,4.5 L 6.8,1.2 L 6.8,11.8 L 3,8.5 L 0,8.5 Z M 9.4,4.2 L 10.3,3.3 L 12.1,5.1 L 13.9,3.3 L 14.8,4.2 L 13,6 L 14.8,7.8 L 13.9,8.7 L 12.1,6.9 L 10.3,8.7 L 9.4,7.8 L 11.2,6 Z");

    private static readonly Geometry KindHeadphonesGeo = Geometry.Parse("M 6.5,1 C 3.4,1 1,3.5 1,6.6 L 1,10.2 C 1,11.1 1.7,11.8 2.6,11.8 L 3.8,11.8 L 3.8,7.2 L 2.2,7.2 L 2.2,6.6 C 2.2,4.2 4.1,2.2 6.5,2.2 C 8.9,2.2 10.8,4.2 10.8,6.6 L 10.8,7.2 L 9.2,7.2 L 9.2,11.8 L 10.4,11.8 C 11.3,11.8 12,11.1 12,10.2 L 12,6.6 C 12,3.5 9.6,1 6.5,1 Z");
    private static readonly Geometry KindBluetoothGeo = Geometry.Parse("M 5.6,0.5 L 9.8,4.1 L 6.9,6.5 L 9.8,8.9 L 5.6,12.5 L 5.6,7.6 L 3.1,9.7 L 2.2,8.7 L 5.0,6.5 L 2.2,4.3 L 3.1,3.3 L 5.6,5.4 Z M 6.8,2.9 L 6.8,5.4 L 8.2,4.1 Z M 6.8,7.6 L 6.8,10.1 L 8.2,8.9 Z");
    private static readonly Geometry KindMonitorGeo = Geometry.Parse("M 1,1.5 L 12,1.5 C 12.55,1.5 13,1.95 13,2.5 L 13,9 C 13,9.55 12.55,10 12,10 L 8,10 L 8,11.3 L 9.8,11.3 L 9.8,12.4 L 3.2,12.4 L 3.2,11.3 L 5,11.3 L 5,10 L 1,10 C 0.45,10 0,9.55 0,9 L 0,2.5 C 0,1.95 0.45,1.5 1,1.5 Z M 1.2,2.7 L 1.2,8.8 L 11.8,8.8 L 11.8,2.7 Z");
    private static readonly Geometry KindSpeakersGeo = Geometry.Parse("M 2.5,0.8 L 10.5,0.8 C 11.1,0.8 11.6,1.3 11.6,1.9 L 11.6,11.6 C 11.6,12.2 11.1,12.7 10.5,12.7 L 2.5,12.7 C 1.9,12.7 1.4,12.2 1.4,11.6 L 1.4,1.9 C 1.4,1.3 1.9,0.8 2.5,0.8 Z M 6.5,2.4 C 5.7,2.4 5.1,3 5.1,3.8 C 5.1,4.6 5.7,5.2 6.5,5.2 C 7.3,5.2 7.9,4.6 7.9,3.8 C 7.9,3 7.3,2.4 6.5,2.4 Z M 6.5,6.4 C 4.9,6.4 3.6,7.7 3.6,9.3 C 3.6,10.9 4.9,12.2 6.5,12.2 C 8.1,12.2 9.4,10.9 9.4,9.3 C 9.4,7.7 8.1,6.4 6.5,6.4 Z");
    private static readonly Geometry AppFallbackMusicGeo = Geometry.Parse("M 4.5,9.5 C 3.4,9.5 2.5,10.2 2.5,11.1 C 2.5,12 3.4,12.7 4.5,12.7 C 5.6,12.7 6.5,12 6.5,11.1 L 6.5,3.8 L 11.5,2.6 L 11.5,8.2 C 10.4,8.2 9.5,8.9 9.5,9.8 C 9.5,10.7 10.4,11.4 11.5,11.4 C 12.6,11.4 13.5,10.7 13.5,9.8 L 13.5,0.8 L 5.3,2.8 L 5.3,9.6 Z");
    private static readonly Geometry SystemBellGeo = Geometry.Parse("M 6.5,1 C 4.3,1 2.6,2.8 2.6,5 L 2.6,8.2 L 1.2,9.8 L 1.2,10.6 L 11.8,10.6 L 11.8,9.8 L 10.4,8.2 L 10.4,5 C 10.4,2.8 8.7,1 6.5,1 Z M 5.1,11.4 C 5.3,12.2 5.9,12.7 6.5,12.7 C 7.1,12.7 7.7,12.2 7.9,11.4 Z");

    private readonly Dictionary<string, AppRowControls> _appRows = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, ImageSource?> _exeIconCache = new(StringComparer.OrdinalIgnoreCase);

    private AppLanguage _language = AppLanguage.ZhCN;
    private AudioStateSnapshot _snapshot = AudioStateSnapshot.Empty;
    private DrawerMode _drawerMode = DrawerMode.None;

    public bool IsMixerExpanded => _drawerMode == DrawerMode.Mixer;

    public event Action<int>? MasterVolumeChanged;
    public event Action<bool>? MasterMuteSetRequested;
    public event Action? MasterMuteToggleRequested;
    public event Action? MicrophoneMuteToggleRequested;
    public event Action<string>? OutputDeviceSelected;
    public event Action<string, int>? AppVolumeChanged;
    public event Action<string, bool>? AppMuteSetRequested;
    public event Action<string>? AppMuteToggleRequested;
    public event Action<bool>? MixerDrawerChanged;

    public AudioWidget() : base("audio")
    {
        InitializeComponent();

        MasterSlider.ValueChangedByUser += val =>
        {
            MasterPercentText.Text = $"{val}%";
            if (_snapshot.IsMasterMuted && val > 0)
            {
                MasterSlider.IsMuted = false;
                UpdateSpeakerIcon(val, isMuted: false);
                MasterMuteSetRequested?.Invoke(false);
            }
            else
            {
                UpdateSpeakerIcon(val, _snapshot.IsMasterMuted);
            }
            MasterVolumeChanged?.Invoke(val);
        };

        MasterSlider.WheelStepped += ApplyMasterWheelDelta;

        ApplyLanguage(AppLanguage.ZhCN);
        UpdateSnapshot(AudioStateSnapshot.Empty);
    }

    public void ApplyLanguage(AppLanguage language)
    {
        _language = language;
        var s = AppStrings.For(language);

        DeviceToggleButton.ToolTip = s.AudioSwitchDeviceTip;
        MasterMuteButton.ToolTip = s.AudioSpeakerMuteTip;
        MixerToggleButton.ToolTip = s.AudioMixerTip;
        DevicesHeaderText.Text = s.AudioDevicesHeader;
        MixerHeaderText.Text = s.AudioMixerHeader;
        NoAppsText.Text = s.AudioNoActiveApps;

        RenderSnapshot(_snapshot);
    }

    public void UpdateSnapshot(AudioStateSnapshot snapshot)
    {
        _snapshot = snapshot;
        RenderSnapshot(snapshot);
    }

    private void RenderSnapshot(AudioStateSnapshot snap)
    {
        var s = AppStrings.For(_language);

        // 1) Active output device button
        if (snap.HasOutputDevice)
        {
            ActiveDeviceNameText.Text = string.IsNullOrWhiteSpace(snap.ActiveDeviceShortName)
                ? s.AudioKindDefault
                : snap.ActiveDeviceShortName;
            ActiveDeviceIconPath.Data = GetDeviceKindGeometry(snap.ActiveDeviceKind);
            DeviceToggleButton.ToolTip = string.IsNullOrWhiteSpace(snap.ActiveDeviceFullName)
                ? s.AudioSwitchDeviceTip
                : $"{snap.ActiveDeviceFullName}\n{s.AudioSwitchDeviceTip}";
        }
        else
        {
            ActiveDeviceNameText.Text = s.AudioNoOutputDevice;
            ActiveDeviceIconPath.Data = KindSpeakersGeo;
            DeviceToggleButton.ToolTip = s.AudioNoOutputDevice;
        }

        // 2) Microphone indicator button
        MicToggleButton.IsEnabled = snap.HasMicrophone;
        if (!snap.HasMicrophone)
        {
            MicSlashPath.Visibility = Visibility.Collapsed;
            MicIconPath.SetResourceReference(WpfPath.FillProperty, "MutedTextBrush");
            MicToggleButton.SetResourceReference(WpfButton.BackgroundProperty, "GlassButtonBrush");
            MicToggleButton.SetResourceReference(WpfButton.BorderBrushProperty, "GlassButtonBorderBrush");
            MicToggleButton.ToolTip = s.AudioMicUnavailableTip;
        }
        else if (snap.IsMicrophoneMuted)
        {
            MicSlashPath.Visibility = Visibility.Visible;
            MicIconPath.SetResourceReference(WpfPath.FillProperty, "DangerBrush");
            MicToggleButton.SetResourceReference(WpfButton.BackgroundProperty, "DangerSoftBrush");
            MicToggleButton.SetResourceReference(WpfButton.BorderBrushProperty, "DangerBrush");
            MicToggleButton.ToolTip = string.IsNullOrWhiteSpace(snap.MicrophoneName)
                ? s.AudioMicMutedTip
                : $"{snap.MicrophoneName} — {s.AudioMicMutedTip}";
        }
        else
        {
            MicSlashPath.Visibility = Visibility.Collapsed;
            MicIconPath.SetResourceReference(WpfPath.FillProperty, "PrimaryTextBrush");
            MicToggleButton.SetResourceReference(WpfButton.BackgroundProperty, "GlassButtonBrush");
            MicToggleButton.SetResourceReference(WpfButton.BorderBrushProperty, "GlassButtonBorderBrush");
            MicToggleButton.ToolTip = string.IsNullOrWhiteSpace(snap.MicrophoneName)
                ? s.AudioMicActiveTip
                : $"{snap.MicrophoneName} — {s.AudioMicActiveTip}";
        }

        // 3) Master volume slider & speaker glyph (do not fight active drag)
        if (!MasterSlider.IsUserDragging)
        {
            MasterSlider.Value = snap.MasterVolumePercent;
            MasterSlider.IsMuted = snap.IsMasterMuted;
            MasterPercentText.Text = $"{snap.MasterVolumePercent}%";
            MasterPercentText.Opacity = snap.IsMasterMuted ? 0.55 : 1.0;
            UpdateSpeakerIcon(snap.MasterVolumePercent, snap.IsMasterMuted);
        }

        // 4) Sync open drawer contents
        if (_drawerMode == DrawerMode.Devices)
        {
            RebuildDevicesList(snap.OutputDevices, s);
        }
        else if (_drawerMode == DrawerMode.Mixer)
        {
            ReconcileMixerRows(snap.AppSessions);
        }
    }

    private void UpdateSpeakerIcon(int volumePercent, bool isMuted)
    {
        if (isMuted || volumePercent == 0)
        {
            SpeakerBasePath.Data = SpeakerMutedGeo;
            SpeakerBasePath.Fill = isMuted
                ? new SolidColorBrush(WpfColor.FromRgb(0xFB, 0x71, 0x85))
                : (System.Windows.Media.Brush)FindResource("MutedTextBrush");
        }
        else
        {
            SpeakerBasePath.Data = volumePercent >= 50 ? SpeakerHighGeo : SpeakerLowGeo;
            SpeakerBasePath.SetResourceReference(WpfPath.FillProperty, "PrimaryTextBrush");
        }
    }

    private void SetDrawerMode(DrawerMode next)
    {
        if (_drawerMode == next)
        {
            next = DrawerMode.None;
        }

        var wasMixer = _drawerMode == DrawerMode.Mixer;
        _drawerMode = next;

        DevicesDrawer.Visibility = _drawerMode == DrawerMode.Devices ? Visibility.Visible : Visibility.Collapsed;
        MixerDrawer.Visibility = _drawerMode == DrawerMode.Mixer ? Visibility.Visible : Visibility.Collapsed;
        AnimateChevronRotation(DeviceChevronRotate, _drawerMode == DrawerMode.Devices ? 180.0 : 0.0);

        UpdateDrawerButtonHighlights();

        var s = AppStrings.For(_language);
        if (_drawerMode == DrawerMode.Devices)
        {
            RebuildDevicesList(_snapshot.OutputDevices, s);
            AnimateDisclosureReveal(DevicesDrawer);
        }
        else if (_drawerMode == DrawerMode.Mixer)
        {
            ReconcileMixerRows(_snapshot.AppSessions);
            AnimateDisclosureReveal(MixerDrawer);
        }

        var isMixerNow = _drawerMode == DrawerMode.Mixer;
        if (wasMixer != isMixerNow)
        {
            MixerDrawerChanged?.Invoke(isMixerNow);
        }
    }

    private void UpdateDrawerButtonHighlights()
    {
        if (_drawerMode == DrawerMode.Devices)
        {
            DeviceToggleButton.SetResourceReference(WpfButton.BackgroundProperty, "AccentSoftBrush");
            DeviceToggleButton.SetResourceReference(WpfButton.BorderBrushProperty, "AccentBrush");
        }
        else
        {
            DeviceToggleButton.SetResourceReference(WpfButton.BackgroundProperty, "GlassButtonBrush");
            DeviceToggleButton.SetResourceReference(WpfButton.BorderBrushProperty, "GlassButtonBorderBrush");
        }

        if (_drawerMode == DrawerMode.Mixer)
        {
            MixerToggleButton.SetResourceReference(WpfButton.BackgroundProperty, "AccentSoftBrush");
            MixerToggleButton.SetResourceReference(WpfButton.BorderBrushProperty, "AccentBrush");
            MixerIconPath.SetResourceReference(WpfPath.StrokeProperty, "AccentBrush");
        }
        else
        {
            MixerToggleButton.SetResourceReference(WpfButton.BackgroundProperty, "GlassButtonBrush");
            MixerToggleButton.SetResourceReference(WpfButton.BorderBrushProperty, "GlassButtonBorderBrush");
            MixerIconPath.SetResourceReference(WpfPath.StrokeProperty, "SecondaryTextBrush");
        }
    }

    private void RebuildDevicesList(IReadOnlyList<AudioOutputDevice> devices, LocalizedStrings s)
    {
        DevicesListPanel.Children.Clear();

        if (devices.Count == 0)
        {
            DevicesListPanel.Children.Add(new TextBlock
            {
                Text = s.AudioNoOutputDevice,
                FontSize = 11,
                TextAlignment = TextAlignment.Center,
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(0, 8, 0, 8),
                Style = (Style)FindResource("TabularBodyTextStyle"),
                Foreground = (System.Windows.Media.Brush)FindResource("MutedTextBrush")
            });
            return;
        }

        foreach (var dev in devices)
        {
            var grid = new Grid();
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var activeDot = new Ellipse
            {
                Width = 5,
                Height = 5,
                Margin = new Thickness(0, 0, 4, 0),
                VerticalAlignment = VerticalAlignment.Center,
                Fill = dev.IsDefault ? (System.Windows.Media.Brush)FindResource("AccentBrush") : WpfBrushes.Transparent
            };
            Grid.SetColumn(activeDot, 0);

            var icon = new WpfPath
            {
                Width = 12,
                Height = 12,
                Margin = new Thickness(0, 0, 4, 0),
                Stretch = Stretch.Uniform,
                Data = GetDeviceKindGeometry(dev.Kind),
                VerticalAlignment = VerticalAlignment.Center,
                Fill = dev.IsDefault
                    ? (System.Windows.Media.Brush)FindResource("AccentBrush")
                    : (System.Windows.Media.Brush)FindResource("SecondaryTextBrush")
            };
            Grid.SetColumn(icon, 1);

            var nameText = new TextBlock
            {
                Text = dev.ShortName,
                FontSize = 11.5,
                FontWeight = dev.IsDefault ? FontWeights.SemiBold : FontWeights.Normal,
                TextTrimming = TextTrimming.CharacterEllipsis,
                VerticalAlignment = VerticalAlignment.Center,
                Style = (Style)FindResource("TabularBodyTextStyle"),
                Foreground = dev.IsDefault
                    ? (System.Windows.Media.Brush)FindResource("PrimaryTextBrush")
                    : (System.Windows.Media.Brush)FindResource("SecondaryTextBrush")
            };
            Grid.SetColumn(nameText, 2);

            var kindBadge = new TextBlock
            {
                Text = GetDeviceKindLabel(dev.Kind, s),
                FontSize = 10,
                Margin = new Thickness(4, 0, 0, 0),
                VerticalAlignment = VerticalAlignment.Center,
                Style = (Style)FindResource("TabularBodyTextStyle"),
                Foreground = (System.Windows.Media.Brush)FindResource("MutedTextBrush")
            };
            Grid.SetColumn(kindBadge, 3);

            grid.Children.Add(activeDot);
            grid.Children.Add(icon);
            grid.Children.Add(nameText);
            grid.Children.Add(kindBadge);

            var btn = new WpfButton
            {
                Content = grid,
                HorizontalContentAlignment = System.Windows.HorizontalAlignment.Stretch,
                Padding = new Thickness(8, 4, 8, 4),
                ToolTip = dev.FriendlyName,
                Style = (Style)FindResource("AudioPillButtonStyle"),
                Background = WpfBrushes.Transparent,
                BorderBrush = WpfBrushes.Transparent
            };

            var targetId = dev.Id;
            var isCurrent = dev.IsDefault;
            btn.Click += (_, e) =>
            {
                e.Handled = true;
                if (!isCurrent)
                {
                    OutputDeviceSelected?.Invoke(targetId);
                }
            };

            if (isCurrent)
            {
                btn.SetResourceReference(WpfButton.BackgroundProperty, "AccentSoftBrush");
                btn.SetResourceReference(WpfButton.BorderBrushProperty, "AccentBrush");
            }

            if (DevicesListPanel.Children.Count > 0)
            {
                DevicesListPanel.Children.Add(new Border
                {
                    Style = (Style)FindResource("GlassHairlineDividerStyle"),
                    Margin = new Thickness(0, 4, 0, 4)
                });
            }
            DevicesListPanel.Children.Add(btn);
        }
    }

    private void ReconcileMixerRows(IReadOnlyList<AudioAppVolumeItem> sessions)
    {
        NoAppsText.Visibility = sessions.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        MixerScrollViewer.Visibility = sessions.Count == 0 ? Visibility.Collapsed : Visibility.Visible;

        var incomingKeys = new HashSet<string>(sessions.Select(x => x.GroupKey), StringComparer.OrdinalIgnoreCase);

        // Remove ended sessions (except one currently being dragged)
        foreach (var staleKey in _appRows.Keys.Where(k => !incomingKeys.Contains(k)).ToList())
        {
            if (_appRows[staleKey].Slider.IsUserDragging) continue;
            MixerRowsPanel.Children.Remove(_appRows[staleKey].RootBorder);
            _appRows.Remove(staleKey);
        }

        // Create or update existing rows in order without breaking slider mouse capture
        for (var i = 0; i < sessions.Count; i++)
        {
            var item = sessions[i];
            if (!_appRows.TryGetValue(item.GroupKey, out var row))
            {
                row = CreateAppRow(item);
                _appRows[item.GroupKey] = row;
                MixerRowsPanel.Children.Add(row.RootBorder);
            }

            UpdateAppRow(row, item);

            // Reorder cleanly only when not dragging that row
            if (!row.Slider.IsUserDragging)
            {
                var currentIdx = MixerRowsPanel.Children.IndexOf(row.RootBorder);
                if (currentIdx >= 0 && currentIdx != i && i < MixerRowsPanel.Children.Count)
                {
                    MixerRowsPanel.Children.RemoveAt(currentIdx);
                    MixerRowsPanel.Children.Insert(i, row.RootBorder);
                }
            }
        }

        for (var i = 0; i < MixerRowsPanel.Children.Count; i++)
        {
            ((Border)MixerRowsPanel.Children[i]).BorderThickness = new Thickness(0, i == 0 ? 0 : 1, 0, 0);
        }
    }

    private AppRowControls CreateAppRow(AudioAppVolumeItem item)
    {
        var groupKey = item.GroupKey;

        var iconImg = new WpfImage
        {
            Width = 15,
            Height = 15,
            Stretch = Stretch.Uniform,
            Visibility = Visibility.Collapsed
        };
        RenderOptions.SetBitmapScalingMode(iconImg, BitmapScalingMode.HighQuality);

        var fallbackPath = new WpfPath
        {
            Width = 13,
            Height = 13,
            Stretch = Stretch.Uniform,
            Data = item.IsSystemSounds ? SystemBellGeo : AppFallbackMusicGeo,
            Fill = (System.Windows.Media.Brush)FindResource("SecondaryTextBrush")
        };

        var slashPath = new WpfPath
        {
            StrokeThickness = 1.8,
            StrokeStartLineCap = PenLineCap.Round,
            StrokeEndLineCap = PenLineCap.Round,
            Data = Geometry.Parse("M 1.5,1.5 L 14.5,14.5"),
            Visibility = Visibility.Collapsed
        };

        slashPath.SetResourceReference(WpfPath.StrokeProperty, "DangerBrush");

        var iconGrid = new Grid { Width = 16, Height = 16 };
        iconGrid.Children.Add(iconImg);
        iconGrid.Children.Add(fallbackPath);
        iconGrid.Children.Add(slashPath);

        var muteBtn = new WpfButton
        {
            Width = 26,
            Height = 26,
            Margin = new Thickness(0, 0, 8, 0),
            Content = iconGrid,
            Style = (Style)FindResource("GhostIconButtonStyle"),
            ToolTip = AppStrings.For(_language).AudioSpeakerMuteTip
        };

        var nameText = new TextBlock
        {
            FontSize = 11.5,
            FontWeight = FontWeights.Medium,
            TextTrimming = TextTrimming.CharacterEllipsis,
            Style = (Style)FindResource("TabularBodyTextStyle"),
            Foreground = (System.Windows.Media.Brush)FindResource("PrimaryTextBrush")
        };

        var percentText = new TextBlock
        {
            FontSize = 11,
            MinWidth = 32,
            TextAlignment = TextAlignment.Right,
            Margin = new Thickness(4, 0, 0, 0),
            Style = (Style)FindResource("TabularBodyTextStyle"),
            Foreground = (System.Windows.Media.Brush)FindResource("SecondaryTextBrush")
        };

        var topLine = new Grid();
        topLine.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        topLine.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        Grid.SetColumn(nameText, 0);
        Grid.SetColumn(percentText, 1);
        topLine.Children.Add(nameText);
        topLine.Children.Add(percentText);

        var slider = new LiquidVolumeSlider
        {
            Compact = true,
            Margin = new Thickness(0, 1, 0, 0)
        };

        var rightCol = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        rightCol.Children.Add(topLine);
        rightCol.Children.Add(slider);

        var rowGrid = new Grid();
        rowGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        rowGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        Grid.SetColumn(muteBtn, 0);
        Grid.SetColumn(rightCol, 1);
        rowGrid.Children.Add(muteBtn);
        rowGrid.Children.Add(rightCol);

        var rootBorder = new Border
        {
            Background = WpfBrushes.Transparent,
            Padding = new Thickness(4, 8, 8, 8),
            Child = rowGrid
        };
        rootBorder.SetResourceReference(Border.BorderBrushProperty, "HairlineDividerBrush");
        SetIsInteractiveControl(rootBorder, true);

        var row = new AppRowControls
        {
            RootBorder = rootBorder,
            MuteButton = muteBtn,
            IconImage = iconImg,
            FallbackIconPath = fallbackPath,
            MuteBadgeSlash = slashPath,
            NameText = nameText,
            PercentText = percentText,
            Slider = slider,
            GroupKey = groupKey
        };

        muteBtn.Click += (_, e) =>
        {
            e.Handled = true;
            var nextMuted = !slider.IsMuted;
            slider.IsMuted = nextMuted;
            slashPath.Visibility = nextMuted ? Visibility.Visible : Visibility.Collapsed;
            percentText.Opacity = nextMuted ? 0.50 : 1.0;
            AppMuteToggleRequested?.Invoke(groupKey);
        };

        slider.ValueChangedByUser += val =>
        {
            percentText.Text = $"{val}%";
            if (slider.IsMuted && val > 0)
            {
                slider.IsMuted = false;
                slashPath.Visibility = Visibility.Collapsed;
                percentText.Opacity = 1.0;
                AppMuteSetRequested?.Invoke(groupKey, false);
            }
            AppVolumeChanged?.Invoke(groupKey, val);
        };

        void HandleAppWheel(int delta)
        {
            var (nextVol, nextMuted) = AudioVolumeMath.ApplyWheelStep(slider.Value, slider.IsMuted, delta, stepPercent: 2);
            var wasMuted = slider.IsMuted;
            slider.Value = nextVol;
            slider.IsMuted = nextMuted;
            percentText.Text = $"{nextVol}%";
            slashPath.Visibility = nextMuted ? Visibility.Visible : Visibility.Collapsed;
            percentText.Opacity = nextMuted ? 0.50 : 1.0;

            if (wasMuted != nextMuted)
            {
                AppMuteSetRequested?.Invoke(groupKey, nextMuted);
            }
            AppVolumeChanged?.Invoke(groupKey, nextVol);
        }

        slider.WheelStepped += HandleAppWheel;
        rootBorder.PreviewMouseWheel += (_, e) =>
        {
            HandleAppWheel(e.Delta);
            e.Handled = true;
        };

        return row;
    }

    private void UpdateAppRow(AppRowControls row, AudioAppVolumeItem item)
    {
        row.NameText.Text = item.DisplayName;
        row.NameText.Opacity = item.IsActive ? 1.0 : 0.72;

        if (!string.Equals(row.LoadedExePath, item.ExecutablePath, StringComparison.OrdinalIgnoreCase))
        {
            row.LoadedExePath = item.ExecutablePath;
            var iconSrc = ResolveExeIcon(item.ExecutablePath);
            if (iconSrc is not null)
            {
                row.IconImage.Source = iconSrc;
                row.IconImage.Visibility = Visibility.Visible;
                row.FallbackIconPath.Visibility = Visibility.Collapsed;
            }
            else
            {
                row.IconImage.Visibility = Visibility.Collapsed;
                row.FallbackIconPath.Data = item.IsSystemSounds ? SystemBellGeo : AppFallbackMusicGeo;
                row.FallbackIconPath.Visibility = Visibility.Visible;
            }
        }

        if (!row.Slider.IsUserDragging)
        {
            row.Slider.Value = item.VolumePercent;
            row.Slider.IsMuted = item.IsMuted;
            row.PercentText.Text = $"{item.VolumePercent}%";
            row.PercentText.Opacity = item.IsMuted ? 0.50 : 1.0;
            row.MuteBadgeSlash.Visibility = item.IsMuted ? Visibility.Visible : Visibility.Collapsed;
        }
    }

    private ImageSource? ResolveExeIcon(string? exePath)
    {
        if (string.IsNullOrWhiteSpace(exePath)) return null;
        if (_exeIconCache.TryGetValue(exePath, out var cached)) return cached;

        ImageSource? result = null;
        try
        {
            if (File.Exists(exePath))
            {
                using var ico = System.Drawing.Icon.ExtractAssociatedIcon(exePath);
                if (ico is not null)
                {
                    var hIcon = ico.Handle;
                    var bmp = Imaging.CreateBitmapSourceFromHIcon(
                        hIcon,
                        Int32Rect.Empty,
                        BitmapSizeOptions.FromWidthAndHeight(24, 24));
                    bmp.Freeze();
                    result = bmp;
                }
            }
        }
        catch
        {
            result = null;
        }

        _exeIconCache[exePath] = result;
        return result;
    }

    private void ApplyMasterWheelDelta(int delta)
    {
        var (nextVol, nextMuted) = AudioVolumeMath.ApplyWheelStep(
            MasterSlider.Value,
            MasterSlider.IsMuted,
            delta,
            stepPercent: 2);

        var wasMuted = MasterSlider.IsMuted;
        MasterSlider.Value = nextVol;
        MasterSlider.IsMuted = nextMuted;
        MasterPercentText.Text = $"{nextVol}%";
        MasterPercentText.Opacity = nextMuted ? 0.55 : 1.0;
        UpdateSpeakerIcon(nextVol, nextMuted);

        if (wasMuted != nextMuted)
        {
            MasterMuteSetRequested?.Invoke(nextMuted);
        }
        MasterVolumeChanged?.Invoke(nextVol);
    }

    private void OnMasterPillPreviewWheel(object sender, MouseWheelEventArgs e)
    {
        ApplyMasterWheelDelta(e.Delta);
        e.Handled = true;
    }

    private void OnMasterMuteClick(object sender, RoutedEventArgs e)
    {
        e.Handled = true;
        var nextMuted = !MasterSlider.IsMuted;
        MasterSlider.IsMuted = nextMuted;
        MasterPercentText.Opacity = nextMuted ? 0.55 : 1.0;
        UpdateSpeakerIcon(MasterSlider.Value, nextMuted);
        MasterMuteToggleRequested?.Invoke();
    }

    private void OnMicToggleClick(object sender, RoutedEventArgs e)
    {
        e.Handled = true;
        MicrophoneMuteToggleRequested?.Invoke();
    }

    private void OnDeviceDrawerToggleClick(object sender, RoutedEventArgs e)
    {
        e.Handled = true;
        SetDrawerMode(DrawerMode.Devices);
    }

    private void OnMixerDrawerToggleClick(object sender, RoutedEventArgs e)
    {
        e.Handled = true;
        SetDrawerMode(DrawerMode.Mixer);
    }

    private static Geometry GetDeviceKindGeometry(AudioDeviceKind kind) => kind switch
    {
        AudioDeviceKind.Bluetooth => KindBluetoothGeo,
        AudioDeviceKind.Headphones or AudioDeviceKind.Headset => KindHeadphonesGeo,
        AudioDeviceKind.Monitor => KindMonitorGeo,
        _ => KindSpeakersGeo
    };

    private static string GetDeviceKindLabel(AudioDeviceKind kind, LocalizedStrings s) => kind switch
    {
        AudioDeviceKind.Bluetooth => s.AudioKindBluetooth,
        AudioDeviceKind.Headphones => s.AudioKindHeadphones,
        AudioDeviceKind.Headset => s.AudioKindHeadset,
        AudioDeviceKind.Monitor => s.AudioKindMonitor,
        AudioDeviceKind.Speakers => s.AudioKindSpeakers,
        AudioDeviceKind.Digital => s.AudioKindDigital,
        _ => s.AudioKindDefault
    };
}
