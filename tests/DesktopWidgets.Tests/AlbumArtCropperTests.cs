using DesktopWidgets.Core.Services;
using Xunit;

namespace DesktopWidgets.Tests;

public sealed class AlbumArtCropperTests
{
    [Fact]
    public void AnalyzeBgra32_TrimsWhitePillarboxBarsAndExtractsAccent()
    {
        const int w = 120;
        const int h = 80;
        const int stride = w * 4;
        var pixels = new byte[stride * h];

        // Fill with light-gray/white pillarbox bars (left 20px, right 20px) and crimson artwork in center [20..99]
        for (var y = 0; y < h; y++)
        {
            for (var x = 0; x < w; x++)
            {
                var idx = y * stride + x * 4;
                if (x < 20 || x >= 100)
                {
                    pixels[idx] = 235;     // B
                    pixels[idx + 1] = 235; // G
                    pixels[idx + 2] = 235; // R
                    pixels[idx + 3] = 255; // A
                }
                else
                {
                    pixels[idx] = 40;      // B
                    pixels[idx + 1] = 30;  // G
                    pixels[idx + 2] = 200; // R (crimson artwork)
                    pixels[idx + 3] = 255;
                }
            }
        }

        var result = AlbumArtCropper.AnalyzeBgra32(pixels, w, h, stride);

        // Trimmed [21..98] = 78px wide x 80px tall -> 1:1 square = 78x78 centered!
        Assert.Equal(78, result.CropRect.Width);
        Assert.Equal(78, result.CropRect.Height);
        Assert.InRange(result.CropRect.X, 20, 22);
        Assert.NotNull(result.AmbientAccent);
        Assert.True(result.AmbientAccent.Value.R > 170);
        Assert.True(result.AmbientAccent.Value.B < 60);
    }

    [Fact]
    public void AnalyzeBgra32_PreservesFullBleedSquareArtwork()
    {
        const int size = 64;
        const int stride = size * 4;
        var pixels = new byte[stride * size];

        // Colorful gradient across entire square (no uniform bars)
        for (var y = 0; y < size; y++)
        {
            for (var x = 0; x < size; x++)
            {
                var idx = y * stride + x * 4;
                pixels[idx] = (byte)(x * 4);
                pixels[idx + 1] = (byte)(y * 4);
                pixels[idx + 2] = 180;
                pixels[idx + 3] = 255;
            }
        }

        var result = AlbumArtCropper.AnalyzeBgra32(pixels, size, size, stride);

        Assert.Equal(new PixelRect(0, 0, size, size), result.CropRect);
    }
}
