using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using DesktopWidgets.App.Services;
using DesktopWidgets.Core.Config;
using DesktopWidgets.Core.Layout;
using DesktopWidgets.Core.Localization;
using DesktopWidgets.Core.Models;
using DesktopWidgets.Core.Services;
using DesktopWidgets.Win32.Windowing;
using WpfBrush = System.Windows.Media.Brush;
using WpfBrushes = System.Windows.Media.Brushes;
using WpfButton = System.Windows.Controls.Button;
using WpfColor = System.Windows.Media.Color;
using WpfCursors = System.Windows.Input.Cursors;
using WpfHorizontalAlignment = System.Windows.HorizontalAlignment;
using WpfOrientation = System.Windows.Controls.Orientation;
using WpfPoint = System.Windows.Point;

namespace DesktopWidgets.App.Views;

public partial class CalendarWidget : WidgetWindowBase
{
    private const int MaxCollapsedAgendaItems = 4;

    private static readonly Geometry AgendaModeIconGeometry = Geometry.Parse(
        "M 1,2.5 L 11,2.5 M 1,6 L 11,6 M 1,9.5 L 7.5,9.5");
    private static readonly Geometry MonthModeIconGeometry = Geometry.Parse(
        "M 1,1 L 4.8,1 L 4.8,4.8 L 1,4.8 Z M 7.2,1 L 11,1 L 11,4.8 L 7.2,4.8 Z M 1,7.2 L 4.8,7.2 L 4.8,11 L 1,11 Z M 7.2,7.2 L 11,7.2 L 11,11 L 7.2,11 Z");

    private readonly Dictionary<string, SolidColorBrush> _colorBrushCache = new(StringComparer.OrdinalIgnoreCase);
    private readonly CalendarSideDetailWindow _sideWindow;

    private CalendarViewMode _viewMode = CalendarViewMode.MinimalMonth;
    private CalendarViewMode? _lastAppliedDefaultViewMode;
    private int _displayYear;
    private int _displayMonth;
    private DateOnly? _selectedSideDate;
    private DateOnly _lastRenderedToday;
    private DateTimeOffset _lastNowLocal;
    private string? _expandedEventKey;
    private string? _sideExpandedEventKey;
    private bool _showAllDayEvents;
    private CalendarSnapshot? _snapshot;
    private CalendarConfig _config = new();
    private AppLanguage _language = AppLanguage.ZhCN;
    private bool _isSyncing;
    private RgbColor? _currentGlowColor;
    private string? _lastImminentKey;
    private string? _lastImminentBadgeText;
    private RgbColor? _lastRenderedGlowColor;

    internal CalendarSideDetailWindow SideDetailWindow => _sideWindow;

    protected override bool HasClickAction => false;

    public event Action? RefreshRequested;
    public event Action? OpenSettingsRequested;
    public event Action<CalendarViewMode>? ViewModeChanged;
    public event Action<DateOnly, DateOnly>? DateRangeNeeded;
    public event Action? CompanionVisibilityChanged;

    public CalendarWidget() : base("calendar")
    {
        InitializeComponent();

        _sideWindow = new CalendarSideDetailWindow();
        _sideWindow.CloseRequested += () => CollapseSideDetail(animate: true);
        _sideWindow.OpenSettingsRequested += () => OpenSettingsRequested?.Invoke();
        _sideWindow.StatusBadgeClicked += () =>
        {
            if (_snapshot?.SyncState == CalendarSyncState.AuthFailed)
            {
                OpenSettingsRequested?.Invoke();
            }
        };
        _sideWindow.AutoHiddenChanged += (_, _) => CompanionVisibilityChanged?.Invoke();

        var now = DateTimeOffset.Now;
        var today = DateOnly.FromDateTime(now.DateTime);
        _lastNowLocal = now;
        _lastRenderedToday = today;
        _displayYear = today.Year;
        _displayMonth = today.Month;

        SizeChanged += (_, _) =>
        {
            SyncAmbientGlow(_currentGlowColor);
            SyncSideWindowGeometryIfOpen();
        };
        LocationChanged += (_, _) => SyncSideWindowGeometryIfOpen();
        Closed += (_, _) =>
        {
            StopRefreshAnimation();
            _sideWindow.Close();
        };

        ApplyLanguage(AppLanguage.ZhCN);
    }

