using System.Windows;
using System.Windows.Media;
using DesktopWidgets.Core.Config;
using Color = System.Windows.Media.Color;

namespace DesktopWidgets.App.Services;

public static class ThemeManager
{
    public static (byte Alpha, byte R, byte G, byte B) GetBackdropTint(GeneralConfig cfg)
    {
        var isDark = cfg.Theme == WidgetTheme.DarkFrost;
        var alpha = (byte)Math.Clamp((int)Math.Round(cfg.Opacity * 255.0), 0, 230);
        return isDark
            ? (alpha, (byte)16, (byte)20, (byte)28)
            : (alpha, (byte)242, (byte)246, (byte)252);
    }

    public static void ApplyToResources(ResourceDictionary resources, GeneralConfig cfg)
    {
        var isDark = cfg.Theme == WidgetTheme.DarkFrost;
        var accentColor = ParseColorOrDefault(cfg.AccentHex, Color.FromRgb(0x5C, 0xC8, 0xFF));

        // When DWM Acrylic blur is enabled, DWM renders the tint behind WPF, so WPF keeps a light glass sheen.
        // When Acrylic blur is disabled, WPF surface renders the full configured opacity directly.
        var wpfAlpha = cfg.EnableBackdropBlur
            ? (byte)Math.Clamp((int)Math.Round(cfg.Opacity * 55.0), 8, 65)
            : (byte)Math.Clamp((int)Math.Round(cfg.Opacity * 255.0), 0, 235);

        var surfaceColor = isDark
            ? Color.FromArgb(wpfAlpha, 18, 22, 30)
            : Color.FromArgb(wpfAlpha, 245, 248, 253);

        resources["CardSurfaceBrush"] = CreateFrozenBrush(surfaceColor);
        resources["CardBorderBrush"] = CreateFrozenBrush(isDark
            ? Color.FromArgb(0x2A, 0xFF, 0xFF, 0xFF)
            : Color.FromArgb(0x55, 0xFF, 0xFF, 0xFF));
        resources["EditBorderBrush"] = CreateFrozenBrush(Color.FromArgb(0xCC, accentColor.R, accentColor.G, accentColor.B));

        resources["PrimaryTextBrush"] = CreateFrozenBrush(isDark
            ? Color.FromRgb(0xF4, 0xF7, 0xFB)
            : Color.FromRgb(0x14, 0x1A, 0x24));
        resources["SecondaryTextBrush"] = CreateFrozenBrush(isDark
            ? Color.FromRgb(0xB8, 0xC4, 0xD6)
            : Color.FromRgb(0x3D, 0x4A, 0x5E));
        resources["MutedTextBrush"] = CreateFrozenBrush(isDark
            ? Color.FromRgb(0x88, 0x97, 0xAD)
            : Color.FromRgb(0x61, 0x70, 0x87));
        resources["TrackBackgroundBrush"] = CreateFrozenBrush(isDark
            ? Color.FromArgb(0x2A, 0xFF, 0xFF, 0xFF)
            : Color.FromArgb(0x22, 0x00, 0x00, 0x00));

        resources["AccentBrush"] = CreateFrozenBrush(accentColor);
        resources["AccentSoftBrush"] = CreateFrozenBrush(Color.FromArgb(0x33, accentColor.R, accentColor.G, accentColor.B));
        resources["ButtonHoverBrush"] = CreateFrozenBrush(isDark
            ? Color.FromArgb(0x28, 0xFF, 0xFF, 0xFF)
            : Color.FromArgb(0x1E, 0x00, 0x00, 0x00));
        resources["ButtonPressedBrush"] = CreateFrozenBrush(isDark
            ? Color.FromArgb(0x42, 0xFF, 0xFF, 0xFF)
            : Color.FromArgb(0x30, 0x00, 0x00, 0x00));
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
