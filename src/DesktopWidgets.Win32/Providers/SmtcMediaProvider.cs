using DesktopWidgets.Core.Logging;
using DesktopWidgets.Core.Models;
using DesktopWidgets.Core.Providers;
using Windows.Media.Control;
using Windows.Storage.Streams;

namespace DesktopWidgets.Win32.Providers;

public sealed class SmtcMediaProvider : IMediaProvider
{
    private const int MaxThumbnailBytes = 512 * 1024;
    private readonly SemaphoreSlim _refreshLock = new(1, 1);

    private GlobalSystemMediaTransportControlsSessionManager? _manager;
    private GlobalSystemMediaTransportControlsSession? _currentSession;
    private MediaSessionSnapshot _current = MediaSessionSnapshot.Empty;
    private string _lastTrackKey = string.Empty;
    private byte[]? _cachedThumbnail;
    private bool _disposed;

    public event EventHandler<MediaSessionSnapshot>? SessionChanged;
    public MediaSessionSnapshot Current => _current;

    public async Task InitializeAsync(CancellationToken ct = default)
    {
        if (_disposed) return;

        try
        {
            _manager = await GlobalSystemMediaTransportControlsSessionManager.RequestAsync().AsTask(ct).ConfigureAwait(false);
            _manager.CurrentSessionChanged += OnCurrentSessionChanged;
            _manager.SessionsChanged += OnSessionsChanged;

            AttachToSession(_manager.GetCurrentSession());
            await RefreshSnapshotAsync(ct).ConfigureAwait(false);
            AppLogger.Info("SmtcMediaProvider initialized.");
        }
        catch (Exception ex)
        {
            AppLogger.Warn($"SmtcMediaProvider initialization failed: {ex.Message}");
        }
    }

    public async Task TogglePlayPauseAsync(CancellationToken ct = default)
    {
        var session = _currentSession ?? _manager?.GetCurrentSession();
        if (session is null) return;
        try
        {
            await session.TryTogglePlayPauseAsync().AsTask(ct).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            AppLogger.Warn($"SMTC TogglePlayPause failed: {ex.Message}");
        }
    }

    public async Task NextTrackAsync(CancellationToken ct = default)
    {
        var session = _currentSession ?? _manager?.GetCurrentSession();
        if (session is null) return;
        try
        {
            await session.TrySkipNextAsync().AsTask(ct).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            AppLogger.Warn($"SMTC NextTrack failed: {ex.Message}");
        }
    }

    public async Task PreviousTrackAsync(CancellationToken ct = default)
    {
        var session = _currentSession ?? _manager?.GetCurrentSession();
        if (session is null) return;
        try
        {
            await session.TrySkipPreviousAsync().AsTask(ct).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            AppLogger.Warn($"SMTC PreviousTrack failed: {ex.Message}");
        }
    }

    private void OnCurrentSessionChanged(GlobalSystemMediaTransportControlsSessionManager sender, CurrentSessionChangedEventArgs args)
    {
        AttachToSession(sender.GetCurrentSession());
        _ = RefreshSnapshotAsync(CancellationToken.None);
    }

    private void OnSessionsChanged(GlobalSystemMediaTransportControlsSessionManager sender, SessionsChangedEventArgs args)
    {
        var active = sender.GetCurrentSession();
        if (active != _currentSession)
        {
            AttachToSession(active);
        }
        _ = RefreshSnapshotAsync(CancellationToken.None);
    }

    private void AttachToSession(GlobalSystemMediaTransportControlsSession? session)
    {
        if (_currentSession is not null)
        {
            try
            {
                _currentSession.MediaPropertiesChanged -= OnSessionDetailChanged;
                _currentSession.PlaybackInfoChanged -= OnSessionDetailChanged;
                _currentSession.TimelinePropertiesChanged -= OnSessionDetailChanged;
            }
            catch { }
        }

        _currentSession = session;
        if (_currentSession is not null)
        {
            _currentSession.MediaPropertiesChanged += OnSessionDetailChanged;
            _currentSession.PlaybackInfoChanged += OnSessionDetailChanged;
            _currentSession.TimelinePropertiesChanged += OnSessionDetailChanged;
        }
    }

