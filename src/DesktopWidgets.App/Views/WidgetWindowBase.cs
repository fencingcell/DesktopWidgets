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

public abstract class WidgetWindowBase : Window, IBackdropTarget
{
    private const int WmWindowPosChanging = 0x0046;
    private const int WmDeviceChange = 0x0219;

    private HwndSource? _hwndSource;
    private IntPtr _hwnd;
    private IntPtr _displayRegistration;
    internal event Action<bool>? DisplayOffChanged;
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
    private double? _activeColumnLeftTarget;
    private int _topAnimGeneration;
    private int _opacityAnimGeneration;
    private DampedSpring _springExpand = new(0.0);
    private bool _horizontalMorphActive;
    private bool _isExpandingTarget;
    private bool _hwndWidenedForMorph;
    private double _targetDetailWidth;
    private double _requestedDetailWidth;
    private double _collapsedBaseLeft;
    private bool _hasCollapsedBaseLeft;
    private double _expandedWindowLeft;
    private bool _expandedToLeft;
    private double _currentVisibleCardWidth;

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
    internal IntPtr WindowHandle => _hwnd;
    internal bool IsReflowing => _activeTopAnimTarget.HasValue || _horizontalMorphActive;
    internal bool IsOccluded { get; private set; }
    internal bool NeedsBackdrop => IsVisible && !_isAutoHidden && !IsOccluded && _lensEffect is not null;
    bool IBackdropTarget.NeedsBackdrop => NeedsBackdrop;
    bool IBackdropTarget.IsBackdropMoving => IsUserDragging || IsReflowing;
    BackdropSample? IBackdropTarget.GetBackdropSample() => GetBackdropSample();

    internal void SetOccluded(bool covered)
    {
        if (IsOccluded == covered) return;
        IsOccluded = covered;
        if (!covered)
        {
            UpdateLensBackdropViewbox();
        }
    }

    public bool IsUserDragging => _isDragging;
    public bool IsAutoHidden => _isAutoHidden;
    public double LastVisibleHeight => _lastVisibleHeight;
    public double AnchorLeft => (IsHorizontallyExpanded || _horizontalMorphActive || _hwndWidenedForMorph) && _hasCollapsedBaseLeft
        ? _collapsedBaseLeft
        : Left;
    protected double BaseCardWidth => _general.CardWidth;
    protected bool IsHorizontallyExpanded => _isExpandingTarget && _targetDetailWidth > 0.5;
    protected bool HasHorizontalExpansionVisual => _isExpandingTarget || _horizontalMorphActive || _hwndWidenedForMorph;
    protected bool ExpandedToLeft => _expandedToLeft;
    protected double ExpandedDetailWidth => _targetDetailWidth;
    public bool IsInteractiveActive => !_isAutoHidden && (_isDragging || _springLoopActive || _horizontalMorphActive || IsMouseOver);

    public event Action<string, double, double>? PositionCommitted;
    public event Action<string, double>? CardHeightChanged;
    public event Action<string, bool>? AutoHiddenChanged;
    public event Action? DeviceHardwareChanged;

    protected virtual Border? CardBorderElement => FindName("CardRootBorder") as Border;
    protected virtual bool HasClickAction => false;
    protected virtual bool AllowDrag => true;
    protected virtual bool UsesUniformCardWidth => true;
    protected virtual void OnCardClicked() { }
    protected virtual void OnHoverStateChanged(bool isHovered) { }
    protected virtual void OnBeforeDragStart() { }
    protected virtual void OnHorizontalMorphProgress(double progress, bool expandsToLeft, double baseWidth, double maxDetailWidth) { }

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

