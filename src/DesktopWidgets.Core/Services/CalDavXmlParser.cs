using System.Xml;
using System.Xml.Linq;
using DesktopWidgets.Core.Models;

namespace DesktopWidgets.Core.Services;

public sealed record CalDavReportItem(
    string Href,
    string? ETag,
    string CalendarData);

public static class CalDavXmlParser
{
    private static readonly XNamespace Dav = "DAV:";
    private static readonly XNamespace CalDav = "urn:ietf:params:xml:ns:caldav";
    private static readonly XNamespace Cs = "http://calendarserver.org/ns/";
    private static readonly XNamespace Apple = "http://apple.com/ns/ical/";

    private static readonly string[] FallbackPalette =
    [
        "#38BDF8",
        "#A78BFA",
        "#34D399",
        "#FB923C",
        "#F472B6",
        "#FBBF24"
    ];

    private static readonly XmlReaderSettings SafeXmlSettings = new()
    {
        DtdProcessing = DtdProcessing.Prohibit,
        XmlResolver = null
    };

    public static string? ExtractCurrentUserPrincipalHref(string xml)
    {
        var doc = TryParseDocument(xml);
        if (doc?.Root is null)
        {
            return null;
        }

        foreach (var response in doc.Root.Elements(Dav + "response"))
        {
            foreach (var prop in EnumerateOkProps(response))
            {
                var href = prop.Element(Dav + "current-user-principal")?.Element(Dav + "href")?.Value?.Trim();
                if (!string.IsNullOrWhiteSpace(href))
                {
                    return href;
                }
            }
        }

        return null;
    }

    public static string? ExtractCalendarHomeSetHref(string xml)
    {
        var doc = TryParseDocument(xml);
        if (doc?.Root is null)
        {
            return null;
        }

        foreach (var response in doc.Root.Elements(Dav + "response"))
        {
            foreach (var prop in EnumerateOkProps(response))
            {
                var href = prop.Element(CalDav + "calendar-home-set")?.Element(Dav + "href")?.Value?.Trim();
                if (!string.IsNullOrWhiteSpace(href))
                {
                    return href;
                }
            }
        }

        return null;
    }

    public static IReadOnlyList<CalendarSourceInfo> ParseCalendarList(string xml)
    {
        var doc = TryParseDocument(xml);
        if (doc?.Root is null)
        {
            return [];
        }

        var results = new List<CalendarSourceInfo>();
        var seenIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var response in doc.Root.Elements(Dav + "response"))
        {
            var href = response.Element(Dav + "href")?.Value?.Trim();
            if (string.IsNullOrWhiteSpace(href) || !seenIds.Add(href))
            {
                continue;
            }

            var isCalendar = false;
            var supportsVEvent = true;
            var hasComponentSet = false;
            string? displayName = null;
            string? ctag = null;
            string? rawColor = null;

            foreach (var prop in EnumerateOkProps(response))
            {
                var resourceType = prop.Element(Dav + "resourcetype");
                if (resourceType is not null && resourceType.Element(CalDav + "calendar") is not null)
                {
                    isCalendar = true;
                }

                var compSet = prop.Element(CalDav + "supported-calendar-component-set");
                if (compSet is not null)
                {
                    var comps = compSet.Elements(CalDav + "comp").ToList();
                    if (comps.Count > 0)
                    {
                        hasComponentSet = true;
                        supportsVEvent = comps.Any(c =>
                            string.Equals(c.Attribute("name")?.Value?.Trim(), "VEVENT", StringComparison.OrdinalIgnoreCase));
                    }
                }

                if (string.IsNullOrWhiteSpace(displayName))
                {
                    var dn = prop.Element(Dav + "displayname")?.Value?.Trim();
                    if (!string.IsNullOrWhiteSpace(dn))
                    {
                        displayName = dn;
                    }
                }

                if (string.IsNullOrWhiteSpace(ctag))
                {
                    var ct = prop.Element(Cs + "getctag")?.Value?.Trim();
                    if (!string.IsNullOrWhiteSpace(ct))
                    {
                        ctag = ct;
                    }
                }

                if (string.IsNullOrWhiteSpace(rawColor))
                {
                    var color = prop.Element(Apple + "calendar-color")?.Value?.Trim();
                    if (!string.IsNullOrWhiteSpace(color))
                    {
                        rawColor = color;
                    }
                }
            }

            if (!isCalendar || (hasComponentSet && !supportsVEvent))
            {
                continue;
            }

            var name = !string.IsNullOrWhiteSpace(displayName) ? displayName : DeriveNameFromHref(href);
            var colorHex = NormalizeAppleColorHex(rawColor, href);
            results.Add(new CalendarSourceInfo(
                Id: href,
                Name: name,
                ColorHex: colorHex,
                ProviderKind: CalendarProviderKind.IcloudCalDav,
                CTag: ctag,
                IsEnabled: true));
        }