    private void OnSessionDetailChanged(GlobalSystemMediaTransportControlsSession sender, object args)
    {
        _ = RefreshSnapshotAsync(CancellationToken.None);
    }

    private async Task RefreshSnapshotAsync(CancellationToken ct)
    {
        if (_disposed) return;

        await _refreshLock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var session = _currentSession ?? _manager?.GetCurrentSession();
            if (session is null)
            {
                _lastTrackKey = string.Empty;
                _cachedThumbnail = null;
                Publish(MediaSessionSnapshot.Empty);
                return;
            }

            GlobalSystemMediaTransportControlsSessionMediaProperties? props = null;
            try
            {
                props = await session.TryGetMediaPropertiesAsync().AsTask(ct).ConfigureAwait(false);
            }
            catch { }

            var playback = session.GetPlaybackInfo();
            var timeline = session.GetTimelineProperties();

            var title = props?.Title?.Trim() ?? string.Empty;
            var artist = props?.Artist?.Trim() ?? string.Empty;
            var album = props?.AlbumTitle?.Trim() ?? string.Empty;
            var appId = session.SourceAppUserModelId ?? string.Empty;
            var isPlaying = playback?.PlaybackStatus == GlobalSystemMediaTransportControlsSessionPlaybackStatus.Playing;

            var duration = timeline is not null && timeline.EndTime > timeline.StartTime
                ? timeline.EndTime - timeline.StartTime
                : TimeSpan.Zero;
            var position = timeline is not null && timeline.Position >= timeline.StartTime
                ? timeline.Position - timeline.StartTime
                : TimeSpan.Zero;
            if (duration > TimeSpan.Zero && position > duration)
            {
                position = duration;
            }

            var trackKey = $"{appId}|{title}|{artist}|{album}";
            byte[]? thumb = _cachedThumbnail;
            if (!string.Equals(trackKey, _lastTrackKey, StringComparison.Ordinal))
            {
                _lastTrackKey = trackKey;
                thumb = await TryReadThumbnailAsync(props?.Thumbnail, ct).ConfigureAwait(false);
                _cachedThumbnail = thumb;
            }

            var hasContent = !string.IsNullOrWhiteSpace(title) || isPlaying;
            var snapshot = hasContent
                ? new MediaSessionSnapshot(
                    HasSession: true,
                    Title: string.IsNullOrWhiteSpace(title) ? "正在播放" : title,
                    Artist: artist,
                    AlbumTitle: album,
                    SourceAppId: appId,
                    IsPlaying: isPlaying,
                    Position: position,
                    Duration: duration,
                    ThumbnailBytes: thumb,
                    CapturedAtUtc: DateTimeOffset.UtcNow)
                : MediaSessionSnapshot.Empty;

            Publish(snapshot);
        }
        catch (Exception ex)
        {
            AppLogger.Warn($"SMTC refresh error: {ex.Message}");
        }
        finally
        {
            _refreshLock.Release();
        }
    }

    private static async Task<byte[]?> TryReadThumbnailAsync(IRandomAccessStreamReference? thumbRef, CancellationToken ct)
    {
        if (thumbRef is null) return null;
        try
        {
            using var stream = await thumbRef.OpenReadAsync().AsTask(ct).ConfigureAwait(false);
            if (stream.Size == 0 || stream.Size > MaxThumbnailBytes * 4)
            {
                return null;
            }

            var length = (uint)Math.Min(stream.Size, MaxThumbnailBytes);
            using var reader = new DataReader(stream);
            var loaded = await reader.LoadAsync(length).AsTask(ct).ConfigureAwait(false);
            if (loaded == 0) return null;

            var bytes = new byte[loaded];
            reader.ReadBytes(bytes);
            return bytes;
        }
        catch
        {
            return null;
        }
    }

    private void Publish(MediaSessionSnapshot snapshot)
    {
        _current = snapshot;
        SessionChanged?.Invoke(this, snapshot);
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;

        AttachToSession(null);
        if (_manager is not null)
        {
            try
            {
                _manager.CurrentSessionChanged -= OnCurrentSessionChanged;
                _manager.SessionsChanged -= OnSessionsChanged;
            }
            catch { }
            _manager = null;
        }
        _refreshLock.Dispose();
    }
}
