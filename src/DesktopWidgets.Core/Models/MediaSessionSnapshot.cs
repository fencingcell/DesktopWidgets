namespace DesktopWidgets.Core.Models;

public sealed record MediaSessionSnapshot(
    bool HasSession,
    string Title,
    string Artist,
    string AlbumTitle,
    string SourceAppId,
    bool IsPlaying,
    TimeSpan Position,
    TimeSpan Duration,
    byte[]? ThumbnailBytes,
    DateTimeOffset CapturedAtUtc)
{
    public static MediaSessionSnapshot Empty { get; } = new(
        HasSession: false,
        Title: string.Empty,
        Artist: string.Empty,
        AlbumTitle: string.Empty,
        SourceAppId: string.Empty,
        IsPlaying: false,
        Position: TimeSpan.Zero,
        Duration: TimeSpan.Zero,
        ThumbnailBytes: null,
        CapturedAtUtc: DateTimeOffset.UtcNow);
}