        return results;
    }

    public static IReadOnlyList<CalDavReportItem> ParseReportItems(string xml)
    {
        var doc = TryParseDocument(xml);
        if (doc?.Root is null)
        {
            return [];
        }

        var items = new List<CalDavReportItem>();

        foreach (var response in doc.Root.Elements(Dav + "response"))
        {
            var href = response.Element(Dav + "href")?.Value?.Trim();
            if (string.IsNullOrWhiteSpace(href))
            {
                continue;
            }

            string? etag = null;
            string? calendarData = null;

            foreach (var prop in EnumerateOkProps(response))
            {
                if (string.IsNullOrWhiteSpace(etag))
                {
                    var tag = prop.Element(Dav + "getetag")?.Value?.Trim();
                    if (!string.IsNullOrWhiteSpace(tag))
                    {
                        etag = tag;
                    }
                }

                if (string.IsNullOrWhiteSpace(calendarData))
                {
                    var data = prop.Element(CalDav + "calendar-data")?.Value;
                    if (!string.IsNullOrWhiteSpace(data))
                    {
                        calendarData = data;
                    }
                }
            }

            if (!string.IsNullOrWhiteSpace(calendarData))
            {
                items.Add(new CalDavReportItem(href, etag, calendarData));
            }
        }

        return items;
    }

    public static string NormalizeAppleColorHex(string? rawColor, string? fallbackSeed = null)
    {
        if (!string.IsNullOrWhiteSpace(rawColor))
        {
            var trimmed = rawColor.Trim();
            if (trimmed.StartsWith('#'))
            {
                var digits = trimmed[1..];
                if (digits.Length == 8 && AreAllAsciiHex(digits))
                {
                    return "#" + digits[..6].ToUpperInvariant();
                }

                if (digits.Length == 6 && AreAllAsciiHex(digits))
                {
                    return "#" + digits.ToUpperInvariant();
                }

                if (digits.Length == 3 && AreAllAsciiHex(digits))
                {
                    return $"#{char.ToUpperInvariant(digits[0])}{char.ToUpperInvariant(digits[0])}" +
                           $"{char.ToUpperInvariant(digits[1])}{char.ToUpperInvariant(digits[1])}" +
                           $"{char.ToUpperInvariant(digits[2])}{char.ToUpperInvariant(digits[2])}";
                }
            }
        }

        return SelectFallbackColor(fallbackSeed ?? string.Empty);
    }

    private static XDocument? TryParseDocument(string xml)
    {
        if (string.IsNullOrWhiteSpace(xml))
        {
            return null;
        }

        try
        {
            using var stringReader = new StringReader(xml);
            using var xmlReader = XmlReader.Create(stringReader, SafeXmlSettings);
            return XDocument.Load(xmlReader);
        }
        catch (XmlException)
        {
            return null;
        }
    }

    private static IEnumerable<XElement> EnumerateOkProps(XElement response)
    {
        foreach (var propStat in response.Elements(Dav + "propstat"))
        {
            if (!IsOkPropStat(propStat))
            {
                continue;
            }

            var prop = propStat.Element(Dav + "prop");
            if (prop is not null)
            {
                yield return prop;
            }
        }
    }

    private static bool IsOkPropStat(XElement propStat)
    {
        var statusText = propStat.Element(Dav + "status")?.Value;
        if (string.IsNullOrWhiteSpace(statusText))
        {
            return false;
        }

        var parts = statusText.Trim().Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        return parts.Length >= 2 && string.Equals(parts[1], "200", StringComparison.Ordinal);
    }

    private static bool AreAllAsciiHex(string value)
    {
        foreach (var ch in value)
        {
            if (!Uri.IsHexDigit(ch))
            {
                return false;
            }
        }

        return true;
    }

    private static string SelectFallbackColor(string seed)
    {
        // FNV-1a 32-bit hash for process-stable fallback colors.
        var hash = 2166136261u;
        foreach (var ch in seed)
        {
            hash ^= ch;
            hash *= 16777619u;
        }

        return FallbackPalette[hash % (uint)FallbackPalette.Length];
    }

    private static string DeriveNameFromHref(string href)
    {
        var trimmed = href.Trim().TrimEnd('/');
        var lastSlash = trimmed.LastIndexOf('/');
        var segment = lastSlash >= 0 ? trimmed[(lastSlash + 1)..] : trimmed;
        if (string.IsNullOrWhiteSpace(segment))
        {
            return "Calendar";
        }

        try
        {
            return Uri.UnescapeDataString(segment);
        }
        catch (UriFormatException)
        {
            return segment;
        }
    }
}