        if (_isExpandingTarget && _requestedDetailWidth > 0.5)
        {
            var baseLeft = _hasCollapsedBaseLeft ? _collapsedBaseLeft : Left;
            var res = HorizontalExpandLayout.ComputeExpandedBounds(
                baseLeft,
                general.CardWidth,
                _requestedDetailWidth,
                ResolveCurrentScreenWorkArea());
            _targetDetailWidth = res.DetailWidth;
            _expandedWindowLeft = res.ExpandedLeft;
            _expandedToLeft = res.ExpandsToLeft;
            _horizontalMorphActive = false;
            _springExpand.SnapTo(1.0);
            _currentVisibleCardWidth = res.ExpandedWidth;
            _hwndWidenedForMorph = false;
            ResetCardBorderMorphOverrides();
            OnHorizontalMorphProgress(1.0, res.ExpandsToLeft, general.CardWidth, res.DetailWidth);
            ApplyWindowBoundsAtomic(res.ExpandedLeft, res.ExpandedWidth);
        }
        else
        {
            var restoreLeft = (_horizontalMorphActive || _hwndWidenedForMorph) && _hasCollapsedBaseLeft;
            _horizontalMorphActive = false;
            _isExpandingTarget = false;
            _springExpand.SnapTo(0.0);
            _targetDetailWidth = 0;
            _requestedDetailWidth = 0;
            _currentVisibleCardWidth = 0;
            _hwndWidenedForMorph = false;
            _expandedToLeft = false;
            ResetCardBorderMorphOverrides();
            if (restoreLeft)
            {
                ApplyWindowBoundsAtomic(_collapsedBaseLeft, general.CardWidth);
            }
            else if (UsesUniformCardWidth)
            {
                Width = general.CardWidth;
                MinWidth = general.CardWidth;
                MaxWidth = general.CardWidth;
            }
            OnHorizontalMorphProgress(0.0, false, general.CardWidth, 0);
        }

        var isEditMode = !general.LayoutLocked && AllowDrag;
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

    internal void SyncFixedBounds(double left, double top, double width, double height)
    {
        var w = Math.Max(120.0, Math.Round(width));
        var h = Math.Max(80.0, Math.Round(height));
        var l = Math.Round(left);
        var t = Math.Round(top);

        MinWidth = 0;
        MaxWidth = double.PositiveInfinity;
        MinHeight = 0;
        MaxHeight = double.PositiveInfinity;
        Width = w;
        Height = h;
        MinWidth = w;
        MaxWidth = w;
        MinHeight = h;
        MaxHeight = h;
        Left = l;
        Top = t;

        if (_hwnd != IntPtr.Zero && PresentationSource.FromVisual(this)?.CompositionTarget is { } target)
        {
            var m = target.TransformToDevice;
            var tl = m.Transform(new System.Windows.Point(l, t));
            DesktopWindowHost.SetWindowBounds(
                _hwnd,
                (int)Math.Round(tl.X),
                (int)Math.Round(tl.Y),
                Math.Max(1, (int)Math.Round(w * m.M11)),
                Math.Max(1, (int)Math.Round(h * m.M22)));
        }

        UpdateLensBackdropViewbox();
    }

