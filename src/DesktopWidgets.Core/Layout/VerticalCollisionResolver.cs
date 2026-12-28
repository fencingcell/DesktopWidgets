namespace DesktopWidgets.Core.Layout;

public sealed record VerticalPushAdjustment(string WidgetId, double NewTop, bool WasPushed);

/// <summary>
/// Resolves vertical layout in stacked columns whenever a widget dynamically grows, shrinks,
/// auto-hides (e.g. MediaWidget when idle or BatteryWidget when empty), or reappears.
/// - Pushes overlapping widgets below cleanly downward with uniform spacing.
/// - Pulls contiguously stacked widgets below an auto-hidden card smoothly upward to close gaps.
/// - Preserves intentional large gaps between separate stacks in the same column.
/// - Relaxes displaced widgets back to their resting Top once upper cards shrink or reappear.
/// </summary>
public static class VerticalCollisionResolver
{
    public const double DefaultMaxContiguousStackGap = 64.0;

    public static IReadOnlyList<VerticalPushAdjustment> Resolve(
        string anchorWidgetId,
        IReadOnlyList<WidgetRect> currentWidgets,
        IReadOnlyDictionary<string, double> restingTops,
        ScreenRect workArea,
        double verticalGap = SnapAlignmentCalculator.DefaultVerticalGap,
        IReadOnlySet<string>? hiddenWidgetIds = null,
        IReadOnlyDictionary<string, double>? restingHeights = null,
        double maxContiguousStackGap = DefaultMaxContiguousStackGap)
    {
        var anchor = currentWidgets.FirstOrDefault(w =>
            string.Equals(w.Id, anchorWidgetId, StringComparison.OrdinalIgnoreCase));
        if (string.IsNullOrEmpty(anchor.Id))
        {
            return [];
        }

        // Collect all widgets in the same visual column (horizontal overlap >= 40% of narrower width)
        // sorted strictly top-to-bottom by their resting (or current) Top.
        var column = currentWidgets
            .Where(w => string.Equals(w.Id, anchor.Id, StringComparison.OrdinalIgnoreCase) ||
                        AreInSameColumn(anchor, w))
            .OrderBy(w => restingTops.TryGetValue(w.Id, out var rest) ? rest : w.Top)
            .ThenBy(w => w.Top)
            .ToList();

        if (column.Count < 2)
        {
            return [];
        }

        var adjustments = new List<VerticalPushAdjustment>();

        double? lastVisibleBottom = null;         // Bottom of the most recent visible card in the column (prevents overlap globally)
        double? lastVisibleBottomInStack = null;  // Bottom of the most recent visible card in the CURRENT contiguous stack
        double? firstHiddenTopInStack = null;     // RestingTop if the current contiguous stack starts with hidden card(s)
        double? prevRestingBottom = null;         // Resting bottom of immediately preceding card (visible or hidden)
        var stackHasHiddenCard = false;

        for (var i = 0; i < column.Count; i++)
        {
            var widget = column[i];
            var restingTop = restingTops.TryGetValue(widget.Id, out var rest) ? rest : widget.Top;
            var restingHeight = restingHeights is not null &&
                                restingHeights.TryGetValue(widget.Id, out var rh) &&
                                rh > 1.0
                ? rh
                : widget.Height;

            var isHidden = hiddenWidgetIds is not null && hiddenWidgetIds.Contains(widget.Id);
            var isContiguous = prevRestingBottom.HasValue &&
                               (restingTop - prevRestingBottom.Value) <= maxContiguousStackGap;

            if (!isContiguous)
            {
                // Start of an independent vertical stack in the same column — do not pull across deliberate gaps.
                stackHasHiddenCard = false;
                firstHiddenTopInStack = null;
                lastVisibleBottomInStack = null;
            }

            if (isHidden)
            {
                if (!stackHasHiddenCard && !lastVisibleBottomInStack.HasValue)
                {
                    firstHiddenTopInStack = restingTop;
                }
                stackHasHiddenCard = true;
                prevRestingBottom = restingTop + restingHeight;
                continue;
            }

            double desiredTop;
            if (stackHasHiddenCard)
            {
                if (lastVisibleBottomInStack.HasValue && isContiguous)
                {
                    desiredTop = lastVisibleBottomInStack.Value + verticalGap;
                }
                else if (firstHiddenTopInStack.HasValue)
                {
                    desiredTop = firstHiddenTopInStack.Value;
                }
                else
                {
                    desiredTop = restingTop;
                }

                // Still prevent overlapping any visible card higher in the column if an upper stack expanded.
                if (lastVisibleBottom.HasValue && lastVisibleBottom.Value + verticalGap > desiredTop)
                {
                    desiredTop = lastVisibleBottom.Value + verticalGap;
                }
            }
            else
            {
                var minAllowedTop = lastVisibleBottom.HasValue
                    ? lastVisibleBottom.Value + verticalGap
                    : double.NegativeInfinity;

                desiredTop = minAllowedTop > restingTop ? minAllowedTop : restingTop;
            }

            var maxTop = Math.Max(workArea.Top, workArea.Bottom - widget.Height);
            desiredTop = Math.Clamp(desiredTop, workArea.Top, maxTop);
            var roundedTop = Math.Round(desiredTop);
            var wasPushed = roundedTop > restingTop + 0.5;

            if (Math.Abs(roundedTop - widget.Top) >= 0.5)
            {
                adjustments.Add(new VerticalPushAdjustment(widget.Id, roundedTop, wasPushed));
            }

            lastVisibleBottom = roundedTop + widget.Height;
            lastVisibleBottomInStack = roundedTop + widget.Height;
            prevRestingBottom = restingTop + restingHeight;
        }

        return adjustments;
    }

    public static bool AreInSameColumn(WidgetRect a, WidgetRect b)
    {
        var overlap = Math.Min(a.Right, b.Right) - Math.Max(a.Left, b.Left);
        if (overlap <= 0) return false;
        var minWidth = Math.Max(1.0, Math.Min(a.Width, b.Width));
        return overlap / minWidth >= 0.40;
    }
}
