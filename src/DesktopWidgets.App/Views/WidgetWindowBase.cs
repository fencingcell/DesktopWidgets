using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Media3D;
using System.Windows.Shapes;
using System.Windows.Shell;
using DesktopWidgets.App.Effects;
using DesktopWidgets.App.Services;
using DesktopWidgets.Core.Config;
using DesktopWidgets.Core.Layout;
using DesktopWidgets.Core.Services;
using DesktopWidgets.Win32.Windowing;
using Color = System.Windows.Media.Color;
using FormsScreen = System.Windows.Forms.Screen;

namespace DesktopWidgets.App.Views;

public abstract class WidgetWindowBase : Window
{
    private const int WmWindowPosChanging = 0x0046;
    private const int WmDeviceChange = 0x0219;
    private const double BackdropPadPixels = 26.0;

    private HwndSource? _hwndSource;
    private IntPtr _hwnd;
    private DesktopPinGuard? _pinGuard;
    private DesktopBackdropService? _backdropService;
    private Func<IReadOnlyList<WidgetRect>>? _siblingProvider;

    private GeneralConfig _general = new();
    private WidgetPlacement _placement = new();

    private bool _isDragging;
    private bool _isPointerDownForClick;
    private bool _isAutoHidden;
    private System.Windows.Point _dragStartScreenDip;
    private double _dragStartLeft;
    private double _dragStartTop;
    private double _lastReportedHeight;
    private double _lastVisibleHeight;
    private double? _activeTopAnimTarget;
    private int _topAnimGeneration;

    // GPU HLSL Liquid Glass Refraction Lens + Damped Spring Physics
    private System.Windows.Shapes.Rectangle? _lensBackdropRect;
    private ImageBrush? _lensBackdropBrush;
    private LiquidGlassLensEffect? _lensEffect;
    private RgbColor? _ambientGlowColor;
    private double _marginNormX = 0.08;
    private double _marginNormY = 0.12;
    private double _ambientGlowCenterX = 0.22;
    private double _ambientGlowCenterY = 0.50;
    private double _ambientGlowRadiusScale = 1.0;
    private double _ambientGlowStrengthScale = 1.0;

    // Fallback specular light overlays (used in SoftBlur / HeavyAcrylic modes or if shader unavailable)
    private Border? _hoverSurfaceLight;
    private Border? _hoverRimLight;
    private RadialGradientBrush? _surfaceSpotlightBrush;
    private RadialGradientBrush? _rimSpotlightBrush;

    private ScaleTransform? _cardScaleTransform;
    private TranslateTransform? _cardTranslateTransform;

    private DampedSpring _springMouseX = new(0.5);
    private DampedSpring _springMouseY = new(0.5);
    private DampedSpring _springHover = new(0.0);
    private DampedSpring _springPress = new(0.0);
    private DampedSpring _springScale = new(1.0);
    private DampedSpring _springPullX = new(0.0);
    private DampedSpring _springPullY = new(0.0);
    private bool _springLoopActive;
    private long _lastSpringTick;

    public static readonly DependencyProperty IsInteractiveControlProperty =
        DependencyProperty.RegisterAttached(
            "IsInteractiveControl",
            typeof(bool),
            typeof(WidgetWindowBase),
            new FrameworkPropertyMetadata(false, FrameworkPropertyMetadataOptions.Inherits));

    public static void SetIsInteractiveControl(DependencyObject element, bool value)
        => element.SetValue(IsInteractiveControlProperty, value);

    public static bool GetIsInteractiveControl(DependencyObject element)
        => (bool)element.GetValue(IsInteractiveControlProperty);

    public string WidgetId { get; }
    public bool IsUserDragging => _isDragging;
    public bool IsAutoHidden => _isAutoHidden;
    public double LastVisibleHeight => _lastVisibleHeight;
    public bool IsInteractiveActive => !_isAutoHidden && (_isDragging || _springLoopActive || IsMouseOver);

    public event Action<string, double, double>? PositionCommitted;
    public event Action<string, double>? CardHeightChanged;
    public event Action<string, bool>? AutoHiddenChanged;
    public event Action? DeviceHardwareChanged;

    protected virtual Border? CardBorderElement => FindName("CardRootBorder") as Border;
    protected virtual bool HasClickAction => false;
    protected virtual void OnCardClicked() { }
    protected virtual void OnHoverStateChanged(bool isHovered) { }

