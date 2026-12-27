using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Shell;
using DesktopWidgets.App.Services;
using DesktopWidgets.Core.Config;
using DesktopWidgets.Core.Layout;
using DesktopWidgets.Win32.Windowing;
using Color = System.Windows.Media.Color;
using FormsScreen = System.Windows.Forms.Screen;

namespace DesktopWidgets.App.Views;

public abstract class WidgetWindowBase : Window
{
    private const int WmWindowPosChanging = 0x0046;
    private const int WmDeviceChange = 0x0219;

    private HwndSource? _hwndSource;
    private IntPtr _hwnd;
    private DesktopPinGuard? _pinGuard;
    private Func<IReadOnlyList<WidgetRect>>? _siblingProvider;

    private GeneralConfig _general = new();
    private WidgetPlacement _placement = new();

    private bool _isDragging;
    private bool _isPointerDownForClick;
    private System.Windows.Point _dragStartScreenDip;
    private double _dragStartLeft;
    private double _dragStartTop;

    // Live Liquid Glass cursor light-refraction overlays
    private Border? _hoverSurfaceLight;
    private Border? _hoverRimLight;
    private RadialGradientBrush? _surfaceSpotlightBrush;
    private RadialGradientBrush? _rimSpotlightBrush;
    private ScaleTransform? _cardScaleTransform;

