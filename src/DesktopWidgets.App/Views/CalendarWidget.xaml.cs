using System.Diagnostics;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using DesktopWidgets.Core.Config;
using DesktopWidgets.Core.Localization;
using DesktopWidgets.Core.Logging;
using DesktopWidgets.Core.Models;
using DesktopWidgets.Core.Services;
using WpfBrush = System.Windows.Media.Brush;
using WpfBrushes = System.Windows.Media.Brushes;
using WpfButton = System.Windows.Controls.Button;
using WpfColor = System.Windows.Media.Color;
using WpfCursors = System.Windows.Input.Cursors;
using WpfHorizontalAlignment = System.Windows.HorizontalAlignment;
using WpfOrientation = System.Windows.Controls.Orientation;
using WpfPath = System.Windows.Shapes.Path;
using WpfPoint = System.Windows.Point;

namespace DesktopWidgets.App.Views;

public partial class CalendarWidget : WidgetWindowBase
{
    private const int MaxCollapsedAgendaItems = 4;
    private const string FallbackEventColorHex = "#38BDF8";

    private static readonly CultureInfo ZhCulture = CultureInfo.GetCultureInfo("zh-CN");
    private static readonly CultureInfo EnCulture = CultureInfo.GetCultureInfo("en-US");

    private static readonly Geometry AgendaModeIconGeometry = Geometry.Parse(
        "M 1,2.5 L 11,2.5 M 1,6 L 11,6 M 1,9.5 L 7.5,9.5");
    private static readonly Geometry MonthModeIconGeometry = Geometry.Parse(
        "M 1,1 L 4.8,1 L 4.8,4.8 L 1,4.8 Z M 7.2,1 L 11,1 L 11,4.8 L 7.2,4.8 Z M 1,7.2 L 4.8,7.2 L 4.8,11 L 1,11 Z M 7.2,7.2 L 11,7.2 L 11,11 L 7.2,11 Z");
    private static readonly Geometry LocationPinGeometry = Geometry.Parse(
        "M 5.5,0.6 C 3.1,0.6 1.2,2.5 1.2,4.9 C 1.2,8.1 5.5,11.6 5.5,11.6 C 5.5,11.6 9.8,8.1 9.8,4.9 C 9.8,2.5 7.9,0.6 5.5,0.6 Z M 5.5,6.4 C 4.67,6.4 4,5.73 4,4.9 C 4,4.07 4.67,3.4 5.5,3.4 C 6.33,3.4 7,4.07 7,4.9 C 7,5.73 6.33,6.4 5.5,6.4 Z");
    private static readonly Geometry LinkIconGeometry = Geometry.Parse(
        "M 4.8,7.2 L 7.2,4.8 M 3.4,5.2 L 2.2,6.4 C 1.2,7.4 1.2,9 2.2,10 C 3.2,11 4.8,11 5.8,10 L 7,8.8 M 5,3.2 L 6.2,2 C 7.2,1 8.8,1 9.8,2 C 10.8,3 10.8,4.6 9.8,5.6 L 8.6,6.8");

    private readonly Dictionary<string, SolidColorBrush> _colorBrushCache = new(StringComparer.OrdinalIgnoreCase);

    private CalendarViewMode _viewMode = CalendarViewMode.MinimalMonth;
    private CalendarViewMode? _lastAppliedDefaultViewMode;
    private int _displayYear;
    private int _displayMonth;
    private DateOnly _selectedDate;
    private DateOnly _lastRenderedToday;
    private DateTimeOffset _lastNowLocal;
    private string? _expandedEventKey;
    private bool _showAllDayEvents;
    private CalendarSnapshot? _snapshot;
    private CalendarConfig _config = new();
    private AppLanguage _language = AppLanguage.ZhCN;
    private bool _isSyncing;
    private RgbColor? _currentGlowColor;
    private string? _lastImminentKey;
    private string? _lastImminentBadgeText;
    private RgbColor? _lastRenderedGlowColor;

    protected override bool HasClickAction => false;

    public event Action? RefreshRequested;
    public event Action? OpenSettingsRequested;
    public event Action<CalendarViewMode>? ViewModeChanged;
    public event Action<DateOnly, DateOnly>? DateRangeNeeded;

