using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace DesktopWidgets.Core.Services;

public sealed record IcsDateValue(
    DateTimeOffset Value,
    bool IsAllDay,
    bool IsFloating,
    string? TzId);

public sealed record ParsedVEvent(
    string Uid,
    string Summary,
    DateTimeOffset Start,
    DateTimeOffset End,
    bool IsAllDay,
    string? StartTzId,
    string? RRule,
    IReadOnlyList<IcsDateValue> ExDates,
    IcsDateValue? RecurrenceId,
    bool IsCancelled,
    string? Location = null,
    string? Description = null,
    string? ActionUrl = null,
    string? SourceHref = null,
    string? ETag = null);

public static partial class IcsParser
{
    private readonly record struct RawDateToken(string RawValue, string? ValueType, string? TzId);

    private sealed class VEventBuilder
    {
        public string? Uid { get; set; }
        public string? Summary { get; set; }
        public RawDateToken? DtStart { get; set; }
        public RawDateToken? DtEnd { get; set; }
        public string? Duration { get; set; }
        public string? RRule { get; set; }
        public List<RawDateToken> ExDates { get; } = [];
        public RawDateToken? RecurrenceId { get; set; }
        public bool IsCancelled { get; set; }
        public string? Location { get; set; }
        public string? Description { get; set; }
        public string? Url { get; set; }
    }

    private sealed class VTimeZoneBuilder
    {
        public string? TzId { get; set; }
        public TimeSpan? StandardOffset { get; set; }
        public TimeSpan? DaylightOffset { get; set; }
    }

    private static readonly char[] AlwaysTrimUrlTrailingChars =
    [
        '.', ',', ';', ':', '!', '?', '\'', '"', '>', '}',
        '。', '，', '、', '；', '：', '！', '？', '」', '』', '》', '】'
    ];

    public static IReadOnlyList<ParsedVEvent> Parse(
        string icsContent,
        TimeZoneInfo? targetTimeZone = null,
        string? sourceHref = null,
        string? etag = null)
    {
        if (string.IsNullOrWhiteSpace(icsContent))
        {
            return [];
        }

        var defaultTargetTz = targetTimeZone ?? TimeZoneInfo.Local;
        var content = icsContent[0] == '\uFEFF' ? icsContent[1..] : icsContent;
        var lines = UnfoldLines(content);

        var componentStack = new List<string>();
        var eventStack = new List<VEventBuilder>();
        var completedBuilders = new List<VEventBuilder>();
        var vtimezoneOffsets = new Dictionary<string, TimeSpan>(StringComparer.OrdinalIgnoreCase);
        VTimeZoneBuilder? currentTimeZone = null;

        foreach (var line in lines)
        {
            if (!TryParseContentLine(line, out var name, out var parameters, out var value))
            {
                continue;
            }

            if (name == "BEGIN")
            {
                var component = value.Trim().ToUpperInvariant();
                if (component.Length == 0)
                {
                    continue;
                }

                componentStack.Add(component);
                if (component == "VEVENT")
                {
                    eventStack.Add(new VEventBuilder());
                }
                else if (component == "VTIMEZONE")
                {
                    currentTimeZone = new VTimeZoneBuilder();
                }

                continue;
            }

            if (name == "END")
            {
                var component = value.Trim().ToUpperInvariant();
                if (component.Length == 0)
                {
                    continue;
                }

                var matchIdx = componentStack.LastIndexOf(component);
                if (matchIdx < 0)
                {
                    continue;
                }

                for (var i = componentStack.Count - 1; i >= matchIdx; i--)
                {
                    var closing = componentStack[i];
                    componentStack.RemoveAt(i);

                    if (closing == "VEVENT" && eventStack.Count > 0)
                    {
                        var finished = eventStack[^1];
                        eventStack.RemoveAt(eventStack.Count - 1);
                        if (i == matchIdx)
                        {
                            completedBuilders.Add(finished);
                        }
                    }
                    else if (closing == "VTIMEZONE")
                    {
                        CommitTimeZoneOffset(currentTimeZone, vtimezoneOffsets);
                        currentTimeZone = null;
                    }
                }

                continue;
            }

            var currentComponent = componentStack.Count > 0 ? componentStack[^1] : string.Empty;
            var parentComponent = componentStack.Count > 1 ? componentStack[^2] : string.Empty;

            if (currentComponent == "VTIMEZONE" && currentTimeZone is not null)
            {
                if (name == "TZID")
                {
                    var tzid = value.Trim();
                    if (tzid.Length > 0)
                    {
                        currentTimeZone.TzId = tzid;
                    }
                }

                continue;
            }

            if ((currentComponent is "STANDARD" or "DAYLIGHT") &&
                parentComponent == "VTIMEZONE" &&
                currentTimeZone is not null)
            {
                if (name == "TZOFFSETTO" && TryParseUtcOffset(value.Trim(), out var offset))
                {
                    if (currentComponent == "STANDARD")
                    {
                        currentTimeZone.StandardOffset = offset;
                    }
                    else
                    {
                        currentTimeZone.DaylightOffset = offset;
                    }
                }

                continue;
            }

            // Strictly ignore properties inside nested sub-components such as VALARM.
            if (currentComponent != "VEVENT" || eventStack.Count == 0)
            {
                continue;
            }

            ApplyVEventProperty(eventStack[^1], name, parameters, value);
        }

        if (completedBuilders.Count == 0)
        {
            return [];
        }

        var results = new List<ParsedVEvent>(completedBuilders.Count);
        foreach (var builder in completedBuilders)
        {
            var parsed = FinalizeEvent(builder, vtimezoneOffsets, defaultTargetTz, sourceHref, etag);
            if (parsed is not null)
            {
                results.Add(parsed);
            }
        }

        return results;
    }

