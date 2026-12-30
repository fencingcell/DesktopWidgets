using System.Diagnostics;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Navigation;
using System.Windows.Threading;
using DesktopWidgets.Core.Localization;
using DesktopWidgets.Core.Logging;
using DesktopWidgets.Core.Models;

namespace DesktopWidgets.App.Views;

public partial class MediaWidget
{
    private readonly Func<LyricsTrack, CancellationToken, Task<LyricsResult>> _findLyrics;
    private readonly DispatcherTimer _lyricsClock = new(DispatcherPriority.Background)
    {
        Interval = TimeSpan.FromMilliseconds(125)
    };
    private LyricsTrack? _lyricsTrack;
    private CancellationTokenSource? _lyricsRequest;
    private LyricsResult _lyrics = new(LyricsState.NoMatch);
    private int _highlightedLine = -1;
    private bool _showLyrics;
    private bool _followLyrics = true;

    public event Action<bool>? LyricsViewChanged;
    public event Action? LyricsSettingsRequested;

    private void InitializeLyrics()
    {
        _lyricsClock.Tick += (_, _) => UpdateLyricHighlight(GetPlaybackPosition());
        IsVisibleChanged += (_, _) => UpdateLyricsClock();
        Closed += (_, _) =>
        {
            _lyricsClock.Stop();
            _lyricsRequest?.Cancel();
        };
    }

    public void ApplyLyricsView(bool showLyrics)
    {
        if (_showLyrics == showLyrics) return;
        _showLyrics = showLyrics;
        AlbumArtFrame.Width = AlbumArtFrame.Height = showLyrics ? 36 : 68;
        FallbackArtGlyph.Width = FallbackArtGlyph.Height = showLyrics ? 16 : 24;
        LyricsPane.Visibility = showLyrics ? Visibility.Visible : Visibility.Collapsed;
        LyricsViewGlyph.Visibility = showLyrics ? Visibility.Collapsed : Visibility.Visible;
        PlayerViewGlyph.Visibility = showLyrics ? Visibility.Visible : Visibility.Collapsed;
        ApplyLyricsLanguage(AppStrings.For(_language));
        RefreshLyrics();
        if (showLyrics && IsLoaded && _snapshot.HasSession) AnimateDisclosureReveal(LyricsPane);
    }

    public void RefreshLyrics(bool force = false)
    {
        var track = _showLyrics && _snapshot.HasSession
            ? new LyricsTrack(_snapshot.Title, _snapshot.Artist, _snapshot.AlbumTitle,
                (int)Math.Round(_snapshot.Duration.TotalSeconds)) { SourceAppId = _snapshot.SourceAppId }
            : null;
        if (!force && _lyricsTrack == track) return;

        _lyricsRequest?.Cancel();
        _lyricsRequest = null;
        _lyricsTrack = track;
        RenderLyrics(new LyricsResult(track is null ? LyricsState.NoMatch : LyricsState.Loading));
        if (track is null) return;

        var request = new CancellationTokenSource();
        _lyricsRequest = request;
        _ = LoadLyricsAsync(track, request);
    }

    private async Task LoadLyricsAsync(LyricsTrack track, CancellationTokenSource request)
    {
        try
        {
            var result = await _findLyrics(track, request.Token).WaitAsync(TimeSpan.FromSeconds(24), request.Token);
            if (!request.IsCancellationRequested && ReferenceEquals(_lyricsRequest, request)) RenderLyrics(result);
        }
        catch (OperationCanceledException) when (request.IsCancellationRequested) { }
        catch (TimeoutException)
        {
            request.Cancel();
            if (ReferenceEquals(_lyricsRequest, request)) RenderLyrics(new LyricsResult(LyricsState.TimedOut));
        }
        catch (Exception ex)
        {
            AppLogger.Warn($"Lyrics lookup failed ({ex.GetType().Name}).");
            if (ReferenceEquals(_lyricsRequest, request)) RenderLyrics(new LyricsResult(LyricsState.SourceUnavailable));
        }
        finally
        {
            if (ReferenceEquals(_lyricsRequest, request)) _lyricsRequest = null;
            request.Dispose();
        }
    }

    private void ApplyLyricsLanguage(LocalizedStrings strings)
    {
        var label = _showLyrics ? strings.MediaPlayerView : strings.MediaLyricsView;
        LyricsViewButton.ToolTip = label;
        AutomationProperties.SetName(LyricsViewButton, label);
        LyricsSettingsButton.Content = strings.MediaLyricsSettings;
        LyricsFollowButton.Content = strings.MediaLyricsFollow;
        LyricsStatusText.Text = _lyrics.State switch
        {
            LyricsState.Loading => strings.MediaLyricsLoading,
            LyricsState.SourceUnavailable => strings.MediaLyricsUnavailable,
            LyricsState.TimedOut => strings.MediaLyricsTimedOut,
            _ => strings.MediaLyricsNoMatch
        };
    }

