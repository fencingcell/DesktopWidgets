using System.IO;
using System.Windows;
using System.Windows.Media.Imaging;
using DesktopWidgets.Core.Models;

namespace DesktopWidgets.App.Views;

public partial class MediaWidget : WidgetWindowBase
{
    private MediaSessionSnapshot _snapshot = MediaSessionSnapshot.Empty;
    private byte[]? _lastThumbRef;
    private bool _hideWhenIdle;

    public event Func<Task>? PreviousRequested;
    public event Func<Task>? PlayPauseRequested;
    public event Func<Task>? NextRequested;

    public MediaWidget() : base("media")
    {
        InitializeComponent();
    }

    public void SetHideWhenIdle(bool hideWhenIdle)
    {
        _hideWhenIdle = hideWhenIdle;
        ApplyVisibilityState();
    }

    public void UpdateSnapshot(MediaSessionSnapshot snapshot)
    {
        _snapshot = snapshot;

        if (!snapshot.HasSession)
        {
            IdlePanel.Visibility = Visibility.Visible;
            ActivePanel.Visibility = Visibility.Collapsed;
            ApplyVisibilityState();
            return;
        }

        IdlePanel.Visibility = Visibility.Collapsed;
        ActivePanel.Visibility = Visibility.Visible;

        TitleText.Text = snapshot.Title;
        ArtistText.Text = string.IsNullOrWhiteSpace(snapshot.Artist) ? snapshot.AlbumTitle : snapshot.Artist;
        PlayPauseGlyph.Text = snapshot.IsPlaying ? "\uE769" : "\uE768";

        UpdateTimelineDisplay(snapshot.Position, snapshot.Duration);

        if (!ReferenceEquals(_lastThumbRef, snapshot.ThumbnailBytes))
        {
            _lastThumbRef = snapshot.ThumbnailBytes;
            UpdateThumbnail(snapshot.ThumbnailBytes);
        }

        ApplyVisibilityState();
    }

    public void TickInterpolatedProgress()
    {
        if (!_snapshot.HasSession || !_snapshot.IsPlaying || _snapshot.Duration <= TimeSpan.Zero)
        {
            return;
        }

        var elapsed = DateTimeOffset.UtcNow - _snapshot.CapturedAtUtc;
        var pos = _snapshot.Position + elapsed;
        if (pos > _snapshot.Duration) pos = _snapshot.Duration;
        UpdateTimelineDisplay(pos, _snapshot.Duration);
    }

    private void UpdateTimelineDisplay(TimeSpan pos, TimeSpan dur)
    {
        if (dur > TimeSpan.Zero)
        {
            ProgressBarTrack.Value = Math.Clamp(pos.TotalSeconds / dur.TotalSeconds * 100.0, 0.0, 100.0);
            TimelineText.Text = $"{FormatSpan(pos)} / {FormatSpan(dur)}";
        }
        else
        {
            ProgressBarTrack.Value = 0;
            TimelineText.Text = _snapshot.IsPlaying ? "播放中" : "已暂停";
        }
    }

    private void UpdateThumbnail(byte[]? bytes)
    {
        if (bytes is null || bytes.Length == 0)
        {
            AlbumArtImage.Source = null;
            FallbackArtGlyph.Visibility = Visibility.Visible;
            return;
        }

        try
        {
            using var ms = new MemoryStream(bytes);
            var bmp = new BitmapImage();
            bmp.BeginInit();
            bmp.CacheOption = BitmapCacheOption.OnLoad;
            bmp.DecodePixelWidth = 128;
            bmp.StreamSource = ms;
            bmp.EndInit();
            bmp.Freeze();

            AlbumArtImage.Source = bmp;
            FallbackArtGlyph.Visibility = Visibility.Collapsed;
        }
        catch
        {
            AlbumArtImage.Source = null;
            FallbackArtGlyph.Visibility = Visibility.Visible;
        }
    }

    private void ApplyVisibilityState()
    {
        if (_hideWhenIdle && !_snapshot.HasSession)
        {
            Opacity = 0;
            IsHitTestVisible = false;
        }
        else
        {
            Opacity = 1;
            IsHitTestVisible = true;
        }
    }

    private static string FormatSpan(TimeSpan ts)
        => ts.TotalHours >= 1
            ? $"{(int)ts.TotalHours}:{ts.Minutes:D2}:{ts.Seconds:D2}"
            : $"{ts.Minutes:D2}:{ts.Seconds:D2}";

    private async void OnPrevClick(object sender, RoutedEventArgs e)
    {
        e.Handled = true;
        if (PreviousRequested is not null) await PreviousRequested.Invoke();
    }

    private async void OnPlayPauseClick(object sender, RoutedEventArgs e)
    {
        e.Handled = true;
        if (PlayPauseRequested is not null) await PlayPauseRequested.Invoke();
    }

    private async void OnNextClick(object sender, RoutedEventArgs e)
    {
        e.Handled = true;
        if (NextRequested is not null) await NextRequested.Invoke();
    }
}