    public static string? ExtractSafeActionUrl(string? explicitUrl, string? location, string? description)
    {
        if (TryValidateExplicitHttpUrl(explicitUrl, out var validatedExplicit))
        {
            return validatedExplicit;
        }

        if (TryFindFirstHttpUrlInText(location, out var locationUrl))
        {
            return locationUrl;
        }

        if (TryFindFirstHttpUrlInText(description, out var descriptionUrl))
        {
            return descriptionUrl;
        }

        return null;
    }

    private static void CommitTimeZoneOffset(VTimeZoneBuilder? tzBuilder, Dictionary<string, TimeSpan> offsets)
    {
        if (tzBuilder is null || string.IsNullOrWhiteSpace(tzBuilder.TzId))
        {
            return;
        }

        var fallback = tzBuilder.StandardOffset ?? tzBuilder.DaylightOffset;
        if (fallback.HasValue)
        {
            offsets[tzBuilder.TzId] = fallback.Value;
        }
    }

    private static void ApplyVEventProperty(
        VEventBuilder builder,
        string name,
        Dictionary<string, string>? parameters,
        string value)
    {
        switch (name)
        {
            case "UID":
                builder.Uid = UnescapeText(value).Trim();
                break;
            case "SUMMARY":
                builder.Summary = UnescapeText(value).Trim();
                break;
            case "LOCATION":
                builder.Location = UnescapeText(value).Trim();
                break;
            case "DESCRIPTION":
                builder.Description = UnescapeText(value).Trim();
                break;
            case "URL":
                builder.Url = value.Trim();
                break;
            case "RRULE":
                var rrule = value.Trim();
                builder.RRule = rrule.Length > 0 ? rrule : null;
                break;
            case "STATUS":
                builder.IsCancelled = string.Equals(value.Trim(), "CANCELLED", StringComparison.OrdinalIgnoreCase);
                break;
            case "DURATION":
                builder.Duration = value.Trim();
                break;
            case "DTSTART":
                builder.DtStart = CreateRawDateToken(value, parameters);
                break;
            case "DTEND":
                builder.DtEnd = CreateRawDateToken(value, parameters);
                break;
            case "RECURRENCE-ID":
                builder.RecurrenceId = CreateRawDateToken(value, parameters);
                break;
            case "EXDATE":
                var valueType = GetParameter(parameters, "VALUE");
                var tzid = GetParameter(parameters, "TZID");
                var parts = value.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
                foreach (var part in parts)
                {
                    builder.ExDates.Add(new RawDateToken(part, valueType, tzid));
                }

                break;
        }
    }