    internal void AttachCompanionServices(DesktopPinGuard pinGuard, DesktopBackdropService backdropService)
    {
        _sideWindow.AttachServices(pinGuard, backdropService, static () => []);
    }

    public void ApplyCompanionPresentation(GeneralConfig general)
    {
        _sideWindow.ApplyPresentation(
            general,
            new WidgetPlacement { Enabled = true, ClickThroughWhenLocked = false });
    }

    public void ApplyLanguage(AppLanguage language)
    {
        _language = language;
        RenderAll();
    }

    public void ApplyCalendarConfig(CalendarConfig config)
    {
        _config = config ?? new CalendarConfig();
        var normalizedDefault = NormalizeMainViewMode(_config.DefaultViewMode);
        if (_lastAppliedDefaultViewMode != normalizedDefault)
        {
            _lastAppliedDefaultViewMode = normalizedDefault;
            _viewMode = normalizedDefault;
            if (_viewMode == CalendarViewMode.CompactAgenda && _selectedSideDate.HasValue)
            {
                CollapseSideDetail(animate: false);
            }
        }

        RenderAll();
    }

    public void UpdateSnapshot(CalendarSnapshot snapshot)
    {
        _snapshot = snapshot;
        RenderAll();
    }

    public void CollapseSideDetail(bool animate = false)
    {
        var hadSelection = _selectedSideDate.HasValue;
        _selectedSideDate = null;
        _sideExpandedEventKey = null;
        _sideWindow.Dismiss(animate);

        if (hadSelection && _viewMode == CalendarViewMode.MinimalMonth)
        {
            RenderAll();
        }
    }

    protected override void OnBeforeDragStart()
    {
        CollapseSideDetail(animate: false);
    }

    public void SetSyncing(bool isSyncing)
    {
        if (_isSyncing == isSyncing)
        {
            return;
        }

        _isSyncing = isSyncing;
        if (isSyncing)
        {
            RefreshIconPath.SetResourceReference(System.Windows.Shapes.Path.StrokeProperty, "AccentBrush");
            var spin = new DoubleAnimation(0, 360, TimeSpan.FromMilliseconds(900))
            {
                RepeatBehavior = RepeatBehavior.Forever
            };
            RefreshIconRotate.BeginAnimation(RotateTransform.AngleProperty, spin);
        }
        else
        {
            StopRefreshAnimation();
        }

        UpdateRefreshTooltip();
    }

    private void StopRefreshAnimation()
    {
        RefreshIconRotate.BeginAnimation(RotateTransform.AngleProperty, null);
        RefreshIconRotate.Angle = 0;
        RefreshIconPath.SetResourceReference(System.Windows.Shapes.Path.StrokeProperty, "SecondaryTextBrush");
    }

    public void RefreshClock(DateTimeOffset nowLocal)
    {
        var today = DateOnly.FromDateTime(nowLocal.DateTime);
        var previousToday = _lastRenderedToday;
        var dayChanged = today != previousToday;

        _lastNowLocal = nowLocal;
        _lastRenderedToday = today;

        if (dayChanged)
        {
            if (_displayYear == previousToday.Year && _displayMonth == previousToday.Month)
            {
                _displayYear = today.Year;
                _displayMonth = today.Month;
            }

            if (_selectedSideDate == previousToday)
            {
                _selectedSideDate = today;
                _sideExpandedEventKey = null;
            }

            _expandedEventKey = null;
            _showAllDayEvents = false;
            RenderAll();
            RequestDateRangeIfNeeded();
            return;
        }

        var s = AppStrings.For(_language);
        var culture = CalendarAgendaUiHelper.GetActiveCulture(_language);
        var projection = CalendarViewProjector.BuildAgenda(
            today,
            _lastNowLocal,
            _config.UpcomingDays,
            _config.EnableImminentGlow,
            _snapshot?.Events ?? []);

        var (imminentKey, imminentBadgeSig) = ComputeImminentFingerprint(projection, s, culture);
        var imminentChanged =
            !string.Equals(imminentKey, _lastImminentKey, StringComparison.Ordinal) ||
            !string.Equals(imminentBadgeSig, _lastImminentBadgeText, StringComparison.Ordinal);
        var glowChanged = projection.ImminentGlowColor != _lastRenderedGlowColor;

        if (imminentChanged)
        {
            _lastImminentKey = imminentKey;
            _lastImminentBadgeText = imminentBadgeSig;

            if (_viewMode == CalendarViewMode.CompactAgenda)
            {
                var savedOffset = AgendaScrollViewer.VerticalOffset;
                RenderAgendaSection(s, culture, today, projection);
                AgendaScrollViewer.UpdateLayout();
                AgendaScrollViewer.ScrollToVerticalOffset(savedOffset);
            }
            else if (_selectedSideDate == today)
            {
                var savedOffset = _sideWindow.CurrentScrollOffset;
                RenderSideWindowContents(today);
                _sideWindow.RestoreScrollOffset(savedOffset);
            }
        }

        if (glowChanged)
        {
            _lastRenderedGlowColor = projection.ImminentGlowColor;
            SyncAmbientGlow(projection.ImminentGlowColor);
        }
    }

