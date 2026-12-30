using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using WpfColor = System.Windows.Media.Color;
using WpfUserControl = System.Windows.Controls.UserControl;

namespace DesktopWidgets.App.Views;

public partial class LiquidVolumeSlider : WpfUserControl
{
    private int _value;
    private bool _isMuted;
    private bool _compact;
    private bool _isDragging;

    public bool IsUserDragging => _isDragging;

    public int Value
    {
        get => _value;
        set
        {
            var clamped = Math.Clamp(value, 0, 100);
            if (_value == clamped) return;
            _value = clamped;
            UpdateVisuals();
        }
    }

    public bool IsMuted
    {
        get => _isMuted;
        set
        {
            if (_isMuted == value) return;
            _isMuted = value;
            UpdateVisuals();
        }
    }

    public bool Compact
    {
        get => _compact;
        set
        {
            _compact = value;
            TrackHost.Height = value ? 18 : 22;
            ApplyTrackThickness(highlighted: IsMouseOver || _isDragging);
            ThumbBead.Width = value ? 10 : 12;
            ThumbBead.Height = value ? 10 : 12;
            ThumbBead.CornerRadius = new CornerRadius(value ? 5 : 6);
            UpdateVisuals();
        }
    }

    public event Action<int>? ValueChangedByUser;
    public event Action<int>? WheelStepped;

    public LiquidVolumeSlider()
    {
        InitializeComponent();
        SizeChanged += (_, _) => UpdateVisuals();
        MouseEnter += (_, _) => UpdateInteractionVisuals(true);
        MouseLeave += (_, _) => UpdateInteractionVisuals(false);
        MouseLeftButtonDown += OnSliderMouseDown;
        MouseMove += OnSliderMouseMove;
        MouseLeftButtonUp += OnSliderMouseUp;
        LostMouseCapture += (_, _) =>
        {
            _isDragging = false;
            UpdateInteractionVisuals(IsMouseOver);
        };
        PreviewMouseWheel += OnSliderPreviewWheel;
    }

    private void OnSliderMouseDown(object sender, MouseButtonEventArgs e)
    {
        _isDragging = true;
        CaptureMouse();
        UpdateInteractionVisuals(true);
        ApplyPointerX(e.GetPosition(TrackHost).X);
        e.Handled = true;
    }

    private void OnSliderMouseMove(object sender, System.Windows.Input.MouseEventArgs e)
    {
        if (!_isDragging) return;
        ApplyPointerX(e.GetPosition(TrackHost).X);
        e.Handled = true;
    }

    private void OnSliderMouseUp(object sender, MouseButtonEventArgs e)
    {
        if (!_isDragging) return;
        _isDragging = false;
        ReleaseMouseCapture();
        UpdateInteractionVisuals(IsMouseOver);
        e.Handled = true;
    }

    private void OnSliderPreviewWheel(object sender, MouseWheelEventArgs e)
    {
        WheelStepped?.Invoke(e.Delta);
        e.Handled = true;
    }

    private void ApplyPointerX(double x)
    {
        var w = Math.Max(1.0, TrackHost.ActualWidth);
        var next = (int)Math.Round(Math.Clamp(x / w, 0.0, 1.0) * 100.0);
        if (next != _value)
        {
            _value = next;
            UpdateVisuals();
            ValueChangedByUser?.Invoke(_value);
        }
    }

    private void UpdateInteractionVisuals(bool highlighted)
    {
        var active = highlighted || _isDragging;
        ApplyTrackThickness(active);

        var targetScale = _isDragging ? 1.18 : (highlighted ? 1.10 : 1.0);
        AnimateThumbScale(targetScale);
        ThumbBead.Opacity = _isMuted ? 0.50 : (active ? 1.0 : 0.86);
    }

    private void ApplyTrackThickness(bool highlighted)
    {
        var h = _compact
            ? (highlighted ? 5.5 : 4.0)
            : (highlighted ? 7.0 : 5.0);
        var r = h / 2.0;
        TrackBorder.Height = h;
        TrackBorder.CornerRadius = new CornerRadius(r);
        FillBorder.Height = h;
        FillBorder.CornerRadius = new CornerRadius(r);
    }

    private void AnimateThumbScale(double target)
    {
        var anim = new DoubleAnimation(ThumbScale.ScaleX, target, TimeSpan.FromMilliseconds(140))
        {
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut },
            FillBehavior = FillBehavior.Stop
        };
        anim.Completed += (_, _) =>
        {
            ThumbScale.ScaleX = target;
            ThumbScale.ScaleY = target;
        };
        ThumbScale.ScaleX = target;
        ThumbScale.ScaleY = target;
        ThumbScale.BeginAnimation(ScaleTransform.ScaleXProperty, anim);
        ThumbScale.BeginAnimation(ScaleTransform.ScaleYProperty, anim);
    }

    private void UpdateVisuals()
    {
        var w = TrackHost.ActualWidth;
        if (w < 4) return;

        var ratio = Math.Clamp(_value, 0, 100) / 100.0;
        var fillW = Math.Round(w * ratio);
        FillBorder.Width = Math.Max(0, fillW);

        var thumbW = ThumbBead.Width;
        var maxThumbX = Math.Max(0, w - thumbW);
        ThumbTransform.X = Math.Clamp(fillW - thumbW / 2.0, 0, maxThumbX);

        if (_isMuted)
        {
            FillBorder.Opacity = 0.34;
            ThumbBead.Opacity = 0.50;
            ThumbBead.BorderBrush = new SolidColorBrush(WpfColor.FromArgb(0x88, 251, 113, 133));
        }
        else
        {
            FillBorder.Opacity = 1.0;
            ThumbBead.Opacity = IsMouseOver || _isDragging ? 1.0 : 0.86;
            ThumbBead.SetResourceReference(BorderBrushProperty, "AccentBrush");
        }
    }
}