    private void RenderLyrics(LyricsResult result)
    {
        _lyrics = result;
        var document = result.Document;
        _followLyrics = true;
        _highlightedLine = -1;
        LyricsFollowButton.Visibility = Visibility.Collapsed;
        LyricsLines.Children.Clear();
        LyricsScroller.ScrollToTop();
        LyricsScroller.Visibility = document is null ? Visibility.Collapsed : Visibility.Visible;
        LyricsStatePanel.Visibility = document is null ? Visibility.Visible : Visibility.Collapsed;
        LyricsSettingsButton.Visibility = result.State == LyricsState.SourceUnavailable
            ? Visibility.Visible : Visibility.Collapsed;
        LyricsCredit.Visibility = document?.Attribution is null ? Visibility.Collapsed : Visibility.Visible;
        LyricsCredit.ToolTip = LyricsCreditText.Text = document?.Attribution ?? string.Empty;
        LyricsSourceLink.NavigateUri = document?.SourceUrl;

        if (document is not null)
        {
            foreach (var line in document.Lines)
            {
                var display = new TextBlock
                {
                    Text = line.Text,
                    TextWrapping = TextWrapping.Wrap,
                    FontSize = 14,
                    Style = (Style)FindResource("TabularBodyTextStyle"),
                    Margin = new Thickness(0, 4, 0, 4)
                };
                display.SetResourceReference(TextBlock.ForegroundProperty, "SecondaryTextBrush");
                LyricsLines.Children.Add(display);
            }
            UpdateLyricHighlight(GetPlaybackPosition());
        }

        ApplyLyricsLanguage(AppStrings.For(_language));
        UpdateLyricsClock();
    }

    internal void UpdateLyricsClock()
    {
        _lyricsClock.IsEnabled = _showLyrics && _snapshot.IsPlaying && _lyrics.Document is { IsTimed: true } &&
            IsVisible && !IsAutoHidden && !IsOccluded;
    }

    private void UpdateLyricHighlight(TimeSpan position)
    {
        if (_lyrics.Document is not { IsTimed: true } document) return;
        var index = document.FindActiveLine(position);
        if (index == _highlightedLine) return;

        SetLineEmphasis(_highlightedLine, false);
        _highlightedLine = index;
        SetLineEmphasis(index, true);
        if (_followLyrics) ScrollToCurrentLine();
    }

    private void SetLineEmphasis(int index, bool highlight)
    {
        if (index < 0 || index >= LyricsLines.Children.Count) return;
        var line = (TextBlock)LyricsLines.Children[index];
        line.FontSize = highlight ? 18 : 14;
        line.FontWeight = highlight ? FontWeights.SemiBold : FontWeights.Normal;
        line.SetResourceReference(TextBlock.ForegroundProperty, highlight ? "PrimaryTextBrush" : "SecondaryTextBrush");
    }

    private void ScrollToCurrentLine()
    {
        _ = Dispatcher.InvokeAsync(() =>
        {
            if (!_followLyrics || !_showLyrics) return;
            if (_highlightedLine < 0) LyricsScroller.ScrollToTop();
            else if (_highlightedLine < LyricsLines.Children.Count)
            {
                var line = (TextBlock)LyricsLines.Children[_highlightedLine];
                var center = line.TranslatePoint(new System.Windows.Point(0, line.ActualHeight / 2), LyricsLines).Y;
                LyricsScroller.ScrollToVerticalOffset(center - LyricsScroller.ViewportHeight / 2);
            }
        }, DispatcherPriority.Loaded);
    }

    private void OnLyricsViewClick(object sender, RoutedEventArgs e)
    {
        e.Handled = true;
        ApplyLyricsView(!_showLyrics);
        LyricsViewChanged?.Invoke(_showLyrics);
    }

    private void OnLyricsMouseWheel(object sender, MouseWheelEventArgs e) => PauseLyricsFollow();

    private void OnLyricsScrollBarMouseDown(object sender, MouseButtonEventArgs e)
    {
        if (LyricsScroller.Template?.FindName("PART_VerticalScrollBar", LyricsScroller) is UIElement { IsMouseOver: true })
        {
            PauseLyricsFollow();
        }
    }

    private void PauseLyricsFollow()
    {
        if (_lyrics.Document is not { IsTimed: true } || LyricsScroller.ScrollableHeight <= 0) return;
        _followLyrics = false;
        LyricsFollowButton.Visibility = Visibility.Visible;
    }

    private void OnLyricsFollowClick(object sender, RoutedEventArgs e)
    {
        e.Handled = true;
        _followLyrics = true;
        LyricsFollowButton.Visibility = Visibility.Collapsed;
        ScrollToCurrentLine();
    }

    private void OnLyricsSettingsClick(object sender, RoutedEventArgs e)
    {
        e.Handled = true;
        LyricsSettingsRequested?.Invoke();
    }

    private void OnLyricsSourceNavigate(object sender, RequestNavigateEventArgs e)
    {
        e.Handled = true;
        if (_lyrics.Document?.SourceUrl is not { } url) return;
        try { Process.Start(new ProcessStartInfo(url.AbsoluteUri) { UseShellExecute = true }); }
        catch (System.ComponentModel.Win32Exception) { }
    }
}