    private static CalendarViewMode NormalizeMainViewMode(CalendarViewMode mode)
        => mode == CalendarViewMode.CompactAgenda
            ? CalendarViewMode.CompactAgenda
            : CalendarViewMode.MinimalMonth;

    private void UpdateRefreshTooltip()
    {
        var s = AppStrings.For(_language);
        RefreshButton.ToolTip = _isSyncing ? s.CalendarSyncing : s.CalendarRefreshTip;
    }

    private void RenderAll(bool animateAgendaEvent = false)
    {
        var s = AppStrings.For(_language);
        var culture = CalendarAgendaUiHelper.GetActiveCulture(_language);
        var today = _lastRenderedToday;
        var events = _snapshot?.Events ?? [];

        var dayText = string.Format(culture, s.CalendarDayHeaderFormat, today.ToDateTime(TimeOnly.MinValue));
        var weekdayText = today.ToDateTime(TimeOnly.MinValue).ToString("ddd", culture);
        HeaderDateText.Text = $"{dayText} {weekdayText}";

        if (_config.ShowLunarDate && _language == AppLanguage.ZhCN)
        {
            var lunar = LunarDateFormatter.FormatShort(today);
            HeaderLunarText.Text = lunar;
            HeaderLunarText.Visibility = string.IsNullOrEmpty(lunar) ? Visibility.Collapsed : Visibility.Visible;
        }
        else
        {
            HeaderLunarText.Text = string.Empty;
            HeaderLunarText.Visibility = Visibility.Collapsed;
        }

        UpdateRefreshTooltip();
        var isCompactAgenda = _viewMode == CalendarViewMode.CompactAgenda;
        SwitchModeIconPath.Data = isCompactAgenda ? MonthModeIconGeometry : AgendaModeIconGeometry;
        SwitchModeButton.ToolTip = isCompactAgenda ? s.CalendarSwitchToMonthTip : s.CalendarSwitchToAgendaTip;

        MonthSectionBorder.Visibility = isCompactAgenda ? Visibility.Collapsed : Visibility.Visible;
        AgendaSectionPanel.Visibility = isCompactAgenda ? Visibility.Visible : Visibility.Collapsed;

        var projection = CalendarViewProjector.BuildAgenda(
            today,
            _lastNowLocal,
            _config.UpcomingDays,
            _config.EnableImminentGlow,
            events);

        if (isCompactAgenda)
        {
            RenderAgendaSection(s, culture, today, projection, animateAgendaEvent);
        }
        else
        {
            RenderMonthSection(s, culture, today, events);
            if (_selectedSideDate.HasValue)
            {
                RenderSideWindowContents(_selectedSideDate.Value);
            }
        }

        var (imminentKey, imminentBadgeSig) = ComputeImminentFingerprint(projection, s, culture);
        _lastImminentKey = imminentKey;
        _lastImminentBadgeText = imminentBadgeSig;
        _lastRenderedGlowColor = projection.ImminentGlowColor;
        SyncAmbientGlow(projection.ImminentGlowColor);
    }

    private void RenderSideWindowContents(DateOnly targetDate, bool animateExpanded = false)
    {
        _sideWindow.RenderDay(
            targetDate,
            _lastRenderedToday,
            _lastNowLocal,
            _config,
            _snapshot,
            _language,
            _sideExpandedEventKey,
            newKey =>
            {
                _sideExpandedEventKey = newKey;
                var savedOffset = _sideWindow.CurrentScrollOffset;
                RenderSideWindowContents(targetDate, animateExpanded: newKey is not null);
                _sideWindow.RestoreScrollOffset(savedOffset);
            },
            animateExpanded);
    }