    protected void SetHorizontalExpansion(
        bool expanded,
        double desiredDetailWidth = HorizontalExpandLayout.DefaultDetailPaneWidth,
        bool animate = true)
    {
        var canAnimate = animate && IsLoaded && IsVisible && !_isAutoHidden && _hwnd != IntPtr.Zero;
        var usePreallocatedCanvas = canAnimate && _general.BackdropMode == GlassBackdropMode.CrystalLiquid && CardBorderElement is not null;

        if (expanded)
        {
            // Already cleanly settled at the requested expanded width -> nothing to re-animate.
            if (_isExpandingTarget &&
                !_horizontalMorphActive &&
                Math.Abs(_springExpand.Value - 1.0) < 0.001 &&
                Math.Abs(_requestedDetailWidth - Math.Max(0, desiredDetailWidth)) < 0.5)
            {
                return;
            }

            if (!_hasCollapsedBaseLeft || (!_isExpandingTarget && !_horizontalMorphActive && !_hwndWidenedForMorph))
            {
                _collapsedBaseLeft = Left;
                _hasCollapsedBaseLeft = true;
            }

            _requestedDetailWidth = Math.Max(0, desiredDetailWidth);
            var res = HorizontalExpandLayout.ComputeExpandedBounds(
                _collapsedBaseLeft,
                _general.CardWidth,
                _requestedDetailWidth,
                ResolveCurrentScreenWorkArea());

            _targetDetailWidth = res.DetailWidth;
            _expandedWindowLeft = res.ExpandedLeft;
            _expandedToLeft = res.ExpandsToLeft;
            _isExpandingTarget = res.DetailWidth > 0.5;

            if (!_isExpandingTarget)
            {
                SnapHorizontalCollapsed();
                return;
            }

            if (!canAnimate)
            {
                _horizontalMorphActive = false;
                _hwndWidenedForMorph = false;
                _springExpand.SnapTo(1.0);
                _currentVisibleCardWidth = res.ExpandedWidth;
                ResetCardBorderMorphOverrides();
                OnHorizontalMorphProgress(1.0, res.ExpandsToLeft, _general.CardWidth, res.DetailWidth);
                ApplyWindowBoundsAtomic(res.ExpandedLeft, res.ExpandedWidth);
                _backdropService?.Invalidate();
                SyncShaderUniforms();
                UpdateLensBackdropViewbox();
                return;
            }

            var currentP = Math.Clamp(_springExpand.Value, 0.0, 1.0);
            var startVisW = _general.CardWidth + _targetDetailWidth * currentP;
            _currentVisibleCardWidth = startVisW;

            if (usePreallocatedCanvas && CardBorderElement is { } border)
            {
                border.HorizontalAlignment = _expandedToLeft ? System.Windows.HorizontalAlignment.Right : System.Windows.HorizontalAlignment.Left;
                border.Width = startVisW;
                OnHorizontalMorphProgress(currentP, _expandedToLeft, _general.CardWidth, _targetDetailWidth);

                if (!_hwndWidenedForMorph || Math.Abs(Width - res.ExpandedWidth) > 0.5 || Math.Abs(Left - res.ExpandedLeft) > 0.5)
                {
                    _hwndWidenedForMorph = true;
                    ApplyWindowBoundsAtomic(res.ExpandedLeft, res.ExpandedWidth);
                }
            }
            else
            {
                _hwndWidenedForMorph = false;
                ResetCardBorderMorphOverrides();
                OnHorizontalMorphProgress(currentP, _expandedToLeft, _general.CardWidth, _targetDetailWidth);
            }

            _springExpand.Target = 1.0;
            _horizontalMorphActive = true;
            _backdropService?.Invalidate();
            SyncShaderUniforms();
            UpdateLensBackdropViewbox();
            EnsureSpringLoopRunning();
            return;
        }

        // Collapsing
        if (!_isExpandingTarget && !_horizontalMorphActive && !_hwndWidenedForMorph && _springExpand.Value <= 0.001)
        {
            OnHorizontalMorphProgress(0.0, false, _general.CardWidth, 0);
            return;
        }

        _isExpandingTarget = false;

        if (!canAnimate || _targetDetailWidth <= 0.5)
        {
            SnapHorizontalCollapsed();
            return;
        }

        var currentCollapseP = Math.Clamp(_springExpand.Value, 0.0, 1.0);
        var currentCollapseW = _general.CardWidth + _targetDetailWidth * currentCollapseP;
        _currentVisibleCardWidth = currentCollapseW;

        if (usePreallocatedCanvas && CardBorderElement is { } collapseBorder)
        {
            collapseBorder.HorizontalAlignment = _expandedToLeft ? System.Windows.HorizontalAlignment.Right : System.Windows.HorizontalAlignment.Left;
            collapseBorder.Width = currentCollapseW;
            _hwndWidenedForMorph = true;
        }
        else
        {
            _hwndWidenedForMorph = false;
            ResetCardBorderMorphOverrides();
        }

        _springExpand.Target = 0.0;
        _horizontalMorphActive = true;
        _backdropService?.Invalidate();
        EnsureSpringLoopRunning();
    }

