namespace DesktopWidgets.Core.Search;

public enum PullGesturePhase
{
    Idle,
    MiddleDown,
    Passthrough,
    Pulling,
    ArmedToCommit
}

public enum PullGestureAction
{
    None,
    PullUpdated,
    Commit,
    Cancel
}

public readonly record struct PullGestureUpdate(
    PullGestureAction Action,
    PullGesturePhase Phase,
    double Progress,
    double VisualOffsetDp,
    bool IsArmed,
    bool SendCancelMode);

public enum AppLaunchKind
{
    FileOrShortcut,
    UwpAppUserModelId
}

public sealed record AppIndexEntry(
    string AppKey,
    string DisplayName,
    string LaunchTarget,
    AppLaunchKind LaunchKind,
    string? WorkingDirectory = null,
    string? ExecutableAlias = null,
    string? Subtitle = null,
    string? IconSourcePath = null);

public sealed record SearchUsageRecord(
    string AppKey,
    int LaunchCount,
    DateTimeOffset LastUsedUtc);

public enum SearchResultKind
{
    Calculator,
    App,
    Url,
    WebSearch
}

public sealed record SearchResultItem(
    SearchResultKind Kind,
    string Title,
    string Subtitle,
    string BadgeText,
    string ExecutionValue,
    AppIndexEntry? AppEntry = null,
    double Score = 0);

public sealed record SearchQueryOutput(
    string NormalizedQuery,
    string ActiveEngineBadge,
    IReadOnlyList<SearchResultItem> Items);

public sealed record AppMatchResult(
    AppIndexEntry Entry,
    double Score);