    private (double Left, double Top, double Width, double Height, bool OpensToLeft) ComputeSideFlyoutRect()
    {
        var (screens, primary) = GetScreenWorkAreasDip();
        var myH = ActualHeight > 20 ? ActualHeight : (Height > 20 ? Height : 230.0);
        var myW = ActualWidth > 20 ? ActualWidth : Width;
        var cx = Left + myW / 2.0;
        var cy = Top + myH / 2.0;
        var workArea = screens.FirstOrDefault(sc =>
            cx >= sc.Left && cx <= sc.Right && cy >= sc.Top && cy <= sc.Bottom);
        if (workArea.Width <= 0)
        {
            workArea = primary;
        }

        var placement = HorizontalExpandLayout.ComputeFlyoutBounds(
            Left,
            myW,
            HorizontalExpandLayout.DefaultFlyoutWidth,
            workArea);

        var clampedTop = Math.Clamp(Top, workArea.Top, Math.Max(workArea.Top, workArea.Bottom - myH));
        return (placement.Left, Math.Round(clampedTop), placement.Width, Math.Round(myH), placement.OpensToLeft);
    }

    private void SyncSideWindowGeometryIfOpen()
    {
        if (!_selectedSideDate.HasValue || _sideWindow.IsAutoHidden || !_sideWindow.IsVisible)
        {
            return;
        }

        var (l, t, w, h, _) = ComputeSideFlyoutRect();
        _sideWindow.SyncFixedBounds(l, t, w, h);
    }

    private void RenderMonthSection(
        LocalizedStrings s,
        CultureInfo culture,
        DateOnly today,
        IReadOnlyList<CalendarEventItem> events)
    {
        var firstOfMonth = new DateOnly(_displayYear, _displayMonth, 1);
        MonthTitleText.Text = string.Format(culture, s.CalendarMonthHeaderFormat, firstOfMonth.ToDateTime(TimeOnly.MinValue));

        TodayButtonText.Text = s.CalendarToday;
        var isCurrentMonth = _displayYear == today.Year && _displayMonth == today.Month;
        if (isCurrentMonth)
        {
            TodayButton.Background = WpfBrushes.Transparent;
            TodayButton.BorderBrush = WpfBrushes.Transparent;
            TodayButtonText.SetResourceReference(TextBlock.ForegroundProperty, "MutedTextBrush");
        }
        else
        {
            TodayButton.SetResourceReference(WpfButton.BackgroundProperty, "AccentSoftBrush");
            TodayButton.SetResourceReference(WpfButton.BorderBrushProperty, "AccentBrush");
            TodayButtonText.SetResourceReference(TextBlock.ForegroundProperty, "AccentBrush");
        }

        WeekdayHeaderGrid.Children.Clear();
        var rawWeekdays = _config.WeekStartsOnMonday ? s.CalendarWeekdaysMon : s.CalendarWeekdaysSun;
        var weekdayLabels = rawWeekdays.Split(',', StringSplitOptions.TrimEntries);
        var bodyStyle = (Style)FindResource("TabularBodyTextStyle");
        var mutedBrush = (WpfBrush)FindResource("MutedTextBrush");

        foreach (var label in weekdayLabels)
        {
            WeekdayHeaderGrid.Children.Add(new TextBlock
            {
                Text = label,
                FontSize = 10,
                Style = bodyStyle,
                Foreground = mutedBrush,
                HorizontalAlignment = WpfHorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center
            });
        }

        var gridData = CalendarViewProjector.BuildMonthGrid(
            _displayYear,
            _displayMonth,
            today,
            _selectedSideDate ?? today,
            _config.WeekStartsOnMonday,
            events);

        MonthCellsGrid.Children.Clear();
        var cellStyle = (Style)FindResource("CalendarDayCellButtonStyle");
        var primaryBrush = (WpfBrush)FindResource("PrimaryTextBrush");
        var secondaryBrush = (WpfBrush)FindResource("SecondaryTextBrush");
        var accentBrush = (WpfBrush)FindResource("AccentBrush");
        var accentSoftBrush = (WpfBrush)FindResource("AccentSoftBrush");

        foreach (var cell in gridData.Cells)
        {
            var isHighlightedSelected = _selectedSideDate.HasValue && cell.Date == _selectedSideDate.Value;

            var indicator = new Border
            {
                CornerRadius = new CornerRadius(7),
                BorderThickness = new Thickness(0),
                Background = WpfBrushes.Transparent,
                IsHitTestVisible = false
            };

            if (cell.IsToday)
            {
                indicator.Background = accentSoftBrush;
                indicator.BorderBrush = accentBrush;
                indicator.BorderThickness = new Thickness(isHighlightedSelected ? 1.4 : 0.9);
            }
            else if (isHighlightedSelected)
            {
                indicator.Background = new SolidColorBrush(WpfColor.FromArgb(0x2A, 255, 255, 255));
                indicator.BorderBrush = new SolidColorBrush(WpfColor.FromArgb(0x70, 255, 255, 255));
                indicator.BorderThickness = new Thickness(0.8);
            }

            var cellGrid = new Grid();
            cellGrid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
            cellGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

            var dayNumber = new TextBlock
            {
                Text = cell.Date.Day.ToString(CultureInfo.InvariantCulture),
                FontSize = 11,
                LineHeight = 13,
                LineStackingStrategy = LineStackingStrategy.BlockLineHeight,
                FontWeight = cell.IsToday || isHighlightedSelected ? FontWeights.SemiBold : FontWeights.Normal,
                HorizontalAlignment = WpfHorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(0, 1.5, 0, 0),
                Style = bodyStyle,
                Foreground = cell.IsToday || isHighlightedSelected ? primaryBrush : secondaryBrush
            };
            Grid.SetRow(dayNumber, 0);

            var barsPanel = BuildMicroBarsPanel(cell.BarColorHexes);
            Grid.SetRow(barsPanel, 1);

            cellGrid.Children.Add(dayNumber);
            cellGrid.Children.Add(barsPanel);

            var rootContainer = new Grid();
            rootContainer.Children.Add(indicator);
            rootContainer.Children.Add(cellGrid);

            var btn = new WpfButton
            {
                Content = rootContainer,
                Style = cellStyle,
                Opacity = cell.IsCurrentMonth ? 1.0 : 0.32
            };

            if (cell.EventCount > 0)
            {
                var cellDayLabel = string.Format(culture, s.CalendarDayHeaderFormat, cell.Date.ToDateTime(TimeOnly.MinValue));
                var countLabel = string.Format(culture, s.CalendarDayCountFormat, cell.EventCount);
                btn.ToolTip = $"{cellDayLabel} · {countLabel}";
            }

            var clickedCell = cell;
            btn.Click += (_, e) =>
            {
                e.Handled = true;
                OnDayCellClicked(clickedCell);
            };

            MonthCellsGrid.Children.Add(btn);
        }
    }