    private static RawDateToken CreateRawDateToken(string rawValue, Dictionary<string, string>? parameters)
        => new(rawValue.Trim(), GetParameter(parameters, "VALUE"), GetParameter(parameters, "TZID"));

    private static string? GetParameter(Dictionary<string, string>? parameters, string key)
        => parameters is not null && parameters.TryGetValue(key, out var val) && !string.IsNullOrWhiteSpace(val)
            ? val.Trim()
            : null;

    private static ParsedVEvent? FinalizeEvent(
        VEventBuilder builder,
        Dictionary<string, TimeSpan> vtimezoneOffsets,
        TimeZoneInfo targetTz,
        string? sourceHref,
        string? etag)
    {
        try
        {
            if (builder.DtStart is not { } rawStart ||
                !TryParseDateValue(rawStart, vtimezoneOffsets, targetTz, out var startValue))
            {
                return null;
            }

            DateTimeOffset end;
            if (builder.DtEnd is { } rawEnd &&
                TryParseDateValue(rawEnd, vtimezoneOffsets, targetTz, out var endValue))
            {
                end = endValue.Value;
            }
            else if (!string.IsNullOrWhiteSpace(builder.Duration) &&
                     TryParseDuration(builder.Duration, out var duration))
            {
                if (startValue.IsAllDay &&
                    duration.Days > 0 &&
                    duration.Hours == 0 &&
                    duration.Minutes == 0 &&
                    duration.Seconds == 0 &&
                    duration.Milliseconds == 0)
                {
                    end = TryAddDaysInZone(startValue.Value.Date, duration.Days, targetTz, startValue.Value);
                }
                else
                {
                    end = TryAddDurationInZone(startValue.Value, duration, targetTz);
                }
            }
            else
            {
                end = startValue.IsAllDay
                    ? TryAddDaysInZone(startValue.Value.Date, 1, targetTz, startValue.Value)
                    : startValue.Value;
            }

            if (startValue.IsAllDay && end <= startValue.Value)
            {
                end = TryAddDaysInZone(startValue.Value.Date, 1, targetTz, startValue.Value);
            }
            else if (!startValue.IsAllDay && end < startValue.Value)
            {
                end = startValue.Value;
            }

            List<IcsDateValue> exDates = [];
            foreach (var rawExDate in builder.ExDates)
            {
                if (TryParseDateValue(rawExDate, vtimezoneOffsets, targetTz, out var parsedExDate))
                {
                    exDates.Add(parsedExDate);
                }
            }

            IcsDateValue? recurrenceId = null;
            if (builder.RecurrenceId is { } rawRecurrenceId &&
                TryParseDateValue(rawRecurrenceId, vtimezoneOffsets, targetTz, out var parsedRecurrenceId))
            {
                recurrenceId = parsedRecurrenceId;
            }

            var location = NormalizeOptionalText(builder.Location);
            var description = NormalizeOptionalText(builder.Description);
            var actionUrl = ExtractSafeActionUrl(builder.Url, location, description);

            return new ParsedVEvent(
                Uid: builder.Uid ?? string.Empty,
                Summary: builder.Summary ?? string.Empty,
                Start: startValue.Value,
                End: end,
                IsAllDay: startValue.IsAllDay,
                StartTzId: startValue.TzId,
                RRule: builder.RRule,
                ExDates: exDates,
                RecurrenceId: recurrenceId,
                IsCancelled: builder.IsCancelled,
                Location: location,
                Description: description,
                ActionUrl: actionUrl,
                SourceHref: sourceHref,
                ETag: etag);
        }
        catch (ArgumentOutOfRangeException)
        {
            return null;
        }
    }

