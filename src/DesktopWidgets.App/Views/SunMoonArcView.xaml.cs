using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;
using DesktopWidgets.Core.Models;
using WpfBrush = System.Windows.Media.Brush;
using WpfBrushes = System.Windows.Media.Brushes;
using WpfColor = System.Windows.Media.Color;
using WpfPath = System.Windows.Shapes.Path;
using WpfPoint = System.Windows.Point;
using WpfSize = System.Windows.Size;
using WpfUserControl = System.Windows.Controls.UserControl;

namespace DesktopWidgets.App.Views;

public partial class SunMoonArcView : WpfUserControl
{
    private const double HorizontalPadding = 16.0;
    private const double TopApexMargin = 14.0;
    private const double BottomHorizonMargin = 13.0;
    private const int ArcSegments = 56;

    private SunMoonSnapshot? _snapshot;

    public WpfPoint OrbCenterPoint { get; private set; } = new(0.5, 0.5);
    public event Action<WpfPoint>? OrbPositionUpdated;

    public SunMoonArcView()
    {
        InitializeComponent();
        SizeChanged += (_, _) => Redraw();
    }

    public void Update(SunMoonSnapshot snapshot)
    {
        _snapshot = snapshot;
        Redraw();
    }

    private void Redraw()
    {
        ArcCanvas.Children.Clear();
        if (_snapshot is null)
        {
            return;
        }

        var w = ActualWidth > 20 ? ActualWidth : (Width > 20 ? Width : 252.0);
        var h = ActualHeight > 20 ? ActualHeight : (Height > 20 ? Height : 72.0);

        var leftX = HorizontalPadding;
        var rightX = Math.Max(leftX + 40.0, w - HorizontalPadding);
        var spanX = rightX - leftX;
        var horizonY = Math.Max(28.0, h - BottomHorizonMargin);
        var apexY = Math.Min(TopApexMargin, horizonY - 18.0);
        var arcHeight = Math.Max(14.0, horizonY - apexY);

        var orbRgb = _snapshot.OrbColor;
        var orbColor = WpfColor.FromRgb(orbRgb.R, orbRgb.G, orbRgb.B);

        // 1) Quiet star specks in upper dome when in night mode
        if (!_snapshot.IsDaytime)
        {
            AddStar(w * 0.14, h * 0.24, 1.8, 0x62);
            AddStar(w * 0.85, h * 0.20, 2.0, 0x58);
            AddStar(w * 0.74, h * 0.34, 1.4, 0x46);
            AddStar(w * 0.27, h * 0.16, 1.3, 0x3E);
        }

        // 2) Subtle fading horizon rule
        var horizonBrush = new LinearGradientBrush
        {
            StartPoint = new WpfPoint(0, 0.5),
            EndPoint = new WpfPoint(1, 0.5)
        };
        horizonBrush.GradientStops.Add(new GradientStop(WpfColor.FromArgb(0x00, 255, 255, 255), 0.0));
        horizonBrush.GradientStops.Add(new GradientStop(WpfColor.FromArgb(0x40, 224, 236, 255), 0.18));
        horizonBrush.GradientStops.Add(new GradientStop(WpfColor.FromArgb(0x40, 224, 236, 255), 0.82));
        horizonBrush.GradientStops.Add(new GradientStop(WpfColor.FromArgb(0x00, 255, 255, 255), 1.0));
        horizonBrush.Freeze();

        ArcCanvas.Children.Add(new Line
        {
            X1 = Math.Max(2.0, leftX - 10.0),
            Y1 = horizonY,
            X2 = Math.Min(w - 2.0, rightX + 10.0),
            Y2 = horizonY,
            Stroke = horizonBrush,
            StrokeThickness = 0.9
        });

        // 3) Full unelapsed dome trajectory (delicate dashed hairline)
        var fullGeo = BuildArcGeometry(leftX, spanX, horizonY, arcHeight, 0.0, 1.0);
        ArcCanvas.Children.Add(new WpfPath
        {
            Data = fullGeo,
            Stroke = new SolidColorBrush(WpfColor.FromArgb(0x34, 224, 236, 255)),
            StrokeThickness = 1.05,
            StrokeDashArray = new DoubleCollection { 2.4, 3.4 },
            StrokeStartLineCap = PenLineCap.Round,
            StrokeEndLineCap = PenLineCap.Round
        });

        // 4) Elapsed trajectory with soft under-glow + luminous color trail
        var progress = Math.Clamp(_snapshot.ArcProgress, 0.0, 1.0);
        if (progress > 0.008)
        {
            var elapsedGeo = BuildArcGeometry(leftX, spanX, horizonY, arcHeight, 0.0, progress);

            var glowTrailBrush = new LinearGradientBrush
            {
                StartPoint = new WpfPoint(0, 0.5),
                EndPoint = new WpfPoint(1, 0.5)
            };
            glowTrailBrush.GradientStops.Add(new GradientStop(WpfColor.FromArgb(0x08, orbColor.R, orbColor.G, orbColor.B), 0.0));
            glowTrailBrush.GradientStops.Add(new GradientStop(WpfColor.FromArgb(0x36, orbColor.R, orbColor.G, orbColor.B), 1.0));
            glowTrailBrush.Freeze();

            ArcCanvas.Children.Add(new WpfPath
            {
                Data = elapsedGeo,
                Stroke = glowTrailBrush,
                StrokeThickness = 5.0,
                StrokeStartLineCap = PenLineCap.Round,
                StrokeEndLineCap = PenLineCap.Round
            });

            var trailBrush = new LinearGradientBrush
            {
                StartPoint = new WpfPoint(0, 0.5),
                EndPoint = new WpfPoint(1, 0.5)
            };
            trailBrush.GradientStops.Add(new GradientStop(WpfColor.FromArgb(0x46, orbColor.R, orbColor.G, orbColor.B), 0.0));
            trailBrush.GradientStops.Add(new GradientStop(WpfColor.FromArgb(0xEC, orbColor.R, orbColor.G, orbColor.B), 1.0));
            trailBrush.Freeze();

            ArcCanvas.Children.Add(new WpfPath
            {
                Data = elapsedGeo,
                Stroke = trailBrush,
                StrokeThickness = 1.75,
                StrokeStartLineCap = PenLineCap.Round,
                StrokeEndLineCap = PenLineCap.Round
            });
        }

        // 5) Sunrise & sunset anchor nodes on the horizon
        AddAnchorDot(leftX, horizonY, progress > 0.01 ? orbColor : WpfColor.FromArgb(0x88, 224, 236, 255));
        AddAnchorDot(rightX, horizonY, progress >= 0.99 ? orbColor : WpfColor.FromArgb(0x66, 224, 236, 255));

        // 6) Celestial body at real progress coordinate
        var orbX = leftX + spanX * progress;
        var orbY = horizonY - arcHeight * Math.Sin(Math.PI * progress);

        if (_snapshot.IsDaytime)
        {
            DrawSolarOrb(orbX, orbY, orbColor);
        }
        else
        {
            DrawLunarDisc(orbX, orbY, _snapshot.MoonPhaseFraction, _snapshot.MoonIllumination, _snapshot.IsSouthernHemisphere, orbColor);
        }

        OrbCenterPoint = new WpfPoint(orbX, orbY);
        OrbPositionUpdated?.Invoke(OrbCenterPoint);
    }