    private StackPanel BuildMicroBarsPanel(IReadOnlyList<string> barColorHexes)
    {
        var panel = new StackPanel
        {
            Orientation = WpfOrientation.Horizontal,
            HorizontalAlignment = WpfHorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Bottom,
            Height = 2,
            Margin = new Thickness(0, 1, 0, 2.5),
            IsHitTestVisible = false
        };

        var count = Math.Min(barColorHexes.Count, 3);
        if (count == 0)
        {
            return panel;
        }

        var barWidth = count switch
        {
            1 => 12.0,
            2 => 6.0,
            _ => 4.5
        };

        for (var i = 0; i < count; i++)
        {
            panel.Children.Add(new Border
            {
                Width = barWidth,
                Height = 2.0,
                CornerRadius = new CornerRadius(1.0),
                Background = CalendarAgendaUiHelper.GetOrCreateColorBrush(_colorBrushCache, barColorHexes[i]),
                Margin = i < count - 1 ? new Thickness(0, 0, 2.0, 0) : new Thickness(0)
            });
        }

        return panel;
    }

    private void RenderAgendaSection(
        LocalizedStrings s,
        CultureInfo culture,
        DateOnly today,
        CalendarAgendaProjection projection,
        bool animateAgendaEvent = false)
    {
        AgendaHeaderText.Text = string.Empty;
        AgendaHeaderText.Visibility = Visibility.Collapsed;

        StatusBadgeButton.MaxWidth = 200.0;
        var syncState = _snapshot?.SyncState ?? CalendarSyncState.Unconfigured;
        if (syncState == CalendarSyncState.AuthFailed)
        {
            StatusBadgeText.Text = s.CalendarAuthFailed;
            StatusBadgeText.SetResourceReference(TextBlock.ForegroundProperty, "DangerBrush");
            StatusBadgeButton.Cursor = WpfCursors.Hand;
            StatusBadgeButton.ToolTip = string.IsNullOrWhiteSpace(_snapshot?.StatusMessage)
                ? s.CalendarOpenSettingsAction
                : $"{_snapshot.StatusMessage}\n{s.CalendarOpenSettingsAction}";
            StatusBadgeButton.Visibility = Visibility.Visible;
        }
        else if (syncState == CalendarSyncState.OfflineCached)
        {
            var stamp = CalendarAgendaUiHelper.FormatOfflineTimestamp(_snapshot?.LastSyncedUtc, today, culture);
            StatusBadgeText.Text = string.Format(culture, s.CalendarOfflineFormat, stamp);
            StatusBadgeText.SetResourceReference(TextBlock.ForegroundProperty, "WarningBrush");
            StatusBadgeButton.Cursor = WpfCursors.Arrow;
            StatusBadgeButton.ToolTip = _snapshot?.StatusMessage;
            StatusBadgeButton.Visibility = Visibility.Visible;
        }
        else if (syncState == CalendarSyncState.Error && !string.IsNullOrWhiteSpace(_snapshot?.StatusMessage))
        {
            StatusBadgeText.Text = _snapshot.StatusMessage;
            StatusBadgeText.SetResourceReference(TextBlock.ForegroundProperty, "DangerBrush");
            StatusBadgeButton.Cursor = WpfCursors.Arrow;
            StatusBadgeButton.ToolTip = _snapshot.StatusMessage;
            StatusBadgeButton.Visibility = Visibility.Visible;
        }
        else
        {
            StatusBadgeText.Text = string.Empty;
            StatusBadgeButton.Visibility = Visibility.Collapsed;
        }

        AgendaSubHeaderGrid.Visibility = StatusBadgeButton.Visibility == Visibility.Visible
            ? Visibility.Visible
            : Visibility.Collapsed;

        var isUnconfigured = _snapshot is null
            ? !_config.Icloud.Enabled && !_config.Subscriptions.Any(sub => sub.Enabled && !string.IsNullOrWhiteSpace(sub.Url))
            : _snapshot.SyncState == CalendarSyncState.Unconfigured && _snapshot.Events.Count == 0;

        if (isUnconfigured)
        {
            UnconfiguredHintText.Text = s.CalendarUnconfiguredHint;
            OpenSettingsButtonText.Text = s.CalendarOpenSettingsAction;
            UnconfiguredPanel.Visibility = Visibility.Visible;
            AgendaListBorder.Visibility = Visibility.Collapsed;
            UpcomingFooterText.Visibility = Visibility.Collapsed;
            return;
        }

        UnconfiguredPanel.Visibility = Visibility.Collapsed;
        AgendaListBorder.Visibility = Visibility.Visible;

        AgendaItemsPanel.Children.Clear();
        var dayEvents = projection.DayEvents;
        if (dayEvents.Count == 0)
        {
            NoEventsText.Text = s.CalendarNoEventsDay;
            NoEventsText.Visibility = Visibility.Visible;
            AgendaScrollViewer.Visibility = Visibility.Collapsed;
            ToggleAllEventsButton.Visibility = Visibility.Collapsed;
        }
        else
        {
            NoEventsText.Visibility = Visibility.Collapsed;
            AgendaScrollViewer.Visibility = Visibility.Visible;

            var visibleCount = _showAllDayEvents || dayEvents.Count <= MaxCollapsedAgendaItems
                ? dayEvents.Count
                : MaxCollapsedAgendaItems;

            for (var i = 0; i < visibleCount; i++)
            {
                CalendarAgendaUiHelper.AddAgendaEventRow(
                    AgendaItemsPanel,
                    this,
                    _colorBrushCache,
                    dayEvents[i],
                    projection.TargetDate,
                    _lastNowLocal,
                    s,
                    culture,
                    _expandedEventKey,
                    newKey =>
                    {
                        _expandedEventKey = newKey;
                        RenderAll(animateAgendaEvent: newKey is not null);
                    },
                    animateAgendaEvent);
            }

            if (dayEvents.Count > MaxCollapsedAgendaItems)
            {
                ToggleAllEventsText.Text = _showAllDayEvents
                    ? s.CalendarCollapseEvents
                    : string.Format(culture, s.CalendarShowMoreFormat, dayEvents.Count - MaxCollapsedAgendaItems);
                ToggleAllEventsButton.Visibility = Visibility.Visible;
            }
            else
            {
                ToggleAllEventsButton.Visibility = Visibility.Collapsed;
            }
        }

        if (projection.NextUpcomingEvent is { } next)
        {
            var nextStartDate = DateOnly.FromDateTime(next.StartLocal.DateTime);
            var dayPrefix = nextStartDate == today.AddDays(1)
                ? s.CalendarTomorrow
                : string.Format(culture, s.CalendarDayHeaderFormat, next.StartLocal.DateTime);
            var timeLabel = next.IsAllDay
                ? s.CalendarAllDay
                : next.StartLocal.ToString("HH:mm", CultureInfo.InvariantCulture);
            var moreSuffix = projection.UpcomingAdditionalCount > 0
                ? $" (+{projection.UpcomingAdditionalCount})"
                : string.Empty;

            var nextTitle = string.IsNullOrWhiteSpace(next.Title) ? next.CalendarName : next.Title;
            UpcomingFooterText.Text = $"{dayPrefix} · {timeLabel} {nextTitle}{moreSuffix}";
            UpcomingFooterText.ToolTip = UpcomingFooterText.Text;
            UpcomingFooterText.Visibility = Visibility.Visible;
        }
        else
        {
            UpcomingFooterText.Text = string.Empty;
            UpcomingFooterText.Visibility = Visibility.Collapsed;
        }
    }

