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
            WidgetTheme.LiquidGlass => (
                (byte)Math.Clamp((int)Math.Round(cfg.Opacity * 140.0), 8, 120),
                (byte)20,
                (byte)26,
                (byte)38),

            WidgetTheme.LightFrost => (alpha, (byte)244, (byte)248, (byte)255),

            _ => (alpha, (byte)14, (byte)18, (byte)26)
        };
    }

    public static void ApplyToResources(ResourceDictionary resources, GeneralConfig cfg)
    {
        var isLight = cfg.Theme == WidgetTheme.LightFrost;
        var isLiquid = cfg.Theme == WidgetTheme.LiquidGlass;
        var isCrystal = cfg.BackdropMode == GlassBackdropMode.CrystalLiquid;
        var accent = ParseColorOrDefault(cfg.AccentHex, Color.FromRgb(0x7D, 0xD3, 0xFC));

        // Apple HIG concentric geometry: 24px outer squircle - 12px uniform margin = 12px inner concentric well.
        var radius = isCrystal ? 24.0 : 8.0;
        resources["CardCornerRadius"] = new CornerRadius(radius);
        resources["CardInnerCornerRadius"] = new CornerRadius(Math.Max(6.0, radius - 1.5));
        resources["InnerPillCornerRadius"] = new CornerRadius(isCrystal ? 12.0 : 6.0);
        resources["MicroBadgeCornerRadius"] = new CornerRadius(isCrystal ? 7.0 : 5.0);

        // 1) Card body surface: crystal-clear optical glass with delicate top sheen + bottom bounce reflection.
        if (isLiquid)
        {
            var centerAlpha = isCrystal
                ? (byte)Math.Clamp((int)Math.Round(cfg.Opacity * 210.0), 8, 175)
                : (byte)Math.Clamp((int)Math.Round(cfg.Opacity * 85.0), 6, 70);

            var surface = new LinearGradientBrush
            {
                StartPoint = new System.Windows.Point(0, 0),
                EndPoint = new System.Windows.Point(0, 1)
            };
            surface.GradientStops.Add(new GradientStop(Color.FromArgb((byte)Math.Min(255, centerAlpha + 34), 255, 255, 255), 0.00));
            surface.GradientStops.Add(new GradientStop(Color.FromArgb((byte)Math.Max(6, centerAlpha - 2), 205, 228, 255), 0.16));
            surface.GradientStops.Add(new GradientStop(Color.FromArgb(centerAlpha, 14, 18, 28), 0.56));
            surface.GradientStops.Add(new GradientStop(Color.FromArgb((byte)Math.Min(255, centerAlpha + 14), 220, 238, 255), 1.00));
            surface.Freeze();
            resources["CardSurfaceBrush"] = surface;
        }
        else if (isLight)
        {
            var bodyAlpha = isCrystal
                ? (byte)Math.Clamp((int)Math.Round(cfg.Opacity * 225.0), 32, 220)
                : (byte)Math.Clamp((int)Math.Round(cfg.Opacity * 110.0), 22, 115);

            var surface = new LinearGradientBrush
            {
                StartPoint = new System.Windows.Point(0, 0),
                EndPoint = new System.Windows.Point(0, 1)
            };
            surface.GradientStops.Add(new GradientStop(Color.FromArgb((byte)Math.Min(255, bodyAlpha + 32), 255, 255, 255), 0.0));
            surface.GradientStops.Add(new GradientStop(Color.FromArgb(bodyAlpha, 240, 246, 255), 0.55));
            surface.GradientStops.Add(new GradientStop(Color.FromArgb((byte)Math.Min(255, bodyAlpha + 22), 255, 255, 255), 1.0));
            surface.Freeze();
            resources["CardSurfaceBrush"] = surface;
        }
        else
        {
            var bodyAlpha = isCrystal
                ? (byte)Math.Clamp((int)Math.Round(cfg.Opacity * 235.0), 24, 230)
                : (byte)Math.Clamp((int)Math.Round(cfg.Opacity * 90.0), 14, 88);

            var surface = new LinearGradientBrush
            {
                StartPoint = new System.Windows.Point(0, 0),
                EndPoint = new System.Windows.Point(0, 1)
            };
            surface.GradientStops.Add(new GradientStop(Color.FromArgb((byte)Math.Min(255, bodyAlpha + 20), 40, 48, 66), 0.0));
            surface.GradientStops.Add(new GradientStop(Color.FromArgb(bodyAlpha, 14, 18, 28), 0.65));
            surface.GradientStops.Add(new GradientStop(Color.FromArgb((byte)Math.Min(255, bodyAlpha + 10), 28, 36, 52), 1.0));
            surface.Freeze();
            resources["CardSurfaceBrush"] = surface;
        }

        // 2) Diagonal prismatic liquid rim border (subtle cyan/white/lavender glass edge dispersion).
        var rimBrush = new LinearGradientBrush
        {
            StartPoint = new System.Windows.Point(0, 0),
            EndPoint = new System.Windows.Point(1, 1)
        };
        if (isLight)
        {
            rimBrush.GradientStops.Add(new GradientStop(Color.FromArgb(0xEE, 255, 255, 255), 0.00));
            rimBrush.GradientStops.Add(new GradientStop(Color.FromArgb(0x66, 255, 255, 255), 0.35));
            rimBrush.GradientStops.Add(new GradientStop(Color.FromArgb(0x28, 120, 140, 170), 0.65));
            rimBrush.GradientStops.Add(new GradientStop(Color.FromArgb(0xCC, 255, 255, 255), 1.00));
        }
        else if (isLiquid)
        {
            rimBrush.GradientStops.Add(new GradientStop(Color.FromArgb(0xDF, 255, 255, 255), 0.00));
            rimBrush.GradientStops.Add(new GradientStop(Color.FromArgb(0x64, 196, 236, 255), 0.22));
            rimBrush.GradientStops.Add(new GradientStop(Color.FromArgb(0x22, 255, 255, 255), 0.50));
            rimBrush.GradientStops.Add(new GradientStop(Color.FromArgb(0x52, 218, 206, 255), 0.78));
            rimBrush.GradientStops.Add(new GradientStop(Color.FromArgb(0xB8, 255, 255, 255), 1.00));
        }
        else
        {
            rimBrush.GradientStops.Add(new GradientStop(Color.FromArgb(0x96, 255, 255, 255), 0.00));
            rimBrush.GradientStops.Add(new GradientStop(Color.FromArgb(0x28, 255, 255, 255), 0.45));
            rimBrush.GradientStops.Add(new GradientStop(Color.FromArgb(0x66, 255, 255, 255), 1.00));
        }
        rimBrush.Freeze();
        resources["CardBorderBrush"] = rimBrush;

        // 3) Restrained top specular caustic lip & dark smoked inner glass wells.
        var topLip = new LinearGradientBrush
        {
            StartPoint = new System.Windows.Point(0, 0.5),
            EndPoint = new System.Windows.Point(1, 0.5)
        };
        topLip.GradientStops.Add(new GradientStop(Color.FromArgb(0x00, 255, 255, 255), 0.0));
        topLip.GradientStops.Add(new GradientStop(Color.FromArgb(isLiquid ? (byte)0x38 : (byte)0x2A, 225, 234, 252), 0.25));
        topLip.GradientStops.Add(new GradientStop(Color.FromArgb(isLiquid ? (byte)0x1E : (byte)0x16, 225, 234, 252), 0.72));
        topLip.GradientStops.Add(new GradientStop(Color.FromArgb(0x00, 255, 255, 255), 1.0));
        topLip.Freeze();
        resources["TopCausticBrush"] = topLip;

        resources["EditBorderBrush"] = CreateFrozenBrush(Color.FromArgb(0xCC, accent.R, accent.G, accent.B));
        resources["InnerPillBrush"] = CreateFrozenBrush(isLight
            ? Color.FromArgb(0x3A, 255, 255, 255)
            : Color.FromArgb(isLiquid ? (byte)0x38 : (byte)0x2E, 8, 11, 18));
        resources["InnerPillBorderBrush"] = CreateFrozenBrush(isLight
            ? Color.FromArgb(0x5A, 255, 255, 255)
            : Color.FromArgb(isLiquid ? (byte)0x20 : (byte)0x1A, 220, 232, 255));
        resources["HairlineDividerBrush"] = CreateFrozenBrush(isLight
            ? Color.FromArgb(0x18, 15, 23, 42)
            : Color.FromArgb(0x16, 226, 236, 255));
        resources["RowHoverBrush"] = CreateFrozenBrush(isLight
            ? Color.FromArgb(0x18, 15, 23, 42)
            : Color.FromArgb(0x18, 255, 255, 255));

        resources["PrimaryTextBrush"] = CreateFrozenBrush(isLight
            ? Color.FromRgb(0x11, 0x17, 0x22)
            : Color.FromRgb(0xE2, 0xE8, 0xF2));
        resources["SecondaryTextBrush"] = CreateFrozenBrush(isLight
            ? Color.FromRgb(0x33, 0x41, 0x55)
            : Color.FromRgb(0xB4, 0xC0, 0xD4));
        resources["MutedTextBrush"] = CreateFrozenBrush(isLight
            ? Color.FromRgb(0x56, 0x65, 0x7A)
            : Color.FromArgb(0xB0, 0xC8, 0xD4, 0xE8));
        resources["TrackBackgroundBrush"] = CreateFrozenBrush(isLight
            ? Color.FromArgb(0x22, 0x00, 0x00, 0x00)
            : Color.FromArgb(0x24, 0xFF, 0xFF, 0xFF));

        resources["AccentBrush"] = CreateFrozenBrush(accent);
        resources["AccentSoftBrush"] = CreateFrozenBrush(Color.FromArgb(0x38, accent.R, accent.G, accent.B));

        var success = isLight ? Color.FromRgb(0x16, 0x65, 0x34) : Color.FromRgb(0x4A, 0xDE, 0x80);
        var warning = isLight ? Color.FromRgb(0x85, 0x4D, 0x0E) : Color.FromRgb(0xFB, 0xBF, 0x24);
        var danger = isLight ? Color.FromRgb(0x9F, 0x12, 0x39) : Color.FromRgb(0xFB, 0x71, 0x85);
        resources["SuccessBrush"] = CreateFrozenBrush(success);
        resources["WarningBrush"] = CreateFrozenBrush(warning);
        resources["DangerBrush"] = CreateFrozenBrush(danger);
        resources["SuccessSoftBrush"] = CreateFrozenBrush(Color.FromArgb(0x26, success.R, success.G, success.B));
        resources["WarningSoftBrush"] = CreateFrozenBrush(Color.FromArgb(0x2C, warning.R, warning.G, warning.B));
        resources["DangerSoftBrush"] = CreateFrozenBrush(Color.FromArgb(0x34, danger.R, danger.G, danger.B));
        resources["UploadBrush"] = CreateFrozenBrush(isLight ? Color.FromRgb(0x07, 0x59, 0x85) : accent);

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
            progressFill.GradientStops.Add(new GradientStop(Color.FromArgb(0xB8, 210, 224, 245), 0.0));
            progressFill.GradientStops.Add(new GradientStop(Color.FromArgb(0xDC, 198, 224, 250), 0.65));
            progressFill.GradientStops.Add(new GradientStop(Color.FromArgb(0xE8, accent.R, accent.G, accent.B), 1.0));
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
            : Color.FromArgb(0x1C, 255, 255, 255));
        resources["GlassButtonBorderBrush"] = CreateFrozenBrush(isLight
            ? Color.FromArgb(0x70, 255, 255, 255)
            : Color.FromArgb(0x34, 255, 255, 255));
        resources["ButtonHoverBrush"] = CreateFrozenBrush(isLight
            ? Color.FromArgb(0x24, 0x00, 0x00, 0x00)
            : Color.FromArgb(0x40, 0xFF, 0xFF, 0xFF));
        resources["ButtonPressedBrush"] = CreateFrozenBrush(isLight
            ? Color.FromArgb(0x38, 0x00, 0x00, 0x00)
            : Color.FromArgb(0x5C, 0xFF, 0xFF, 0xFF));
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