    protected WidgetWindowBase(string widgetId)
    {
        WidgetId = widgetId;
        WindowStartupLocation = WindowStartupLocation.Manual;
        WindowStyle = WindowStyle.None;
        ResizeMode = ResizeMode.NoResize;
        ShowInTaskbar = false;
        ShowActivated = false;
        Topmost = false;
        Background = System.Windows.Media.Brushes.Transparent;
        SizeToContent = SizeToContent.Height;
        Width = GeneralConfig.DefaultCardWidth;
        MinWidth = GeneralConfig.DefaultCardWidth;
        MaxWidth = GeneralConfig.DefaultCardWidth;
        UseLayoutRounding = true;
        SnapsToDevicePixels = true;

        WindowChrome.SetWindowChrome(this, new WindowChrome
        {
            CaptionHeight = 0,
            CornerRadius = new CornerRadius(0),
            GlassFrameThickness = new Thickness(-1),
            ResizeBorderThickness = new Thickness(0),
            UseAeroCaptionButtons = false
        });

        SourceInitialized += OnSourceInitialized;
        Loaded += OnLoaded;
        Closed += OnWindowClosed;
        SizeChanged += OnCardSizeChanged;
        LocationChanged += (_, _) => UpdateLensBackdropViewbox();
        MouseEnter += OnCardMouseEnter;
        MouseLeave += OnCardMouseLeave;
        MouseLeftButtonDown += OnCardMouseLeftButtonDown;
        MouseMove += OnCardMouseMove;
        MouseLeftButtonUp += OnCardMouseLeftButtonUp;
        MouseDoubleClick += OnCardMouseDoubleClick;
    }

    public void AttachServices(
        DesktopPinGuard pinGuard,
        DesktopBackdropService backdropService,
        Func<IReadOnlyList<WidgetRect>> siblingProvider)
    {
        _pinGuard = pinGuard;
        _backdropService = backdropService;
        _siblingProvider = siblingProvider;

        _backdropService.BackdropUpdated += OnBackdropSourceUpdated;
        if (_hwnd != IntPtr.Zero && !_isAutoHidden)
        {
            _pinGuard.Register(_hwnd);
        }
    }

    public void SetLensAmbientGlow(
        RgbColor? color,
        double centerX = 0.22,
        double centerY = 0.50,
        double radiusScale = 1.0,
        double strengthScale = 1.0)
    {
        _ambientGlowColor = color;
        _ambientGlowCenterX = Math.Clamp(centerX, 0.0, 1.0);
        _ambientGlowCenterY = Math.Clamp(centerY, 0.0, 1.0);
        _ambientGlowRadiusScale = Math.Clamp(radiusScale, 0.35, 2.5);
        _ambientGlowStrengthScale = Math.Clamp(strengthScale, 0.0, 1.5);
        SyncShaderUniforms();
    }

    public void ApplyPresentation(GeneralConfig general, WidgetPlacement placement)
    {
        _general = general;
        _placement = placement;

        Width = general.CardWidth;
        MinWidth = general.CardWidth;
        MaxWidth = general.CardWidth;

        var isEditMode = !general.LayoutLocked;
        Cursor = isEditMode
            ? System.Windows.Input.Cursors.SizeAll
            : (HasClickAction ? System.Windows.Input.Cursors.Hand : System.Windows.Input.Cursors.Arrow);

        UpdateEditBorder(isEditMode);
        UpdateLensVisualMode();

        if (_hwnd != IntPtr.Zero)
        {
            var clickThrough = _isAutoHidden || (_general.LayoutLocked && placement.ClickThroughWhenLocked);
            DesktopWindowHost.ApplyCornerAndThemeAttributes(_hwnd, general.Theme != WidgetTheme.LightFrost, general.BackdropMode);
            DesktopWindowHost.SetClickThrough(_hwnd, clickThrough);
            ApplyCurrentBackdrop(isDragging: false);
            DesktopWindowHost.SendToBottom(_hwnd);
        }
    }

    public void SetAutoHidden(bool hidden)
    {
        if (_isAutoHidden == hidden)
        {
            if (!hidden && IsLoaded && Visibility != Visibility.Visible)
            {
                RevealFromAutoHide();
            }
            return;
        }

        if (hidden)
        {
            if (ActualHeight > 20)
            {
                _lastVisibleHeight = ActualHeight;
            }

            _isAutoHidden = true;
            BeginAnimation(OpacityProperty, null);
            Opacity = 0;
            IsHitTestVisible = false;

            if (_hwnd != IntPtr.Zero)
            {
                _pinGuard?.Unregister(_hwnd);
                DesktopWindowHost.SetClickThrough(_hwnd, true);
            }

            if (IsVisible)
            {
                Visibility = Visibility.Hidden;
            }

            AutoHiddenChanged?.Invoke(WidgetId, true);
        }
        else
        {
            _isAutoHidden = false;
            RevealFromAutoHide();
            AutoHiddenChanged?.Invoke(WidgetId, false);
        }
    }