    private (string? ImminentKey, string? ImminentBadgeSignature) ComputeImminentFingerprint(
        CalendarAgendaProjection projection,
        LocalizedStrings s,
        CultureInfo culture)
    {
        var imminentKey = projection.ImminentEvent is null ? null : CalendarAgendaUiHelper.BuildEventKey(projection.ImminentEvent);
        List<string>? activeBadges = null;
        foreach (var ev in projection.DayEvents)
        {
            var badge = CalendarAgendaUiHelper.GetImminentBadgeText(ev, _lastNowLocal, s, culture, out _);
            if (!string.IsNullOrEmpty(badge))
            {
                activeBadges ??= [];
                activeBadges.Add($"{CalendarAgendaUiHelper.BuildEventKey(ev)}={badge}");
            }
        }

        var badgeSig = activeBadges is null ? null : string.Join("|", activeBadges);
        return (imminentKey, badgeSig);
    }

    private void SyncAmbientGlow(RgbColor? glowRgb)
    {
        _currentGlowColor = glowRgb;
        if (glowRgb is null || !_config.EnableImminentGlow)
        {
            AmbientGlowOverlay.Background = null;
            SetLensAmbientGlow(null);
            return;
        }

        var rgb = glowRgb.Value;
        const double centerX = 0.25;
        const double centerY = 0.35;
        const double radiusScale = 1.05;
        const double strengthScale = 0.52;

        SetLensAmbientGlow(rgb, centerX: centerX, centerY: centerY, radiusScale: radiusScale, strengthScale: strengthScale);

        var coreAlpha = (byte)Math.Round(175 * strengthScale);
        var midAlpha = (byte)Math.Round(64 * strengthScale);
        var overlayBrush = new RadialGradientBrush
        {
            Center = new WpfPoint(centerX, centerY),
            GradientOrigin = new WpfPoint(centerX, centerY),
            RadiusX = 0.62,
            RadiusY = 0.78
        };
        overlayBrush.GradientStops.Add(new GradientStop(WpfColor.FromArgb(coreAlpha, rgb.R, rgb.G, rgb.B), 0.0));
        overlayBrush.GradientStops.Add(new GradientStop(WpfColor.FromArgb(midAlpha, rgb.R, rgb.G, rgb.B), 0.48));
        overlayBrush.GradientStops.Add(new GradientStop(WpfColor.FromArgb(0x00, rgb.R, rgb.G, rgb.B), 1.0));
        overlayBrush.Freeze();
        AmbientGlowOverlay.Background = overlayBrush;
    }