    private static string? NormalizeOptionalText(string? value)
        => string.IsNullOrWhiteSpace(value) ? null : value;

    private static DateTimeOffset TryAddDaysInZone(DateTime startDate, int days, TimeZoneInfo targetTz, DateTimeOffset fallback)
    {
        if (days <= 0)
        {
            return fallback;
        }

        try
        {
            var maxDays = (DateTime.MaxValue.Date - startDate.Date).Days;
            if (days > maxDays)
            {
                return fallback;
            }

            return CreateDateTimeOffsetInZone(startDate.Date.AddDays(days), targetTz);
        }
        catch (ArgumentOutOfRangeException)
        {
            return fallback;
        }
    }

    private static DateTimeOffset TryAddDurationInZone(DateTimeOffset start, TimeSpan duration, TimeZoneInfo targetTz)
    {
        try
        {
            return TimeZoneInfo.ConvertTime(start.Add(duration), targetTz);
        }
        catch (ArgumentOutOfRangeException)
        {
            return start;
        }
    }

    private static bool TryParseDateValue(
        RawDateToken token,
        Dictionary<string, TimeSpan> vtimezoneOffsets,
        TimeZoneInfo targetTz,
        out IcsDateValue result)
    {
        result = default!;
        var raw = token.RawValue.Trim();
        if (raw.Length == 0)
        {
            return false;
        }

        try
        {
            var isDeclaredDate = string.Equals(token.ValueType, "DATE", StringComparison.OrdinalIgnoreCase);
            if (isDeclaredDate || (raw.Length == 8 && raw.All(char.IsAsciiDigit)))
            {
                if (DateTime.TryParseExact(
                        raw,
                        "yyyyMMdd",
                        CultureInfo.InvariantCulture,
                        DateTimeStyles.None,
                        out var dateOnly))
                {
                    var dto = CreateDateTimeOffsetInZone(dateOnly.Date, targetTz);
                    result = new IcsDateValue(dto, IsAllDay: true, IsFloating: true, TzId: null);
                    return true;
                }

                return false;
            }

            if (raw.EndsWith('Z') || raw.EndsWith('z'))
            {
                var normalizedUtc = raw[..^1].ToUpperInvariant();
                if (DateTime.TryParseExact(
                        normalizedUtc,
                        "yyyyMMdd'T'HHmmss",
                        CultureInfo.InvariantCulture,
                        DateTimeStyles.None,
                        out var utcWall))
                {
                    var utcDto = new DateTimeOffset(DateTime.SpecifyKind(utcWall, DateTimeKind.Utc), TimeSpan.Zero);
                    var converted = TimeZoneInfo.ConvertTime(utcDto, targetTz);
                    result = new IcsDateValue(converted, IsAllDay: false, IsFloating: false, TzId: "UTC");
                    return true;
                }

                return false;
            }

            if (!DateTime.TryParseExact(
                    raw.ToUpperInvariant(),
                    "yyyyMMdd'T'HHmmss",
                    CultureInfo.InvariantCulture,
                    DateTimeStyles.None,
                    out var wallTime))
            {
                return false;
            }

            if (!string.IsNullOrWhiteSpace(token.TzId))
            {
                var sourceDto = ResolveDateTimeInTzId(wallTime, token.TzId, vtimezoneOffsets, targetTz);
                var converted = TimeZoneInfo.ConvertTime(sourceDto, targetTz);
                result = new IcsDateValue(converted, IsAllDay: false, IsFloating: false, TzId: token.TzId);
                return true;
            }

            var floatingDto = CreateDateTimeOffsetInZone(wallTime, targetTz);
            result = new IcsDateValue(floatingDto, IsAllDay: false, IsFloating: true, TzId: null);
            return true;
        }
        catch (ArgumentOutOfRangeException)
        {
            return false;
        }
    }

