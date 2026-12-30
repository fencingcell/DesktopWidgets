namespace DesktopWidgets.Core.Layout;

public sealed record VerticalPushAdjustment(string WidgetId, double NewTop, bool WasPushed)
{
    public double? NewLeft { get; init; }
}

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
        double maxContiguousStackGap = DefaultMaxContiguousStackGap,
        IReadOnlyDictionary<string, double>? restingLefts = null)
    {
        var anchor = currentWidgets.FirstOrDefault(w =>
            string.Equals(w.Id, anchorWidgetId, StringComparison.OrdinalIgnoreCase));
        if (string.IsNullOrEmpty(anchor.Id))
        {
            return [];
        }

        // A displaced card belongs to its saved column until the original stack fits again.
        var anchorAtRest = anchor with { Left = RestingLeft(anchor) };
        bool IsInColumn(WidgetRect widget) => string.Equals(widget.Id, anchor.Id, StringComparison.OrdinalIgnoreCase) ||
            AreInSameColumn(anchorAtRest, widget with { Left = RestingLeft(widget) });

        var column = currentWidgets
            .Where(IsInColumn)
            .OrderBy(w => restingTops.TryGetValue(w.Id, out var rest) ? rest : w.Top)
            .ThenBy(w => w.Top)
            .ToList();

        if (column.Count < 2)
        {
            return [];
        }

        var adjustments = new List<VerticalPushAdjustment>();
        var occupied = currentWidgets.Where(widget => !IsInColumn(widget) && hiddenWidgetIds?.Contains(widget.Id) != true).ToList();
        occupied.AddRange(occupied.Where(widget => Math.Abs(RestingLeft(widget) - widget.Left) >= 0.5)
            .Select(widget => widget with { Left = RestingLeft(widget) }).ToArray());

        double? lastVisibleBottom = null;         // Bottom of the most recent visible card in the column (prevents overlap globally)
        double? lastVisibleBottomInStack = null;  // Bottom of the most recent visible card in the CURRENT contiguous stack
        double? firstHiddenTopInStack = null;     // RestingTop if the current contiguous stack starts with hidden card(s)
        double? prevRestingBottom = null;         // Resting bottom of immediately preceding card (visible or hidden)
        var stackHasHiddenCard = false;
        var stackHasShrunkCard = false;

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
            var restingGap = prevRestingBottom.HasValue
                ? restingTop - prevRestingBottom.Value
                : double.PositiveInfinity;
            var isContiguous = prevRestingBottom.HasValue && restingGap <= maxContiguousStackGap;

            if (!isContiguous)
            {
                // Start of an independent vertical stack in the same column — do not pull across deliberate gaps.
                stackHasHiddenCard = false;
                stackHasShrunkCard = false;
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
            else if (stackHasShrunkCard && isContiguous && lastVisibleBottomInStack.HasValue)
            {
                // Preserve tight resting gap (at least verticalGap) when an upper card in this contiguous stack shrank.
                var effectiveGap = Math.Clamp(restingGap, verticalGap, maxContiguousStackGap);
                desiredTop = lastVisibleBottomInStack.Value + effectiveGap;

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

            var targetLeft = RestingLeft(widget);
            var maxTop = Math.Max(workArea.Top, workArea.Bottom - widget.Height);
            if (lastVisibleBottom.HasValue && lastVisibleBottom.Value + verticalGap > maxTop &&
                FindOverflowPosition(widget with { Left = targetLeft, Top = maxTop }, workArea, occupied, verticalGap) is { } overflow)
            {
                AddAdjustment(widget, overflow.Left, overflow.Top, restingTop);
                occupied.Add(widget with { Left = overflow.Left, Top = overflow.Top });
                prevRestingBottom = restingTop + restingHeight;
                continue;
            }

            var roundedTop = Math.Round(Math.Clamp(desiredTop, workArea.Top, maxTop));
            AddAdjustment(widget, targetLeft, roundedTop, restingTop);

            if (widget.Height < restingHeight - 0.5)
            {
                stackHasShrunkCard = true;
            }

            lastVisibleBottom = roundedTop + widget.Height;
            lastVisibleBottomInStack = roundedTop + widget.Height;
            prevRestingBottom = restingTop + restingHeight;
        }

        return adjustments;

        double RestingLeft(WidgetRect widget) => restingLefts is not null && restingLefts.TryGetValue(widget.Id, out var left)
            ? left : widget.Left;

        void AddAdjustment(WidgetRect widget, double left, double top, double restingTop)
        {
            var movedSideways = Math.Abs(left - widget.Left) >= 0.5;
            if (movedSideways || Math.Abs(top - widget.Top) >= 0.5)
            {
                adjustments.Add(new VerticalPushAdjustment(widget.Id, top, top > restingTop + 0.5)
                {
                    NewLeft = movedSideways ? left : null
                });
            }
        }
    }

    private static (double Left, double Top)? FindOverflowPosition(
        WidgetRect widget, ScreenRect area, IReadOnlyList<WidgetRect> occupied, double gap)
    {
        if (widget.Height > area.Height || widget.Width + gap <= 0) return null;

        var step = widget.Width + gap;
        var inward = widget.Left + widget.Width / 2 >= area.CenterX ? -1 : 1;
        var maxTop = area.Bottom - widget.Height;
        int[] directions = [inward, -inward];
        for (var distance = step; distance <= area.Width; distance += step)
        {
            foreach (var direction in directions)
            {
                var left = widget.Left + direction * distance;
                if (left < area.Left || left + widget.Width > area.Right) continue;

                var neighbors = occupied.Where(other => left < other.Right + gap && left + widget.Width + gap > other.Left).ToArray();
                var possibleTops = neighbors.SelectMany(other => new[] { other.Top - gap - widget.Height, other.Bottom + gap })
                    .Prepend(widget.Top)
                    .Where(top => top >= area.Top && top <= maxTop)
                    .OrderBy(top => Math.Abs(top - widget.Top));
                foreach (var top in possibleTops)
                {
                    if (neighbors.All(other => top >= other.Bottom + gap || top + widget.Height + gap <= other.Top))
                    {
                        return (left, top);
                    }
                }
            }
        }
        return null;
    }

    public static WidgetRect GetColumnAnimationStart(
        WidgetRect current, WidgetRect target, ScreenRect workArea, IReadOnlyList<WidgetRect> occupied)
    {
        if (HasClearPath(current)) return current;

        // A shorter approach inside the destination lane avoids sliding through newly placed cards.
        const double maxApproach = 36;
        var dx = Math.Clamp(current.Left - target.Left, -maxApproach, maxApproach);
        var dy = Math.Clamp(current.Top - target.Top, -maxApproach, maxApproach);
        for (var fraction = 1.0; fraction >= 0.25; fraction /= 2)
        {
            var side = target with { Left = target.Left + dx * fraction };
            var vertical = target with { Top = target.Top + dy * fraction };
            if (Math.Abs(dx) >= Math.Abs(dy))
            {
                if (Math.Abs(dx) * fraction >= 1 && HasClearPath(side)) return side;
                if (Math.Abs(dy) * fraction >= 1 && HasClearPath(vertical)) return vertical;
            }
            else
            {
                if (Math.Abs(dy) * fraction >= 1 && HasClearPath(vertical)) return vertical;
                if (Math.Abs(dx) * fraction >= 1 && HasClearPath(side)) return side;
            }
        }
        return target;

        bool HasClearPath(WidgetRect start)
        {
            var bounds = GetMovementBounds(start, target);
            return bounds.Left >= workArea.Left && bounds.Right <= workArea.Right &&
                   bounds.Top >= workArea.Top && bounds.Bottom <= workArea.Bottom &&
                   occupied.All(other => bounds.Left >= other.Right || bounds.Right <= other.Left ||
                                         bounds.Top >= other.Bottom || bounds.Bottom <= other.Top);
        }
    }

    public static WidgetRect GetMovementBounds(WidgetRect start, WidgetRect target)
    {
        var left = Math.Min(start.Left, target.Left);
        var top = Math.Min(start.Top, target.Top);
        return new WidgetRect(target.Id, left, top, Math.Max(start.Right, target.Right) - left,
            Math.Max(start.Bottom, target.Bottom) - top);
    }

    public static bool AreInSameColumn(WidgetRect a, WidgetRect b)
    {
        var overlap = Math.Min(a.Right, b.Right) - Math.Max(a.Left, b.Left);
        if (overlap <= 0) return false;
        var minWidth = Math.Max(1.0, Math.Min(a.Width, b.Width));
        return overlap / minWidth >= 0.40;
    }
}