    private void SnapHorizontalCollapsed()
    {
        var rawBaseLeft = _hasCollapsedBaseLeft
            ? _collapsedBaseLeft
            : (_expandedToLeft ? Left + _targetDetailWidth : Left);
        var (screens, primary) = GetScreenWorkAreasDip();
        var height = ActualHeight > 1 ? ActualHeight : (_lastVisibleHeight > 1 ? _lastVisibleHeight : 140);
        var (clampedBaseLeft, _) = WindowBoundsClamper.Clamp(rawBaseLeft, Top, _general.CardWidth, height, screens, primary);

        _horizontalMorphActive = false;
        _isExpandingTarget = false;
        _hwndWidenedForMorph = false;
        _springExpand.SnapTo(0.0);
        _targetDetailWidth = 0;
        _requestedDetailWidth = 0;
        _currentVisibleCardWidth = 0;
        _expandedToLeft = false;
        _collapsedBaseLeft = clampedBaseLeft;
        _hasCollapsedBaseLeft = true;

        ResetCardBorderMorphOverrides();
        OnHorizontalMorphProgress(0.0, false, _general.CardWidth, 0);
        ApplyWindowBoundsAtomic(clampedBaseLeft, _general.CardWidth);

        _backdropService?.Invalidate();
        SyncShaderUniforms();
        UpdateLensBackdropViewbox();
    }

    private void StepHorizontalMorph(double dt)
    {
        if (!_horizontalMorphActive) return;

        var stiffness = _isExpandingTarget ? 220.0 : 270.0;
        var damping = _isExpandingTarget ? 28.5 : 32.0;
        _springExpand.Step(dt, stiffness: stiffness, damping: damping);

        var p = Math.Clamp(_springExpand.Value, 0.0, 1.0);
        var visW = _general.CardWidth + _targetDetailWidth * p;
        _currentVisibleCardWidth = visW;

        if (_hwndWidenedForMorph && CardBorderElement is { } border)
        {
            border.Width = visW;
        }
        else
        {
            var curLeft = _expandedToLeft
                ? _collapsedBaseLeft - _targetDetailWidth * p
                : _collapsedBaseLeft;
            ApplyWindowBoundsAtomic(curLeft, visW);
        }

        OnHorizontalMorphProgress(p, _expandedToLeft, _general.CardWidth, _targetDetailWidth);
        UpdateLensBackdropViewbox();
        if (!IsGpuLensActive())
        {
            SyncShaderUniforms();
        }

        if (_springExpand.IsAtRest(epsilon: 0.002))
        {
            var wasWidened = _hwndWidenedForMorph;
            _horizontalMorphActive = false;
            if (_isExpandingTarget)
            {
                var fullW = _general.CardWidth + _targetDetailWidth;
                _springExpand.SnapTo(1.0);
                _currentVisibleCardWidth = fullW;
                _hwndWidenedForMorph = false;
                ResetCardBorderMorphOverrides();
                OnHorizontalMorphProgress(1.0, _expandedToLeft, _general.CardWidth, _targetDetailWidth);
                if (!wasWidened || Math.Abs(Left - _expandedWindowLeft) > 0.5 || Math.Abs(Width - fullW) > 0.5)
                {
                    ApplyWindowBoundsAtomic(_expandedWindowLeft, fullW);
                }
                _backdropService?.Invalidate();
                SyncShaderUniforms();
                UpdateLensBackdropViewbox();
            }
            else
            {
                SnapHorizontalCollapsed();
            }
        }
    }

    private void ResetCardBorderMorphOverrides()
    {
        if (CardBorderElement is { } border)
        {
            border.Width = double.NaN;
            border.HorizontalAlignment = System.Windows.HorizontalAlignment.Stretch;
        }
    }