    public string WidgetId { get; }
    public event Action<string, double, double>? PositionCommitted;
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
        MouseEnter += OnCardMouseEnter;
        MouseLeave += OnCardMouseLeave;
        MouseLeftButtonDown += OnCardMouseLeftButtonDown;
        MouseMove += OnCardMouseMove;
        MouseLeftButtonUp += OnCardMouseLeftButtonUp;
        MouseDoubleClick += OnCardMouseDoubleClick;
    }

    public void AttachServices(DesktopPinGuard pinGuard, Func<IReadOnlyList<WidgetRect>> siblingProvider)
    {
        _pinGuard = pinGuard;
        _siblingProvider = siblingProvider;
        if (_hwnd != IntPtr.Zero)
        {
            _pinGuard.Register(_hwnd);
        }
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

        if (_hwnd != IntPtr.Zero)
        {
            var clickThrough = general.LayoutLocked && placement.ClickThroughWhenLocked;
            DesktopWindowHost.ApplyCornerAndThemeAttributes(_hwnd, general.Theme != WidgetTheme.LightFrost, general.BackdropMode);
            DesktopWindowHost.SetClickThrough(_hwnd, clickThrough);
            ApplyCurrentBackdrop(isDragging: false);
            DesktopWindowHost.SendToBottom(_hwnd);
        }
    }

    public WidgetRect GetCurrentRect()
    {
        var height = ActualHeight > 1 ? ActualHeight : (Height > 1 ? Height : 120);
        return new WidgetRect(WidgetId, Left, Top, Width, height);
    }

    public void MoveClamped(double left, double top)
    {
        var (screens, primary) = GetScreenWorkAreasDip();
        var height = ActualHeight > 1 ? ActualHeight : 140;
        var (clampedL, clampedT) = WindowBoundsClamper.Clamp(left, top, Width, height, screens, primary);
        Left = clampedL;
        Top = clampedT;
    }

    private void OnSourceInitialized(object? sender, EventArgs e)
    {
        _hwnd = new WindowInteropHelper(this).Handle;
        _hwndSource = HwndSource.FromHwnd(_hwnd);
        _hwndSource?.AddHook(WndProcHook);

        var clickThrough = _general.LayoutLocked && _placement.ClickThroughWhenLocked;
        DesktopWindowHost.ApplyDesktopStyle(_hwnd, clickThrough, _general.Theme != WidgetTheme.LightFrost, _general.BackdropMode);
        ApplyCurrentBackdrop(isDragging: false);
        _pinGuard?.Register(_hwnd);
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        InstallInteractiveLiquidLightLayers();
        UpdateEditBorder(!_general.LayoutLocked);
        if (_hwnd != IntPtr.Zero)
        {
            DesktopWindowHost.SendToBottom(_hwnd);
        }
    }

    private void InstallInteractiveLiquidLightLayers()
    {
        if (_hoverSurfaceLight is not null) return;

        var cardBorder = CardBorderElement;
        if (cardBorder?.Child is not Grid rootGrid) return;

        // Enable springy tactile press micro-scale on card body.
        cardBorder.RenderTransformOrigin = new System.Windows.Point(0.5, 0.5);
        _cardScaleTransform = new ScaleTransform(1.0, 1.0);
        cardBorder.RenderTransform = _cardScaleTransform;

        // 1) Cursor-tracking internal liquid caustic spotlight.
        _surfaceSpotlightBrush = new RadialGradientBrush
        {
            Center = new System.Windows.Point(0.5, 0.5),
            GradientOrigin = new System.Windows.Point(0.5, 0.5),
            RadiusX = 0.55,
            RadiusY = 0.72
        };
        _surfaceSpotlightBrush.GradientStops.Add(new GradientStop(Color.FromArgb(0x46, 255, 255, 255), 0.0));
        _surfaceSpotlightBrush.GradientStops.Add(new GradientStop(Color.FromArgb(0x20, 165, 224, 255), 0.42));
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

        // 2) Cursor-tracking refractive specular edge rim (lights up the glass border nearest cursor).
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
            Margin = new Thickness(-1.2),
            IsHitTestVisible = false,
            Opacity = 0.0
        };
        _hoverRimLight.SetResourceReference(Border.CornerRadiusProperty, "CardCornerRadius");
        System.Windows.Controls.Panel.SetZIndex(_hoverRimLight, 95);
        rootGrid.Children.Add(_hoverRimLight);
    }

    private void OnWindowClosed(object? sender, EventArgs e)
    {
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
        UpdateLiquidLightPosition(e.GetPosition(this));
        AnimateHoverOpacity(1.0, durationMs: 170);
        OnHoverStateChanged(true);
    }

    private void OnCardMouseLeave(object sender, System.Windows.Input.MouseEventArgs e)
    {
        AnimateHoverOpacity(0.0, durationMs: 260);
        AnimatePressScale(1.0, durationMs: 140);
        _isPointerDownForClick = false;
        OnHoverStateChanged(false);
    }

    private void OnCardMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.OriginalSource is DependencyObject dep && FindParentButton(dep) is not null)
        {
            return;
        }

        if (_general.LayoutLocked)
        {
            if (HasClickAction)
            {
                _isPointerDownForClick = true;
                _dragStartScreenDip = GetCursorScreenDip(e);
                AnimatePressScale(0.982, durationMs: 85);
                CaptureMouse();
                e.Handled = true;
            }
            return;
        }

        _isDragging = true;
        _dragStartScreenDip = GetCursorScreenDip(e);
        _dragStartLeft = Left;
        _dragStartTop = Top;
        CaptureMouse();
        ApplyCurrentBackdrop(isDragging: true);
        e.Handled = true;
    }

    private void OnCardMouseMove(object sender, System.Windows.Input.MouseEventArgs e)
    {
        UpdateLiquidLightPosition(e.GetPosition(this));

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
    }

    private void OnCardMouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (_isPointerDownForClick)
        {
            _isPointerDownForClick = false;
            ReleaseMouseCapture();
            AnimatePressScale(1.0, durationMs: 140);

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
        if (e.OriginalSource is DependencyObject dep && FindParentButton(dep) is not null)
        {
            return;
        }

        // In edit mode, double-clicking still triggers the card's quick action cleanly.
        if (!_general.LayoutLocked && HasClickAction)
        {
            OnCardClicked();
            e.Handled = true;
        }
    }

    private void UpdateLiquidLightPosition(System.Windows.Point localPos)
    {
        if (_surfaceSpotlightBrush is null || _rimSpotlightBrush is null) return;
        var w = Math.Max(1.0, ActualWidth);
        var h = Math.Max(1.0, ActualHeight);
        var nx = Math.Clamp(localPos.X / w, 0.0, 1.0);
        var ny = Math.Clamp(localPos.Y / h, 0.0, 1.0);
        var pt = new System.Windows.Point(nx, ny);

        _surfaceSpotlightBrush.Center = pt;
        _surfaceSpotlightBrush.GradientOrigin = pt;
        _rimSpotlightBrush.Center = pt;
        _rimSpotlightBrush.GradientOrigin = pt;
    }

    private void AnimateHoverOpacity(double target, int durationMs)
    {
        if (_hoverSurfaceLight is null || _hoverRimLight is null) return;
        var anim = new DoubleAnimation(target, TimeSpan.FromMilliseconds(durationMs))
        {
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }
        };
        _hoverSurfaceLight.BeginAnimation(OpacityProperty, anim);
        _hoverRimLight.BeginAnimation(OpacityProperty, anim);
    }

    private void AnimatePressScale(double target, int durationMs)
    {
        if (_cardScaleTransform is null) return;
        var anim = new DoubleAnimation(target, TimeSpan.FromMilliseconds(durationMs))
        {
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }
        };
        _cardScaleTransform.BeginAnimation(ScaleTransform.ScaleXProperty, anim);
        _cardScaleTransform.BeginAnimation(ScaleTransform.ScaleYProperty, anim);
    }

    private void UpdateEditBorder(bool isEditMode)
    {
        var border = CardBorderElement;
        if (border is null) return;

        border.SetResourceReference(
            Border.BorderBrushProperty,
            isEditMode ? "EditBorderBrush" : "CardBorderBrush");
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

    private static System.Windows.Controls.Button? FindParentButton(DependencyObject? current)
    {
        while (current is not null)
        {
            if (current is System.Windows.Controls.Button btn) return btn;
            current = VisualTreeHelper.GetParent(current);
        }
        return null;
    }
}
