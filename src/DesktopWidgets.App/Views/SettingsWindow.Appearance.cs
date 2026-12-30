using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Shapes;
using System.Windows.Threading;
using DesktopWidgets.Core.Config;
using Windows.UI.ViewManagement;
using WpfBrushes = System.Windows.Media.Brushes;
using WpfColor = System.Windows.Media.Color;
using WpfPoint = System.Windows.Point;

namespace DesktopWidgets.App.Views;

public partial class SettingsWindow
{
    private const int DwmImmersiveDarkMode = 20;
    private const int DwmWindowCornerPreference = 33;
    private const int DwmBorderColor = 34;
    private const int DwmCaptionColor = 35;
    private const int DwmTextColor = 36;
    private const int DwmSystemBackdrop = 38;
    private const int DwmCornerRound = 2;
    private const int DwmBackdropNone = 1;
    private const int DwmBackdropAcrylic = 3;
    private const int WmDwmCompositionChanged = 0x031E;

    [StructLayout(LayoutKind.Sequential)]
    private struct FrameMargins
    {
        public int Left, Right, Top, Bottom;
    }

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attribute, in int value, int size);

    [DllImport("dwmapi.dll")]
    private static extern int DwmExtendFrameIntoClientArea(IntPtr hwnd, in FrameMargins margins);

    private UISettings? _systemAppearance;
    private ResourceDictionary? _settingsPalette;
    private HwndSource? _settingsSource;
    private RadialGradientBrush? _pointerBrush;
    private bool? _isDarkSettings;
    private bool _settingsAppearanceClosed;
    private bool _sheenVisible;

    private static bool AllowSettingsMotion => SystemParameters.ClientAreaAnimation && !SystemParameters.HighContrast;

    private void InitializeSettingsAppearance()
    {
        try
        {
            _systemAppearance = new UISettings();
            _systemAppearance.ColorValuesChanged += OnWindowsAppearanceChanged;
            _systemAppearance.AdvancedEffectsEnabledChanged += OnWindowsAppearanceChanged;
        }
        catch (COMException) { }

        ApplySettingsAppearance();
        SourceInitialized += (_, _) =>
        {
            _settingsSource = PresentationSource.FromVisual(this) as HwndSource;
            _settingsSource?.AddHook(OnSettingsWindowMessage);
            ApplySettingsChrome();
        };
        Closed += (_, _) =>
        {
            _settingsAppearanceClosed = true;
            if (_systemAppearance is not null)
            {
                _systemAppearance.ColorValuesChanged -= OnWindowsAppearanceChanged;
                _systemAppearance.AdvancedEffectsEnabledChanged -= OnWindowsAppearanceChanged;
            }
            _settingsSource?.RemoveHook(OnSettingsWindowMessage);
            _settingsSource = null;
        };

        SettingsSurface.MouseMove += (_, e) =>
        {
            if (!AllowSettingsMotion || _pointerBrush is null || SettingsSurface.ActualWidth <= 0 || SettingsSurface.ActualHeight <= 0)
            {
                SetPointerSheen(false);
                return;
            }

            var pointer = e.GetPosition(SettingsSurface);
            var center = new WpfPoint(pointer.X / SettingsSurface.ActualWidth, pointer.Y / SettingsSurface.ActualHeight);
            _pointerBrush.Center = center;
            _pointerBrush.GradientOrigin = center;
            SetPointerSheen(true);
        };
        SettingsSurface.MouseLeave += (_, _) => SetPointerSheen(false);
        SettingsSurface.MouseLeftButtonDown += OnWindowSurfaceMouseLeftButtonDown;
    }

    private void OnWindowSurfaceMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ButtonState != MouseButtonState.Pressed) return;
        if (e.OriginalSource is DependencyObject dep && IsInteractiveSettingsElement(dep)) return;

        try
        {
            DragMove();
        }
        catch (InvalidOperationException) { }
    }

    private static bool IsInteractiveSettingsElement(DependencyObject? dep)
    {
        while (dep is not null)
        {
            if (dep is System.Windows.Controls.Primitives.ButtonBase or System.Windows.Controls.TextBox or PasswordBox or
                System.Windows.Controls.ComboBox or ComboBoxItem or Slider or Thumb or System.Windows.Controls.Primitives.ScrollBar or
                ListBoxItem or DataGridRow or DataGridColumnHeader or WidgetPreviewCard)
            {
                return true;
            }
            dep = VisualTreeHelper.GetParent(dep);
        }
        return false;
    }

    private void OnMinimizeWindowClick(object sender, RoutedEventArgs e) => WindowState = WindowState.Minimized;

    private void OnCloseWindowClick(object sender, RoutedEventArgs e) => Close();

    private IntPtr OnSettingsWindowMessage(IntPtr hwnd, int message, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (message == WmDwmCompositionChanged) ApplySettingsChrome();
        return IntPtr.Zero;
    }

    private void OnWindowsAppearanceChanged(UISettings sender, object args)
    {
        _ = Dispatcher.InvokeAsync(() =>
        {
            if (!_settingsAppearanceClosed) ApplySettingsAppearance();
        }, DispatcherPriority.Background);
    }

    private void OnSettingsAppearanceChecked(object sender, RoutedEventArgs e)
    {
        if (_isInitializing) return;

        _draft.General.SettingsAppearance = SettingsLightRadio.IsChecked == true ? SettingsAppearance.Light
            : SettingsDarkRadio.IsChecked == true ? SettingsAppearance.Dark
            : SettingsAppearance.System;
        ApplySettingsAppearance();
    }

    private void ApplySettingsAppearance()
    {
        var dark = _draft.General.SettingsAppearance switch
        {
            SettingsAppearance.Light => false,
            SettingsAppearance.Dark => true,
            _ => IsWindowsDark()
        };
        if (_isDarkSettings != dark)
        {
            var next = new ResourceDictionary
            {
                Source = new Uri(dark ? "/DesktopWidgets;component/Themes/SettingsDark.xaml"
                    : "/DesktopWidgets;component/Themes/SettingsLight.xaml", UriKind.Relative)
            };
            if (_settingsPalette is null) Resources.MergedDictionaries.Add(next);
            else Resources.MergedDictionaries[Resources.MergedDictionaries.IndexOf(_settingsPalette)] = next;
            _settingsPalette = next;
            _isDarkSettings = dark;
            _pointerBrush = ((RadialGradientBrush)FindResource("SettingsPointerBrush")).Clone();
            if (PointerSheen.Background is RadialGradientBrush previous)
            {
                _pointerBrush.Center = previous.Center;
                _pointerBrush.GradientOrigin = previous.GradientOrigin;
            }
            PointerSheen.Background = _pointerBrush;
        }

        if (!AllowSettingsMotion) SetPointerSheen(false);
        ApplySettingsChrome();
    }

    private bool IsWindowsDark()
    {
        if (_systemAppearance is null) return true;

        var foreground = _systemAppearance.GetColorValue(UIColorType.Foreground);
        return 2 * foreground.R + 5 * foreground.G + foreground.B > 8 * 128;
    }

    private void ApplySettingsChrome()
    {
        if (_settingsSource?.CompositionTarget is not { } target) return;

        var handle = _settingsSource.Handle;
        var dark = _isDarkSettings == true ? 1 : 0;
        var highContrast = SystemParameters.HighContrast;
        var canvas = ((SolidColorBrush)FindResource("CanvasBg")).Color;
        var foreground = ((SolidColorBrush)FindResource("TextPrimary")).Color;
        var border = ((SolidColorBrush)FindResource("InputBorder")).Color;
        DwmSetWindowAttribute(handle, DwmImmersiveDarkMode, dark, sizeof(int));
        DwmSetWindowAttribute(handle, DwmWindowCornerPreference, DwmCornerRound, sizeof(int));
        DwmSetWindowAttribute(handle, DwmTextColor, highContrast ? -1 : ColorRef(foreground), sizeof(int));

        var glass = !highContrast && _systemAppearance?.AdvancedEffectsEnabled == true &&
            DwmSetWindowAttribute(handle, DwmSystemBackdrop, DwmBackdropAcrylic, sizeof(int)) == 0 &&
            DwmExtendFrameIntoClientArea(handle, new FrameMargins { Left = -1 }) == 0;
        DwmSetWindowAttribute(handle, DwmBorderColor, highContrast || glass && dark == 0 ? -1 : ColorRef(border), sizeof(int));
        DwmSetWindowAttribute(handle, DwmCaptionColor, highContrast || glass ? -1 : ColorRef(canvas), sizeof(int));
        if (glass)
        {
            Background = WpfBrushes.Transparent;
            target.BackgroundColor = Colors.Transparent;
        }
        else
        {
            DwmSetWindowAttribute(handle, DwmSystemBackdrop, DwmBackdropNone, sizeof(int));
            DwmExtendFrameIntoClientArea(handle, default);
            target.BackgroundColor = canvas;
            SetResourceReference(BackgroundProperty, "CanvasBg");
        }
    }

    private static int ColorRef(WpfColor color) => color.R | color.G << 8 | color.B << 16;

    private static void AnimateSettingsPage(FrameworkElement page)
    {
        if (!AllowSettingsMotion) return;

        var translation = new TranslateTransform();
        page.RenderTransform = translation;
        translation.BeginAnimation(TranslateTransform.YProperty, SettingsMotion(4, 0, 180));
        page.BeginAnimation(OpacityProperty, SettingsMotion(0.75, 1, 160));
    }

    private void OnSwitchPositionChanged(object sender, RoutedEventArgs e)
    {
        if (sender is not System.Windows.Controls.CheckBox toggle ||
            toggle.Template?.FindName("Knob", toggle) is not Ellipse thumb) return;

        var knob = thumb.RenderTransform as TranslateTransform;
        if (knob is null || knob.IsFrozen)
        {
            thumb.RenderTransform = knob = new TranslateTransform(knob?.X ?? 0, 0);
        }

        var from = knob.X;
        var to = toggle.IsChecked == true ? 18.0 : 0.0;
        knob.X = to;
        knob.BeginAnimation(TranslateTransform.XProperty, !_isInitializing && e.RoutedEvent != LoadedEvent && AllowSettingsMotion
            ? SettingsMotion(from, to, 150) : null);
    }

    private void SetPointerSheen(bool visible)
    {
        if (_sheenVisible == visible) return;
        _sheenVisible = visible;
        var from = PointerSheen.Opacity;
        var to = visible ? 1.0 : 0.0;
        PointerSheen.Opacity = to;
        PointerSheen.BeginAnimation(OpacityProperty, AllowSettingsMotion ? SettingsMotion(from, to, 180) : null);
    }

    private static DoubleAnimation SettingsMotion(double from, double to, int milliseconds) =>
        new(from, to, TimeSpan.FromMilliseconds(milliseconds))
        {
            FillBehavior = FillBehavior.Stop,
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }
        };
}