    private static DateTimeOffset ResolveDateTimeInTzId(
        DateTime wallTime,
        string tzid,
        Dictionary<string, TimeSpan> vtimezoneOffsets,
        TimeZoneInfo fallbackTz)
    {
        if (TimeZoneInfo.TryFindSystemTimeZoneById(tzid, out var resolvedTz))
        {
            return CreateDateTimeOffsetInZone(wallTime, resolvedTz);
        }

        if (vtimezoneOffsets.TryGetValue(tzid, out var fallbackOffset))
        {
            return new DateTimeOffset(DateTime.SpecifyKind(wallTime, DateTimeKind.Unspecified), fallbackOffset);
        }

        return CreateDateTimeOffsetInZone(wallTime, fallbackTz);
    }

    private static DateTimeOffset CreateDateTimeOffsetInZone(DateTime unspecifiedLocal, TimeZoneInfo tz)
    {
        var dt = DateTime.SpecifyKind(unspecifiedLocal, DateTimeKind.Unspecified);
        if (tz.IsInvalidTime(dt))
        {
            var probe = dt;
            for (var step = 0; step < 12 && tz.IsInvalidTime(probe); step++)
            {
                if (probe > DateTime.MaxValue.AddMinutes(-15))
                {
                    break;
                }

                probe = probe.AddMinutes(15);
            }

            dt = probe;
        }

        var offset = tz.GetUtcOffset(dt);
        try
        {
            return new DateTimeOffset(dt, offset);
        }
        catch (ArgumentOutOfRangeException)
        {
            return offset > TimeSpan.Zero ? DateTimeOffset.MinValue : DateTimeOffset.MaxValue;
        }
    }

    private static bool TryParseUtcOffset(string raw, out TimeSpan offset)
    {
        offset = default;
        var match = UtcOffsetRegex().Match(raw);
        if (!match.Success)
        {
            return false;
        }

        var sign = match.Groups["sign"].Value == "-" ? -1 : 1;
        if (!int.TryParse(match.Groups["h"].Value, NumberStyles.None, CultureInfo.InvariantCulture, out var hours) ||
            !int.TryParse(match.Groups["m"].Value, NumberStyles.None, CultureInfo.InvariantCulture, out var minutes))
        {
            return false;
        }

        var seconds = 0;
        if (match.Groups["s"].Success &&
            !int.TryParse(match.Groups["s"].Value, NumberStyles.None, CultureInfo.InvariantCulture, out seconds))
        {
            return false;
        }

        if (hours > 14 || minutes >= 60 || seconds >= 60)
        {
            return false;
        }

        // DateTimeOffset offsets must be whole minutes within [-14:00, +14:00].
        var totalMinutes = hours * 60 + minutes + (seconds >= 30 ? 1 : 0);
        if (totalMinutes > 14 * 60)
        {
            return false;
        }

        offset = TimeSpan.FromMinutes(sign * totalMinutes);
        return true;
    }