    public CalendarWidget() : base("calendar")
    {
        InitializeComponent();

        var now = DateTimeOffset.Now;
        var today = DateOnly.FromDateTime(now.DateTime);
        _lastNowLocal = now;
        _lastRenderedToday = today;
        _selectedDate = today;
        _displayYear = today.Year;
        _displayMonth = today.Month;

        SizeChanged += (_, _) => SyncAmbientGlow(_currentGlowColor);
        Closed += (_, _) => StopRefreshAnimation();

        ApplyLanguage(AppLanguage.ZhCN);
    }

    public void ApplyLanguage(AppLanguage language)
    {
        _language = language;
        RenderAll();
    }

    public void ApplyCalendarConfig(CalendarConfig config)
    {
        _config = config ?? new CalendarConfig();
        if (_lastAppliedDefaultViewMode != _config.DefaultViewMode)
        {
            _lastAppliedDefaultViewMode = _config.DefaultViewMode;
            _viewMode = _config.DefaultViewMode;
        }

        RenderAll();
    }

    public void UpdateSnapshot(CalendarSnapshot snapshot)
    {
        _snapshot = snapshot;
        RenderAll();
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
            RefreshIconPath.SetResourceReference(WpfPath.StrokeProperty, "AccentBrush");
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
        RefreshIconPath.SetResourceReference(WpfPath.StrokeProperty, "SecondaryTextBrush");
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
            if (_selectedDate == previousToday)
            {
                _selectedDate = today;
                _expandedEventKey = null;
                _showAllDayEvents = false;
            }

            if (_displayYear == previousToday.Year && _displayMonth == previousToday.Month)
            {
                _displayYear = today.Year;
                _displayMonth = today.Month;
            }

            RenderAll();
            RequestDateRangeIfNeeded();
            return;
        }

        var s = AppStrings.For(_language);
        var culture = GetActiveCulture();
        var isCompactAgenda = _viewMode == CalendarViewMode.CompactAgenda;
        var agendaTargetDate = isCompactAgenda ? today : _selectedDate;
        var projection = CalendarViewProjector.BuildAgenda(
            agendaTargetDate,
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

            if (_viewMode != CalendarViewMode.MinimalMonth)
            {
                var savedOffset = AgendaScrollViewer.VerticalOffset;
                RenderAgendaSection(s, culture, today, isCompactAgenda, projection);
                AgendaScrollViewer.UpdateLayout();
                AgendaScrollViewer.ScrollToVerticalOffset(savedOffset);
            }
        }