    private void ApplyWindowBoundsAtomic(double targetLeft, double targetWidth)
    {
        MinWidth = Math.Min(MinWidth > 0 ? MinWidth : _general.CardWidth, targetWidth);
        MaxWidth = Math.Max(MaxWidth > 0 ? MaxWidth : _general.CardWidth, targetWidth);

        if (_hwnd != IntPtr.Zero && PresentationSource.FromVisual(this)?.CompositionTarget is { } target)
        {
            var m = target.TransformToDevice;
            var tl = m.Transform(new System.Windows.Point(targetLeft, Top));
            var pxW = Math.Max(1, (int)Math.Round(targetWidth * m.M11));
            var pxH = Math.Max(1, (int)Math.Round(Math.Max(1.0, ActualHeight > 1 ? ActualHeight : (_lastVisibleHeight > 1 ? _lastVisibleHeight : 140.0)) * m.M22));
            DesktopWindowHost.SetWindowBounds(_hwnd, (int)Math.Round(tl.X), (int)Math.Round(tl.Y), pxW, pxH);
        }

        Left = targetLeft;
        Width = targetWidth;
        MinWidth = targetWidth;
        MaxWidth = targetWidth;
    }

    private (double ScreenLeft, double Width, double Height) GetVisualCardBoundsDip()
    {
        var height = ActualHeight > 1 ? ActualHeight : (_lastVisibleHeight > 1 ? _lastVisibleHeight : 120.0);

        if (_hwndWidenedForMorph && _currentVisibleCardWidth > 1.0)
        {
            var winW = ActualWidth > 1 ? ActualWidth : Width;
            var cardW = Math.Clamp(_currentVisibleCardWidth, _general.CardWidth, Math.Max(_general.CardWidth, winW));
            var cardLeft = _expandedToLeft
                ? Left + Math.Max(0.0, winW - cardW)
                : Left;
            return (cardLeft, cardW, height);
        }

        var settledW = ActualWidth > 1 ? ActualWidth : Width;
        return (Left, settledW, height);
    }