    private static bool TryParseDuration(string raw, out TimeSpan duration)
    {
        duration = default;
        var trimmed = raw.Trim();
        var match = DurationRegex().Match(trimmed);
        if (!match.Success)
        {
            return false;
        }

        var hasW = match.Groups["w"].Success;
        var hasD = match.Groups["d"].Success;
        var hasH = match.Groups["h"].Success;
        var hasM = match.Groups["m"].Success;
        var hasS = match.Groups["s"].Success;

        if (!hasW && !hasD && !hasH && !hasM && !hasS)
        {
            return false;
        }

        if (trimmed.Contains('T', StringComparison.OrdinalIgnoreCase) && !hasH && !hasM && !hasS)
        {
            return false;
        }

        try
        {
            checked
            {
                var weeks = hasW ? long.Parse(match.Groups["w"].Value, CultureInfo.InvariantCulture) : 0L;
                var days = hasD ? long.Parse(match.Groups["d"].Value, CultureInfo.InvariantCulture) : 0L;
                var hours = hasH ? long.Parse(match.Groups["h"].Value, CultureInfo.InvariantCulture) : 0L;
                var minutes = hasM ? long.Parse(match.Groups["m"].Value, CultureInfo.InvariantCulture) : 0L;
                var seconds = hasS ? long.Parse(match.Groups["s"].Value, CultureInfo.InvariantCulture) : 0L;

                var totalSeconds = (weeks * 7L + days) * 86400L + hours * 3600L + minutes * 60L + seconds;
                var ticks = totalSeconds * TimeSpan.TicksPerSecond;
                if (trimmed.StartsWith('-'))
                {
                    ticks = -ticks;
                }

                duration = TimeSpan.FromTicks(ticks);
                return true;
            }
        }
        catch (OverflowException)
        {
            return false;
        }
    }

    private static List<string> UnfoldLines(string content)
    {
        var lines = new List<string>();
        var current = new StringBuilder();

        for (var i = 0; i < content.Length; i++)
        {
            var ch = content[i];
            if (ch == '\r' || ch == '\n')
            {
                var nextIdx = (ch == '\r' && i + 1 < content.Length && content[i + 1] == '\n')
                    ? i + 2
                    : i + 1;

                if (nextIdx < content.Length && (content[nextIdx] == ' ' || content[nextIdx] == '\t'))
                {
                    // RFC 5545 §3.1: remove line break and single leading linear whitespace character.
                    i = nextIdx;
                    continue;
                }

                if (current.Length > 0)
                {
                    lines.Add(current.ToString());
                    current.Clear();
                }

                i = nextIdx - 1;
                continue;
            }

            current.Append(ch);
        }

        if (current.Length > 0)
        {
            lines.Add(current.ToString());
        }

        return lines;
    }

    private static bool TryParseContentLine(
        string line,
        out string name,
        out Dictionary<string, string>? parameters,
        out string value)
    {
        name = string.Empty;
        parameters = null;
        value = string.Empty;

        var colonIdx = -1;
        var inQuotes = false;
        for (var i = 0; i < line.Length; i++)
        {
            var ch = line[i];
            if (ch == '"')
            {
                inQuotes = !inQuotes;
            }
            else if (ch == ':' && !inQuotes)
            {
                colonIdx = i;
                break;
            }
        }

        if (colonIdx <= 0)
        {
            return false;
        }

        var left = line[..colonIdx];
        value = line[(colonIdx + 1)..];

        var firstSemi = left.IndexOf(';');
        if (firstSemi < 0)
        {
            name = left.Trim().ToUpperInvariant();
            return name.Length > 0;
        }

        name = left[..firstSemi].Trim().ToUpperInvariant();
        if (name.Length == 0)
        {
            return false;
        }

        parameters = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var paramStart = firstSemi + 1;
        inQuotes = false;

        for (var i = paramStart; i <= left.Length; i++)
        {
            var atEnd = i == left.Length;
            if (!atEnd && left[i] == '"')
            {
                inQuotes = !inQuotes;
                continue;
            }

            if (!atEnd && (left[i] != ';' || inQuotes))
            {
                continue;
            }

            var segment = left[paramStart..i];
            var eqIdx = segment.IndexOf('=');
            if (eqIdx > 0)
            {
                var paramName = segment[..eqIdx].Trim();
                var paramVal = segment[(eqIdx + 1)..].Trim();
                if (paramVal.Length >= 2 && paramVal[0] == '"' && paramVal[^1] == '"')
                {
                    paramVal = paramVal[1..^1];
                }

                if (paramName.Length > 0)
                {
                    parameters[paramName] = paramVal;
                }
            }

            paramStart = i + 1;
        }

        return true;
    }

