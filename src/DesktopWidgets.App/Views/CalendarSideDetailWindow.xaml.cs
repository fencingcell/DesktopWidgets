using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using DesktopWidgets.Core.Config;
using DesktopWidgets.Core.Localization;
using DesktopWidgets.Core.Models;
using DesktopWidgets.Core.Services;
using WpfCursors = System.Windows.Input.Cursors;

namespace DesktopWidgets.App.Views;

/// <summary>
/// Independent Liquid Glass companion popover for CalendarWidget day agenda details.
/// Eliminates Win32/DWM async leftward-resize teleport artifacts because CalendarWidget
/// stays completely stationary while this flyout smoothly glides out adjacent to it.
/// </summary>
public partial class CalendarSideDetailWindow : WidgetWindowBase
{
    private readonly Dictionary<string, SolidColorBrush> _colorBrushCache = new(StringComparer.OrdinalIgnoreCase);
    private int _transitionGeneration;
    private bool _opensToLeft = true;

    protected override bool AllowDrag => false;
    protected override bool UsesUniformCardWidth => false;

    public event Action? CloseRequested;
    public event Action? OpenSettingsRequested;
    public event Action? StatusBadgeClicked;

    public CalendarSideDetailWindow() : base("calendar-detail")
    {
        InitializeComponent();
        SizeToContent = SizeToContent.Manual;
        SetAutoHidden(true);
    }

    public double CurrentScrollOffset => SideScrollViewer.VerticalOffset;

    public void ScrollToTop() => SideScrollViewer.ScrollToTop();

    public void RestoreScrollOffset(double offset)
    {
        SideScrollViewer.UpdateLayout();
        SideScrollViewer.ScrollToVerticalOffset(offset);
    }

    public void RenderDay(
        DateOnly targetDate,
        DateOnly today,
        DateTimeOffset nowLocal,
        CalendarConfig config,
        CalendarSnapshot? snapshot,
        AppLanguage language,
        string? expandedEventKey,
        Action<string?> onToggleExpanded,
        bool animateExpanded)
    {
        var s = AppStrings.For(language);
        var culture = CalendarAgendaUiHelper.GetActiveCulture(language);
        var events = snapshot?.Events ?? [];

        var projection = CalendarViewProjector.BuildAgenda(
            targetDate,
            nowLocal,
            config.UpcomingDays,
            enableImminentGlow: false,
            events);

        var dayText = string.Format(culture, s.CalendarDayHeaderFormat, targetDate.ToDateTime(TimeOnly.MinValue));
        var weekdayText = targetDate.ToDateTime(TimeOnly.MinValue).ToString("ddd", culture);
        SideDateTitleText.Text = $"{dayText} {weekdayText}";

        var countText = string.Format(culture, s.CalendarDayCountFormat, projection.DayEvents.Count);
        if (config.ShowLunarDate && language == AppLanguage.ZhCN)
        {
            var lunar = LunarDateFormatter.FormatShort(targetDate);
            SideSubtitleText.Text = string.IsNullOrEmpty(lunar) ? countText : $"{lunar} · {countText}";
        }
        else
        {
            SideSubtitleText.Text = countText;
        }

        SideSubtitleText.ToolTip = $"{SideDateTitleText.Text} {SideSubtitleText.Text}";
        SideCloseButton.ToolTip = s.CalendarCollapseAgendaTip;

        var syncState = snapshot?.SyncState ?? CalendarSyncState.Unconfigured;
        if (syncState == CalendarSyncState.AuthFailed)
        {
            SideStatusBadgeText.Text = s.CalendarAuthFailed;
            SideStatusBadgeText.SetResourceReference(TextBlock.ForegroundProperty, "DangerBrush");
            SideStatusBadgeButton.Cursor = WpfCursors.Hand;
            SideStatusBadgeButton.ToolTip = string.IsNullOrWhiteSpace(snapshot?.StatusMessage)
                ? s.CalendarOpenSettingsAction
                : $"{snapshot.StatusMessage}\n{s.CalendarOpenSettingsAction}";
            SideStatusBadgeRow.Visibility = Visibility.Visible;
        }
        else if (syncState == CalendarSyncState.OfflineCached)
        {
            var stamp = CalendarAgendaUiHelper.FormatOfflineTimestamp(snapshot?.LastSyncedUtc, today, culture);
            SideStatusBadgeText.Text = string.Format(culture, s.CalendarOfflineFormat, stamp);
            SideStatusBadgeText.SetResourceReference(TextBlock.ForegroundProperty, "WarningBrush");
            SideStatusBadgeButton.Cursor = WpfCursors.Arrow;
            SideStatusBadgeButton.ToolTip = snapshot?.StatusMessage;
            SideStatusBadgeRow.Visibility = Visibility.Visible;
        }
        else if (syncState == CalendarSyncState.Error && !string.IsNullOrWhiteSpace(snapshot?.StatusMessage))
        {
            SideStatusBadgeText.Text = snapshot.StatusMessage;
            SideStatusBadgeText.SetResourceReference(TextBlock.ForegroundProperty, "DangerBrush");
            SideStatusBadgeButton.Cursor = WpfCursors.Arrow;
            SideStatusBadgeButton.ToolTip = snapshot.StatusMessage;
            SideStatusBadgeRow.Visibility = Visibility.Visible;
        }
        else
        {
            SideStatusBadgeText.Text = string.Empty;
            SideStatusBadgeRow.Visibility = Visibility.Collapsed;
        }

        var isUnconfigured = snapshot is null
            ? !config.Icloud.Enabled && !config.Subscriptions.Any(sub => sub.Enabled && !string.IsNullOrWhiteSpace(sub.Url))
            : snapshot.SyncState == CalendarSyncState.Unconfigured && snapshot.Events.Count == 0;

        if (isUnconfigured)
        {
            SideUnconfiguredHintText.Text = s.CalendarUnconfiguredHint;
            SideOpenSettingsButtonText.Text = s.CalendarOpenSettingsAction;
            SideUnconfiguredPanel.Visibility = Visibility.Visible;
            SideListBorder.Visibility = Visibility.Collapsed;
            return;
        }

        SideUnconfiguredPanel.Visibility = Visibility.Collapsed;
        SideListBorder.Visibility = Visibility.Visible;

        SideItemsPanel.Children.Clear();
        if (projection.DayEvents.Count == 0)
        {
            SideNoEventsText.Text = s.CalendarNoEventsDay;
            SideNoEventsText.Visibility = Visibility.Visible;
            SideScrollViewer.Visibility = Visibility.Collapsed;
            return;
        }

        SideNoEventsText.Visibility = Visibility.Collapsed;
        SideScrollViewer.Visibility = Visibility.Visible;

        foreach (var ev in projection.DayEvents)
        {
            CalendarAgendaUiHelper.AddAgendaEventRow(
                SideItemsPanel,
                this,
                _colorBrushCache,
                ev,
                targetDate,
                nowLocal,
                s,
                culture,
                expandedEventKey,
                onToggleExpanded,
                animateExpanded);
        }
    }

