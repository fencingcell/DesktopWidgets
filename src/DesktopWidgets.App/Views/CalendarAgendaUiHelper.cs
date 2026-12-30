using System.Diagnostics;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using DesktopWidgets.Core.Config;
using DesktopWidgets.Core.Localization;
using DesktopWidgets.Core.Logging;
using DesktopWidgets.Core.Models;
using DesktopWidgets.Core.Services;
using WpfBrush = System.Windows.Media.Brush;
using WpfBrushes = System.Windows.Media.Brushes;
using WpfButton = System.Windows.Controls.Button;
using WpfColor = System.Windows.Media.Color;
using WpfHorizontalAlignment = System.Windows.HorizontalAlignment;
using WpfPath = System.Windows.Shapes.Path;

namespace DesktopWidgets.App.Views;

internal static class CalendarAgendaUiHelper
{
    public const string FallbackEventColorHex = "#38BDF8";

    public static readonly CultureInfo ZhCulture = CultureInfo.GetCultureInfo("zh-CN");
    public static readonly CultureInfo EnCulture = CultureInfo.GetCultureInfo("en-US");

    public static readonly Geometry LocationPinGeometry = Geometry.Parse(
        "M 5.5,0.6 C 3.1,0.6 1.2,2.5 1.2,4.9 C 1.2,8.1 5.5,11.6 5.5,11.6 C 5.5,11.6 9.8,8.1 9.8,4.9 C 9.8,2.5 7.9,0.6 5.5,0.6 Z M 5.5,6.4 C 4.67,6.4 4,5.73 4,4.9 C 4,4.07 4.67,3.4 5.5,3.4 C 6.33,3.4 7,4.07 7,4.9 C 7,5.73 6.33,6.4 5.5,6.4 Z");

    public static readonly Geometry LinkIconGeometry = Geometry.Parse(
        "M 4.8,7.2 L 7.2,4.8 M 3.4,5.2 L 2.2,6.4 C 1.2,7.4 1.2,9 2.2,10 C 3.2,11 4.8,11 5.8,10 L 7,8.8 M 5,3.2 L 6.2,2 C 7.2,1 8.8,1 9.8,2 C 10.8,3 10.8,4.6 9.8,5.6 L 8.6,6.8");

    public static CultureInfo GetActiveCulture(AppLanguage language)
        => language == AppLanguage.ZhCN ? ZhCulture : EnCulture;

    public static string BuildEventKey(CalendarEventItem ev)
        => $"{ev.CalendarId}\u001F{ev.Uid}\u001F{ev.StartLocal:O}";

    public static SolidColorBrush GetOrCreateColorBrush(
        Dictionary<string, SolidColorBrush> cache,
        string? hex)
    {
        var key = string.IsNullOrWhiteSpace(hex) ? FallbackEventColorHex : hex.Trim();
        if (cache.TryGetValue(key, out var cached))
        {
            return cached;
        }

        var rgb = CalendarViewProjector.ParseHexToRgb(key)
            ?? CalendarViewProjector.ParseHexToRgb(FallbackEventColorHex)
            ?? new RgbColor(56, 189, 248);

        var brush = new SolidColorBrush(WpfColor.FromRgb(rgb.R, rgb.G, rgb.B));
        brush.Freeze();
        cache[key] = brush;
        return brush;
    }

    public static string? GetImminentBadgeText(
        CalendarEventItem ev,
        DateTimeOffset nowLocal,
        LocalizedStrings s,
        CultureInfo culture,
        out bool isInProgress)
    {
        isInProgress = false;
        if (ev.IsAllDay)
        {
            return null;
        }

        if (ev.StartLocal <= nowLocal && ev.EndLocal > nowLocal)
        {
            isInProgress = true;
            return s.CalendarInProgressTag;
        }

        if (ev.StartLocal > nowLocal)
        {
            var until = ev.StartLocal - nowLocal;
            if (until <= TimeSpan.FromMinutes(60))
            {
                var mins = Math.Max(1, (int)Math.Ceiling(until.TotalMinutes));
                return string.Format(culture, s.CalendarInMinutesFormat, mins);
            }
        }

        return null;
    }

    public static string FormatEventTimeRange(CalendarEventItem ev, DateOnly targetDate, LocalizedStrings s)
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

    public static string FormatOfflineTimestamp(DateTimeOffset? lastSyncedUtc, DateOnly today, CultureInfo culture)
    {
        if (lastSyncedUtc is null)
        {
            return "--:--";
        }

        var local = lastSyncedUtc.Value.ToLocalTime();
        var syncDate = DateOnly.FromDateTime(local.DateTime);
        return syncDate == today
            ? local.ToString("HH:mm", culture)
            : local.ToString("MM'/'dd HH:mm", culture);
    }

    public static string TrimDescriptionLines(string description, int maxLines)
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

    public static string FormatCompactUrlLabel(Uri uri)
    {
        var path = uri.AbsolutePath;
        if (path == "/" || string.IsNullOrEmpty(path))
        {
            return uri.Host;
        }

        var combined = uri.Host + path;
        return combined.Length > 34 ? combined[..31] + "..." : combined;
    }

