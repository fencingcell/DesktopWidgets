using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using DesktopWidgets.Core.Config;
using DesktopWidgets.Core.Localization;
using DesktopWidgets.Core.Models;
using DesktopWidgets.Core.Services;
using Color = System.Windows.Media.Color;

namespace DesktopWidgets.App.Views;

public partial class MediaWidget : WidgetWindowBase
{
    private MediaSessionSnapshot _snapshot = MediaSessionSnapshot.Empty;
    private byte[]? _lastThumbRef;
    private bool _hideWhenIdle;
    private AppLanguage _language = AppLanguage.ZhCN;

    public event Func<Task>? PreviousRequested;
    public event Func<Task>? PlayPauseRequested;
    public event Func<Task>? NextRequested;

    public MediaWidget(Func<LyricsTrack, CancellationToken, Task<LyricsResult>> findLyrics) : base("media")
    {
        _findLyrics = findLyrics;
        InitializeComponent();
        InitializeLyrics();
        ApplyLanguage(AppLanguage.ZhCN);
    }

    public void ApplyLanguage(AppLanguage language)
    {
        _language = language;
        var s = AppStrings.For(language);
        IdleStatusText.Text = s.MediaIdleText;
        PrevButton.ToolTip = s.MediaPrevTip;
        PlayPauseButton.ToolTip = s.MediaPlayPauseTip;
        NextButton.ToolTip = s.MediaNextTip;
        ApplyLyricsLanguage(s);
        if (_snapshot.HasSession)
        {
            UpdateTimelineDisplay(GetPlaybackPosition(), _snapshot.Duration);
        }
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
            // Hide before collapsing ActivePanel -> IdlePanel so LastVisibleHeight retains full active card height.
            if (_hideWhenIdle)
            {
                SetAutoHidden(true);
            }

            IdlePanel.Visibility = Visibility.Visible;
            ActivePanel.Visibility = Visibility.Collapsed;
            AmbientGlowOverlay.Background = null;

            if (!_hideWhenIdle)
            {
                SetAutoHidden(false);
            }
            RefreshLyrics();
            return;
        }

        IdlePanel.Visibility = Visibility.Collapsed;
        ActivePanel.Visibility = Visibility.Visible;

        TitleText.Text = snapshot.Title;
        ArtistText.Text = string.IsNullOrWhiteSpace(snapshot.Artist) ? snapshot.AlbumTitle : snapshot.Artist;
        PlayIconPath.Visibility = snapshot.IsPlaying ? Visibility.Collapsed : Visibility.Visible;
        PauseIconPath.Visibility = snapshot.IsPlaying ? Visibility.Visible : Visibility.Collapsed;

        var position = GetPlaybackPosition();
        UpdateTimelineDisplay(position, snapshot.Duration);

        if (!ReferenceEquals(_lastThumbRef, snapshot.ThumbnailBytes))
        {
            _lastThumbRef = snapshot.ThumbnailBytes;
            UpdateThumbnail(snapshot.ThumbnailBytes);
        }

