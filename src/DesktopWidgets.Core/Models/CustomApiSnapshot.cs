namespace DesktopWidgets.Core.Models;

public sealed record CustomApiFieldValue(
    string Label,
    string FormattedValue);

public sealed record CustomApiSnapshot(
    string WidgetId,
    string Title,
    IReadOnlyList<CustomApiFieldValue> Values,
    DateTimeOffset UpdatedAtUtc,
    bool IsStale,
    string? LastError);