    public static bool TryValidateHttpUrl(string? rawUrl, out Uri? validatedUri)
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

        if (!string.Equals(uri.Scheme, Uri.UriSchemeHttp, StringComparison.OrdinalIgnoreCase) &&
            !string.Equals(uri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        if (string.IsNullOrWhiteSpace(uri.Host))
        {
            return false;
        }

        validatedUri = uri;
        return true;
    }

    public static void OpenSafeUrl(string? rawUrl)
    {
        if (!TryValidateHttpUrl(rawUrl, out var uri) || uri is null)
        {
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
            AppLogger.Warn($"Calendar action URL open failed for host '{uri.Host}': {ex.Message}");
        }
    }

    public static void AddAgendaEventRow(
        System.Windows.Controls.Panel itemsPanel,
        FrameworkElement resourceHost,
        Dictionary<string, SolidColorBrush> colorCache,
        CalendarEventItem ev,
        DateOnly targetDate,
        DateTimeOffset nowLocal,
        LocalizedStrings s,
        CultureInfo culture,
        string? expandedEventKey,
        Action<string?> onToggleExpanded,
        bool animateExpanded)
    {
        var bodyStyle = (Style)resourceHost.FindResource("TabularBodyTextStyle");
        var primaryBrush = (WpfBrush)resourceHost.FindResource("PrimaryTextBrush");
        var secondaryBrush = (WpfBrush)resourceHost.FindResource("SecondaryTextBrush");
        var mutedBrush = (WpfBrush)resourceHost.FindResource("MutedTextBrush");
        var accentBrush = (WpfBrush)resourceHost.FindResource("AccentBrush");

        var eventKey = BuildEventKey(ev);
        var isExpanded = string.Equals(expandedEventKey, eventKey, StringComparison.Ordinal);
        var eventColorBrush = GetOrCreateColorBrush(colorCache, ev.CalendarColorHex);

        // 3px rounded vertical color bar
        var colorBar = new Border
        {
            Width = 3,
            CornerRadius = new CornerRadius(1.5),
            Background = eventColorBrush,
            Margin = new Thickness(0, 2, 8, 2)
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
            TextTrimming = TextTrimming.CharacterEllipsis,
            Style = bodyStyle,
            Foreground = mutedBrush,
            VerticalAlignment = VerticalAlignment.Center
        };
        Grid.SetColumn(timeText, 0);
        topLine.Children.Add(timeText);

        var badgeText = GetImminentBadgeText(ev, nowLocal, s, culture, out var isInProgress);
        if (!string.IsNullOrEmpty(badgeText))
        {
            var badgeRgb = CalendarViewProjector.ParseHexToRgb(ev.CalendarColorHex) ?? new RgbColor(56, 189, 248);
            var badge = new Border
            {
                Padding = new Thickness(4, 1, 4, 1),
                Margin = new Thickness(4, 0, 0, 0),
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
            badge.SetResourceReference(Border.CornerRadiusProperty, "MicroBadgeCornerRadius");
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
            Style = (Style)resourceHost.FindResource("AgendaEventButtonStyle")
        };
        headerButton.Click += (_, e) =>
        {
            e.Handled = true;
            onToggleExpanded(isExpanded ? null : eventKey);
        };

        var wrapperPanel = new StackPanel();
        wrapperPanel.Children.Add(headerButton);

        if (isExpanded)
        {
            var detailPanel = new StackPanel
            {
                Margin = new Thickness(20, 0, 8, 8)
            };

            var hasDetailContent = false;

            if (!string.IsNullOrWhiteSpace(ev.Location))
            {
                var locRow = new Grid { Margin = new Thickness(0, 0, 0, 4) };
                locRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                locRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

                var locIcon = new WpfPath
                {
                    Width = 9.5,
                    Height = 11,
                    Stretch = Stretch.Uniform,
                    Fill = mutedBrush,
                    Margin = new Thickness(0, 2, 4, 0),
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
                        Margin = new Thickness(0, 0, 0, 4)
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
                    Margin = new Thickness(0, 0, 4, 0),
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
                    HorizontalAlignment = WpfHorizontalAlignment.Left,
                    HorizontalContentAlignment = WpfHorizontalAlignment.Stretch,
                    Style = (Style)resourceHost.FindResource("GlassTextButtonStyle"),
                    ToolTip = validatedUri.Host
                };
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
                    TextWrapping = TextWrapping.Wrap,
                    FontSize = 10,
                    Style = bodyStyle,
                    Foreground = mutedBrush
                });
            }

            wrapperPanel.Children.Add(detailPanel);
            if (animateExpanded) WidgetWindowBase.AnimateDisclosureReveal(detailPanel);
        }

        if (itemsPanel.Children.Count > 0)
        {
            itemsPanel.Children.Add(new Border { Style = (Style)resourceHost.FindResource("GlassHairlineDividerStyle") });
        }

        var row = new Border { Child = wrapperPanel };
        row.SetResourceReference(Border.CornerRadiusProperty, "MicroBadgeCornerRadius");
        if (isExpanded) row.SetResourceReference(Border.BackgroundProperty, "RowHoverBrush");
        itemsPanel.Children.Add(row);
    }
}
