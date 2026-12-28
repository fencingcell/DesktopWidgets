using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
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
            TrackHost.Height = value ? 16 : 20;
            TrackBorder.Height = value ? 4 : 5;
            TrackBorder.CornerRadius = new CornerRadius(value ? 2 : 2.5);
            FillBorder.Height = value ? 4 : 5;
            FillBorder.CornerRadius = new CornerRadius(value ? 2 : 2.5);
            ThumbBead.Width = value ? 9.5 : 11;
            ThumbBead.Height = value ? 9.5 : 11;
            ThumbBead.CornerRadius = new CornerRadius(value ? 4.75 : 5.5);
            UpdateVisuals();
        }
    }

    public event Action<int>? ValueChangedByUser;
    public event Action<int>? WheelStepped;

    public LiquidVolumeSlider()
    {
        InitializeComponent();
        SizeChanged += (_, _) => UpdateVisuals();
        MouseEnter += (_, _) => UpdateThumbHover(true);
        MouseLeave += (_, _) => UpdateThumbHover(false);
        MouseLeftButtonDown += OnSliderMouseDown;
        MouseMove += OnSliderMouseMove;
        MouseLeftButtonUp += OnSliderMouseUp;
        LostMouseCapture += (_, _) =>
        {
            _isDragging = false;
            UpdateThumbHover(IsMouseOver);
        };
        PreviewMouseWheel += OnSliderPreviewWheel;
    }

    private void OnSliderMouseDown(object sender, MouseButtonEventArgs e)
    {
        _isDragging = true;
        CaptureMouse();
        UpdateThumbHover(true);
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
        UpdateThumbHover(IsMouseOver);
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

    private void UpdateThumbHover(bool highlighted)
    {
        ThumbBead.Opacity = _isMuted ? 0.50 : (highlighted || _isDragging ? 1.0 : 0.85);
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
            ThumbBead.Opacity = IsMouseOver || _isDragging ? 1.0 : 0.85;
            ThumbBead.SetResourceReference(BorderBrushProperty, "AccentBrush");
        }
    }
}
