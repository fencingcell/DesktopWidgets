namespace DesktopWidgets.Core.Layout;

public static class SnapAlignmentCalculator
{
    public const double DefaultEdgeMargin = 20.0;
    public const double DefaultVerticalGap = 12.0;
    public const double DefaultSnapThreshold = 10.0;

    public static SnapResult Snap(
        WidgetRect moving,
        IReadOnlyList<WidgetRect> others,
        double snapThreshold = DefaultSnapThreshold,
        double verticalGap = DefaultVerticalGap)
    {
        var snappedLeft = moving.Left;
        var snappedTop = moving.Top;
        var bestDx = snapThreshold + 0.001;
        var bestDy = snapThreshold + 0.001;
        var snappedX = false;
        var snappedY = false;

        foreach (var other in others)
        {
            if (string.Equals(other.Id, moving.Id, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            // Horizontal candidates: align left edges, align right edges, or sit left/right with standard gap.
            ReadOnlySpan<double> xCandidates =
            [
                other.Left,
                other.Right - moving.Width,
                other.Right + verticalGap,
                other.Left - verticalGap - moving.Width
            ];

            foreach (var candidateX in xCandidates)
            {
                var dx = Math.Abs(moving.Left - candidateX);
                if (dx < bestDx)
                {
                    bestDx = dx;
                    snappedLeft = candidateX;
                    snappedX = true;
                }
            }

            // Vertical candidates: stack below with gap, stack above with gap, align tops, align bottoms.
            ReadOnlySpan<double> yCandidates =
            [
                other.Bottom + verticalGap,
                other.Top - verticalGap - moving.Height,
                other.Top,
                other.Bottom - moving.Height
            ];

            foreach (var candidateY in yCandidates)
            {
                var dy = Math.Abs(moving.Top - candidateY);
                if (dy < bestDy)
                {
                    bestDy = dy;
                    snappedTop = candidateY;
                    snappedY = true;
                }
            }
        }

        return new SnapResult(snappedLeft, snappedTop, snappedX, snappedY);
    }

    public static IReadOnlyDictionary<string, (double Left, double Top)> BuildDefaultRightStack(
        ScreenRect primaryWorkArea,
        double cardWidth,
        IReadOnlyList<(string Id, double EstimatedHeight)> cards,
        double edgeMargin = DefaultEdgeMargin,
        double verticalGap = DefaultVerticalGap)
    {
        var result = new Dictionary<string, (double Left, double Top)>(StringComparer.OrdinalIgnoreCase);
        if (cards.Count == 0)
        {
            return result;
        }

        var currentLeft = primaryWorkArea.Right - cardWidth - edgeMargin;
        var currentTop = primaryWorkArea.Top + edgeMargin;
        var maxBottom = primaryWorkArea.Bottom - edgeMargin;

        foreach (var (id, rawHeight) in cards)
        {
            var height = Math.Max(40.0, rawHeight);
            if (currentTop > primaryWorkArea.Top + edgeMargin && currentTop + height > maxBottom)
            {
                // Wrap into a clean uniform column to the left if vertical stack exceeds screen height.
                currentLeft = Math.Max(primaryWorkArea.Left + edgeMargin, currentLeft - cardWidth - verticalGap);
                currentTop = primaryWorkArea.Top + edgeMargin;
            }

            result[id] = (Math.Max(primaryWorkArea.Left, currentLeft), currentTop);
            currentTop += height + verticalGap;
        }

        return result;
    }
}