    private void DrawSolarOrb(double cx, double cy, WpfColor orbColor)
    {
        // Outer warm solar halo
        const double outerSize = 34.0;
        var outerBrush = new RadialGradientBrush
        {
            Center = new WpfPoint(0.5, 0.5),
            GradientOrigin = new WpfPoint(0.5, 0.5),
            RadiusX = 0.5,
            RadiusY = 0.5
        };
        outerBrush.GradientStops.Add(new GradientStop(WpfColor.FromArgb(0x78, orbColor.R, orbColor.G, orbColor.B), 0.0));
        outerBrush.GradientStops.Add(new GradientStop(WpfColor.FromArgb(0x28, orbColor.R, orbColor.G, orbColor.B), 0.48));
        outerBrush.GradientStops.Add(new GradientStop(WpfColor.FromArgb(0x00, orbColor.R, orbColor.G, orbColor.B), 1.0));
        outerBrush.Freeze();
        AddCenteredEllipse(cx, cy, outerSize, outerBrush, null, 0);

        // Inner corona ring
        const double coronaSize = 16.5;
        var coronaBrush = new RadialGradientBrush
        {
            Center = new WpfPoint(0.5, 0.5),
            GradientOrigin = new WpfPoint(0.5, 0.5),
            RadiusX = 0.5,
            RadiusY = 0.5
        };
        coronaBrush.GradientStops.Add(new GradientStop(WpfColor.FromArgb(0xCC, 255, 250, 235), 0.0));
        coronaBrush.GradientStops.Add(new GradientStop(WpfColor.FromArgb(0x66, orbColor.R, orbColor.G, orbColor.B), 0.55));
        coronaBrush.GradientStops.Add(new GradientStop(WpfColor.FromArgb(0x00, orbColor.R, orbColor.G, orbColor.B), 1.0));
        coronaBrush.Freeze();
        AddCenteredEllipse(cx, cy, coronaSize, coronaBrush, null, 0);

        // Luminous solar core
        const double coreSize = 9.5;
        var coreBrush = new RadialGradientBrush
        {
            Center = new WpfPoint(0.42, 0.38),
            GradientOrigin = new WpfPoint(0.42, 0.38),
            RadiusX = 0.65,
            RadiusY = 0.65
        };
        coreBrush.GradientStops.Add(new GradientStop(WpfColor.FromRgb(255, 253, 245), 0.0));
        coreBrush.GradientStops.Add(new GradientStop(orbColor, 0.82));
        coreBrush.GradientStops.Add(new GradientStop(orbColor, 1.0));
        coreBrush.Freeze();
        AddCenteredEllipse(cx, cy, coreSize, coreBrush, new SolidColorBrush(WpfColor.FromArgb(0x70, 255, 255, 255)), 0.5);
    }