        ApplyVisibilityState();
        RefreshLyrics();
        UpdateLyricHighlight(position);
        UpdateLyricsClock();
    }

    public void TickInterpolatedProgress()
    {
        if (!_snapshot.HasSession || !_snapshot.IsPlaying || _snapshot.Duration <= TimeSpan.Zero)
        {
            return;
        }

        UpdateTimelineDisplay(GetPlaybackPosition(), _snapshot.Duration);
    }

    private TimeSpan GetPlaybackPosition()
    {
        var position = _snapshot.Position;
        var elapsed = DateTimeOffset.UtcNow - _snapshot.CapturedAtUtc;
        if (_snapshot.IsPlaying && elapsed > TimeSpan.Zero) position += elapsed;
        return _snapshot.Duration > TimeSpan.Zero && position > _snapshot.Duration ? _snapshot.Duration : position;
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
            var s = AppStrings.For(_language);
            ProgressBarTrack.Value = 0;
            TimelineText.Text = _snapshot.IsPlaying ? s.MediaPlaying : s.MediaPaused;
        }
    }

    private void UpdateThumbnail(byte[]? bytes)
    {
        if (bytes is null || bytes.Length == 0)
        {
            ClearThumbnail();
            return;
        }

        try
        {
            using var ms = new MemoryStream(bytes);
            var decoder = BitmapDecoder.Create(ms, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad);
            if (decoder.Frames.Count == 0)
            {
                ClearThumbnail();
                return;
            }

            // Convert to BGRA32 and run AlbumArtCropper to strip white/gray/black SMTC pillarbox bars + square-crop.
            BitmapSource frame = decoder.Frames[0];
            if (frame.PixelWidth > 256 || frame.PixelHeight > 256)
            {
                var scale = 256.0 / Math.Max(frame.PixelWidth, frame.PixelHeight);
                frame = new TransformedBitmap(frame, new ScaleTransform(scale, scale));
            }

            var bgraFrame = new FormatConvertedBitmap(frame, PixelFormats.Bgra32, null, 0);
            var w = bgraFrame.PixelWidth;
            var h = bgraFrame.PixelHeight;
            var stride = w * 4;
            var pixels = new byte[stride * h];
            bgraFrame.CopyPixels(pixels, stride, 0);

            var analysis = AlbumArtCropper.AnalyzeBgra32(pixels, w, h, stride);
            BitmapSource finalSource = bgraFrame;
            if (analysis.CropRect.Width >= 8 && analysis.CropRect.Height >= 8 &&
                (analysis.CropRect.X > 0 || analysis.CropRect.Y > 0 ||
                 analysis.CropRect.Width < w || analysis.CropRect.Height < h))
            {
                finalSource = new CroppedBitmap(
                    bgraFrame,
                    new Int32Rect(analysis.CropRect.X, analysis.CropRect.Y, analysis.CropRect.Width, analysis.CropRect.Height));
            }

            if (finalSource.CanFreeze) finalSource.Freeze();

            var brush = new ImageBrush(finalSource)
            {
                Stretch = Stretch.UniformToFill,
                AlignmentX = AlignmentX.Center,
                AlignmentY = AlignmentY.Center
            };
            RenderOptions.SetBitmapScalingMode(brush, BitmapScalingMode.HighQuality);
            brush.Freeze();

            AlbumArtFrame.Background = brush;
            FallbackArtGlyph.Visibility = Visibility.Collapsed;
            ApplyAmbientGlow(analysis.AmbientAccent);
        }
        catch
        {
            ClearThumbnail();
        }
    }

    private void ClearThumbnail()
    {
        AlbumArtFrame.SetResourceReference(Border.BackgroundProperty, "InnerPillBrush");
        FallbackArtGlyph.Visibility = Visibility.Visible;
        AmbientGlowOverlay.Background = null;
        SetLensAmbientGlow(null);
    }

    private void ApplyAmbientGlow(RgbColor? accent)
    {
        SetLensAmbientGlow(accent);
        if (accent is null)
        {
            AmbientGlowOverlay.Background = null;
            return;
        }

        var c = accent.Value;
        var glow = new RadialGradientBrush
        {
            Center = new System.Windows.Point(0.20, 0.50),
            GradientOrigin = new System.Windows.Point(0.18, 0.45),
            RadiusX = 0.72,
            RadiusY = 0.95
        };
        glow.GradientStops.Add(new GradientStop(Color.FromArgb(0xB8, c.R, c.G, c.B), 0.0));
        glow.GradientStops.Add(new GradientStop(Color.FromArgb(0x40, c.R, c.G, c.B), 0.50));
        glow.GradientStops.Add(new GradientStop(Color.FromArgb(0x00, c.R, c.G, c.B), 1.0));
        glow.Freeze();
        AmbientGlowOverlay.Background = glow;
    }

    private void ApplyVisibilityState()
    {
        SetAutoHidden(_hideWhenIdle && !_snapshot.HasSession);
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
