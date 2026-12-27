using System.Windows;
using System.Windows.Media;
using DesktopWidgets.Core.Config;
using Color = System.Windows.Media.Color;

namespace DesktopWidgets.App.Services;

public static class ThemeManager
{
    public static (byte Alpha, byte R, byte G, byte B) GetBackdropTint(GeneralConfig cfg)
    {
        var alpha = (byte)Math.Clamp((int)Math.Round(cfg.Opacity * 255.0), 8, 225);

        return cfg.Theme switch
        {
            // Ultra-clear luminous neutral glass so Wallpaper Engine colors shine vividly through blur.
            WidgetTheme.LiquidGlass => (
                (byte)Math.Clamp((int)Math.Round(cfg.Opacity * 170.0), 10, 140),
                (byte)22,
                (byte)28,
                (byte)40),

            WidgetTheme.LightFrost => (alpha, (byte)244, (byte)248, (byte)255),

            // Deeper smoked glass for very bright wallpapers.
            _ => (alpha, (byte)15, (byte)19, (byte)28)
        };
    }

    public static void ApplyToResources(ResourceDictionary resources, GeneralConfig cfg)
    {
        var isLight = cfg.Theme == WidgetTheme.LightFrost;
        var isLiquid = cfg.Theme == WidgetTheme.LiquidGlass;
        var accent = ParseColorOrDefault(cfg.AccentHex, Color.FromRgb(0x7D, 0xD3, 0xFC));

        // 1) Card body surface: vertical liquid-glass optical refraction gradient (top sheen -> clear center -> bottom bounce).
        if (isLiquid)
        {
            var bodyAlpha = cfg.EnableBackdropBlur
                ? (byte)Math.Clamp((int)Math.Round(cfg.Opacity * 95.0), 12, 72)
                : (byte)Math.Clamp((int)Math.Round(cfg.Opacity * 220.0), 36, 195);

            var surface = new LinearGradientBrush
            {
                StartPoint = new System.Windows.Point(0, 0),
                EndPoint = new System.Windows.Point(0, 1)
            };
            surface.GradientStops.Add(new GradientStop(Color.FromArgb((byte)Math.Min(255, bodyAlpha + 36), 255, 255, 255), 0.00));
            surface.GradientStops.Add(new GradientStop(Color.FromArgb(bodyAlpha, 210, 228, 255), 0.24));
            surface.GradientStops.Add(new GradientStop(Color.FromArgb((byte)Math.Max(10, bodyAlpha - 6), 18, 24, 38), 0.74));
            surface.GradientStops.Add(new GradientStop(Color.FromArgb((byte)Math.Min(255, bodyAlpha + 18), 225, 238, 255), 1.00));
            surface.Freeze();
            resources["CardSurfaceBrush"] = surface;
        }
        else if (isLight)
        {
            var bodyAlpha = cfg.EnableBackdropBlur
                ? (byte)Math.Clamp((int)Math.Round(cfg.Opacity * 115.0), 28, 120)
                : (byte)Math.Clamp((int)Math.Round(cfg.Opacity * 240.0), 60, 230);

            var surface = new LinearGradientBrush
            {
                StartPoint = new System.Windows.Point(0, 0),
                EndPoint = new System.Windows.Point(0, 1)
            };
            surface.GradientStops.Add(new GradientStop(Color.FromArgb((byte)Math.Min(255, bodyAlpha + 35), 255, 255, 255), 0.0));
            surface.GradientStops.Add(new GradientStop(Color.FromArgb(bodyAlpha, 238, 244, 252), 0.55));
            surface.GradientStops.Add(new GradientStop(Color.FromArgb((byte)Math.Min(255, bodyAlpha + 22), 255, 255, 255), 1.0));
            surface.Freeze();
            resources["CardSurfaceBrush"] = surface;
        }
        else
        {
            var bodyAlpha = cfg.EnableBackdropBlur
                ? (byte)Math.Clamp((int)Math.Round(cfg.Opacity * 90.0), 18, 88)
                : (byte)Math.Clamp((int)Math.Round(cfg.Opacity * 240.0), 45, 235);

            var surface = new LinearGradientBrush
            {
                StartPoint = new System.Windows.Point(0, 0),
                EndPoint = new System.Windows.Point(0, 1)
            };
            surface.GradientStops.Add(new GradientStop(Color.FromArgb((byte)Math.Min(255, bodyAlpha + 20), 42, 50, 66), 0.0));
            surface.GradientStops.Add(new GradientStop(Color.FromArgb(bodyAlpha, 16, 20, 30), 0.65));
            surface.GradientStops.Add(new GradientStop(Color.FromArgb((byte)Math.Min(255, bodyAlpha + 12), 28, 36, 52), 1.0));
            surface.Freeze();
            resources["CardSurfaceBrush"] = surface;
        }

        // 2) Diagonal specular liquid rim border (catches light top-left & bottom-right like curved optical glass).
        var rimBrush = new LinearGradientBrush
        {
            StartPoint = new System.Windows.Point(0, 0),
            EndPoint = new System.Windows.Point(1, 1)
        };
        if (isLight)
        {
            rimBrush.GradientStops.Add(new GradientStop(Color.FromArgb(0xE0, 255, 255, 255), 0.00));
            rimBrush.GradientStops.Add(new GradientStop(Color.FromArgb(0x55, 255, 255, 255), 0.35));
            rimBrush.GradientStops.Add(new GradientStop(Color.FromArgb(0x28, 120, 140, 170), 0.65));
            rimBrush.GradientStops.Add(new GradientStop(Color.FromArgb(0xB0, 255, 255, 255), 1.00));
        }
        else if (isLiquid)
        {
            rimBrush.GradientStops.Add(new GradientStop(Color.FromArgb(0xCC, 255, 255, 255), 0.00));
            rimBrush.GradientStops.Add(new GradientStop(Color.FromArgb(0x48, 220, 240, 255), 0.24));
            rimBrush.GradientStops.Add(new GradientStop(Color.FromArgb(0x18, 255, 255, 255), 0.52));
            rimBrush.GradientStops.Add(new GradientStop(Color.FromArgb(0x3C, 210, 232, 255), 0.78));
            rimBrush.GradientStops.Add(new GradientStop(Color.FromArgb(0x96, 255, 255, 255), 1.00));
        }
        else
        {
            rimBrush.GradientStops.Add(new GradientStop(Color.FromArgb(0x88, 255, 255, 255), 0.00));
            rimBrush.GradientStops.Add(new GradientStop(Color.FromArgb(0x22, 255, 255, 255), 0.45));
            rimBrush.GradientStops.Add(new GradientStop(Color.FromArgb(0x58, 255, 255, 255), 1.00));
        }
        rimBrush.Freeze();
        resources["CardBorderBrush"] = rimBrush;

        // 3) Top specular caustic lip & inner mini-capsule brushes.
        var topLip = new LinearGradientBrush
        {
            StartPoint = new System.Windows.Point(0, 0.5),
            EndPoint = new System.Windows.Point(1, 0.5)
        };
        topLip.GradientStops.Add(new GradientStop(Color.FromArgb(0x00, 255, 255, 255), 0.0));
        topLip.GradientStops.Add(new GradientStop(Color.FromArgb(isLiquid ? (byte)0x80 : (byte)0x48, 255, 255, 255), 0.25));
        topLip.GradientStops.Add(new GradientStop(Color.FromArgb(isLiquid ? (byte)0x44 : (byte)0x26, 255, 255, 255), 0.70));
        topLip.GradientStops.Add(new GradientStop(Color.FromArgb(0x00, 255, 255, 255), 1.0));
        topLip.Freeze();
        resources["TopCausticBrush"] = topLip;

        resources["EditBorderBrush"] = CreateFrozenBrush(Color.FromArgb(0xE0, accent.R, accent.G, accent.B));
        resources["InnerPillBrush"] = CreateFrozenBrush(isLight
            ? Color.FromArgb(0x36, 255, 255, 255)
            : Color.FromArgb(isLiquid ? (byte)0x1E : (byte)0x16, 255, 255, 255));
        resources["InnerPillBorderBrush"] = CreateFrozenBrush(isLight
            ? Color.FromArgb(0x55, 255, 255, 255)
            : Color.FromArgb(isLiquid ? (byte)0x38 : (byte)0x22, 255, 255, 255));

        resources["PrimaryTextBrush"] = CreateFrozenBrush(isLight
            ? Color.FromRgb(0x11, 0x17, 0x22)
            : Color.FromRgb(0xFB, 0xFD, 0xFF));
        resources["SecondaryTextBrush"] = CreateFrozenBrush(isLight
            ? Color.FromRgb(0x33, 0x41, 0x55)
            : Color.FromRgb(0xDC, 0xE6, 0xF5));
        resources["MutedTextBrush"] = CreateFrozenBrush(isLight
            ? Color.FromRgb(0x56, 0x65, 0x7A)
            : Color.FromArgb(0xB8, 0xE6, 0xF0, 0xFF));
        resources["TrackBackgroundBrush"] = CreateFrozenBrush(isLight
            ? Color.FromArgb(0x22, 0x00, 0x00, 0x00)
            : Color.FromArgb(0x2E, 0xFF, 0xFF, 0xFF));

        resources["AccentBrush"] = CreateFrozenBrush(accent);
        resources["AccentSoftBrush"] = CreateFrozenBrush(Color.FromArgb(0x38, accent.R, accent.G, accent.B));

        // Luminous pill progress gradient (Apple translucent luminous bar)
        var progressFill = new LinearGradientBrush
        {
            StartPoint = new System.Windows.Point(0, 0.5),
            EndPoint = new System.Windows.Point(1, 0.5)
        };
        if (isLight)
        {
            progressFill.GradientStops.Add(new GradientStop(Color.FromArgb(0xE0, accent.R, accent.G, accent.B), 0.0));
            progressFill.GradientStops.Add(new GradientStop(accent, 1.0));
        }
        else if (isLiquid)
        {
            progressFill.GradientStops.Add(new GradientStop(Color.FromArgb(0xCC, 255, 255, 255), 0.0));
            progressFill.GradientStops.Add(new GradientStop(Color.FromArgb(0xFA, 232, 246, 255), 0.65));
            progressFill.GradientStops.Add(new GradientStop(Color.FromArgb(0xFF, accent.R, accent.G, accent.B), 1.0));
        }
        else
        {
            progressFill.GradientStops.Add(new GradientStop(Color.FromArgb(0xD8, accent.R, accent.G, accent.B), 0.0));
            progressFill.GradientStops.Add(new GradientStop(accent, 1.0));
        }
        progressFill.Freeze();
        resources["ProgressFillBrush"] = progressFill;

        resources["GlassButtonBrush"] = CreateFrozenBrush(isLight
            ? Color.FromArgb(0x45, 255, 255, 255)
            : Color.FromArgb(0x28, 255, 255, 255));
        resources["GlassButtonBorderBrush"] = CreateFrozenBrush(isLight
            ? Color.FromArgb(0x70, 255, 255, 255)
            : Color.FromArgb(0x52, 255, 255, 255));
        resources["ButtonHoverBrush"] = CreateFrozenBrush(isLight
            ? Color.FromArgb(0x24, 0x00, 0x00, 0x00)
            : Color.FromArgb(0x3A, 0xFF, 0xFF, 0xFF));
        resources["ButtonPressedBrush"] = CreateFrozenBrush(isLight
            ? Color.FromArgb(0x38, 0x00, 0x00, 0x00)
            : Color.FromArgb(0x54, 0xFF, 0xFF, 0xFF));
    }

    private static SolidColorBrush CreateFrozenBrush(Color c)
    {
        var b = new SolidColorBrush(c);
        b.Freeze();
        return b;
    }

    private static Color ParseColorOrDefault(string? hex, Color fallback)
    {
        try
        {
            if (!string.IsNullOrWhiteSpace(hex) && System.Windows.Media.ColorConverter.ConvertFromString(hex) is Color c)
            {
                return c;
            }
        }
        catch { }
        return fallback;
    }
}
