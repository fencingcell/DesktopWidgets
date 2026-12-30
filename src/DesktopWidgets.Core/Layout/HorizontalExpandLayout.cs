namespace DesktopWidgets.Core.Layout;

public readonly record struct HorizontalExpansionPlacement(
    double ExpandedLeft,
    double ExpandedWidth,
    double DetailWidth,
    bool ExpandsToLeft);

public readonly record struct SideFlyoutPlacement(
    double Left,
    double Width,
    bool OpensToLeft);

/// <summary>
/// Computes horizontal expansion or companion side-flyout bounds so an anchored card
/// (such as CalendarWidget) reveals detail panels toward the screen's inner side while keeping
/// its own column edge rock-steady with sibling cards in the same stack.
/// </summary>
public static class HorizontalExpandLayout
{
    public const double DefaultDetailPaneWidth = 236.0;
    public const double DefaultFlyoutWidth = 248.0;
    public const double DefaultFlyoutGap = 10.0;
    public const double DefaultEdgeMargin = 8.0;

    public static SideFlyoutPlacement ComputeFlyoutBounds(
        double anchorLeft,
        double anchorWidth,
        double desiredFlyoutWidth,
        ScreenRect workArea,
        double gap = DefaultFlyoutGap,
        double edgeMargin = DefaultEdgeMargin)
    {
        var safeAnchorW = Math.Max(120.0, anchorWidth);
        var maxWidth = Math.Max(140.0, workArea.Width - edgeMargin * 2.0);
        var flyoutW = Math.Clamp(desiredFlyoutWidth, 140.0, maxWidth);

        var anchorCenterX = anchorLeft + safeAnchorW / 2.0;
        var workCenterX = workArea.Left + workArea.Width / 2.0;
        var prefersLeft = anchorCenterX >= workCenterX;

        var leftCandidate = anchorLeft - gap - flyoutW;
        var rightCandidate = anchorLeft + safeAnchorW + gap;

        var fitsLeft = leftCandidate >= workArea.Left + edgeMargin - 0.5;
        var fitsRight = rightCandidate + flyoutW <= workArea.Right - edgeMargin + 0.5;

        bool opensToLeft;
        double targetLeft;

        if (prefersLeft)
        {
            if (fitsLeft || !fitsRight)
            {
                opensToLeft = true;
                targetLeft = leftCandidate;
            }
            else
            {
                opensToLeft = false;
                targetLeft = rightCandidate;
            }
        }
        else
        {
            if (fitsRight || !fitsLeft)
            {
                opensToLeft = false;
                targetLeft = rightCandidate;
            }
            else
            {
                opensToLeft = true;
                targetLeft = leftCandidate;
            }
        }

        var minLeft = workArea.Left + edgeMargin;
        var maxLeft = Math.Max(minLeft, workArea.Right - edgeMargin - flyoutW);
        return new SideFlyoutPlacement(
            Left: Math.Round(Math.Clamp(targetLeft, minLeft, maxLeft)),
            Width: Math.Round(flyoutW),
            OpensToLeft: opensToLeft);
    }

    public static HorizontalExpansionPlacement ComputeExpandedBounds(
        double baseLeft,
        double baseWidth,
        double desiredDetailWidth,
        ScreenRect workArea,
        double edgeMargin = DefaultEdgeMargin)
    {
        var safeBaseWidth = Math.Max(120.0, baseWidth);
        var maxAllowedWidth = Math.Max(safeBaseWidth, workArea.Width - edgeMargin * 2.0);
        var clampedDetail = Math.Max(0.0, Math.Min(desiredDetailWidth, maxAllowedWidth - safeBaseWidth));
        var expandedWidth = safeBaseWidth + clampedDetail;

        var cardCenterX = baseLeft + safeBaseWidth / 2.0;
        var workCenterX = workArea.Left + workArea.Width / 2.0;
        var prefersLeft = cardCenterX >= workCenterX;

        var leftExpandX = baseLeft - clampedDetail;
        var rightExpandX = baseLeft;

        var fitsLeft = leftExpandX >= workArea.Left + edgeMargin - 0.5 &&
                       baseLeft + safeBaseWidth <= workArea.Right - edgeMargin + 0.5;
        var fitsRight = rightExpandX >= workArea.Left + edgeMargin - 0.5 &&
                        rightExpandX + expandedWidth <= workArea.Right - edgeMargin + 0.5;

        bool expandsToLeft;
        double targetLeft;

        if (prefersLeft)
        {
            if (fitsLeft)
            {
                expandsToLeft = true;
                targetLeft = leftExpandX;
            }
            else if (fitsRight)
            {
                expandsToLeft = false;
                targetLeft = rightExpandX;
            }
            else
            {
                expandsToLeft = true;
                targetLeft = leftExpandX;
            }
        }
        else
        {
            if (fitsRight)
            {
                expandsToLeft = false;
                targetLeft = rightExpandX;
            }
            else if (fitsLeft)
            {
                expandsToLeft = true;
                targetLeft = leftExpandX;
            }
            else
            {
                expandsToLeft = false;
                targetLeft = rightExpandX;
            }
        }

        var minLeft = workArea.Left + edgeMargin;
        var maxLeft = Math.Max(minLeft, workArea.Right - edgeMargin - expandedWidth);
        var clampedLeft = Math.Clamp(targetLeft, minLeft, maxLeft);

        return new HorizontalExpansionPlacement(
            ExpandedLeft: Math.Round(clampedLeft),
            ExpandedWidth: Math.Round(expandedWidth),
            DetailWidth: Math.Round(clampedDetail),
            ExpandsToLeft: expandsToLeft);
    }
}
