using System.Text.Json.Serialization;
using DesktopWidgets.Core.Services;

namespace DesktopWidgets.Core.Models;

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum CalendarProviderKind
{
    IcloudCalDav,
    IcsSubscription
}

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum CalendarSyncState
{
    Unconfigured,
    Syncing,
    Synced,
    OfflineCached,
    AuthFailed,
    Error
}

public sealed record CalendarSourceInfo(
    string Id,
    string Name,
    string ColorHex,
    CalendarProviderKind ProviderKind,
    string? CTag = null,
    string? HttpETag = null,
    string? LastModified = null,
    bool IsEnabled = true);

public sealed record CalendarEventItem(
    string Uid,
    string CalendarId,
    string CalendarName,
    string CalendarColorHex,
    string Title,
    DateTimeOffset StartLocal,
    DateTimeOffset EndLocal,
    bool IsAllDay,
    string? Location = null,
    string? Description = null,
    string? ActionUrl = null,
    string? SourceHref = null,
    string? ETag = null);

public sealed record CalendarSnapshot(
    CalendarSyncState SyncState,
    string? StatusMessage,
    DateTimeOffset? LastSyncedUtc,
    DateOnly WindowStart,
    DateOnly WindowEnd,
    IReadOnlyList<CalendarSourceInfo> Sources,
    IReadOnlyList<CalendarEventItem> Events,
    string? DiscoveredPrincipalUrl = null,
    string? DiscoveredCalendarHomeUrl = null);

public sealed record CalendarDiscoveryResult(
    bool Success,
    string? ErrorMessage,
    bool IsAuthError,
    string? PrincipalUrl,
    string? CalendarHomeUrl,
    IReadOnlyList<CalendarSourceInfo> Calendars);

public sealed record CalendarMonthCell(
    DateOnly Date,
    bool IsCurrentMonth,
    bool IsToday,
    bool IsSelected,
    int EventCount,
    IReadOnlyList<string> BarColorHexes);

public sealed record CalendarMonthGrid(
    int Year,
    int Month,
    bool WeekStartsOnMonday,
    IReadOnlyList<CalendarMonthCell> Cells);

public sealed record CalendarAgendaProjection(
    DateOnly TargetDate,
    IReadOnlyList<CalendarEventItem> DayEvents,
    CalendarEventItem? NextUpcomingEvent,
    int UpcomingAdditionalCount,
    CalendarEventItem? ImminentEvent,
    bool IsImminentInProgress,
    TimeSpan? TimeUntilImminent,
    RgbColor? ImminentGlowColor);
