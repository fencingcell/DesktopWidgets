using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Shell;
using DesktopWidgets.App.Services;
using DesktopWidgets.Core.Config;
using DesktopWidgets.Core.Layout;
using DesktopWidgets.Win32.Windowing;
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
    private System.Windows.Point _dragStartScreenDip;
    private double _dragStartLeft;
    private double _dragStartTop;

    public string WidgetId { get; }
    public event Action<string, double, double>? PositionCommitted;
    public event Action? DeviceHardwareChanged;

    protected virtual Border? CardBorderElement => FindName("CardRootBorder") as Border;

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
        MouseLeftButtonDown += OnCardMouseLeftButtonDown;
        MouseMove += OnCardMouseMove;
        MouseLeftButtonUp += OnCardMouseLeftButtonUp;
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
        Cursor = isEditMode ? System.Windows.Input.Cursors.SizeAll : System.Windows.Input.Cursors.Arrow;
        UpdateEditBorder(isEditMode);

        if (_hwnd != IntPtr.Zero)
        {
            var clickThrough = general.LayoutLocked && placement.ClickThroughWhenLocked;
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
        DesktopWindowHost.ApplyDesktopStyle(_hwnd, clickThrough, _general.Theme != WidgetTheme.LightFrost);
        ApplyCurrentBackdrop(isDragging: false);
        _pinGuard?.Register(_hwnd);
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        UpdateEditBorder(!_general.LayoutLocked);
        if (_hwnd != IntPtr.Zero)
        {
            DesktopWindowHost.SendToBottom(_hwnd);
        }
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

    private void OnCardMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (_general.LayoutLocked) return;
        if (e.OriginalSource is DependencyObject dep && FindParentButton(dep) is not null)
        {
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
        DesktopWindowHost.ApplyBackdrop(_hwnd, _general.EnableBackdropBlur, a, r, g, b, isDragging);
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