    private void RequestDateRangeIfNeeded()
    {
        if (_snapshot is null || _snapshot.SyncState == CalendarSyncState.Unconfigured)
        {
            return;
        }

        var firstOfMonth = new DateOnly(_displayYear, _displayMonth, 1);
        var lastOfMonth = firstOfMonth.AddMonths(1).AddDays(-1);
        if (firstOfMonth < _snapshot.WindowStart || lastOfMonth > _snapshot.WindowEnd)
        {
            DateRangeNeeded?.Invoke(firstOfMonth.AddDays(-15), lastOfMonth.AddDays(15));
        }
    }

    private void OnDayCellClicked(CalendarMonthCell cell)
    {
        if (_selectedSideDate == cell.Date && cell.IsCurrentMonth)
        {
            CollapseSideDetail(animate: true);
            return;
        }

        var switchedMonth = !cell.IsCurrentMonth;
        if (switchedMonth)
        {
            _displayYear = cell.Date.Year;
            _displayMonth = cell.Date.Month;
        }

        _selectedSideDate = cell.Date;
        _sideExpandedEventKey = null;
        _sideWindow.ScrollToTop();
        RenderAll();

        var (l, t, w, h, opensToLeft) = ComputeSideFlyoutRect();
        _sideWindow.PresentAt(l, t, w, h, opensToLeft, animate: true);

        if (switchedMonth)
        {
            RequestDateRangeIfNeeded();
        }
    }

