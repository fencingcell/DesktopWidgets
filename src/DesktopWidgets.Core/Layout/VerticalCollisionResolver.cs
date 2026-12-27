namespace DesktopWidgets.Core.Layout;

public sealed record VerticalPushAdjustment(string WidgetId, double NewTop, bool WasPushed);

/// <summary>
/// Resolves vertical overlaps in stacked columns whenever a widget dynamically grows or shrinks
/// (e.g. BatteryWidget expanding when a new Bluetooth device connects).
/// Pushes overlapping widgets below cleanly downward with uniform spacing, and pulls previously
/// displaced widgets back toward their resting Top when the upper widget shrinks.
/// </summary>
public static class VerticalCollisionResolver
{
    public static IReadOnlyList<VerticalPushAdjustment> Resolve(
        string resizedWidgetId,
        IReadOnlyList<WidgetRect> currentWidgets,
        IReadOnlyDictionary<string, double> restingTops,
        ScreenRect workArea,
        double verticalGap = SnapAlignmentCalculator.DefaultVerticalGap)
    {
        var resized = currentWidgets.FirstOrDefault(w =>
            string.Equals(w.Id, resizedWidgetId, StringComparison.OrdinalIgnoreCase));
        if (string.IsNullOrEmpty(resized.Id))
        {
            return [];
        }

        // Collect all widgets in the same visual column (horizontal overlap >= 40% of narrower width)
        // sorted strictly top-to-bottom by their resting (or current) Top.
        var column = currentWidgets
            .Where(w => string.Equals(w.Id, resized.Id, StringComparison.OrdinalIgnoreCase) ||
                        AreInSameColumn(resized, w))
            .OrderBy(w => restingTops.TryGetValue(w.Id, out var rest) ? rest : w.Top)
            .ThenBy(w => w.Top)
            .ToList();

        var resizedIdx = column.FindIndex(w =>
            string.Equals(w.Id, resized.Id, StringComparison.OrdinalIgnoreCase));
        if (resizedIdx < 0 || resizedIdx == column.Count - 1)
        {
            return [];
        }

        var adjustments = new List<VerticalPushAdjustment>();
        var cursorBottom = resized.Bottom;

        for (var i = resizedIdx + 1; i < column.Count; i++)
        {
            var widget = column[i];
            var restingTop = restingTops.TryGetValue(widget.Id, out var rest) ? rest : widget.Top;
            var minAllowedTop = cursorBottom + verticalGap;

            double desiredTop;
            bool pushed;
            if (minAllowedTop > restingTop)
            {
                desiredTop = minAllowedTop;
                pushed = true;
            }
            else
            {
                // Upper widget shrank back: smoothly relax toward user's resting Top.
                desiredTop = restingTop;
                pushed = false;
            }

            var maxTop = Math.Max(workArea.Top, workArea.Bottom - widget.Height);
            desiredTop = Math.Clamp(desiredTop, workArea.Top, maxTop);

            if (Math.Abs(desiredTop - widget.Top) >= 0.5)
            {
                adjustments.Add(new VerticalPushAdjustment(widget.Id, Math.Round(desiredTop), pushed));
            }

            cursorBottom = desiredTop + widget.Height;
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
