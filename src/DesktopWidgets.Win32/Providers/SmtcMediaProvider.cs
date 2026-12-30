using DesktopWidgets.Core.Logging;
using DesktopWidgets.Core.Models;
using DesktopWidgets.Core.Providers;
using Windows.Media.Control;
using Windows.Storage.Streams;

namespace DesktopWidgets.Win32.Providers;

public sealed class SmtcMediaProvider : IMediaProvider
{
    private const int MaxThumbnailBytes = 4 * 1024 * 1024;
    private readonly SemaphoreSlim _refreshLock = new(1, 1);

    private GlobalSystemMediaTransportControlsSessionManager? _manager;
    private GlobalSystemMediaTransportControlsSession? _currentSession;
    private MediaSessionSnapshot _current = MediaSessionSnapshot.Empty;
    private string _lastTrackKey = string.Empty;
    private byte[]? _cachedThumbnail;
    private volatile bool _disposed;
    private readonly object _subscriptionGate = new();

    public event EventHandler<MediaSessionSnapshot>? SessionChanged;
    public MediaSessionSnapshot Current => _current;

    public async Task InitializeAsync(CancellationToken ct = default)
    {
        if (_disposed) return;

        try
        {
            var manager = await GlobalSystemMediaTransportControlsSessionManager.RequestAsync().AsTask(ct).ConfigureAwait(false);
            lock (_subscriptionGate)
            {
                if (_disposed) return;
                _manager = manager;
                manager.CurrentSessionChanged += OnCurrentSessionChanged;
                manager.SessionsChanged += OnSessionsChanged;
                BindSession(manager.GetCurrentSession());
            }
            await RefreshSnapshotAsync(forceReloadThumbnail: true, ct).ConfigureAwait(false);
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
        _ = RefreshSnapshotAsync(forceReloadThumbnail: true, CancellationToken.None);
    }

    private void OnSessionsChanged(GlobalSystemMediaTransportControlsSessionManager sender, SessionsChangedEventArgs args)
    {
        var active = sender.GetCurrentSession();
        if (active != _currentSession)
        {
            AttachToSession(active);
        }
        _ = RefreshSnapshotAsync(forceReloadThumbnail: true, CancellationToken.None);
    }

    private void AttachToSession(GlobalSystemMediaTransportControlsSession? session)
    {
        lock (_subscriptionGate)
        {
            if (_disposed) return;
            BindSession(session);
        }
    }

    private void BindSession(GlobalSystemMediaTransportControlsSession? session)
    {
        if (_currentSession is not null)
        {
            try
            {
                _currentSession.MediaPropertiesChanged -= OnMediaPropertiesChanged;
                _currentSession.PlaybackInfoChanged -= OnPlaybackOrTimelineChanged;
                _currentSession.TimelinePropertiesChanged -= OnPlaybackOrTimelineChanged;
            }
            catch { }
        }

        _currentSession = session;
        if (_currentSession is not null)
        {
            _currentSession.MediaPropertiesChanged += OnMediaPropertiesChanged;
            _currentSession.PlaybackInfoChanged += OnPlaybackOrTimelineChanged;
            _currentSession.TimelinePropertiesChanged += OnPlaybackOrTimelineChanged;
        }
    }

    private void OnMediaPropertiesChanged(GlobalSystemMediaTransportControlsSession sender, MediaPropertiesChangedEventArgs args)
    {
        // Always reload thumbnail on MediaPropertiesChanged because many players push updated cover art
        // in a second MediaPropertiesChanged event after the track title has already changed.
        _ = RefreshSnapshotAsync(forceReloadThumbnail: true, CancellationToken.None);
    }

    private void OnPlaybackOrTimelineChanged(GlobalSystemMediaTransportControlsSession sender, object args)
    {
        _ = RefreshSnapshotAsync(forceReloadThumbnail: false, CancellationToken.None);
    }

    private async Task RefreshSnapshotAsync(bool forceReloadThumbnail, CancellationToken ct)
    {
        if (_disposed) return;

        await _refreshLock.WaitAsync(ct).ConfigureAwait(false);
        string? trackChangedToScheduleRetry = null;
        try
        {
            if (_disposed) return;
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
            var timelineReadAt = DateTimeOffset.UtcNow;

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
            // Position refers to the session's timeline timestamp, even when reading it later for a metadata change.
            var positionAt = timeline is not null && timeline.LastUpdatedTime > DateTimeOffset.UnixEpoch &&
                timeline.LastUpdatedTime <= timelineReadAt ? timeline.LastUpdatedTime : timelineReadAt;
            if (duration > TimeSpan.Zero && position > duration)
            {
                position = duration;
            }

            var trackKey = $"{appId}|{title}|{artist}|{album}";
            var trackChanged = !string.Equals(trackKey, _lastTrackKey, StringComparison.Ordinal);
            if (trackChanged)
            {
                _lastTrackKey = trackKey;
                trackChangedToScheduleRetry = trackKey;
            }

            byte[]? thumb = _cachedThumbnail;
            if (trackChanged || forceReloadThumbnail || _cachedThumbnail is null)
            {
                var freshBytes = await TryReadThumbnailAsync(props?.Thumbnail, ct).ConfigureAwait(false);
                if (freshBytes is not null)
                {
                    if (_cachedThumbnail is null || !BytesEqual(_cachedThumbnail, freshBytes))
                    {
                        _cachedThumbnail = freshBytes;
                    }
                    thumb = _cachedThumbnail;
                }
                else if (trackChanged)
                {
                    // Clear stale artwork from the previous track if the new track has no cover yet.
                    _cachedThumbnail = null;
                    thumb = null;
                }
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
                    CapturedAtUtc: positionAt)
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

        // Some desktop players (NetEase / QQ Music / browsers) update SMTC cover art asynchronously
        // ~400-700ms after track title changes without firing a second event. Schedule one quiet re-check.
        if (trackChangedToScheduleRetry is not null && !_disposed)
        {
            var expectedTrack = trackChangedToScheduleRetry;
            _ = Task.Run(async () =>
            {
                try
                {
                    await Task.Delay(650).ConfigureAwait(false);
                    if (!_disposed && string.Equals(_lastTrackKey, expectedTrack, StringComparison.Ordinal))
                    {
                        await RefreshSnapshotAsync(forceReloadThumbnail: true, CancellationToken.None).ConfigureAwait(false);
                    }
                }
                catch { }
            });
        }
    }

    private static async Task<byte[]?> TryReadThumbnailAsync(IRandomAccessStreamReference? thumbRef, CancellationToken ct)
    {
        if (thumbRef is null) return null;
        try
        {
            using var winrtStream = await thumbRef.OpenReadAsync().AsTask(ct).ConfigureAwait(false);
            if (winrtStream.Size == 0 || winrtStream.Size > MaxThumbnailBytes * 2)
            {
                return null;
            }

            winrtStream.Seek(0);
            using var netStream = winrtStream.AsStreamForRead();
            using var ms = new MemoryStream((int)Math.Min(winrtStream.Size, MaxThumbnailBytes));

            var buffer = new byte[16384];
            var total = 0;
            int read;
            while ((read = await netStream.ReadAsync(buffer, ct).ConfigureAwait(false)) > 0)
            {
                if (total + read > MaxThumbnailBytes)
                {
                    return null;
                }
                ms.Write(buffer, 0, read);
                total += read;
            }

            return total > 0 ? ms.ToArray() : null;
        }
        catch
        {
            return null;
        }
    }

    private static bool BytesEqual(byte[] a, byte[] b)
    {
        if (ReferenceEquals(a, b)) return true;
        if (a.Length != b.Length) return false;
        return a.AsSpan().SequenceEqual(b.AsSpan());
    }

    private void Publish(MediaSessionSnapshot snapshot)
    {
        _current = snapshot;
        SessionChanged?.Invoke(this, snapshot);
    }

    public void Dispose()
    {
        lock (_subscriptionGate)
        {
            if (_disposed) return;
            _disposed = true;
            BindSession(null);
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
        }
        // In-flight WinRT requests can still release the semaphore. Its wait handle
        // is never created and it can be collected with this instance.
    }
}