    public void PresentAt(double left, double top, double width, double height, bool opensToLeft, bool animate)
    {
        _transitionGeneration++;
        _opensToLeft = opensToLeft;
        IsHitTestVisible = true;

        var wasVisible = !IsAutoHidden && IsVisible;
        SyncFixedBounds(left, top, width, height);

        if (wasVisible)
        {
            InvalidateAutoHideOpacityAnimation();
            BeginAnimation(OpacityProperty, null);
            Opacity = 1.0;
            FlyoutSlideTransform.BeginAnimation(TranslateTransform.XProperty, null);
            FlyoutSlideTransform.X = 0;

            if (animate)
            {
                AnimateDayContentSwap();
            }
            return;
        }

        SetAutoHidden(false);

        if (animate)
        {
            var startX = opensToLeft ? 12.0 : -12.0;
            FlyoutSlideTransform.X = 0;
            var slide = new DoubleAnimation(startX, 0.0, TimeSpan.FromMilliseconds(220))
            {
                EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut },
                FillBehavior = FillBehavior.Stop
            };
            slide.Completed += (_, _) => FlyoutSlideTransform.X = 0;
            FlyoutSlideTransform.BeginAnimation(TranslateTransform.XProperty, slide);
        }
        else
        {
            FlyoutSlideTransform.BeginAnimation(TranslateTransform.XProperty, null);
            FlyoutSlideTransform.X = 0;
        }
    }

    public void Dismiss(bool animate)
    {
        if (IsAutoHidden && !IsVisible)
        {
            return;
        }

        var gen = ++_transitionGeneration;
        InvalidateAutoHideOpacityAnimation();
        IsHitTestVisible = false;

        if (!animate || !IsLoaded || !IsVisible)
        {
            FlyoutSlideTransform.BeginAnimation(TranslateTransform.XProperty, null);
            FlyoutSlideTransform.X = 0;
            SetAutoHidden(true);
            return;
        }

        var endX = _opensToLeft ? 10.0 : -10.0;
        var fade = new DoubleAnimation(Opacity, 0.0, TimeSpan.FromMilliseconds(145))
        {
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseIn },
            FillBehavior = FillBehavior.Stop
        };
        fade.Completed += (_, _) =>
        {
            if (_transitionGeneration != gen) return;
            FlyoutSlideTransform.BeginAnimation(TranslateTransform.XProperty, null);
            FlyoutSlideTransform.X = 0;
            SetAutoHidden(true);
        };
        Opacity = 0.0;
        BeginAnimation(OpacityProperty, fade);

        var slide = new DoubleAnimation(FlyoutSlideTransform.X, endX, TimeSpan.FromMilliseconds(145))
        {
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseIn },
            FillBehavior = FillBehavior.Stop
        };
        FlyoutSlideTransform.X = endX;
        FlyoutSlideTransform.BeginAnimation(TranslateTransform.XProperty, slide);
    }

    private void AnimateDayContentSwap()
    {
        SideContentHost.Opacity = 1.0;
        var fade = new DoubleAnimation(0.45, 1.0, TimeSpan.FromMilliseconds(135))
        {
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut },
            FillBehavior = FillBehavior.Stop
        };
        SideContentHost.BeginAnimation(OpacityProperty, fade);
    }

    private void OnSideCloseClick(object sender, RoutedEventArgs e)
    {
        e.Handled = true;
        CloseRequested?.Invoke();
    }

    private void OnOpenSettingsClick(object sender, RoutedEventArgs e)
    {
        e.Handled = true;
        OpenSettingsRequested?.Invoke();
    }

    private void OnStatusBadgeClick(object sender, RoutedEventArgs e)
    {
        e.Handled = true;
        StatusBadgeClicked?.Invoke();
    }
}