        if (glowChanged)
        {
            _lastRenderedGlowColor = projection.ImminentGlowColor;
            SyncAmbientGlow(projection.ImminentGlowColor);
        }
    }

    private CultureInfo GetActiveCulture() => _language == AppLanguage.ZhCN ? ZhCulture : EnCulture;

    private void UpdateRefreshTooltip()
    {
        var s = AppStrings.For(_language);
        RefreshButton.ToolTip = _isSyncing ? s.CalendarSyncing : s.CalendarRefreshTip;
    }

    private void RenderAll()
    {
        var s = AppStrings.For(_language);
        var culture = GetActiveCulture();
        var today = _lastRenderedToday;
        var events = _snapshot?.Events ?? [];

        // Header date & optional offline lunar date (Chinese locale only)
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

        // Header action buttons & tooltips
        UpdateRefreshTooltip();
        var isCompactAgenda = _viewMode == CalendarViewMode.CompactAgenda;
        var isExpanded = _viewMode == CalendarViewMode.ExpandedMonthAgenda;

        SwitchModeIconPath.Data = isCompactAgenda ? MonthModeIconGeometry : AgendaModeIconGeometry;
        SwitchModeButton.ToolTip = isCompactAgenda ? s.CalendarSwitchToMonthTip : s.CalendarSwitchToAgendaTip;

        ExpandToggleButton.Visibility = isCompactAgenda ? Visibility.Collapsed : Visibility.Visible;
        ExpandChevronRotate.Angle = isExpanded ? 180.0 : 0.0;
        ExpandToggleButton.ToolTip = isExpanded ? s.CalendarCollapseAgendaTip : s.CalendarExpandAgendaTip;

        // Section visibility per state
        MonthSectionBorder.Visibility = isCompactAgenda ? Visibility.Collapsed : Visibility.Visible;
        AgendaSectionPanel.Visibility = _viewMode == CalendarViewMode.MinimalMonth ? Visibility.Collapsed : Visibility.Visible;
        AgendaSectionPanel.Margin = isCompactAgenda
            ? new Thickness(14, 0, 14, 0)
            : new Thickness(14, 8, 14, 0);

        // Always compute imminent event glow relative to actual nowLocal (independent of selected day)
        var agendaTargetDate = isCompactAgenda ? today : _selectedDate;
        var projection = CalendarViewProjector.BuildAgenda(
            agendaTargetDate,
            _lastNowLocal,
            _config.UpcomingDays,
            _config.EnableImminentGlow,
            events);

        if (!isCompactAgenda)
        {
            RenderMonthSection(s, culture, today, events);
        }

        if (_viewMode != CalendarViewMode.MinimalMonth)
        {
            RenderAgendaSection(s, culture, today, isCompactAgenda, projection);
        }

        var (imminentKey, imminentBadgeSig) = ComputeImminentFingerprint(projection, s, culture);
        _lastImminentKey = imminentKey;
        _lastImminentBadgeText = imminentBadgeSig;
        _lastRenderedGlowColor = projection.ImminentGlowColor;
        SyncAmbientGlow(projection.ImminentGlowColor);
    }

    private void RenderMonthSection(
        LocalizedStrings s,
        CultureInfo culture,
        DateOnly today,
        IReadOnlyList<CalendarEventItem> events)
    {
        var firstOfMonth = new DateOnly(_displayYear, _displayMonth, 1);
        MonthTitleText.Text = string.Format(culture, s.CalendarMonthHeaderFormat, firstOfMonth.ToDateTime(TimeOnly.MinValue));

        // Highlight "Today" button subtly when browsing a different month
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

        // Weekday headers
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

        // 6x7 day cells
        var gridData = CalendarViewProjector.BuildMonthGrid(
            _displayYear,
            _displayMonth,
            today,
            _selectedDate,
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
            var isHighlightedSelected = cell.IsSelected && _viewMode == CalendarViewMode.ExpandedMonthAgenda;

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
                Foreground = cell.IsToday
                    ? primaryBrush
                    : (isHighlightedSelected ? primaryBrush : secondaryBrush)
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

        // Exact geometry spec: 1 bar = 12x2, 2 bars = 6x2 (2px gap), 3 bars = 4.5x2 (2px gap)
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
                Background = GetOrCreateColorBrush(barColorHexes[i]),
                Margin = i < count - 1 ? new Thickness(0, 0, 2.0, 0) : new Thickness(0)
            });
        }

        return panel;
    }

    private void RenderAgendaSection(
        LocalizedStrings s,
        CultureInfo culture,
        DateOnly today,
        bool isCompactAgenda,
        CalendarAgendaProjection projection)
    {
        // Selected day sub-header (visible in ExpandedMonthAgenda)
        if (!isCompactAgenda)
        {
            var selDateTime = _selectedDate.ToDateTime(TimeOnly.MinValue);
            var selDateStr = string.Format(culture, s.CalendarDayHeaderFormat, selDateTime);
            var selWeekday = selDateTime.ToString("ddd", culture);
            AgendaHeaderText.Text = projection.DayEvents.Count > 0
                ? $"{selDateStr} {selWeekday} · {string.Format(culture, s.CalendarDayCountFormat, projection.DayEvents.Count)}"
                : $"{selDateStr} {selWeekday}";
            AgendaHeaderText.Visibility = Visibility.Visible;
        }
        else
        {
            AgendaHeaderText.Text = string.Empty;
            AgendaHeaderText.Visibility = Visibility.Collapsed;
        }

        // Sync status badge (AuthFailed / OfflineCached / Error)
        StatusBadgeButton.MaxWidth = isCompactAgenda ? 204.0 : 116.0;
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
            var stamp = FormatOfflineTimestamp(_snapshot?.LastSyncedUtc, today, culture);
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

        AgendaSubHeaderGrid.Visibility =
            AgendaHeaderText.Visibility == Visibility.Visible || StatusBadgeButton.Visibility == Visibility.Visible
                ? Visibility.Visible
                : Visibility.Collapsed;

        // Unconfigured guided pill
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

        // Events list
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
                AgendaItemsPanel.Children.Add(
                    BuildAgendaEventRow(dayEvents[i], projection.TargetDate, s, culture));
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

        // Upcoming preview footer (only in CompactAgenda when NextUpcomingEvent != null)
        if (isCompactAgenda && projection.NextUpcomingEvent is { } next)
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

    private FrameworkElement BuildAgendaEventRow(
        CalendarEventItem ev,
        DateOnly targetDate,
        LocalizedStrings s,
        CultureInfo culture)
    {
        var bodyStyle = (Style)FindResource("TabularBodyTextStyle");
        var primaryBrush = (WpfBrush)FindResource("PrimaryTextBrush");
        var secondaryBrush = (WpfBrush)FindResource("SecondaryTextBrush");
        var mutedBrush = (WpfBrush)FindResource("MutedTextBrush");
        var accentBrush = (WpfBrush)FindResource("AccentBrush");

        var eventKey = BuildEventKey(ev);
        var isExpanded = string.Equals(_expandedEventKey, eventKey, StringComparison.Ordinal);
        var eventColorBrush = GetOrCreateColorBrush(ev.CalendarColorHex);

        // 3px rounded vertical color bar
        var colorBar = new Border
        {
            Width = 3,
            CornerRadius = new CornerRadius(1.5),
            Background = eventColorBrush,
            Margin = new Thickness(0, 1.5, 7, 1.5)
        };
        Grid.SetColumn(colorBar, 0);

        // Top line: time readout + optional imminent badge
        var topLine = new Grid();
        topLine.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        topLine.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var timeText = new TextBlock
        {
            Text = FormatEventTimeRange(ev, targetDate, s),
            FontSize = 11,
            Style = bodyStyle,
            Foreground = mutedBrush,
            VerticalAlignment = VerticalAlignment.Center
        };
        Grid.SetColumn(timeText, 0);
        topLine.Children.Add(timeText);

        var badgeText = GetImminentBadgeText(ev, s, culture, out var isInProgress);
        if (!string.IsNullOrEmpty(badgeText))
        {
            var badgeRgb = CalendarViewProjector.ParseHexToRgb(ev.CalendarColorHex) ?? new RgbColor(56, 189, 248);
            var badge = new Border
            {
                CornerRadius = new CornerRadius(4),
                Padding = new Thickness(4.5, 0.5, 4.5, 0.5),
                Margin = new Thickness(6, 0, 0, 0),
                Background = new SolidColorBrush(WpfColor.FromArgb(isInProgress ? (byte)0x38 : (byte)0x26, badgeRgb.R, badgeRgb.G, badgeRgb.B)),
                BorderBrush = new SolidColorBrush(WpfColor.FromArgb(0x70, badgeRgb.R, badgeRgb.G, badgeRgb.B)),
                BorderThickness = new Thickness(0.6),
                Child = new TextBlock
                {
                    Text = badgeText,
                    FontSize = 9.5,
                    FontWeight = FontWeights.SemiBold,
                    Style = bodyStyle,
                    Foreground = primaryBrush
                }
            };
            Grid.SetColumn(badge, 1);
            topLine.Children.Add(badge);
        }

        // Title line
        var titleText = new TextBlock
        {
            Text = string.IsNullOrWhiteSpace(ev.Title) ? ev.CalendarName : ev.Title,
            FontSize = 11.5,
            FontWeight = FontWeights.Medium,
            Style = bodyStyle,
            Foreground = primaryBrush,
            Margin = new Thickness(0, 1, 0, 0),
            TextTrimming = isExpanded ? TextTrimming.None : TextTrimming.CharacterEllipsis,
            TextWrapping = isExpanded ? TextWrapping.Wrap : TextWrapping.NoWrap
        };

        var textStack = new StackPanel();
        textStack.Children.Add(topLine);
        textStack.Children.Add(titleText);
        Grid.SetColumn(textStack, 1);

        var summaryGrid = new Grid();
        summaryGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        summaryGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        summaryGrid.Children.Add(colorBar);
        summaryGrid.Children.Add(textStack);

        var headerButton = new WpfButton
        {
            Content = summaryGrid,
            Style = (Style)FindResource("AgendaEventButtonStyle")
        };
        headerButton.Click += (_, e) =>
        {
            e.Handled = true;
            _expandedEventKey = isExpanded ? null : eventKey;
            RenderAll();
            UpdateLayout();
            SyncAmbientGlow(_currentGlowColor);
        };

        var wrapperPanel = new StackPanel();
        wrapperPanel.Children.Add(headerButton);

        // Accordion detail panel (sibling outside headerButton so URL button never nests inside Button)
        if (isExpanded)
        {
            var detailPanel = new StackPanel
            {
                Margin = new Thickness(16, 1, 8, 6)
            };

            var hasDetailContent = false;

            if (!string.IsNullOrWhiteSpace(ev.Location))
            {
                var locRow = new Grid { Margin = new Thickness(0, 0, 0, 3) };
                locRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                locRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

                var locIcon = new WpfPath
                {
                    Width = 9.5,
                    Height = 11,
                    Stretch = Stretch.Uniform,
                    Fill = mutedBrush,
                    Margin = new Thickness(0, 1.5, 5, 0),
                    VerticalAlignment = VerticalAlignment.Top,
                    Data = LocationPinGeometry
                };
                Grid.SetColumn(locIcon, 0);

                var locText = new TextBlock
                {
                    Text = ev.Location.Trim(),
                    FontSize = 10.5,
                    Style = bodyStyle,
                    Foreground = secondaryBrush,
                    TextWrapping = TextWrapping.Wrap
                };
                Grid.SetColumn(locText, 1);

                locRow.Children.Add(locIcon);
                locRow.Children.Add(locText);
                detailPanel.Children.Add(locRow);
                hasDetailContent = true;
            }

            if (!string.IsNullOrWhiteSpace(ev.Description))
            {
                var trimmedDesc = TrimDescriptionLines(ev.Description, maxLines: 3);
                if (!string.IsNullOrEmpty(trimmedDesc))
                {
                    detailPanel.Children.Add(new TextBlock
                    {
                        Text = trimmedDesc,
                        FontSize = 10.5,
                        LineHeight = 14.5,
                        LineStackingStrategy = LineStackingStrategy.BlockLineHeight,
                        MaxHeight = 44,
                        TextWrapping = TextWrapping.Wrap,
                        TextTrimming = TextTrimming.CharacterEllipsis,
                        Style = bodyStyle,
                        Foreground = mutedBrush,
                        Margin = new Thickness(0, 0, 0, 3)
                    });
                    hasDetailContent = true;
                }
            }

            if (TryValidateHttpUrl(ev.ActionUrl, out var validatedUri) && validatedUri is not null)
            {
                var linkContent = new Grid
                {
                    VerticalAlignment = VerticalAlignment.Center
                };
                linkContent.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                linkContent.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

                var linkIcon = new WpfPath
                {
                    Width = 10,
                    Height = 10,
                    Stretch = Stretch.Uniform,
                    Stroke = accentBrush,
                    StrokeThickness = 1.25,
                    StrokeStartLineCap = PenLineCap.Round,
                    StrokeEndLineCap = PenLineCap.Round,
                    Margin = new Thickness(0, 0, 4.5, 0),
                    VerticalAlignment = VerticalAlignment.Center,
                    Data = LinkIconGeometry
                };
                Grid.SetColumn(linkIcon, 0);

                var linkLabel = new TextBlock
                {
                    Text = FormatCompactUrlLabel(validatedUri),
                    FontSize = 10.5,
                    TextTrimming = TextTrimming.CharacterEllipsis,
                    Style = bodyStyle,
                    Foreground = accentBrush,
                    VerticalAlignment = VerticalAlignment.Center
                };
                Grid.SetColumn(linkLabel, 1);

                linkContent.Children.Add(linkIcon);
                linkContent.Children.Add(linkLabel);

                var urlButton = new WpfButton
                {
                    Content = linkContent,
                    Margin = new Thickness(0, 2, 0, 0),
                    Padding = new Thickness(7, 3, 8, 3),
                    HorizontalAlignment = WpfHorizontalAlignment.Left,
                    HorizontalContentAlignment = WpfHorizontalAlignment.Stretch,
                    Style = (Style)FindResource("CalendarActionPillButtonStyle"),
                    ToolTip = validatedUri.Host
                };
                WidgetWindowBase.SetIsInteractiveControl(urlButton, true);

                var rawUrlToOpen = ev.ActionUrl;
                urlButton.Click += (_, e) =>
                {
                    e.Handled = true;
                    OpenSafeUrl(rawUrlToOpen);
                };

                detailPanel.Children.Add(urlButton);
                hasDetailContent = true;
            }

            if (!hasDetailContent && !string.IsNullOrWhiteSpace(ev.CalendarName))
            {
                detailPanel.Children.Add(new TextBlock
                {
                    Text = ev.CalendarName,
                    FontSize = 10,
                    Style = bodyStyle,
                    Foreground = mutedBrush
                });
            }

            wrapperPanel.Children.Add(detailPanel);
        }

        return new Border
        {
            CornerRadius = new CornerRadius(7),
            Background = isExpanded
                ? new SolidColorBrush(WpfColor.FromArgb(0x16, 255, 255, 255))
                : WpfBrushes.Transparent,
            Margin = new Thickness(0, 0, 0, 2),
            Child = wrapperPanel
        };
    }

    private (string? ImminentKey, string? ImminentBadgeSignature) ComputeImminentFingerprint(
        CalendarAgendaProjection projection,
        LocalizedStrings s,
        CultureInfo culture)
    {
        var imminentKey = projection.ImminentEvent is null ? null : BuildEventKey(projection.ImminentEvent);
        List<string>? activeBadges = null;
        foreach (var ev in projection.DayEvents)
        {
            var badge = GetImminentBadgeText(ev, s, culture, out _);
            if (!string.IsNullOrEmpty(badge))
            {
                activeBadges ??= [];
                activeBadges.Add($"{BuildEventKey(ev)}={badge}");
            }
        }

        var badgeSignature = activeBadges is null ? null : string.Join("|", activeBadges);
        return (imminentKey, badgeSignature);
    }

    private string? GetImminentBadgeText(
        CalendarEventItem ev,
        LocalizedStrings s,
        CultureInfo culture,
        out bool isInProgress)
    {
        isInProgress = false;
        if (ev.IsAllDay)
        {
            return null;
        }

        if (ev.StartLocal <= _lastNowLocal && ev.EndLocal > _lastNowLocal)
        {
            isInProgress = true;
            return s.CalendarInProgressTag;
        }

        var delta = ev.StartLocal - _lastNowLocal;
        if (delta > TimeSpan.Zero && delta <= TimeSpan.FromMinutes(60))
        {
            var minutes = Math.Max(1, (int)Math.Ceiling(delta.TotalMinutes));
            return string.Format(culture, s.CalendarInMinutesFormat, minutes);
        }

        return null;
    }

    private static string FormatEventTimeRange(CalendarEventItem ev, DateOnly targetDate, LocalizedStrings s)
    {
        if (ev.IsAllDay)
        {
            return s.CalendarAllDay;
        }

        var dayStart = targetDate.ToDateTime(TimeOnly.MinValue);
        var dayEnd = targetDate.AddDays(1).ToDateTime(TimeOnly.MinValue);
        var startsBeforeDay = ev.StartLocal.DateTime < dayStart;
        var endsAfterDay = ev.EndLocal.DateTime > dayEnd;

        if (startsBeforeDay && endsAfterDay)
        {
            return s.CalendarAllDay;
        }

        if (startsBeforeDay)
        {
            return $"→ {ev.EndLocal.ToString("HH:mm", CultureInfo.InvariantCulture)}";
        }

        if (endsAfterDay)
        {
            return $"{ev.StartLocal.ToString("HH:mm", CultureInfo.InvariantCulture)} →";
        }

        if (ev.EndLocal > ev.StartLocal)
        {
            return $"{ev.StartLocal.ToString("HH:mm", CultureInfo.InvariantCulture)}–{ev.EndLocal.ToString("HH:mm", CultureInfo.InvariantCulture)}";
        }

        return ev.StartLocal.ToString("HH:mm", CultureInfo.InvariantCulture);
    }

    private static string FormatOfflineTimestamp(DateTimeOffset? lastSyncedUtc, DateOnly today, CultureInfo culture)
    {
        if (lastSyncedUtc is null)
        {
            return "--:--";
        }

        var local = lastSyncedUtc.Value.ToLocalTime();
        var syncDate = DateOnly.FromDateTime(local.DateTime);
        return syncDate == today
            ? local.ToString("HH:mm", culture)
            : local.ToString("MM/dd HH:mm", culture);
    }

    private static string TrimDescriptionLines(string description, int maxLines)
    {
        var normalized = description.Replace("\r\n", "\n").Replace('\r', '\n').Trim();
        if (string.IsNullOrEmpty(normalized))
        {
            return string.Empty;
        }

        var lines = normalized.Split('\n', StringSplitOptions.TrimEntries);
        var nonEmpty = lines.Where(l => l.Length > 0).Take(maxLines).ToArray();
        return string.Join(Environment.NewLine, nonEmpty);
    }

    private static string FormatCompactUrlLabel(Uri uri)
    {
        var path = uri.AbsolutePath;
        if (path == "/" || string.IsNullOrEmpty(path))
        {
            return uri.Host;
        }

        var combined = uri.Host + path;
        return combined.Length > 34 ? combined[..31] + "..." : combined;
    }

    private static string BuildEventKey(CalendarEventItem ev)
        => $"{ev.CalendarId}\u001F{ev.Uid}\u001F{ev.StartLocal:O}";

    private SolidColorBrush GetOrCreateColorBrush(string? hex)
    {
        var key = string.IsNullOrWhiteSpace(hex) ? FallbackEventColorHex : hex.Trim();
        if (_colorBrushCache.TryGetValue(key, out var cached))
        {
            return cached;
        }

        var rgb = CalendarViewProjector.ParseHexToRgb(key)
            ?? CalendarViewProjector.ParseHexToRgb(FallbackEventColorHex)
            ?? new RgbColor(56, 189, 248);

        var brush = new SolidColorBrush(WpfColor.FromRgb(rgb.R, rgb.G, rgb.B));
        brush.Freeze();
        _colorBrushCache[key] = brush;
        return brush;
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
        if (!cell.IsCurrentMonth)
        {
            _displayYear = cell.Date.Year;
            _displayMonth = cell.Date.Month;
            _selectedDate = cell.Date;
            _expandedEventKey = null;
            _showAllDayEvents = false;
            _viewMode = CalendarViewMode.ExpandedMonthAgenda;
            RenderAll();
            UpdateLayout();
            SyncAmbientGlow(_currentGlowColor);
            RequestDateRangeIfNeeded();
            return;
        }

        if (_viewMode == CalendarViewMode.ExpandedMonthAgenda && _selectedDate == cell.Date)
        {
            _viewMode = CalendarViewMode.MinimalMonth;
            _expandedEventKey = null;
            _showAllDayEvents = false;
        }
        else
        {
            _selectedDate = cell.Date;
            _expandedEventKey = null;
            _showAllDayEvents = false;
            _viewMode = CalendarViewMode.ExpandedMonthAgenda;
        }

        RenderAll();
        UpdateLayout();
        SyncAmbientGlow(_currentGlowColor);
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
        _showAllDayEvents = false;

        RenderAll();
        UpdateLayout();
        SyncAmbientGlow(_currentGlowColor);
        ViewModeChanged?.Invoke(_viewMode);
    }

    private void OnExpandToggleClick(object sender, RoutedEventArgs e)
    {
        e.Handled = true;
        _viewMode = _viewMode == CalendarViewMode.ExpandedMonthAgenda
            ? CalendarViewMode.MinimalMonth
            : CalendarViewMode.ExpandedMonthAgenda;
        _expandedEventKey = null;
        _showAllDayEvents = false;

        RenderAll();
        UpdateLayout();
        SyncAmbientGlow(_currentGlowColor);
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
        _selectedDate = today;
        _expandedEventKey = null;
        _showAllDayEvents = false;
        RenderAll();
        RequestDateRangeIfNeeded();
    }

    private void OnToggleAllEventsClick(object sender, RoutedEventArgs e)
    {
        e.Handled = true;
        _showAllDayEvents = !_showAllDayEvents;
        RenderAll();
        UpdateLayout();
        SyncAmbientGlow(_currentGlowColor);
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

    private static bool TryValidateHttpUrl(string? rawUrl, out Uri? validatedUri)
    {
        validatedUri = null;
        if (string.IsNullOrWhiteSpace(rawUrl))
        {
            return false;
        }

        if (!Uri.TryCreate(rawUrl.Trim(), UriKind.Absolute, out var uri))
        {
            return false;
        }

        if (string.IsNullOrWhiteSpace(uri.Host))
        {
            return false;
        }

        if (!string.Equals(uri.Scheme, Uri.UriSchemeHttp, StringComparison.OrdinalIgnoreCase) &&
            !string.Equals(uri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        validatedUri = uri;
        return true;
    }

    private static void OpenSafeUrl(string? rawUrl)
    {
        if (!TryValidateHttpUrl(rawUrl, out var uri) || uri is null)
        {
            AppLogger.Warn("CalendarWidget blocked non-HTTP(S) action URL.");
            return;
        }

        try
        {
            Process.Start(new ProcessStartInfo(uri.AbsoluteUri)
            {
                UseShellExecute = true
            });
        }
        catch (Exception ex)
        {
            AppLogger.Warn($"CalendarWidget failed to open URL ({uri.Host}): {ex.Message}");
        }
    }
}