    private void RevealFromAutoHide()
    {
        IsHitTestVisible = true;
        if (!IsVisible)
        {
            Opacity = 0;
            Show();
        }
        else
        {
            Visibility = Visibility.Visible;
        }

        if (_hwnd != IntPtr.Zero)
        {
            var clickThrough = _general.LayoutLocked && _placement.ClickThroughWhenLocked;
            DesktopWindowHost.ApplyCornerAndThemeAttributes(_hwnd, _general.Theme != WidgetTheme.LightFrost, _general.BackdropMode);
            DesktopWindowHost.SetClickThrough(_hwnd, clickThrough);
            ApplyCurrentBackdrop(isDragging: false);
            DesktopWindowHost.SendToBottom(_hwnd);
            _pinGuard?.Register(_hwnd);
        }

        UpdateLensVisualMode();
        UpdateLensBackdropViewbox();

        var fromOpacity = Opacity;
        Opacity = 1.0;
        var fade = new DoubleAnimation(fromOpacity, 1.0, TimeSpan.FromMilliseconds(180))
        {
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut },
            FillBehavior = FillBehavior.Stop
        };
        fade.Completed += (_, _) =>
        {
            if (!_isAutoHidden)
            {
                Opacity = 1.0;
            }
        };
        BeginAnimation(OpacityProperty, fade);
    }

    public WidgetRect GetCurrentRect()
    {
        var height = ActualHeight > 1 ? ActualHeight : (_lastVisibleHeight > 1 ? _lastVisibleHeight : (Height > 1 ? Height : 120));
        return new WidgetRect(WidgetId, Left, Top, Width, height);
    }

    public WidgetRect GetLayoutRect(double fallbackHeight = 120)
    {
        var effectiveTop = _activeTopAnimTarget ?? Top;
        var height = !_isAutoHidden && ActualHeight > 1
            ? ActualHeight
            : (_lastVisibleHeight > 1
                ? _lastVisibleHeight
                : (ActualHeight > 1 ? ActualHeight : (Height > 1 ? Height : fallbackHeight)));
        return new WidgetRect(WidgetId, Left, effectiveTop, Width, height);
    }

    public void MoveClamped(double left, double top)
    {
        var (screens, primary) = GetScreenWorkAreasDip();
        var height = ActualHeight > 1 ? ActualHeight : (_lastVisibleHeight > 1 ? _lastVisibleHeight : 140);
        var (clampedL, clampedT) = WindowBoundsClamper.Clamp(left, top, Width, height, screens, primary);
        _topAnimGeneration++;
        _activeTopAnimTarget = null;
        BeginAnimation(TopProperty, null);
        Left = clampedL;
        Top = clampedT;
        UpdateLensBackdropViewbox();
    }

    /// <summary>
    /// Smoothly glides this card vertically out of the way (or back to rest / collapsed gap)
    /// with a liquid ease when a card above it dynamically grows, shrinks, or auto-hides.
    /// </summary>
    public void AnimateTopTo(double targetTop)
    {
        if (_activeTopAnimTarget.HasValue && Math.Abs(_activeTopAnimTarget.Value - targetTop) < 0.5)
        {
            return;
        }
        if (!_activeTopAnimTarget.HasValue && Math.Abs(Top - targetTop) < 0.5)
        {
            return;
        }

        var fromTop = Top;
        var gen = ++_topAnimGeneration;
        _activeTopAnimTarget = targetTop;

        // Set local base value to targetTop first so FillBehavior.Stop never snaps back to an older value.
        Top = targetTop;
        var anim = new DoubleAnimation(fromTop, targetTop, TimeSpan.FromMilliseconds(240))
        {
            EasingFunction = new BackEase { EasingMode = EasingMode.EaseOut, Amplitude = 0.18 },
            FillBehavior = FillBehavior.Stop
        };
        anim.Completed += (_, _) =>
        {
            if (_topAnimGeneration != gen) return;
            _activeTopAnimTarget = null;
            Top = targetTop;
            UpdateLensBackdropViewbox();
        };
        BeginAnimation(TopProperty, anim);
    }

    private void OnSourceInitialized(object? sender, EventArgs e)
    {
        _hwnd = new WindowInteropHelper(this).Handle;
        _hwndSource = HwndSource.FromHwnd(_hwnd);
        _hwndSource?.AddHook(WndProcHook);

        var clickThrough = _isAutoHidden || (_general.LayoutLocked && _placement.ClickThroughWhenLocked);
        DesktopWindowHost.ApplyDesktopStyle(_hwnd, clickThrough, _general.Theme != WidgetTheme.LightFrost, _general.BackdropMode);
        ApplyCurrentBackdrop(isDragging: false);
        if (!_isAutoHidden)
        {
            _pinGuard?.Register(_hwnd);
        }
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        InstallLiquidGlassLayers();
        UpdateEditBorder(!_general.LayoutLocked);
        UpdateLensVisualMode();
        UpdateLensBackdropViewbox();

        _lastReportedHeight = ActualHeight;
        if (!_isAutoHidden && ActualHeight > 20)
        {
            _lastVisibleHeight = ActualHeight;
            CardHeightChanged?.Invoke(WidgetId, ActualHeight);
        }
        if (_hwnd != IntPtr.Zero)
        {
            DesktopWindowHost.SendToBottom(_hwnd);
        }
    }

    private void OnCardSizeChanged(object sender, SizeChangedEventArgs e)
    {
        SyncShaderUniforms();
        UpdateLensBackdropViewbox();

        if (_isAutoHidden) return;

        if (e.NewSize.Height > 20)
        {
            _lastVisibleHeight = e.NewSize.Height;
        }

        if (IsLoaded && Math.Abs(e.NewSize.Height - _lastReportedHeight) >= 2.0)
        {
            _lastReportedHeight = e.NewSize.Height;
            CardHeightChanged?.Invoke(WidgetId, e.NewSize.Height);
        }
    }

    private void InstallLiquidGlassLayers()
    {
        if (_cardScaleTransform is not null) return;

        var cardBorder = CardBorderElement;
        if (cardBorder?.Child is not Grid rootGrid) return;

        // Spring-driven elastic hover pull + press squash transform group.
        cardBorder.RenderTransformOrigin = new System.Windows.Point(0.5, 0.5);
        _cardScaleTransform = new ScaleTransform(1.0, 1.0);
        _cardTranslateTransform = new TranslateTransform(0.0, 0.0);
        var group = new TransformGroup();
        group.Children.Add(_cardScaleTransform);
        group.Children.Add(_cardTranslateTransform);
        cardBorder.RenderTransform = group;

        // 1) True GPU HLSL Liquid Glass Refraction Lens layer (renders behind card UI content).
        if (LiquidGlassLensEffect.IsSupported)
        {
            _lensEffect = new LiquidGlassLensEffect();
            _lensBackdropBrush = new ImageBrush
            {
                Stretch = Stretch.Fill,
                ViewboxUnits = BrushMappingMode.RelativeToBoundingBox
            };
            RenderOptions.SetBitmapScalingMode(_lensBackdropBrush, BitmapScalingMode.Linear);

            _lensBackdropRect = new System.Windows.Shapes.Rectangle
            {
                Fill = _lensBackdropBrush,
                Effect = _lensEffect,
                IsHitTestVisible = false,
                Margin = new Thickness(0),
                Visibility = Visibility.Collapsed
            };
            System.Windows.Controls.Panel.SetZIndex(_lensBackdropRect, -20);
            rootGrid.Children.Insert(0, _lensBackdropRect);
        }

        // 2) Fallback WPF cursor spotlight + rim highlight (active when SoftBlur / HeavyAcrylic or no wallpaper source).
        _surfaceSpotlightBrush = new RadialGradientBrush
        {
            Center = new System.Windows.Point(0.5, 0.5),
            GradientOrigin = new System.Windows.Point(0.5, 0.5),
            RadiusX = 0.52,
            RadiusY = 0.70
        };
        _surfaceSpotlightBrush.GradientStops.Add(new GradientStop(Color.FromArgb(0x46, 255, 255, 255), 0.0));
        _surfaceSpotlightBrush.GradientStops.Add(new GradientStop(Color.FromArgb(0x1E, 165, 224, 255), 0.44));
        _surfaceSpotlightBrush.GradientStops.Add(new GradientStop(Color.FromArgb(0x00, 255, 255, 255), 1.0));

        _hoverSurfaceLight = new Border
        {
            Background = _surfaceSpotlightBrush,
            IsHitTestVisible = false,
            Opacity = 0.0
        };
        _hoverSurfaceLight.SetResourceReference(Border.CornerRadiusProperty, "CardInnerCornerRadius");
        System.Windows.Controls.Panel.SetZIndex(_hoverSurfaceLight, 90);
        rootGrid.Children.Add(_hoverSurfaceLight);

        _rimSpotlightBrush = new RadialGradientBrush
        {
            Center = new System.Windows.Point(0.5, 0.5),
            GradientOrigin = new System.Windows.Point(0.5, 0.5),
            RadiusX = 0.48,
            RadiusY = 0.68
        };
        _rimSpotlightBrush.GradientStops.Add(new GradientStop(Color.FromArgb(0xFA, 255, 255, 255), 0.0));
        _rimSpotlightBrush.GradientStops.Add(new GradientStop(Color.FromArgb(0x88, 175, 232, 255), 0.48));
        _rimSpotlightBrush.GradientStops.Add(new GradientStop(Color.FromArgb(0x00, 255, 255, 255), 1.0));

        _hoverRimLight = new Border
        {
            BorderBrush = _rimSpotlightBrush,
            BorderThickness = new Thickness(1.6),
            Margin = new Thickness(-1.3),
            IsHitTestVisible = false,
            Opacity = 0.0
        };
        _hoverRimLight.SetResourceReference(Border.CornerRadiusProperty, "CardCornerRadius");
        System.Windows.Controls.Panel.SetZIndex(_hoverRimLight, 95);
        rootGrid.Children.Add(_hoverRimLight);
    }

    private void OnBackdropSourceUpdated()
    {
        UpdateLensVisualMode();
        UpdateLensBackdropViewbox();
    }

    private bool IsGpuLensActive()
        => _general.BackdropMode == GlassBackdropMode.CrystalLiquid &&
           _lensBackdropRect is not null &&
           _lensEffect is not null &&
           _backdropService is { HasValidBackdrop: true };

    private void UpdateLensVisualMode()
    {
        var border = CardBorderElement;
        if (border is null) return;

        if (IsGpuLensActive() && _lensBackdropRect is not null && _lensBackdropBrush is not null)
        {
            _lensBackdropBrush.ImageSource = _backdropService!.CurrentSource;
            _lensBackdropRect.Visibility = Visibility.Visible;
            // Let the GPU HLSL shader render the entire refracted glass lens + SDF rim cleanly!
            border.Background = System.Windows.Media.Brushes.Transparent;
            border.BorderThickness = new Thickness(0);
            SyncShaderUniforms();
        }
        else
        {
            if (_lensBackdropRect is not null)
            {
                _lensBackdropRect.Visibility = Visibility.Collapsed;
            }
            border.SetResourceReference(Border.BackgroundProperty, "CardSurfaceBrush");
            border.BorderThickness = new Thickness(1.3);
            UpdateEditBorder(!_general.LayoutLocked);
        }
    }

    private void UpdateLensBackdropViewbox()
    {
        if (!IsGpuLensActive() || _lensBackdropBrush is null || _backdropService is null) return;
        if (ActualWidth < 8 || ActualHeight < 8) return;

        var source = PresentationSource.FromVisual(this);
        var toDevice = source?.CompositionTarget?.TransformToDevice ?? Matrix.Identity;

        var topLeftPx = toDevice.Transform(new System.Windows.Point(Left, Top));
        var sizePx = toDevice.Transform(new System.Windows.Point(Left + ActualWidth, Top + ActualHeight));
        var cardW = Math.Max(1.0, sizePx.X - topLeftPx.X);
        var cardH = Math.Max(1.0, sizePx.Y - topLeftPx.Y);

        var pad = BackdropPadPixels;
        var bx = _backdropService.OriginX;
        var by = _backdropService.OriginY;
        var bw = Math.Max(1.0, _backdropService.PixelWidth);
        var bh = Math.Max(1.0, _backdropService.PixelHeight);

        var vx = (topLeftPx.X - pad - bx) / bw;
        var vy = (topLeftPx.Y - pad - by) / bh;
        var vw = (cardW + 2.0 * pad) / bw;
        var vh = (cardH + 2.0 * pad) / bh;

        // Clamp safely inside [0,1]
        vx = Math.Clamp(vx, 0.0, 0.99);
        vy = Math.Clamp(vy, 0.0, 0.99);
        vw = Math.Clamp(vw, 0.01, 1.0 - vx);
        vh = Math.Clamp(vh, 0.01, 1.0 - vy);

        _lensBackdropBrush.Viewbox = new Rect(vx, vy, vw, vh);

        _marginNormX = Math.Clamp(pad / (cardW + 2.0 * pad), 0.02, 0.25);
        _marginNormY = Math.Clamp(pad / (cardH + 2.0 * pad), 0.02, 0.25);

        SyncShaderUniforms();
    }

    private void SyncShaderUniforms()
    {
        if (_lensEffect is null) return;

        var w = Math.Max(16.0, ActualWidth > 1 ? ActualWidth : Width);
        var h = Math.Max(16.0, ActualHeight > 1 ? ActualHeight : 120);
        _lensEffect.CardGeom = new Point4D(w, h, 20.0, 22.0);

        _lensEffect.PointerState = new Point4D(
            Math.Clamp(_springMouseX.Value, 0.0, 1.0),
            Math.Clamp(_springMouseY.Value, 0.0, 1.0),
            Math.Clamp(_springHover.Value, 0.0, 1.2),
            Math.Clamp(_springPress.Value, 0.0, 1.2));

        var isLight = _general.Theme == WidgetTheme.LightFrost ? 1.0 : 0.0;
        var tintOpacity = _general.Theme == WidgetTheme.LiquidGlass
            ? Math.Clamp(_general.Opacity, 0.0, 0.70)
            : Math.Clamp(_general.Opacity + 0.12, 0.08, 0.85);

        // Refraction scale (Snell rim bend in px) + RGB chromatic aberration intensity
        _lensEffect.OpticalParams = new Point4D(18.0, 0.24, tintOpacity, isLight);

        var r = _ambientGlowColor?.R / 255.0 ?? 0.0;
        var g = _ambientGlowColor?.G / 255.0 ?? 0.0;
        var b = _ambientGlowColor?.B / 255.0 ?? 0.0;
        var ambStrength = _ambientGlowColor.HasValue ? 1.0 : 0.0;
        var isEdit = _general.LayoutLocked ? 0.0 : 1.0;

        _lensEffect.MarginAndGlowA = new Point4D(_marginNormX, _marginNormY, r, g);
        _lensEffect.GlowAndState = new Point4D(b, ambStrength, isEdit, 0.0);
        _lensEffect.GlowLayout = new Point4D(
            _ambientGlowCenterX,
            _ambientGlowCenterY,
            _ambientGlowRadiusScale,
            _ambientGlowStrengthScale);
    }

    private void EnsureSpringLoopRunning()
    {
        if (_springLoopActive) return;
        _springLoopActive = true;
        _lastSpringTick = Stopwatch.GetTimestamp();
        CompositionTarget.Rendering += OnSpringFrame;
    }

    private void OnSpringFrame(object? sender, EventArgs e)
    {
        var now = Stopwatch.GetTimestamp();
        var dt = (double)(now - _lastSpringTick) / Stopwatch.Frequency;
        _lastSpringTick = now;

        _springMouseX.Step(dt, stiffness: 190, damping: 18);
        _springMouseY.Step(dt, stiffness: 190, damping: 18);
        _springHover.Step(dt, stiffness: 210, damping: 20);
        _springPress.Step(dt, stiffness: 320, damping: 22);
        _springScale.Step(dt, stiffness: 280, damping: 19);
        _springPullX.Step(dt, stiffness: 180, damping: 17);
        _springPullY.Step(dt, stiffness: 180, damping: 17);

        if (_cardScaleTransform is not null)
        {
            _cardScaleTransform.ScaleX = _springScale.Value;
            _cardScaleTransform.ScaleY = _springScale.Value;
        }
        if (_cardTranslateTransform is not null)
        {
            _cardTranslateTransform.X = _springPullX.Value;
            _cardTranslateTransform.Y = _springPullY.Value;
        }

        if (IsGpuLensActive())
        {
            SyncShaderUniforms();
            if (_hoverSurfaceLight is not null) _hoverSurfaceLight.Opacity = 0.0;
            if (_hoverRimLight is not null) _hoverRimLight.Opacity = 0.0;
        }
        else if (_surfaceSpotlightBrush is not null && _rimSpotlightBrush is not null &&
                 _hoverSurfaceLight is not null && _hoverRimLight is not null)
        {
            var pt = new System.Windows.Point(
                Math.Clamp(_springMouseX.Value, 0.0, 1.0),
                Math.Clamp(_springMouseY.Value, 0.0, 1.0));
            _surfaceSpotlightBrush.Center = pt;
            _surfaceSpotlightBrush.GradientOrigin = pt;
            _rimSpotlightBrush.Center = pt;
            _rimSpotlightBrush.GradientOrigin = pt;
            var op = Math.Clamp(_springHover.Value, 0.0, 1.0);
            _hoverSurfaceLight.Opacity = op;
            _hoverRimLight.Opacity = op;
        }

        if (_springMouseX.IsAtRest() && _springMouseY.IsAtRest() &&
            _springHover.IsAtRest() && _springPress.IsAtRest() &&
            _springScale.IsAtRest() && _springPullX.IsAtRest() && _springPullY.IsAtRest())
        {
            CompositionTarget.Rendering -= OnSpringFrame;
            _springLoopActive = false;
        }
    }

    private void OnWindowClosed(object? sender, EventArgs e)
    {
        if (_springLoopActive)
        {
            CompositionTarget.Rendering -= OnSpringFrame;
            _springLoopActive = false;
        }
        if (_backdropService is not null)
        {
            _backdropService.BackdropUpdated -= OnBackdropSourceUpdated;
        }
        if (_hwnd != IntPtr.Zero)
        {
            _pinGuard?.Unregister(_hwnd);
        }
        if (_hwndSource is not null)
        {
            _hwndSource.RemoveHook(WndProcHook);
            _hwndSource = null;
        }
    }

    private IntPtr WndProcHook(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg == WmWindowPosChanging)
        {
            DesktopWindowHost.HandleWmWindowPosChanging(lParam);
        }
        else if (msg == WmDeviceChange)
        {
            DeviceHardwareChanged?.Invoke();
        }

        return IntPtr.Zero;
    }

    private void OnCardMouseEnter(object sender, System.Windows.Input.MouseEventArgs e)
    {
        var (nx, ny) = NormalizePointer(e.GetPosition(this));
        _springMouseX.SnapTo(nx);
        _springMouseY.SnapTo(ny);
        _springHover.Target = 1.0;
        _springScale.Target = 1.012;
        UpdateElasticPull(nx, ny);
        EnsureSpringLoopRunning();
        OnHoverStateChanged(true);
    }

    private void OnCardMouseLeave(object sender, System.Windows.Input.MouseEventArgs e)
    {
        _springHover.Target = 0.0;
        _springPress.Target = 0.0;
        _springScale.Target = 1.0;
        _springPullX.Target = 0.0;
        _springPullY.Target = 0.0;
        _isPointerDownForClick = false;
        EnsureSpringLoopRunning();
        OnHoverStateChanged(false);
    }

    private void OnCardMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.OriginalSource is DependencyObject dep && IsInsideInteractiveControl(dep))
        {
            return;
        }

        if (_general.LayoutLocked)
        {
            if (HasClickAction)
            {
                _isPointerDownForClick = true;
                _dragStartScreenDip = GetCursorScreenDip(e);
                _springPress.Target = 1.0;
                _springScale.Target = 0.974;
                EnsureSpringLoopRunning();
                CaptureMouse();
                e.Handled = true;
            }
            return;
        }

        _isDragging = true;
        _dragStartScreenDip = GetCursorScreenDip(e);
        _dragStartLeft = Left;
        _dragStartTop = Top;
        _springPullX.Target = 0.0;
        _springPullY.Target = 0.0;
        _springScale.Target = 1.015;
        EnsureSpringLoopRunning();
        CaptureMouse();
        ApplyCurrentBackdrop(isDragging: true);
        e.Handled = true;
    }

    private void OnCardMouseMove(object sender, System.Windows.Input.MouseEventArgs e)
    {
        var (nx, ny) = NormalizePointer(e.GetPosition(this));
        _springMouseX.Target = nx;
        _springMouseY.Target = ny;
        if (!_isDragging)
        {
            UpdateElasticPull(nx, ny);
        }
        EnsureSpringLoopRunning();

        if (!_isDragging) return;

        var current = GetCursorScreenDip(e);
        var rawLeft = _dragStartLeft + (current.X - _dragStartScreenDip.X);
        var rawTop = _dragStartTop + (current.Y - _dragStartScreenDip.Y);

        var height = ActualHeight > 1 ? ActualHeight : 120;
        var moving = new WidgetRect(WidgetId, rawLeft, rawTop, Width, height);
        var others = _siblingProvider?.Invoke() ?? [];
        var snapped = SnapAlignmentCalculator.Snap(moving, others);

        var (screens, primary) = GetScreenWorkAreasDip();
        var (clampedL, clampedT) = WindowBoundsClamper.Clamp(snapped.Left, snapped.Top, Width, height, screens, primary);
        _topAnimGeneration++;
        _activeTopAnimTarget = null;
        BeginAnimation(TopProperty, null);
        Left = clampedL;
        Top = clampedT;
        UpdateLensBackdropViewbox();
    }

    private void OnCardMouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (_isPointerDownForClick)
        {
            _isPointerDownForClick = false;
            ReleaseMouseCapture();
            _springPress.Target = 0.0;
            _springScale.Target = IsMouseOver ? 1.012 : 1.0;
            EnsureSpringLoopRunning();

            var current = GetCursorScreenDip(e);
            var dx = current.X - _dragStartScreenDip.X;
            var dy = current.Y - _dragStartScreenDip.Y;
            var dist = Math.Sqrt(dx * dx + dy * dy);
            if (dist <= 6.0 && HasClickAction)
            {
                OnCardClicked();
            }

            if (_hwnd != IntPtr.Zero) DesktopWindowHost.SendToBottom(_hwnd);
            e.Handled = true;
            return;
        }

        if (!_isDragging) return;

        _isDragging = false;
        ReleaseMouseCapture();
        _springScale.Target = IsMouseOver ? 1.012 : 1.0;
        EnsureSpringLoopRunning();
        ApplyCurrentBackdrop(isDragging: false);
        if (_hwnd != IntPtr.Zero)
        {
            DesktopWindowHost.SendToBottom(_hwnd);
        }

        PositionCommitted?.Invoke(WidgetId, Math.Round(Left), Math.Round(Top));
        e.Handled = true;
    }

    private void OnCardMouseDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (e.OriginalSource is DependencyObject dep && IsInsideInteractiveControl(dep))
        {
            return;
        }

        if (!_general.LayoutLocked && HasClickAction)
        {
            OnCardClicked();
            e.Handled = true;
        }
    }

    private (double Nx, double Ny) NormalizePointer(System.Windows.Point localPos)
    {
        var w = Math.Max(1.0, ActualWidth);
        var h = Math.Max(1.0, ActualHeight);
        return (Math.Clamp(localPos.X / w, 0.0, 1.0), Math.Clamp(localPos.Y / h, 0.0, 1.0));
    }

    private void UpdateElasticPull(double nx, double ny)
    {
        // Subtle Apple Liquid Glass magnetic elasticity toward cursor (±3px).
        _springPullX.Target = (nx - 0.5) * 5.0;
        _springPullY.Target = (ny - 0.5) * 4.0;
    }

    private void UpdateEditBorder(bool isEditMode)
    {
        var border = CardBorderElement;
        if (border is null) return;

        if (!IsGpuLensActive())
        {
            border.SetResourceReference(
                Border.BorderBrushProperty,
                isEditMode ? "EditBorderBrush" : "CardBorderBrush");
        }
        SyncShaderUniforms();
    }

    private void ApplyCurrentBackdrop(bool isDragging)
    {
        if (_hwnd == IntPtr.Zero) return;
        var (a, r, g, b) = ThemeManager.GetBackdropTint(_general);
        DesktopWindowHost.ApplyBackdrop(_hwnd, _general.BackdropMode, a, r, g, b, isDragging);
    }

    private System.Windows.Point GetCursorScreenDip(System.Windows.Input.MouseEventArgs e)
    {
        var pt = PointToScreen(e.GetPosition(this));
        var source = PresentationSource.FromVisual(this);
        if (source?.CompositionTarget is not null)
        {
            return source.CompositionTarget.TransformFromDevice.Transform(pt);
        }
        return pt;
    }

    public (IReadOnlyList<ScreenRect> Screens, ScreenRect Primary) GetScreenWorkAreasDip()
    {
        var source = PresentationSource.FromVisual(this);
        var transform = source?.CompositionTarget?.TransformFromDevice ?? Matrix.Identity;

        var list = new List<ScreenRect>();
        var primary = new ScreenRect(0, 0, SystemParameters.WorkArea.Width, SystemParameters.WorkArea.Height);

        foreach (var s in FormsScreen.AllScreens)
        {
            var wa = s.WorkingArea;
            var tl = transform.Transform(new System.Windows.Point(wa.Left, wa.Top));
            var br = transform.Transform(new System.Windows.Point(wa.Right, wa.Bottom));
            var rect = new ScreenRect(tl.X, tl.Y, Math.Max(200, br.X - tl.X), Math.Max(200, br.Y - tl.Y));
            list.Add(rect);
            if (s.Primary)
            {
                primary = rect;
            }
        }

        return (list, primary);
    }

    private static bool IsInsideInteractiveControl(DependencyObject? current)
    {
        while (current is not null)
        {
            if (current is System.Windows.Controls.Primitives.ButtonBase or
                System.Windows.Controls.Slider or
                System.Windows.Controls.Primitives.Thumb or
                System.Windows.Controls.Primitives.ScrollBar)
            {
                return true;
            }
            if (GetIsInteractiveControl(current))
            {
                return true;
            }
            current = VisualTreeHelper.GetParent(current);
        }
        return false;
    }
}
