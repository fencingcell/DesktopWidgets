using System.Globalization;
using System.Text.RegularExpressions;
using DesktopWidgets.Core.Config;
using DesktopWidgets.Core.Localization;

namespace DesktopWidgets.Core.Search;

public static partial class SearchQueryRouter
{
    private const int MaxTotalResults = 8;

    public static SearchQueryOutput BuildResults(
        string? rawQuery,
        SearchConfig config,
        IReadOnlyList<AppIndexEntry> catalog,
        IReadOnlyDictionary<string, SearchUsageRecord>? usage,
        DateTimeOffset nowUtc,
        AppLanguage language)
    {
        var s = AppStrings.For(language);
        var defaultBadge = GetDefaultEngineBadge(config.DefaultEngine, language);
        var query = rawQuery?.Trim() ?? string.Empty;

        if (string.IsNullOrEmpty(query))
        {
            return new SearchQueryOutput(string.Empty, defaultBadge, []);
        }

        if (TryMatchExplicitPrefix(query, language, out var prefixBadge, out var prefixQuery, out var prefixUrl))
        {
            var webItem = new SearchResultItem(
                SearchResultKind.WebSearch,
                prefixQuery,
                string.Format(CultureInfo.CurrentCulture, s.SearchWebHintFormat, prefixBadge),
                s.SearchBadgeWeb,
                prefixUrl,
                Score: 1200);
            return new SearchQueryOutput(query, prefixBadge, [webItem]);
        }

        var results = new List<SearchResultItem>(MaxTotalResults);

        // 1. Offline Calculator
        if (ExpressionEvaluator.TryEvaluate(query, out var calc))
        {
            results.Add(new SearchResultItem(
                SearchResultKind.Calculator,
                calc.FormattedDisplay,
                s.SearchActionCopyHint,
                s.SearchBadgeCalc,
                calc.CopyText,
                Score: 1500));
        }

        // 2. Direct URL (http/https only)
        if (TryBuildSafeWebUrl(query, out var safeUrl))
        {
            results.Add(new SearchResultItem(
                SearchResultKind.Url,
                safeUrl,
                s.SearchOpenUrlHint,
                s.SearchBadgeUrl,
                safeUrl,
                Score: 1100));
        }

        // 3. Local Apps
        var appSlots = Math.Max(1, MaxTotalResults - results.Count - 1);
        var matches = AppEntryMatcher.Rank(query, catalog, usage, nowUtc, appSlots);
        foreach (var match in matches)
        {
            var subtitle = string.IsNullOrWhiteSpace(match.Entry.Subtitle)
                ? s.SearchLaunchAppHint
                : match.Entry.Subtitle;
            results.Add(new SearchResultItem(
                SearchResultKind.App,
                match.Entry.DisplayName,
                subtitle,
                s.SearchBadgeApp,
                match.Entry.LaunchTarget,
                AppEntry: match.Entry,
                Score: match.Score));
        }

        // 4. Default web search fallback (always available at tail, or primary when no other hits)
        var fallbackUrl = BuildEngineSearchUrl(config.DefaultEngine, config.CustomSearchUrlTemplate, query);
        results.Add(new SearchResultItem(
            SearchResultKind.WebSearch,
            query,
            string.Format(CultureInfo.CurrentCulture, s.SearchWebHintFormat, defaultBadge),
            s.SearchBadgeWeb,
            fallbackUrl,
            Score: 10));

        var activeBadge = results.Count > 0 && results[0].Kind == SearchResultKind.Calculator
            ? s.SearchBadgeCalc
            : results.Count > 0 && results[0].Kind == SearchResultKind.Url
                ? s.SearchBadgeUrl
                : defaultBadge;

        return new SearchQueryOutput(query, activeBadge, results);
    }

    public static bool TryBuildSafeWebUrl(string? input, out string normalizedUrl)
    {
        normalizedUrl = string.Empty;
        if (string.IsNullOrWhiteSpace(input)) return false;

        var trimmed = input.Trim();
        if (trimmed.Any(char.IsWhiteSpace)) return false;

        // Explicit scheme present -> strictly allow only http / https.
        if (trimmed.Contains("://", StringComparison.Ordinal))
        {
            if (Uri.TryCreate(trimmed, UriKind.Absolute, out var explicitUri) &&
                (explicitUri.Scheme == Uri.UriSchemeHttp || explicitUri.Scheme == Uri.UriSchemeHttps) &&
                !string.IsNullOrWhiteSpace(explicitUri.Host))
            {
                normalizedUrl = trimmed;
                return true;
            }
            return false;
        }

        // Reject other schemes like javascript:, file:, data:, mailto:, etc.
        var colonIdx = trimmed.IndexOf(':');
        if (colonIdx > 0)
        {
            var beforeColon = trimmed[..colonIdx];
            var afterColon = trimmed[(colonIdx + 1)..];
            var isHostWithPort = (beforeColon.Equals("localhost", StringComparison.OrdinalIgnoreCase) ||
                                  DomainRegex().IsMatch(beforeColon) ||
                                  Ipv4Regex().IsMatch(beforeColon)) &&
                                 PortPathRegex().IsMatch(afterColon);
            if (!isHostWithPort)
            {
                return false;
            }

            var scheme = beforeColon.Equals("localhost", StringComparison.OrdinalIgnoreCase) ||
                         Ipv4Regex().IsMatch(beforeColon)
                ? "http://"
                : "https://";
            var candidate = scheme + trimmed;
            if (Uri.TryCreate(candidate, UriKind.Absolute, out var hostPortUri) &&
                (hostPortUri.Scheme == Uri.UriSchemeHttp || hostPortUri.Scheme == Uri.UriSchemeHttps))
            {
                normalizedUrl = candidate;
                return true;
            }
            return false;
        }

        // Bare domain (e.g. github.com or docs.microsoft.com/en-us)
        var slashIdx = trimmed.IndexOf('/');
        var hostPart = slashIdx >= 0 ? trimmed[..slashIdx] : trimmed;
        if (DomainRegex().IsMatch(hostPart))
        {
            var candidate = "https://" + trimmed;
            if (Uri.TryCreate(candidate, UriKind.Absolute, out var domainUri) &&
                domainUri.Scheme == Uri.UriSchemeHttps)
            {
                normalizedUrl = candidate;
                return true;
            }
        }

        return false;
    }