    private void DrawLunarDisc(
        double cx,
        double cy,
        double phaseFraction,
        double illumination,
        bool isSouthernHemisphere,
        WpfColor moonTint)
    {
        // Cool lunar atmospheric glow scaled by moon illumination
        var haloAlpha = (byte)Math.Round(42 + 64 * Math.Clamp(illumination, 0.0, 1.0));
        var haloMidAlpha = (byte)Math.Round(haloAlpha * 0.32);
        const double haloSize = 30.0;

        var haloBrush = new RadialGradientBrush
        {
            Center = new WpfPoint(0.5, 0.5),
            GradientOrigin = new WpfPoint(0.5, 0.5),
            RadiusX = 0.5,
            RadiusY = 0.5
        };
        haloBrush.GradientStops.Add(new GradientStop(WpfColor.FromArgb(haloAlpha, moonTint.R, moonTint.G, moonTint.B), 0.0));
        haloBrush.GradientStops.Add(new GradientStop(WpfColor.FromArgb(haloMidAlpha, 146, 188, 245), 0.52));
        haloBrush.GradientStops.Add(new GradientStop(WpfColor.FromArgb(0x00, 146, 188, 245), 1.0));
        haloBrush.Freeze();
        AddCenteredEllipse(cx, cy, haloSize, haloBrush, null, 0);

        // Dark side of the moon disc with subtle earthshine rim
        const double moonDiameter = 14.0;
        const double moonRadius = moonDiameter / 2.0;
        var darkFill = new SolidColorBrush(WpfColor.FromArgb(0x78, 18, 25, 40));
        var rimStroke = new SolidColorBrush(WpfColor.FromArgb(0x58, 200, 222, 248));
        AddCenteredEllipse(cx, cy, moonDiameter, darkFill, rimStroke, 0.8);

        // Lit lunar hemisphere path (exact two-arc phase projection)
        var litGeometry = BuildMoonLitGeometry(cx, cy, moonRadius - 0.35, phaseFraction, isSouthernHemisphere);
        if (litGeometry is not null)
        {
            var litBrush = new RadialGradientBrush
            {
                Center = new WpfPoint(0.45, 0.40),
                GradientOrigin = new WpfPoint(0.45, 0.40),
                RadiusX = 0.75,
                RadiusY = 0.75
            };
            litBrush.GradientStops.Add(new GradientStop(WpfColor.FromRgb(248, 252, 255), 0.0));
            litBrush.GradientStops.Add(new GradientStop(WpfColor.FromRgb(210, 228, 250), 1.0));
            litBrush.Freeze();

            ArcCanvas.Children.Add(new WpfPath
            {
                Data = litGeometry,
                Fill = litBrush
            });
        }
    }