    private void OnRefreshClick(object sender, RoutedEventArgs e)
    {
        e.Handled = true;
        if (_isSyncing)
        {
            return;
        }

        RefreshRequested?.Invoke();
    }

    private void OnSwitchModeClick(object sender, RoutedEventArgs e)
    {
        e.Handled = true;
        _viewMode = _viewMode == CalendarViewMode.CompactAgenda
            ? CalendarViewMode.MinimalMonth
            : CalendarViewMode.CompactAgenda;
        _lastAppliedDefaultViewMode = _viewMode;
        _expandedEventKey = null;
        _sideExpandedEventKey = null;
        _showAllDayEvents = false;

        if (_viewMode == CalendarViewMode.CompactAgenda && _selectedSideDate.HasValue)
        {
            CollapseSideDetail(animate: false);
        }

        RenderAll();
        AnimateDisclosureReveal(_viewMode == CalendarViewMode.CompactAgenda ? AgendaSectionPanel : MonthSectionBorder);
        ViewModeChanged?.Invoke(_viewMode);
    }

    private void OnPrevMonthClick(object sender, RoutedEventArgs e)
    {
        e.Handled = true;
        var prev = new DateOnly(_displayYear, _displayMonth, 1).AddMonths(-1);
        _displayYear = prev.Year;
        _displayMonth = prev.Month;
        RenderAll();
        RequestDateRangeIfNeeded();
    }

    private void OnNextMonthClick(object sender, RoutedEventArgs e)
    {
        e.Handled = true;
        var next = new DateOnly(_displayYear, _displayMonth, 1).AddMonths(1);
        _displayYear = next.Year;
        _displayMonth = next.Month;
        RenderAll();
        RequestDateRangeIfNeeded();
    }

    private void OnTodayClick(object sender, RoutedEventArgs e)
    {
        e.Handled = true;
        var today = _lastRenderedToday;
        _displayYear = today.Year;
        _displayMonth = today.Month;
        if (_selectedSideDate.HasValue)
        {
            _selectedSideDate = today;
            _sideExpandedEventKey = null;
        }

        RenderAll();
        RequestDateRangeIfNeeded();
    }

    private void OnToggleAllEventsClick(object sender, RoutedEventArgs e)
    {
        e.Handled = true;
        var firstAddedChild = AgendaItemsPanel.Children.Count;
        _showAllDayEvents = !_showAllDayEvents;
        RenderAll();
        if (_showAllDayEvents)
        {
            for (var i = firstAddedChild; i < AgendaItemsPanel.Children.Count; i++)
            {
                AnimateDisclosureReveal(AgendaItemsPanel.Children[i]);
            }
        }
    }

    private void OnOpenSettingsClick(object sender, RoutedEventArgs e)
    {
        e.Handled = true;
        OpenSettingsRequested?.Invoke();
    }

    private void OnStatusBadgeClick(object sender, RoutedEventArgs e)
    {
        e.Handled = true;
        if (_snapshot?.SyncState == CalendarSyncState.AuthFailed)
        {
            OpenSettingsRequested?.Invoke();
        }
    }
}
