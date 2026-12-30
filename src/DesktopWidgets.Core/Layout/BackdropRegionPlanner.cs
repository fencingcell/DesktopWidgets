using DesktopWidgets.Core.Services;

namespace DesktopWidgets.Core.Layout;

public readonly record struct BackdropSample(double X, double Y, double Width, double Height)
{
    public PixelRect Pixels => new((int)X, (int)Y,
        (int)Math.Ceiling(X + Width) - (int)X, (int)Math.Ceiling(Y + Height) - (int)Y);
}

public static class BackdropRegionPlanner
{
    public const int Padding = 26;

    // Keep the fractional brush coordinates. Only the backing store is rounded outwards.
    public static BackdropSample Sample(double left, double top, double width, double height,
        int originX, int originY, int sourceWidth, int sourceHeight)
    {
        var x = Math.Clamp(left - Padding - originX, 0, sourceWidth * 0.99);
        var y = Math.Clamp(top - Padding - originY, 0, sourceHeight * 0.99);
        return new(x, y,
            Math.Min(sourceWidth - x, Math.Max(sourceWidth * 0.01, width + 2 * Padding)),
            Math.Min(sourceHeight - y, Math.Max(sourceHeight * 0.01, height + 2 * Padding)));
    }

    public static bool Contains(PixelRect outer, PixelRect inner) =>
        inner.X >= outer.X && inner.Y >= outer.Y &&
        inner.X + inner.Width <= outer.X + outer.Width &&
        inner.Y + inner.Height <= outer.Y + outer.Height;

    // Each brush needs one contiguous texture. Merge overlapping strips when their
    // bounding box costs no more than the two original uploads.
    public static PixelRect[] Group(IEnumerable<PixelRect> requests)
    {
        var result = new List<PixelRect>();
        foreach (var region in requests)
        {
            if (region.Width <= 0 || region.Height <= 0) continue;
            var r = region;
            for (var i = result.Count - 1; i >= 0; --i)
            {
                var s = result[i];
                int left = Math.Min(r.X, s.X), top = Math.Min(r.Y, s.Y);
                int w = Math.Max(r.X + r.Width, s.X + s.Width) - left;
                int h = Math.Max(r.Y + r.Height, s.Y + s.Height) - top;
                if (w > r.Width + s.Width || h > r.Height + s.Height ||
                    (long)w * h > (long)r.Width * r.Height + (long)s.Width * s.Height) continue;
                r = new PixelRect(left, top, w, h);
                result.RemoveAt(i);
                i = result.Count;
            }
            result.Add(r);
        }
        return result.ToArray();
    }

    // Subtract only actual opaque interiors. Grouped bounding boxes would hide gaps.
    public static bool IsCovered(PixelRect card, IReadOnlyList<PixelRect> covers)
    {
        if (covers.Count == 0 || card.Width <= 0 || card.Height <= 0) return false;
        var visible = new List<PixelRect> { card };
        foreach (var c in covers)
        {
            for (var i = visible.Count - 1; i >= 0; --i)
            {
                var r = visible[i];
                int l = Math.Max(c.X, r.X), t = Math.Max(c.Y, r.Y);
                int b = Math.Min(c.Y + c.Height, r.Y + r.Height);
                int right = Math.Min(c.X + c.Width, r.X + r.Width);
                if (l >= right || t >= b) continue;
                visible.RemoveAt(i);
                if (t > r.Y) visible.Add(new(r.X, r.Y, r.Width, t - r.Y));
                if (b < r.Y + r.Height) visible.Add(new(r.X, b, r.Width, r.Y + r.Height - b));
                if (l > r.X) visible.Add(new(r.X, t, l - r.X, b - t));
                if (right < r.X + r.Width) visible.Add(new(right, t, r.X + r.Width - right, b - t));
            }
            if (visible.Count == 0) return true;
        }
        return false;
    }
}