    private static Geometry? BuildMoonLitGeometry(
        double cx,
        double cy,
        double r,
        double phaseFraction,
        bool isSouthernHemisphere)
    {
        var p = phaseFraction % 1.0;
        if (p < 0) p += 1.0;

        // Southern hemisphere sees waxing/waning lit side mirrored horizontally
        if (isSouthernHemisphere)
        {
            p = (1.0 - p) % 1.0;
        }

        // New moon -> dark disc only
        if (p <= 0.015 || p >= 0.985)
        {
            return null;
        }

        // Full moon -> complete circle
        if (Math.Abs(p - 0.5) <= 0.015)
        {
            var full = new EllipseGeometry(new WpfPoint(cx, cy), r, r);
            full.Freeze();
            return full;
        }

        var top = new WpfPoint(cx, cy - r);
        var bot = new WpfPoint(cx, cy + r);
        var terminatorRx = Math.Abs(Math.Cos(2.0 * Math.PI * p)) * r;

        var figure = new PathFigure { StartPoint = top, IsClosed = true, IsFilled = true };

        if (p < 0.5)
        {
            // Waxing (right limb lit): top -> bot clockwise along right edge
            figure.Segments.Add(new ArcSegment(bot, new WpfSize(r, r), 0, isLargeArc: false, SweepDirection.Clockwise, isStroked: false));

            if (terminatorRx < 0.25)
            {
                // First quarter straight terminator
                figure.Segments.Add(new LineSegment(top, isStroked: false));
            }
            else
            {
                // Crescent (p < 0.25) bows right (CCW going bot -> top); gibbous (p > 0.25) bows left (CW)
                var sweep = p < 0.25 ? SweepDirection.Counterclockwise : SweepDirection.Clockwise;
                figure.Segments.Add(new ArcSegment(top, new WpfSize(terminatorRx, r), 0, isLargeArc: false, sweep, isStroked: false));
            }
        }
        else
        {
            // Waning (left limb lit): top -> bot counterclockwise along left edge
            figure.Segments.Add(new ArcSegment(bot, new WpfSize(r, r), 0, isLargeArc: false, SweepDirection.Counterclockwise, isStroked: false));

            if (terminatorRx < 0.25)
            {
                // Last quarter straight terminator
                figure.Segments.Add(new LineSegment(top, isStroked: false));
            }
            else
            {
                // Gibbous (p < 0.75) bows right (CCW going bot -> top); crescent (p > 0.75) bows left (CW)
                var sweep = p < 0.75 ? SweepDirection.Counterclockwise : SweepDirection.Clockwise;
                figure.Segments.Add(new ArcSegment(top, new WpfSize(terminatorRx, r), 0, isLargeArc: false, sweep, isStroked: false));
            }
        }

        var geo = new PathGeometry([figure]);
        geo.Freeze();
        return geo;
    }

    private static PathGeometry BuildArcGeometry(
        double leftX,
        double spanX,
        double horizonY,
        double arcHeight,
        double startT,
        double endT)
    {
        var steps = Math.Max(4, (int)Math.Ceiling(ArcSegments * Math.Abs(endT - startT)));
        var startPt = EvalArc(leftX, spanX, horizonY, arcHeight, startT);
        var figure = new PathFigure { StartPoint = startPt, IsClosed = false, IsFilled = false };

        var pts = new PointCollection(steps);
        for (var i = 1; i <= steps; i++)
        {
            var t = startT + (endT - startT) * i / steps;
            pts.Add(EvalArc(leftX, spanX, horizonY, arcHeight, t));
        }

        figure.Segments.Add(new PolyLineSegment(pts, isStroked: true));
        var geo = new PathGeometry([figure]);
        geo.Freeze();
        return geo;
    }

    private static WpfPoint EvalArc(double leftX, double spanX, double horizonY, double arcHeight, double t)
    {
        var x = leftX + spanX * t;
        var y = horizonY - arcHeight * Math.Sin(Math.PI * t);
        return new WpfPoint(x, y);
    }

    private void AddAnchorDot(double cx, double cy, WpfColor color)
    {
        var fill = new SolidColorBrush(color);
        fill.Freeze();
        AddCenteredEllipse(cx, cy, 4.0, fill, WpfBrushes.Transparent, 0);
    }

    private void AddStar(double cx, double cy, double size, byte alpha)
    {
        var fill = new SolidColorBrush(WpfColor.FromArgb(alpha, 224, 240, 255));
        fill.Freeze();
        AddCenteredEllipse(cx, cy, size, fill, null, 0);
    }

    private void AddCenteredEllipse(double cx, double cy, double diameter, WpfBrush fill, WpfBrush? stroke, double strokeThickness)
    {
        var ellipse = new Ellipse
        {
            Width = diameter,
            Height = diameter,
            Fill = fill,
            Stroke = stroke,
            StrokeThickness = strokeThickness
        };
        Canvas.SetLeft(ellipse, cx - diameter / 2.0);
        Canvas.SetTop(ellipse, cy - diameter / 2.0);
        ArcCanvas.Children.Add(ellipse);
    }
}
