namespace DesktopWidgets.Core.Services;

public readonly record struct PixelRect(int X, int Y, int Width, int Height);
public readonly record struct RgbColor(byte R, byte G, byte B);
public readonly record struct AlbumArtAnalysis(PixelRect CropRect, RgbColor? AmbientAccent);

/// <summary>
/// Pure pixel-level analyzer for SMTC album art bitmaps (BGRA32):
/// 1) Automatically trims uniform pillarbox/letterbox bars (such as white/gray/black bars baked into SMTC thumbnails).
/// 2) Center-crops the remaining artwork to a clean 1:1 square.
/// 3) Extracts a vibrant ambient accent color for Liquid Glass mood glow.
/// </summary>
public static class AlbumArtCropper
{
    public static AlbumArtAnalysis AnalyzeBgra32(byte[] bgra, int width, int height, int stride)
    {
        if (width <= 0 || height <= 0 || stride < width * 4 || bgra.Length < stride * height)
        {
            return new AlbumArtAnalysis(new PixelRect(0, 0, Math.Max(0, width), Math.Max(0, height)), null);
        }

        var left = 0;
        var right = width - 1;
        var top = 0;
        var bottom = height - 1;

        var maxTrimX = (int)(width * 0.35);
        var maxTrimY = (int)(height * 0.35);

        // Trim left & right uniform neutral pillarbox bars (white / gray / black SMTC padding).
        if (width >= 16)
        {
            var refLeft = ReadPixel(bgra, stride, 0, height / 2);
            if (IsNeutralBarColor(refLeft))
            {
                while (left < maxTrimX && IsUniformColumn(bgra, stride, left, height, refLeft))
                {
                    left++;
                }
            }

            var refRight = ReadPixel(bgra, stride, width - 1, height / 2);
            if (IsNeutralBarColor(refRight))
            {
                while (right > width - 1 - maxTrimX && right > left + 8 && IsUniformColumn(bgra, stride, right, height, refRight))
                {
                    right--;
                }
            }
        }

        // Trim top & bottom uniform neutral letterbox bars.
        if (height >= 16)
        {
            var refTop = ReadPixel(bgra, stride, (left + right) / 2, 0);
            if (IsNeutralBarColor(refTop))
            {
                while (top < maxTrimY && IsUniformRow(bgra, stride, top, left, right, refTop))
                {
                    top++;
                }
            }

            var refBottom = ReadPixel(bgra, stride, (left + right) / 2, height - 1);
            if (IsNeutralBarColor(refBottom))
            {
                while (bottom > height - 1 - maxTrimY && bottom > top + 8 && IsUniformRow(bgra, stride, bottom, left, right, refBottom))
                {
                    bottom--;
                }
            }
        }

        // Inset by 1px if any bar was trimmed to avoid JPEG compression fringe at the seam.
        if (left > 0 && right - left > 16) left++;
        if (right < width - 1 && right - left > 16) right--;
        if (top > 0 && bottom - top > 16) top++;
        if (bottom < height - 1 && bottom - top > 16) bottom--;

        var trimW = right - left + 1;
        var trimH = bottom - top + 1;

        // Center-crop to 1:1 square so album art fills rounded squircle cleanly without distortion.
        var side = Math.Min(trimW, trimH);
        var sqX = left + (trimW - side) / 2;
        var sqY = top + (trimH - side) / 2;
        var crop = new PixelRect(sqX, sqY, side, side);

        var accent = ExtractAmbientColor(bgra, stride, crop);
        return new AlbumArtAnalysis(crop, accent);
    }

    private static bool IsUniformColumn(byte[] bgra, int stride, int x, int height, RgbColor reference)
    {
        var step = Math.Max(1, height / 48);
        var sampled = 0;
        var matched = 0;

        for (var y = 0; y < height; y += step)
        {
            sampled++;
            var p = ReadPixel(bgra, stride, x, y);
            if (ColorDistance(p, reference) <= 22)
            {
                matched++;
            }
        }

        return sampled > 0 && (double)matched / sampled >= 0.94;
    }

    private static bool IsUniformRow(byte[] bgra, int stride, int y, int left, int right, RgbColor reference)
    {
        var span = right - left + 1;
        var step = Math.Max(1, span / 48);
        var sampled = 0;
        var matched = 0;

        for (var x = left; x <= right; x += step)
        {
            sampled++;
            var p = ReadPixel(bgra, stride, x, y);
            if (ColorDistance(p, reference) <= 22)
            {
                matched++;
            }
        }

        return sampled > 0 && (double)matched / sampled >= 0.94;
    }

    private static RgbColor? ExtractAmbientColor(byte[] bgra, int stride, PixelRect rect)
    {
        if (rect.Width <= 0 || rect.Height <= 0) return null;

        var stepX = Math.Max(1, rect.Width / 24);
        var stepY = Math.Max(1, rect.Height / 24);

        double weightedR = 0, weightedG = 0, weightedB = 0, totalWeight = 0;

        for (var y = rect.Y; y < rect.Y + rect.Height; y += stepY)
        {
            for (var x = rect.X; x < rect.X + rect.Width; x += stepX)
            {
                var p = ReadPixel(bgra, stride, x, y);
                var max = Math.Max(p.R, Math.Max(p.G, p.B));
                var min = Math.Min(p.R, Math.Min(p.G, p.B));
                var chroma = max - min;

                // Prefer colorful mid-tone pixels over near-white / near-black margins.
                if (max < 35 || min > 235) continue;
                var weight = chroma > 20 ? (chroma / 255.0) * 3.0 + 0.4 : 0.15;

                weightedR += p.R * weight;
                weightedG += p.G * weight;
                weightedB += p.B * weight;
                totalWeight += weight;
            }
        }

        if (totalWeight <= 0.01) return null;

        var r = (byte)Math.Clamp((int)Math.Round(weightedR / totalWeight), 0, 255);
        var g = (byte)Math.Clamp((int)Math.Round(weightedG / totalWeight), 0, 255);
        var b = (byte)Math.Clamp((int)Math.Round(weightedB / totalWeight), 0, 255);
        return new RgbColor(r, g, b);
    }

    private static RgbColor ReadPixel(byte[] bgra, int stride, int x, int y)
    {
        var idx = y * stride + x * 4;
        return new RgbColor(bgra[idx + 2], bgra[idx + 1], bgra[idx]);
    }

    private static int ColorDistance(RgbColor a, RgbColor b)
        => Math.Max(Math.Abs(a.R - b.R), Math.Max(Math.Abs(a.G - b.G), Math.Abs(a.B - b.B)));

    /// <summary>
    /// True for achromatic matte bars (white, light gray, dark gray, black) baked into SMTC thumbnails,
    /// avoiding accidental cropping of colorful minimalist album artwork.
    /// </summary>
    private static bool IsNeutralBarColor(RgbColor c)
    {
        var max = Math.Max(c.R, Math.Max(c.G, c.B));
        var min = Math.Min(c.R, Math.Min(c.G, c.B));
        return (max - min) <= 28;
    }
}
