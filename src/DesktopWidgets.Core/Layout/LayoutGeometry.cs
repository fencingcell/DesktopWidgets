namespace DesktopWidgets.Core.Layout;

public readonly record struct ScreenRect(double Left, double Top, double Width, double Height)
{
    public double Right => Left + Width;
    public double Bottom => Top + Height;
    public double CenterX => Left + Width / 2.0;
    public double CenterY => Top + Height / 2.0;
}

public readonly record struct WidgetRect(string Id, double Left, double Top, double Width, double Height)
{
    public double Right => Left + Width;
    public double Bottom => Top + Height;
}

public readonly record struct SnapResult(double Left, double Top, bool SnappedX, bool SnappedY);