    private static string UnescapeText(string raw)
    {
        if (raw.IndexOf('\\') < 0)
        {
            return raw;
        }

        var sb = new StringBuilder(raw.Length);
        for (var i = 0; i < raw.Length; i++)
        {
            var ch = raw[i];
            if (ch == '\\' && i + 1 < raw.Length)
            {
                switch (raw[i + 1])
                {
                    case '\\':
                        sb.Append('\\');
                        i++;
                        continue;
                    case ',':
                        sb.Append(',');
                        i++;
                        continue;
                    case ';':
                        sb.Append(';');
                        i++;
                        continue;
                    case 'n':
                    case 'N':
                        sb.Append('\n');
                        i++;
                        continue;
                }
            }

            sb.Append(ch);
        }

        return sb.ToString();
    }

    private static bool TryValidateExplicitHttpUrl(string? raw, out string? safeUrl)
    {
        safeUrl = null;
        if (string.IsNullOrWhiteSpace(raw))
        {
            return false;
        }

        var candidate = TrimTrailingUrlPunctuation(raw.Trim());
        if (candidate.Length == 0 || candidate.Any(char.IsWhiteSpace))
        {
            return false;
        }

        if (Uri.TryCreate(candidate, UriKind.Absolute, out var uri) &&
            (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps) &&
            !string.IsNullOrWhiteSpace(uri.Host))
        {
            safeUrl = candidate;
            return true;
        }

        return false;
    }

    private static bool TryFindFirstHttpUrlInText(string? text, out string? safeUrl)
    {
        safeUrl = null;
        if (string.IsNullOrWhiteSpace(text))
        {
            return false;
        }

        foreach (Match match in HttpUrlRegex().Matches(text))
        {
            var candidate = TrimTrailingUrlPunctuation(match.Value);
            if (candidate.Length == 0)
            {
                continue;
            }

            if (Uri.TryCreate(candidate, UriKind.Absolute, out var uri) &&
                (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps) &&
                !string.IsNullOrWhiteSpace(uri.Host))
            {
                safeUrl = candidate;
                return true;
            }
        }

        return false;
    }

    private static string TrimTrailingUrlPunctuation(string candidate)
    {
        var end = candidate.Length;
        while (end > 0)
        {
            var ch = candidate[end - 1];
            if (Array.IndexOf(AlwaysTrimUrlTrailingChars, ch) >= 0)
            {
                end--;
                continue;
            }

            if (ch == ')' && CountChar(candidate, end, ')') > CountChar(candidate, end, '('))
            {
                end--;
                continue;
            }

            if (ch == '）' && CountChar(candidate, end, '）') > CountChar(candidate, end, '（'))
            {
                end--;
                continue;
            }

            if (ch == ']' && CountChar(candidate, end, ']') > CountChar(candidate, end, '['))
            {
                end--;
                continue;
            }

            break;
        }

        return candidate[..end];
    }

    private static int CountChar(string value, int length, char target)
    {
        var count = 0;
        for (var i = 0; i < length; i++)
        {
            if (value[i] == target)
            {
                count++;
            }
        }

        return count;
    }

    [GeneratedRegex(@"^[+-]?P(?:(?<w>\d+)W)?(?:(?<d>\d+)D)?(?:T(?:(?<h>\d+)H)?(?:(?<m>\d+)M)?(?:(?<s>\d+)S)?)?$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex DurationRegex();

    [GeneratedRegex(@"^(?<sign>[+-])(?<h>\d{2})(?<m>\d{2})(?<s>\d{2})?$", RegexOptions.CultureInvariant)]
    private static partial Regex UtcOffsetRegex();

    [GeneratedRegex(@"https?://[^\s<>""'`]+", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex HttpUrlRegex();
}