    public static string BuildEngineSearchUrl(SearchWebEngine engine, string? customTemplate, string query)
    {
        var encoded = Uri.EscapeDataString(query);
        return engine switch
        {
            SearchWebEngine.Google => $"https://www.google.com/search?q={encoded}",
            SearchWebEngine.Baidu => $"https://www.baidu.com/s?wd={encoded}",
            SearchWebEngine.Custom when IsValidCustomSearchTemplate(customTemplate) =>
                customTemplate!.Contains("{query}", StringComparison.OrdinalIgnoreCase)
                    ? customTemplate.Replace("{query}", encoded, StringComparison.OrdinalIgnoreCase)
                    : customTemplate + encoded,
            _ => $"https://www.bing.com/search?q={encoded}"
        };
    }

    public static bool IsValidCustomSearchTemplate(string? template)
    {
        if (string.IsNullOrWhiteSpace(template)) return false;
        var trimmed = template.Trim();
        var sample = trimmed.Contains("{query}", StringComparison.OrdinalIgnoreCase)
            ? trimmed.Replace("{query}", "test", StringComparison.OrdinalIgnoreCase)
            : trimmed + "test";
        return Uri.TryCreate(sample, UriKind.Absolute, out var uri) &&
               (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps) &&
               !string.IsNullOrWhiteSpace(uri.Host);
    }

    public static bool IsValidAppUserModelId(string? aumid)
    {
        if (string.IsNullOrWhiteSpace(aumid) || aumid.Length > 256) return false;
        if (aumid.Contains("..", StringComparison.Ordinal)) return false;
        return SafeAumidRegex().IsMatch(aumid);
    }

    public static string GetDefaultEngineBadge(SearchWebEngine engine, AppLanguage language) => engine switch
    {
        SearchWebEngine.Google => "Google",
        SearchWebEngine.Baidu => language == AppLanguage.ZhCN ? "百度" : "Baidu",
        SearchWebEngine.Custom => language == AppLanguage.ZhCN ? "自定义" : "Custom",
        _ => "Bing"
    };

    private static bool TryMatchExplicitPrefix(
        string query,
        AppLanguage language,
        out string engineBadge,
        out string keyword,
        out string url)
    {
        engineBadge = string.Empty;
        keyword = string.Empty;
        url = string.Empty;

        var spaceIdx = query.IndexOf(' ');
        if (spaceIdx <= 0 || spaceIdx >= query.Length - 1) return false;

        var prefix = query[..spaceIdx].ToLowerInvariant();
        var rest = query[(spaceIdx + 1)..].Trim();
        if (string.IsNullOrEmpty(rest)) return false;

        var encoded = Uri.EscapeDataString(rest);
        switch (prefix)
        {
            case "g":
                engineBadge = "Google";
                keyword = rest;
                url = $"https://www.google.com/search?q={encoded}";
                return true;
            case "b":
            case "bing":
                engineBadge = "Bing";
                keyword = rest;
                url = $"https://www.bing.com/search?q={encoded}";
                return true;
            case "bd":
                engineBadge = language == AppLanguage.ZhCN ? "百度" : "Baidu";
                keyword = rest;
                url = $"https://www.baidu.com/s?wd={encoded}";
                return true;
            case "gh":
                engineBadge = "GitHub";
                keyword = rest;
                url = $"https://github.com/search?q={encoded}";
                return true;
            case "bl":
                engineBadge = language == AppLanguage.ZhCN ? "B站" : "Bilibili";
                keyword = rest;
                url = $"https://search.bilibili.com/all?keyword={encoded}";
                return true;
            default:
                return false;
        }
    }

    [GeneratedRegex(@"^(?:[a-zA-Z0-9](?:[a-zA-Z0-9-]{0,61}[a-zA-Z0-9])?\.)+[a-zA-Z]{2,24}$")]
    private static partial Regex DomainRegex();

    [GeneratedRegex(@"^(?:\d{1,3}\.){3}\d{1,3}$")]
    private static partial Regex Ipv4Regex();

    [GeneratedRegex(@"^\d{1,5}(?:/.*)?$")]
    private static partial Regex PortPathRegex();

    [GeneratedRegex(@"^[A-Za-z0-9._!{}\-\[\]\(\)\\/:]+$")]
    private static partial Regex SafeAumidRegex();
}