    private ScreenRect ResolveCurrentScreenWorkArea()
    {
        var (screens, primary) = GetScreenWorkAreasDip();
        var height = ActualHeight > 1 ? ActualHeight : (_lastVisibleHeight > 1 ? _lastVisibleHeight : 140);
        var cx = AnchorLeft + _general.CardWidth / 2.0;
        var cy = Top + height / 2.0;

        foreach (var screen in screens)
        {
            if (cx >= screen.Left && cx <= screen.Right && cy >= screen.Top && cy <= screen.Bottom)
            {
                return screen;
            }
        }

        return primary;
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
            if (_activeColumnLeftTarget is double left && _activeTopAnimTarget is double top)
            {
                MoveClamped(left, top);
            }

            if (ActualHeight > 20)
            {
                _lastVisibleHeight = ActualHeight;
            }

            _isAutoHidden = true;
            _opacityAnimGeneration++;
            if (_lensBackdropBrush is not null) _lensBackdropBrush.ImageSource = null;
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

        var opacityGen = ++_opacityAnimGeneration;
        var fromOpacity = Opacity;
        Opacity = 1.0;
        var fade = new DoubleAnimation(fromOpacity, 1.0, TimeSpan.FromMilliseconds(180))
        {
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut },
            FillBehavior = FillBehavior.Stop
        };
        fade.Completed += (_, _) =>
        {
            if (!_isAutoHidden && _opacityAnimGeneration == opacityGen)
            {
                Opacity = 1.0;
            }
        };
        BeginAnimation(OpacityProperty, fade);
    }

    protected void InvalidateAutoHideOpacityAnimation() => _opacityAnimGeneration++;

    public WidgetRect GetCurrentRect()
    {
        var height = ActualHeight > 1 ? ActualHeight : (_lastVisibleHeight > 1 ? _lastVisibleHeight : (Height > 1 ? Height : 120));
        return new WidgetRect(WidgetId, AnchorLeft, Top, _general.CardWidth, height);
    }

    public WidgetRect GetLayoutRect(double fallbackHeight = 120)
    {
        var effectiveTop = _activeTopAnimTarget ?? Top;
        var height = !_isAutoHidden && ActualHeight > 1
            ? ActualHeight
            : (_lastVisibleHeight > 1
                ? _lastVisibleHeight
                : (ActualHeight > 1 ? ActualHeight : (Height > 1 ? Height : fallbackHeight)));
        return new WidgetRect(WidgetId, _activeColumnLeftTarget ?? AnchorLeft, effectiveTop, _general.CardWidth, height);
    }

    public void MoveClamped(double left, double top)
    {
        var (screens, primary) = GetScreenWorkAreasDip();
        var height = ActualHeight > 1 ? ActualHeight : (_lastVisibleHeight > 1 ? _lastVisibleHeight : 140);
        var (clampedL, clampedT) = WindowBoundsClamper.Clamp(left, top, _general.CardWidth, height, screens, primary);
        StopReflowAnimations();

        _collapsedBaseLeft = clampedL;
        _hasCollapsedBaseLeft = true;

        if (_isExpandingTarget || _hwndWidenedForMorph)
        {
            var res = HorizontalExpandLayout.ComputeExpandedBounds(
                clampedL,
                _general.CardWidth,
                _requestedDetailWidth,
                ResolveCurrentScreenWorkArea());
            _targetDetailWidth = res.DetailWidth;
            _expandedWindowLeft = res.ExpandedLeft;
            _expandedToLeft = res.ExpandsToLeft;
            var p = Math.Clamp(_springExpand.Value, 0.0, 1.0);
            OnHorizontalMorphProgress(p, res.ExpandsToLeft, _general.CardWidth, res.DetailWidth);
            Top = clampedT;
            ApplyWindowBoundsAtomic(res.ExpandedLeft, res.ExpandedWidth);
        }
        else
        {
            Left = clampedL;
            Top = clampedT;
        }

        UpdateLensBackdropViewbox();
    }

    internal void AnimateColumnMove(WidgetRect start, WidgetRect target, bool useShortApproach)
    {
        if (HasHorizontalExpansionVisual)
        {
            MoveClamped(target.Left, target.Top);
            return;
        }

        var card = CardBorderElement;
        var initialOpacity = Math.Min(card?.Opacity ?? 1.0, useShortApproach ? 0.55 : 1.0);
        StopReflowAnimations();
        var generation = _topAnimGeneration;
        _activeColumnLeftTarget = target.Left;
        _activeTopAnimTarget = target.Top;
        _collapsedBaseLeft = target.Left;
        _hasCollapsedBaseLeft = true;

        static DoubleAnimation Slide(double from, double to) => new(from, to, TimeSpan.FromMilliseconds(260))
        {
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut },
            FillBehavior = FillBehavior.Stop
        };

        var vertical = Slide(start.Top, target.Top);
        vertical.Completed += (_, _) =>
        {
            if (_topAnimGeneration != generation) return;
            StopReflowAnimations();
            UpdateLensBackdropViewbox();
        };
        BeginAnimation(LeftProperty, Slide(start.Left, target.Left));
        BeginAnimation(TopProperty, vertical);
        Left = target.Left;
        Top = target.Top;

        if (card is not null && initialOpacity < 1)
        {
            card.BeginAnimation(OpacityProperty, new DoubleAnimation(initialOpacity, 1, TimeSpan.FromMilliseconds(160))
            {
                EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut },
                FillBehavior = FillBehavior.Stop
            });
        }
    }

    private void StopReflowAnimations()
    {
        _topAnimGeneration++;
        if (_activeColumnLeftTarget.HasValue)
        {
            _activeColumnLeftTarget = null;
            BeginAnimation(LeftProperty, null);
            CardBorderElement?.BeginAnimation(OpacityProperty, null);
        }
        _activeTopAnimTarget = null;
        BeginAnimation(TopProperty, null);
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
        if (_activeColumnLeftTarget is double left)
        {
            MoveClamped(left, targetTop);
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
        _displayRegistration = DisplayPowerMonitor.Register(_hwnd);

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
        UpdateEditBorder(!_general.LayoutLocked && AllowDrag);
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
            UpdateLensBackdropViewbox();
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
                if (_lensBackdropBrush is not null) _lensBackdropBrush.ImageSource = null;
            }
            border.SetResourceReference(Border.BackgroundProperty, "CardSurfaceBrush");
            border.BorderThickness = new Thickness(1.3);
            UpdateEditBorder(!_general.LayoutLocked && AllowDrag);
        }
    }

    internal BackdropSample? GetBackdropSample()
    {
        if (_backdropService is not { HasValidBackdrop: true } source ||
            ActualWidth < 8 || ActualHeight < 8 || !double.IsFinite(Left) || !double.IsFinite(Top)) return null;
        var (cardLeft, cardWidth, cardHeight) = GetVisualCardBoundsDip();
        var m = PresentationSource.FromVisual(this)?.CompositionTarget?.TransformToDevice ?? Matrix.Identity;
        var origin = m.Transform(new System.Windows.Point(cardLeft, Top));
        return BackdropRegionPlanner.Sample(origin.X, origin.Y, cardWidth * m.M11, cardHeight * m.M22,
            source.OriginX, source.OriginY, source.PixelWidth, source.PixelHeight);
    }

    private void UpdateLensBackdropViewbox()
    {
        if (!IsGpuLensActive() || _lensBackdropBrush is null || _backdropService is null ||
            IsOccluded || _isAutoHidden || GetBackdropSample() is not { } sample) return;
        _backdropService.Bind(_lensBackdropBrush, sample);

        var (_, cardWidth, cardHeight) = GetVisualCardBoundsDip();
        var m = PresentationSource.FromVisual(this)?.CompositionTarget?.TransformToDevice ?? Matrix.Identity;
        const double pad = BackdropRegionPlanner.Padding;
        _marginNormX = Math.Clamp(pad / (cardWidth * m.M11 + 2 * pad), 0.02, 0.25);
        _marginNormY = Math.Clamp(pad / (cardHeight * m.M22 + 2 * pad), 0.02, 0.25);
        SyncShaderUniforms();
    }

    private void SyncShaderUniforms()
    {
        if (_lensEffect is null) return;

        var (_, cardWidth, cardHeight) = GetVisualCardBoundsDip();
        var w = Math.Max(16.0, cardWidth);
        var h = Math.Max(16.0, cardHeight);
        // 24px Apple HIG concentric outer corner radius with 24px curved optical bevel.
        _lensEffect.CardGeom = new Point4D(w, h, 24.0, 24.0);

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
        var isEdit = (!_general.LayoutLocked && AllowDrag) ? 1.0 : 0.0;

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

        StepHorizontalMorph(dt);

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

        if (!_horizontalMorphActive &&
            _springMouseX.IsAtRest() && _springMouseY.IsAtRest() &&
            _springHover.IsAtRest() && _springPress.IsAtRest() &&
            _springScale.IsAtRest() && _springPullX.IsAtRest() && _springPullY.IsAtRest())
        {
            CompositionTarget.Rendering -= OnSpringFrame;
            _springLoopActive = false;
        }
    }

    private void OnWindowClosed(object? sender, EventArgs e)
    {
        if (_displayRegistration != IntPtr.Zero) DisplayPowerMonitor.Unregister(_displayRegistration);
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
        else if (DisplayPowerMonitor.GetDisplayOff(msg, wParam, lParam) is bool off)
        {
            DisplayOffChanged?.Invoke(off);
        }

        return IntPtr.Zero;
    }

    private void OnCardMouseEnter(object sender, System.Windows.Input.MouseEventArgs e)
    {
        var (nx, ny) = NormalizePointer(e);
        _springMouseX.SnapTo(nx);
        _springMouseY.SnapTo(ny);
        _springHover.Target = 1.0;
        _springScale.Target = 1.008;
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

        if (_general.LayoutLocked || !AllowDrag)
        {
            if (_general.LayoutLocked && HasClickAction)
            {
                _isPointerDownForClick = true;
                _dragStartScreenDip = GetCursorScreenDip(e);
                _springPress.Target = 1.0;
                _springScale.Target = 0.982;
                EnsureSpringLoopRunning();
                CaptureMouse();
                e.Handled = true;
            }
            return;
        }

        OnBeforeDragStart();
        _isDragging = true;
        _dragStartScreenDip = GetCursorScreenDip(e);
        _dragStartLeft = Left;
        _dragStartTop = Top;
        if (_activeTopAnimTarget.HasValue)
        {
            StopReflowAnimations();
            Left = _dragStartLeft;
            Top = _dragStartTop;
        }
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
        var (nx, ny) = NormalizePointer(e);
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
            _springScale.Target = IsMouseOver ? 1.008 : 1.0;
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
        _springScale.Target = IsMouseOver ? 1.008 : 1.0;
        EnsureSpringLoopRunning();
        ApplyCurrentBackdrop(isDragging: false);
        if (_hwnd != IntPtr.Zero)
        {
            DesktopWindowHost.SendToBottom(_hwnd);
        }

        _collapsedBaseLeft = Left;
        _hasCollapsedBaseLeft = true;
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

    private (double Nx, double Ny) NormalizePointer(System.Windows.Input.MouseEventArgs e)
    {
        if (CardBorderElement is { ActualWidth: > 1, ActualHeight: > 1 } card)
        {
            var localPos = e.GetPosition(card);
            return (Math.Clamp(localPos.X / card.ActualWidth, 0.0, 1.0), Math.Clamp(localPos.Y / card.ActualHeight, 0.0, 1.0));
        }

        var winPos = e.GetPosition(this);
        var w = Math.Max(1.0, ActualWidth);
        var h = Math.Max(1.0, ActualHeight);
        return (Math.Clamp(winPos.X / w, 0.0, 1.0), Math.Clamp(winPos.Y / h, 0.0, 1.0));
    }

    private void UpdateElasticPull(double nx, double ny)
    {
        // Restrained Apple Liquid Glass magnetic parallax (±2px) — weighty and calm, never jittery.
        _springPullX.Target = (nx - 0.5) * 4.0;
        _springPullY.Target = (ny - 0.5) * 3.0;
    }

    /// <summary>
    /// Smooth Apple-style progressive disclosure animation for expandable drawers/details panels.
    /// Uses RenderTransform + Opacity so SizeToContent computes final height once (zero layout thrash).
    /// </summary>
    protected internal static void AnimateDisclosureReveal(UIElement element)
    {
        var translate = new TranslateTransform(0, -6);
        element.RenderTransform = translate;
        element.Opacity = 0;

        var fade = new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(210))
        {
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut },
            FillBehavior = FillBehavior.Stop
        };
        fade.Completed += (_, _) => element.Opacity = 1;
        element.Opacity = 1;
        element.BeginAnimation(OpacityProperty, fade);

        var slide = new DoubleAnimation(-6, 0, TimeSpan.FromMilliseconds(220))
        {
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut },
            FillBehavior = FillBehavior.Stop
        };
        slide.Completed += (_, _) => translate.Y = 0;
        translate.Y = 0;
        translate.BeginAnimation(TranslateTransform.YProperty, slide);
    }

    protected static void AnimateChevronRotation(RotateTransform rotateTransform, double targetAngle)
    {
        var anim = new DoubleAnimation(rotateTransform.Angle, targetAngle, TimeSpan.FromMilliseconds(210))
        {
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut },
            FillBehavior = FillBehavior.Stop
        };
        anim.Completed += (_, _) => rotateTransform.Angle = targetAngle;
        rotateTransform.Angle = targetAngle;
        rotateTransform.BeginAnimation(RotateTransform.AngleProperty, anim);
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
            if (current is System.Windows.Documents.Hyperlink or
                System.Windows.Controls.Primitives.ButtonBase or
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
            current = current switch
            {
                FrameworkContentElement content => content.Parent ?? ContentOperations.GetParent(content),
                ContentElement content => ContentOperations.GetParent(content),
                _ => VisualTreeHelper.GetParent(current)
            };
        }
        return false;
    }
}
