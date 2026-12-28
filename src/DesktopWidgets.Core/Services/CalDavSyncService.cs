using System.Net;
using System.Net.Http.Headers;
using System.Text;
using DesktopWidgets.Core.Config;
using DesktopWidgets.Core.Logging;
using DesktopWidgets.Core.Models;
using DesktopWidgets.Core.Providers;

namespace DesktopWidgets.Core.Services;

public sealed class CalDavSyncService : ICalendarSyncService, IDisposable
{
    private const int MaxRedirects = 5;
    private static readonly TimeSpan RequestTimeout = TimeSpan.FromSeconds(15);
    private static readonly HttpMethod PropFindMethod = new("PROPFIND");
    private static readonly HttpMethod ReportMethod = new("REPORT");
    private static readonly Uri IcloudEntryUri = new("https://caldav.icloud.com/");
    private static readonly Uri IcloudChinaEntryUri = new("https://caldav.icloud.com.cn/");

    private const string PrincipalPropFindBody = """
        <?xml version="1.0" encoding="utf-8"?>
        <D:propfind xmlns:D="DAV:">
          <D:prop>
            <D:current-user-principal />
          </D:prop>
        </D:propfind>
        """;

    private const string HomeSetPropFindBody = """
        <?xml version="1.0" encoding="utf-8"?>
        <D:propfind xmlns:D="DAV:" xmlns:C="urn:ietf:params:xml:ns:caldav">
          <D:prop>
            <C:calendar-home-set />
          </D:prop>
        </D:propfind>
        """;

    private const string CalendarListPropFindBody = """
        <?xml version="1.0" encoding="utf-8"?>
        <D:propfind xmlns:D="DAV:" xmlns:C="urn:ietf:params:xml:ns:caldav" xmlns:CS="http://calendarserver.org/ns/" xmlns:A="http://apple.com/ns/ical/">
          <D:prop>
            <D:resourcetype />
            <D:displayname />
            <CS:getctag />
            <A:calendar-color />
            <C:supported-calendar-component-set />
          </D:prop>
        </D:propfind>
        """;

    private readonly ICredentialProtector _credentialProtector;
    private readonly HttpClient _http;
    private readonly TimeZoneInfo _targetTimeZone;
    private readonly Func<DateTimeOffset> _clock;

    public CalDavSyncService(
        ICredentialProtector credentialProtector,
        HttpMessageHandler? httpHandler = null,
        TimeZoneInfo? targetTimeZone = null,
        Func<DateTimeOffset>? clock = null)
    {
        ArgumentNullException.ThrowIfNull(credentialProtector);
        _credentialProtector = credentialProtector;
        _targetTimeZone = targetTimeZone ?? TimeZoneInfo.Local;
        _clock = clock ?? (() => DateTimeOffset.UtcNow);

        var ownsHandler = httpHandler is null;
        var handler = httpHandler ?? new HttpClientHandler
        {
            AllowAutoRedirect = false,
            AutomaticDecompression = DecompressionMethods.All
        };

        _http = new HttpClient(handler, disposeHandler: ownsHandler)
        {
            Timeout = RequestTimeout
        };
        _http.DefaultRequestHeaders.UserAgent.ParseAdd("DesktopWidgets/1.0");
    }

    public async Task<CalendarDiscoveryResult> TestAndDiscoverIcloudAsync(
        string appleId,
        string appPassword,
        CancellationToken ct = default)
    {
        var trimmedId = appleId?.Trim() ?? string.Empty;
        var trimmedPassword = appPassword?.Trim() ?? string.Empty;
        if (string.IsNullOrWhiteSpace(trimmedId) || string.IsNullOrWhiteSpace(trimmedPassword))
        {
            return new CalendarDiscoveryResult(
                Success: false,
                ErrorMessage: "Apple ID and App-Specific Password are required.",
                IsAuthError: false,
                PrincipalUrl: null,
                CalendarHomeUrl: null,
                Calendars: []);
        }

        var authHeader = BuildBasicAuthHeader(trimmedId, trimmedPassword);
        var discovery = await DiscoverIcloudAsync(authHeader, ct).ConfigureAwait(false);
        return new CalendarDiscoveryResult(
            Success: discovery.Success,
            ErrorMessage: discovery.ErrorMessage,
            IsAuthError: discovery.IsAuthError,
            PrincipalUrl: discovery.PrincipalUri?.AbsoluteUri,
            CalendarHomeUrl: discovery.CalendarHomeUri?.AbsoluteUri,
            Calendars: discovery.Calendars);
    }

    public async Task<CalendarSnapshot> SyncAsync(
        CalendarConfig config,
        DateOnly windowStart,
        DateOnly windowEnd,
        CalendarSnapshot? previousSnapshot,
        bool forceRefresh = false,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(config);

        var now = _clock();
        var icloud = config.Icloud ?? new IcloudCalDavConfig();
        var enabledSubs = (config.Subscriptions ?? [])
            .Where(s => s is not null && s.Enabled && !string.IsNullOrWhiteSpace(s.Url))
            .ToList();

        var hasIcloudCredentials =
            icloud.Enabled &&
            !string.IsNullOrWhiteSpace(icloud.AppleId) &&
            !string.IsNullOrWhiteSpace(icloud.ProtectedAppPasswordBase64);

        if (!hasIcloudCredentials && enabledSubs.Count == 0)
        {
            return new CalendarSnapshot(
                SyncState: CalendarSyncState.Unconfigured,
                StatusMessage: null,
                LastSyncedUtc: null,
                WindowStart: windowStart,
                WindowEnd: windowEnd,
                Sources: [],
                Events: []);
        }

        var windowMatchesPrevious =
            previousSnapshot is not null &&
            previousSnapshot.WindowStart == windowStart &&
            previousSnapshot.WindowEnd == windowEnd;

        var previousSourcesById = (previousSnapshot?.Sources ?? [])
            .GroupBy(s => s.Id, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);

        var previousEventsByCalendarId = (previousSnapshot?.Events ?? [])
            .GroupBy(e => e.CalendarId, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => (IReadOnlyList<CalendarEventItem>)g.ToList(), StringComparer.OrdinalIgnoreCase);

        var allSources = new List<CalendarSourceInfo>();
        var allEvents = new List<CalendarEventItem>();
        var errors = new List<string>();
        var icloudAuthFailed = false;
        var anySourceSucceeded = false;
        var anySourceFailed = false;
        var anyNarrowerFallback = false;
        string? discoveredPrincipalUrl = null;
        string? discoveredCalendarHomeUrl = null;

        if (hasIcloudCredentials)
        {
            var decryptedPassword = _credentialProtector.Unprotect(icloud.ProtectedAppPasswordBase64);
            if (string.IsNullOrWhiteSpace(decryptedPassword))
            {
                icloudAuthFailed = true;
                anySourceFailed = true;
                if (previousSnapshot is not null && !windowMatchesPrevious)
                {
                    anyNarrowerFallback = true;
                }

                discoveredPrincipalUrl = NullIfWhiteSpace(icloud.CachedPrincipalUrl);
                discoveredCalendarHomeUrl = NullIfWhiteSpace(icloud.CachedCalendarHomeUrl);
                errors.Add("Unable to decrypt saved iCloud password.");
                PreservePreviousIcloudState(previousSnapshot, allSources, allEvents, clearValidators: !windowMatchesPrevious);
            }
            else
            {
                var authHeader = BuildBasicAuthHeader(icloud.AppleId.Trim(), decryptedPassword.Trim());
                var icloudOutcome = await SyncIcloudAsync(
                    icloud,
                    authHeader,
                    windowStart,
                    windowEnd,
                    windowMatchesPrevious,
                    previousSnapshot,
                    previousSourcesById,
                    previousEventsByCalendarId,
                    forceRefresh,
                    ct).ConfigureAwait(false);

                allSources.AddRange(icloudOutcome.Sources);
                allEvents.AddRange(icloudOutcome.Events);
                errors.AddRange(icloudOutcome.Errors);
                icloudAuthFailed |= icloudOutcome.AuthFailed;
                anySourceSucceeded |= icloudOutcome.AnySucceeded;
                anySourceFailed |= icloudOutcome.AnyFailed;
                if (icloudOutcome.UsedFallback && previousSnapshot is not null && !windowMatchesPrevious)
                {
                    anyNarrowerFallback = true;
                }

                discoveredPrincipalUrl = icloudOutcome.DiscoveredPrincipalUrl;
                discoveredCalendarHomeUrl = icloudOutcome.DiscoveredCalendarHomeUrl;
            }
        }

        foreach (var sub in enabledSubs)
        {
            previousSourcesById.TryGetValue(sub.Id, out var prevSource);
            previousEventsByCalendarId.TryGetValue(sub.Id, out var prevEvents);

            var subOutcome = await SyncIcsSubscriptionAsync(
                sub,
                windowStart,
                windowEnd,
                windowMatchesPrevious,
                prevSource,
                prevEvents,
                forceRefresh,
                ct).ConfigureAwait(false);

            allSources.Add(subOutcome.Source);
            allEvents.AddRange(subOutcome.Events);
            if (subOutcome.ErrorMessage is not null)
            {
                errors.Add(subOutcome.ErrorMessage);
            }

            if (subOutcome.Succeeded)
            {
                anySourceSucceeded = true;
            }
            else
            {
                anySourceFailed = true;
                if (previousSnapshot is not null && !windowMatchesPrevious)
                {
                    anyNarrowerFallback = true;
                }
            }
        }

        allEvents.Sort(CompareCalendarItems);

        CalendarSyncState syncState;
        DateTimeOffset? lastSyncedUtc;
        string? statusMessage = errors.Count > 0 ? string.Join("; ", errors) : null;

        if (icloudAuthFailed)
        {
            syncState = CalendarSyncState.AuthFailed;
            lastSyncedUtc = anySourceSucceeded ? now : previousSnapshot?.LastSyncedUtc;
        }
        else if (!anySourceFailed)
        {
            syncState = CalendarSyncState.Synced;
            lastSyncedUtc = now;
            statusMessage = null;
        }
        else if (anySourceSucceeded)
        {
            syncState = CalendarSyncState.OfflineCached;
            lastSyncedUtc = now;
        }
        else if (allEvents.Count > 0 || previousSnapshot?.LastSyncedUtc is not null)
        {
            syncState = CalendarSyncState.OfflineCached;
            lastSyncedUtc = previousSnapshot?.LastSyncedUtc;
        }
        else
        {
            syncState = CalendarSyncState.Error;
            lastSyncedUtc = previousSnapshot?.LastSyncedUtc;
        }

        var effectiveWindowStart = windowStart;
        var effectiveWindowEnd = windowEnd;
        if (anyNarrowerFallback && previousSnapshot is not null)
        {
            var clampedStart = previousSnapshot.WindowStart > windowStart ? previousSnapshot.WindowStart : windowStart;
            var clampedEnd = previousSnapshot.WindowEnd < windowEnd ? previousSnapshot.WindowEnd : windowEnd;
            if (clampedStart <= clampedEnd)
            {
                effectiveWindowStart = clampedStart;
                effectiveWindowEnd = clampedEnd;
            }
            else
            {
                effectiveWindowStart = previousSnapshot.WindowStart;
                effectiveWindowEnd = previousSnapshot.WindowEnd;
            }
        }

        return new CalendarSnapshot(
            SyncState: syncState,
            StatusMessage: statusMessage,
            LastSyncedUtc: lastSyncedUtc,
            WindowStart: effectiveWindowStart,
            WindowEnd: effectiveWindowEnd,
            Sources: allSources,
            Events: allEvents,
            DiscoveredPrincipalUrl: discoveredPrincipalUrl,
            DiscoveredCalendarHomeUrl: discoveredCalendarHomeUrl);
    }

    public static string SanitizeUrlForLog(Uri uri)
    {
        ArgumentNullException.ThrowIfNull(uri);
        if (!uri.IsAbsoluteUri)
        {
            var cut = uri.OriginalString.IndexOfAny(['?', '#']);
            return cut >= 0 ? uri.OriginalString[..cut] : uri.OriginalString;
        }

        var authority = uri.IsDefaultPort ? uri.Host : $"{uri.Host}:{uri.Port}";
        return $"{uri.Scheme}://{authority}{uri.AbsolutePath}";
    }

    public void Dispose() => _http.Dispose();

    private async Task<IcloudSyncOutcome> SyncIcloudAsync(
        IcloudCalDavConfig icloudConfig,
        AuthenticationHeaderValue authHeader,
        DateOnly windowStart,
        DateOnly windowEnd,
        bool windowMatchesPrevious,
        CalendarSnapshot? previousSnapshot,
        Dictionary<string, CalendarSourceInfo> previousSourcesById,
        Dictionary<string, IReadOnlyList<CalendarEventItem>> previousEventsByCalendarId,
        bool forceRefresh,
        CancellationToken ct)
    {
        var sources = new List<CalendarSourceInfo>();
        var events = new List<CalendarEventItem>();
        var errors = new List<string>();
        string? discoveredPrincipalUrl = NullIfWhiteSpace(icloudConfig.CachedPrincipalUrl);
        string? discoveredHomeUrl = null;
        Uri? effectiveHomeUri = null;
        IReadOnlyList<CalendarSourceInfo>? calendarList = null;

        if (!string.IsNullOrWhiteSpace(icloudConfig.CachedCalendarHomeUrl) &&
            Uri.TryCreate(icloudConfig.CachedCalendarHomeUrl.Trim(), UriKind.Absolute, out var cachedHomeUri) &&
            IsTrustedAuthRedirect(IcloudEntryUri, cachedHomeUri))
        {
            var listAttempt = await FetchCalendarListAsync(cachedHomeUri, authHeader, ct).ConfigureAwait(false);
            if (listAttempt.Success)
            {
                effectiveHomeUri = listAttempt.FinalUri;
                discoveredHomeUrl = listAttempt.FinalUri?.AbsoluteUri;
                calendarList = listAttempt.Calendars;
            }
            else if (listAttempt.IsAuthError)
            {
                PreservePreviousIcloudState(previousSnapshot, sources, events, clearValidators: !windowMatchesPrevious);
                errors.Add(listAttempt.ErrorMessage ?? "iCloud authentication failed.");
                return new IcloudSyncOutcome(
                    sources,
                    events,
                    errors,
                    AuthFailed: true,
                    AnySucceeded: false,
                    AnyFailed: true,
                    UsedFallback: true,
                    discoveredPrincipalUrl,
                    NullIfWhiteSpace(icloudConfig.CachedCalendarHomeUrl));
            }
            else if (listAttempt.StatusCode is HttpStatusCode.NotFound or HttpStatusCode.Gone)
            {
                AppLogger.Info($"Cached iCloud calendar home returned {(int)listAttempt.StatusCode} at {SanitizeUrlForLog(cachedHomeUri)}; re-running discovery.");
            }
            else
            {
                PreservePreviousIcloudState(previousSnapshot, sources, events, clearValidators: !windowMatchesPrevious);
                errors.Add(listAttempt.ErrorMessage ?? "Failed to list iCloud calendars.");
                return new IcloudSyncOutcome(
                    sources,
                    events,
                    errors,
                    AuthFailed: false,
                    AnySucceeded: false,
                    AnyFailed: true,
                    UsedFallback: true,
                    discoveredPrincipalUrl,
                    NullIfWhiteSpace(icloudConfig.CachedCalendarHomeUrl));
            }
        }

        if (calendarList is null)
        {
            var discovery = await DiscoverIcloudAsync(authHeader, ct).ConfigureAwait(false);
            if (!discovery.Success)
            {
                PreservePreviousIcloudState(previousSnapshot, sources, events, clearValidators: !windowMatchesPrevious);
                errors.Add(discovery.ErrorMessage ?? "iCloud discovery failed.");
                return new IcloudSyncOutcome(
                    sources,
                    events,
                    errors,
                    discovery.IsAuthError,
                    AnySucceeded: false,
                    AnyFailed: true,
                    UsedFallback: true,
                    discoveredPrincipalUrl,
                    discoveredHomeUrl);
            }

            discoveredPrincipalUrl = discovery.PrincipalUri?.AbsoluteUri;
            discoveredHomeUrl = discovery.CalendarHomeUri?.AbsoluteUri;
            effectiveHomeUri = discovery.CalendarHomeUri;
            calendarList = discovery.Calendars;
        }

        var disabledIds = new HashSet<string>(icloudConfig.DisabledCalendarIds ?? [], StringComparer.OrdinalIgnoreCase);
        var reportBody = BuildCalendarQueryBody(windowStart, windowEnd);
        var anySucceeded = false;
        var anyFailed = false;
        var usedFallback = false;
        var authFailed = false;

        foreach (var rawCal in calendarList)
        {
            var isEnabled = !disabledIds.Contains(rawCal.Id);
            if (!isEnabled)
            {
                sources.Add(rawCal with { IsEnabled = false, CTag = null });
                continue;
            }

            previousSourcesById.TryGetValue(rawCal.Id, out var prevSource);
            previousEventsByCalendarId.TryGetValue(rawCal.Id, out var prevEvents);

            var canReuseByCTag =
                !forceRefresh &&
                windowMatchesPrevious &&
                prevSource is not null &&
                prevSource.IsEnabled &&
                prevSource.ProviderKind == CalendarProviderKind.IcloudCalDav &&
                !string.IsNullOrWhiteSpace(rawCal.CTag) &&
                string.Equals(prevSource.CTag, rawCal.CTag, StringComparison.Ordinal);

            if (canReuseByCTag)
            {
                sources.Add(rawCal with { IsEnabled = true });
                if (prevEvents is not null)
                {
                    events.AddRange(prevEvents.Select(e => e with
                    {
                        CalendarName = rawCal.Name,
                        CalendarColorHex = rawCal.ColorHex
                    }));
                }

                anySucceeded = true;
                continue;
            }

            var calUri = ResolveHref(effectiveHomeUri ?? IcloudEntryUri, rawCal.Id);
            if (calUri is null || !IsTrustedAuthRedirect(IcloudEntryUri, calUri))
            {
                anyFailed = true;
                usedFallback = true;
                errors.Add($"Untrusted or invalid iCloud calendar URL for '{rawCal.Name}'.");
                sources.Add(rawCal with { IsEnabled = true, CTag = windowMatchesPrevious ? prevSource?.CTag : null });
                if (prevEvents is not null)
                {
                    events.AddRange(prevEvents);
                }

                continue;
            }

            var reportOutcome = await FetchCalendarReportAsync(
                calUri,
                authHeader,
                reportBody,
                rawCal,
                windowStart,
                windowEnd,
                ct).ConfigureAwait(false);

            if (reportOutcome.Success)
            {
                sources.Add(rawCal with { IsEnabled = true });
                events.AddRange(reportOutcome.Events);
                anySucceeded = true;
            }
            else
            {
                anyFailed = true;
                usedFallback = true;
                errors.Add(reportOutcome.ErrorMessage ?? $"Failed to sync iCloud calendar '{rawCal.Name}'.");
                sources.Add(rawCal with { IsEnabled = true, CTag = windowMatchesPrevious ? prevSource?.CTag : null });
                if (prevEvents is not null)
                {
                    events.AddRange(prevEvents);
                }

                if (reportOutcome.IsAuthError)
                {
                    authFailed = true;
                    PreserveRemainingPreviousIcloudEvents(
                        calendarList,
                        rawCal.Id,
                        previousSourcesById,
                        previousEventsByCalendarId,
                        sources,
                        events,
                        disabledIds,
                        clearValidators: !windowMatchesPrevious);
                    break;
                }
            }
        }

        // If the calendar home legitimately contains zero calendars, count discovery itself as successful.
        if (calendarList.Count == 0 && !anyFailed)
        {
            anySucceeded = true;
        }

        return new IcloudSyncOutcome(
            sources,
            events,
            errors,
            AuthFailed: authFailed,
            AnySucceeded: anySucceeded,
            AnyFailed: anyFailed,
            UsedFallback: usedFallback,
            DiscoveredPrincipalUrl: discoveredPrincipalUrl,
            DiscoveredCalendarHomeUrl: discoveredHomeUrl);
    }

    private async Task<DiscoveryOutcome> DiscoverIcloudAsync(AuthenticationHeaderValue authHeader, CancellationToken ct)
    {
        var globalOutcome = await DiscoverIcloudFromEntryAsync(IcloudEntryUri, authHeader, ct).ConfigureAwait(false);
        if (globalOutcome.Success || globalOutcome.IsUntrustedRedirect)
        {
            return globalOutcome;
        }

        AppLogger.Info($"iCloud discovery via {IcloudEntryUri.Host} did not succeed ({globalOutcome.ErrorMessage}); trying Mainland China endpoint {IcloudChinaEntryUri.Host}.");
        var chinaOutcome = await DiscoverIcloudFromEntryAsync(IcloudChinaEntryUri, authHeader, ct).ConfigureAwait(false);
        if (chinaOutcome.Success)
        {
            return chinaOutcome;
        }

        return chinaOutcome.IsAuthError ? chinaOutcome : globalOutcome;
    }

    private async Task<DiscoveryOutcome> DiscoverIcloudFromEntryAsync(
        Uri entryUri,
        AuthenticationHeaderValue authHeader,
        CancellationToken ct)
    {
        try
        {
            // Step 1: PROPFIND current-user-principal on entry URI (caldav.icloud.com or caldav.icloud.com.cn)
            using var principalSend = await SendWithRedirectsAsync(
                PropFindMethod,
                entryUri,
                authHeader,
                depth: "0",
                xmlBody: PrincipalPropFindBody,
                ifNoneMatch: null,
                ifModifiedSince: null,
                accept: "application/xml, text/xml",
                ct).ConfigureAwait(false);

            if (IsAuthStatus(principalSend.Response.StatusCode))
            {
                AppLogger.Warn($"iCloud principal discovery returned {(int)principalSend.Response.StatusCode} at {SanitizeUrlForLog(principalSend.FinalUri)}.");
                return DiscoveryOutcome.AuthFailure($"iCloud authentication failed ({(int)principalSend.Response.StatusCode}) at {principalSend.FinalUri.Host}.");
            }

            if (!principalSend.Response.IsSuccessStatusCode)
            {
                AppLogger.Warn($"iCloud principal discovery failed ({(int)principalSend.Response.StatusCode}) at {SanitizeUrlForLog(principalSend.FinalUri)}.");
                return DiscoveryOutcome.Failure($"iCloud principal discovery failed ({(int)principalSend.Response.StatusCode}).");
            }

            if (!IsTrustedAuthRedirect(entryUri, principalSend.FinalUri))
            {
                return DiscoveryOutcome.UntrustedRedirect("iCloud principal discovery redirected to an untrusted host.");
            }

            var principalXml = await principalSend.Response.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
            var principalHref = CalDavXmlParser.ExtractCurrentUserPrincipalHref(principalXml);
            var principalUri = ResolveHref(principalSend.FinalUri, principalHref);
            if (principalUri is null || !IsTrustedAuthRedirect(entryUri, principalUri))
            {
                return DiscoveryOutcome.UntrustedRedirect("iCloud response did not contain a valid trusted principal URL.");
            }

            // Step 2: PROPFIND calendar-home-set on principal URI
            using var homeSend = await SendWithRedirectsAsync(
                PropFindMethod,
                principalUri,
                authHeader,
                depth: "0",
                xmlBody: HomeSetPropFindBody,
                ifNoneMatch: null,
                ifModifiedSince: null,
                accept: "application/xml, text/xml",
                ct).ConfigureAwait(false);

            if (IsAuthStatus(homeSend.Response.StatusCode))
            {
                AppLogger.Warn($"iCloud home-set discovery returned {(int)homeSend.Response.StatusCode} at {SanitizeUrlForLog(homeSend.FinalUri)}.");
                return DiscoveryOutcome.AuthFailure($"iCloud authentication failed ({(int)homeSend.Response.StatusCode}) at {homeSend.FinalUri.Host}.");
            }

            if (!homeSend.Response.IsSuccessStatusCode)
            {
                AppLogger.Warn($"iCloud home-set discovery failed ({(int)homeSend.Response.StatusCode}) at {SanitizeUrlForLog(homeSend.FinalUri)}.");
                return DiscoveryOutcome.Failure($"iCloud home-set discovery failed ({(int)homeSend.Response.StatusCode}).");
            }

            if (!IsTrustedAuthRedirect(entryUri, homeSend.FinalUri))
            {
                return DiscoveryOutcome.UntrustedRedirect("iCloud home-set discovery redirected to an untrusted host.");
            }

            var homeXml = await homeSend.Response.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
            var homeHref = CalDavXmlParser.ExtractCalendarHomeSetHref(homeXml);
            var homeUri = ResolveHref(homeSend.FinalUri, homeHref);
            if (homeUri is null || !IsTrustedAuthRedirect(entryUri, homeUri))
            {
                return DiscoveryOutcome.UntrustedRedirect("iCloud response did not contain a valid trusted calendar-home-set URL.");
            }

            // Step 3: PROPFIND Depth:1 on calendar-home-set URI
            var listAttempt = await FetchCalendarListAsync(homeUri, authHeader, ct).ConfigureAwait(false);
            if (!listAttempt.Success)
            {
                return listAttempt.IsAuthError
                    ? DiscoveryOutcome.AuthFailure(listAttempt.ErrorMessage ?? "iCloud authentication failed (401/403).")
                    : DiscoveryOutcome.Failure(listAttempt.ErrorMessage ?? "Failed to list iCloud calendars.");
            }

            return new DiscoveryOutcome(
                Success: true,
                ErrorMessage: null,
                IsAuthError: false,
                IsUntrustedRedirect: false,
                PrincipalUri: principalUri,
                CalendarHomeUri: listAttempt.FinalUri ?? homeUri,
                Calendars: listAttempt.Calendars);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            AppLogger.Warn($"iCloud CalDAV discovery error at {entryUri.Host}: {ex.GetType().Name} ({SanitizeErrorMessage(ex.Message)})");
            return DiscoveryOutcome.Failure($"iCloud discovery error: {SanitizeErrorMessage(ex.Message)}");
        }
    }

    private async Task<CalendarListOutcome> FetchCalendarListAsync(
        Uri calendarHomeUri,
        AuthenticationHeaderValue authHeader,
        CancellationToken ct)
    {
        try
        {
            using var listSend = await SendWithRedirectsAsync(
                PropFindMethod,
                calendarHomeUri,
                IsTrustedAuthRedirect(IcloudEntryUri, calendarHomeUri) ? authHeader : null,
                depth: "1",
                xmlBody: CalendarListPropFindBody,
                ifNoneMatch: null,
                ifModifiedSince: null,
                accept: "application/xml, text/xml",
                ct).ConfigureAwait(false);

            if (IsAuthStatus(listSend.Response.StatusCode))
            {
                return new CalendarListOutcome(false, true, listSend.Response.StatusCode, "iCloud authentication failed (401/403).", listSend.FinalUri, []);
            }

            if (!listSend.Response.IsSuccessStatusCode)
            {
                AppLogger.Warn($"iCloud calendar list failed ({(int)listSend.Response.StatusCode}) at {SanitizeUrlForLog(listSend.FinalUri)}.");
                return new CalendarListOutcome(
                    false,
                    false,
                    listSend.Response.StatusCode,
                    $"iCloud calendar list failed ({(int)listSend.Response.StatusCode}).",
                    listSend.FinalUri,
                    []);
            }

            if (!IsTrustedAuthRedirect(IcloudEntryUri, listSend.FinalUri))
            {
                return new CalendarListOutcome(
                    false,
                    false,
                    listSend.Response.StatusCode,
                    "iCloud calendar list redirected to an untrusted host.",
                    listSend.FinalUri,
                    []);
            }

            var xml = await listSend.Response.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
            var calendars = CalDavXmlParser.ParseCalendarList(xml);
            return new CalendarListOutcome(true, false, listSend.Response.StatusCode, null, listSend.FinalUri, calendars);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            AppLogger.Warn($"iCloud calendar list error at {SanitizeUrlForLog(calendarHomeUri)}: {ex.GetType().Name} ({SanitizeErrorMessage(ex.Message)})");
            return new CalendarListOutcome(false, false, null, $"iCloud calendar list error: {SanitizeErrorMessage(ex.Message)}", null, []);
        }
    }

    private async Task<ReportOutcome> FetchCalendarReportAsync(
        Uri calendarUri,
        AuthenticationHeaderValue authHeader,
        string reportBody,
        CalendarSourceInfo calendar,
        DateOnly windowStart,
        DateOnly windowEnd,
        CancellationToken ct)
    {
        try
        {
            using var send = await SendWithRedirectsAsync(
                ReportMethod,
                calendarUri,
                IsTrustedAuthRedirect(IcloudEntryUri, calendarUri) ? authHeader : null,
                depth: "1",
                xmlBody: reportBody,
                ifNoneMatch: null,
                ifModifiedSince: null,
                accept: "application/xml, text/xml",
                ct).ConfigureAwait(false);

            if (IsAuthStatus(send.Response.StatusCode))
            {
                return new ReportOutcome(false, true, "iCloud authentication failed (401/403).", []);
            }

            if (!send.Response.IsSuccessStatusCode)
            {
                AppLogger.Warn($"iCloud REPORT failed ({(int)send.Response.StatusCode}) for '{calendar.Name}' at {SanitizeUrlForLog(send.FinalUri)}.");
                return new ReportOutcome(false, false, $"iCloud calendar '{calendar.Name}' failed ({(int)send.Response.StatusCode}).", []);
            }

            if (!IsTrustedAuthRedirect(IcloudEntryUri, send.FinalUri))
            {
                AppLogger.Warn($"iCloud REPORT redirected to untrusted host '{SanitizeUrlForLog(send.FinalUri)}' for '{calendar.Name}'.");
                return new ReportOutcome(false, false, $"iCloud calendar '{calendar.Name}' redirected to an untrusted host.", []);
            }

            var xml = await send.Response.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
            var reportItems = CalDavXmlParser.ParseReportItems(xml);
            var rawEvents = new List<ParsedVEvent>();
            foreach (var item in reportItems)
            {
                var parsed = IcsParser.Parse(item.CalendarData, _targetTimeZone, item.Href, item.ETag);
                if (parsed.Count > 0)
                {
                    rawEvents.AddRange(parsed);
                }
            }

            var expanded = RecurrenceExpander.Expand(
                rawEvents,
                calendar.Id,
                calendar.Name,
                calendar.ColorHex,
                windowStart,
                windowEnd,
                _targetTimeZone);

            return new ReportOutcome(true, false, null, expanded);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            AppLogger.Warn($"iCloud REPORT error for '{calendar.Name}' at {SanitizeUrlForLog(calendarUri)}: {ex.GetType().Name} ({SanitizeErrorMessage(ex.Message)})");
            return new ReportOutcome(false, false, $"iCloud calendar '{calendar.Name}' error: {SanitizeErrorMessage(ex.Message)}", []);
        }
    }

    private async Task<SubscriptionOutcome> SyncIcsSubscriptionAsync(
        IcsSubscriptionConfig sub,
        DateOnly windowStart,
        DateOnly windowEnd,
        bool windowMatchesPrevious,
        CalendarSourceInfo? prevSource,
        IReadOnlyList<CalendarEventItem>? prevEvents,
        bool forceRefresh,
        CancellationToken ct)
    {
        var fallbackSource = prevSource is not null
            ? prevSource with
            {
                Name = sub.Name,
                ColorHex = sub.ColorHex,
                IsEnabled = true,
                HttpETag = windowMatchesPrevious ? prevSource.HttpETag : null,
                LastModified = windowMatchesPrevious ? prevSource.LastModified : null
            }
            : new CalendarSourceInfo(sub.Id, sub.Name, sub.ColorHex, CalendarProviderKind.IcsSubscription, IsEnabled: true);

        if (!TryNormalizeSubscriptionUri(sub.Url, out var uri))
        {
            AppLogger.Warn($"ICS subscription '{sub.Name}' has an invalid URL scheme or syntax.");
            return new SubscriptionOutcome(false, fallbackSource, prevEvents ?? [], $"Invalid ICS URL for '{sub.Name}'.");
        }

        var canSendConditional = !forceRefresh && windowMatchesPrevious && prevSource is not null;
        var ifNoneMatch = canSendConditional ? NullIfWhiteSpace(prevSource?.HttpETag) : null;
        var ifModifiedSince = canSendConditional ? NullIfWhiteSpace(prevSource?.LastModified) : null;
        var sentConditional = ifNoneMatch is not null || ifModifiedSince is not null;

        try
        {
            using var send = await SendWithRedirectsAsync(
                HttpMethod.Get,
                uri,
                authHeader: null,
                depth: null,
                xmlBody: null,
                ifNoneMatch: ifNoneMatch,
                ifModifiedSince: ifModifiedSince,
                accept: "text/calendar, */*;q=0.1",
                ct).ConfigureAwait(false);

            if (send.Response.StatusCode == HttpStatusCode.NotModified && sentConditional)
            {
                var updatedETag = ExtractETag(send.Response) ?? prevSource?.HttpETag;
                var updatedLastModified = ExtractLastModified(send.Response) ?? prevSource?.LastModified;
                var source = new CalendarSourceInfo(
                    Id: sub.Id,
                    Name: sub.Name,
                    ColorHex: sub.ColorHex,
                    ProviderKind: CalendarProviderKind.IcsSubscription,
                    HttpETag: updatedETag,
                    LastModified: updatedLastModified,
                    IsEnabled: true);
                var reusedEvents = (prevEvents ?? [])
                    .Select(e => e with { CalendarName = sub.Name, CalendarColorHex = sub.ColorHex })
                    .ToList();
                return new SubscriptionOutcome(true, source, reusedEvents, null);
            }

            if (!send.Response.IsSuccessStatusCode)
            {
                AppLogger.Warn($"ICS subscription '{sub.Name}' ({SanitizeUrlForLog(send.FinalUri)}) returned {(int)send.Response.StatusCode}.");
                return new SubscriptionOutcome(
                    false,
                    fallbackSource,
                    prevEvents ?? [],
                    $"ICS '{sub.Name}' failed ({(int)send.Response.StatusCode}).");
            }

            var icsBody = await send.Response.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
            var etag = ExtractETag(send.Response);
            var lastModified = ExtractLastModified(send.Response);
            var sanitizedHref = SanitizeUrlForLog(send.FinalUri);
            var rawEvents = IcsParser.Parse(icsBody, _targetTimeZone, sanitizedHref, etag);
            var expanded = RecurrenceExpander.Expand(
                rawEvents,
                sub.Id,
                sub.Name,
                sub.ColorHex,
                windowStart,
                windowEnd,
                _targetTimeZone);

            var syncedSource = new CalendarSourceInfo(
                Id: sub.Id,
                Name: sub.Name,
                ColorHex: sub.ColorHex,
                ProviderKind: CalendarProviderKind.IcsSubscription,
                HttpETag: etag,
                LastModified: lastModified,
                IsEnabled: true);

            return new SubscriptionOutcome(true, syncedSource, expanded, null);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            AppLogger.Warn($"ICS subscription '{sub.Name}' ({SanitizeUrlForLog(uri)}) failed: {ex.GetType().Name} ({SanitizeErrorMessage(ex.Message)})");
            return new SubscriptionOutcome(false, fallbackSource, prevEvents ?? [], $"ICS '{sub.Name}' error: {SanitizeErrorMessage(ex.Message)}");
        }
    }

    private async Task<RedirectSendResult> SendWithRedirectsAsync(
        HttpMethod method,
        Uri originalUri,
        AuthenticationHeaderValue? authHeader,
        string? depth,
        string? xmlBody,
        string? ifNoneMatch,
        string? ifModifiedSince,
        string? accept,
        CancellationToken ct)
    {
        var currentUri = originalUri;
        var attachAuth =
            authHeader is not null &&
            string.Equals(originalUri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase);

        for (var hop = 0; hop <= MaxRedirects; hop++)
        {
            using var req = new HttpRequestMessage(method, currentUri);
            if (attachAuth && authHeader is not null)
            {
                req.Headers.Authorization = authHeader;
            }

            if (depth is not null)
            {
                req.Headers.TryAddWithoutValidation("Depth", depth);
            }

            if (ifNoneMatch is not null)
            {
                req.Headers.TryAddWithoutValidation("If-None-Match", ifNoneMatch);
            }

            if (ifModifiedSince is not null)
            {
                req.Headers.TryAddWithoutValidation("If-Modified-Since", ifModifiedSince);
            }

            if (accept is not null)
            {
                req.Headers.TryAddWithoutValidation("Accept", accept);
            }

            if (xmlBody is not null)
            {
                req.Content = new StringContent(xmlBody, Encoding.UTF8, "application/xml");
            }

            var response = await _http.SendAsync(req, HttpCompletionOption.ResponseContentRead, ct).ConfigureAwait(false);
            if (!IsMethodPreservingRedirect(response.StatusCode))
            {
                return new RedirectSendResult(response, currentUri);
            }

            var location = response.Headers.Location;
            if (location is null)
            {
                return new RedirectSendResult(response, currentUri);
            }

            if (hop == MaxRedirects)
            {
                response.Dispose();
                throw new HttpRequestException($"Too many redirects ({MaxRedirects}) for {SanitizeUrlForLog(originalUri)}.");
            }

            var nextUri = location.IsAbsoluteUri ? location : new Uri(currentUri, location);
            if (!IsHttpOrHttps(nextUri))
            {
                response.Dispose();
                throw new HttpRequestException($"Unsupported redirect scheme '{nextUri.Scheme}'.");
            }

            attachAuth = attachAuth && IsTrustedAuthRedirect(originalUri, nextUri);
            response.Dispose();
            currentUri = nextUri;
        }

        throw new HttpRequestException($"Too many redirects ({MaxRedirects}) for {SanitizeUrlForLog(originalUri)}.");
    }

    private static bool IsTrustedAuthRedirect(Uri original, Uri target)
    {
        if (!string.Equals(target.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        if (string.Equals(original.Host, target.Host, StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        return IsTrustedIcloudHost(original.Host) && IsTrustedIcloudHost(target.Host);
    }

    private static bool IsTrustedIcloudHost(string host)
        => string.Equals(host, "icloud.com", StringComparison.OrdinalIgnoreCase) ||
           host.EndsWith(".icloud.com", StringComparison.OrdinalIgnoreCase) ||
           string.Equals(host, "icloud.com.cn", StringComparison.OrdinalIgnoreCase) ||
           host.EndsWith(".icloud.com.cn", StringComparison.OrdinalIgnoreCase);

    private static bool IsMethodPreservingRedirect(HttpStatusCode statusCode)
        => statusCode is HttpStatusCode.MovedPermanently
            or HttpStatusCode.Found
            or HttpStatusCode.TemporaryRedirect
            or HttpStatusCode.PermanentRedirect;

    private static bool IsAuthStatus(HttpStatusCode statusCode)
        => statusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden;

    private static bool IsHttpOrHttps(Uri uri)
        => string.Equals(uri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase) ||
           string.Equals(uri.Scheme, Uri.UriSchemeHttp, StringComparison.OrdinalIgnoreCase);

    private static AuthenticationHeaderValue BuildBasicAuthHeader(string appleId, string appPassword)
    {
        var token = Convert.ToBase64String(Encoding.UTF8.GetBytes($"{appleId}:{appPassword}"));
        return new AuthenticationHeaderValue("Basic", token);
    }

    private static Uri? ResolveHref(Uri baseUri, string? href)
    {
        if (string.IsNullOrWhiteSpace(href))
        {
            return null;
        }

        return Uri.TryCreate(baseUri, href.Trim(), out var resolved) ? resolved : null;
    }

    private static bool TryNormalizeSubscriptionUri(string rawUrl, out Uri uri)
    {
        uri = null!;
        var trimmed = rawUrl.Trim();
        if (trimmed.StartsWith("webcal://", StringComparison.OrdinalIgnoreCase))
        {
            trimmed = "https://" + trimmed["webcal://".Length..];
        }
        else if (trimmed.StartsWith("webcals://", StringComparison.OrdinalIgnoreCase))
        {
            trimmed = "https://" + trimmed["webcals://".Length..];
        }

        return Uri.TryCreate(trimmed, UriKind.Absolute, out uri!) && IsHttpOrHttps(uri);
    }

    private string BuildCalendarQueryBody(DateOnly windowStart, DateOnly windowEnd)
    {
        var paddedStart = windowStart > DateOnly.MinValue ? windowStart.AddDays(-1) : windowStart;
        var paddedEnd = windowEnd <= DateOnly.MaxValue.AddDays(-2) ? windowEnd.AddDays(2) : DateOnly.MaxValue;

        var startUtc = ConvertLocalDateStartToUtc(paddedStart);
        var endUtc = ConvertLocalDateStartToUtc(paddedEnd);

        return $"""
            <?xml version="1.0" encoding="utf-8"?>
            <C:calendar-query xmlns:D="DAV:" xmlns:C="urn:ietf:params:xml:ns:caldav">
              <D:prop>
                <D:getetag />
                <C:calendar-data />
              </D:prop>
              <C:filter>
                <C:comp-filter name="VCALENDAR">
                  <C:comp-filter name="VEVENT">
                    <C:time-range start="{startUtc:yyyyMMdd'T'HHmmss'Z'}" end="{endUtc:yyyyMMdd'T'HHmmss'Z'}" />
                  </C:comp-filter>
                </C:comp-filter>
              </C:filter>
            </C:calendar-query>
            """;
    }

    private DateTimeOffset ConvertLocalDateStartToUtc(DateOnly date)
    {
        var unspecified = DateTime.SpecifyKind(date.ToDateTime(TimeOnly.MinValue), DateTimeKind.Unspecified);
        if (_targetTimeZone.IsInvalidTime(unspecified))
        {
            var probe = unspecified;
            for (var step = 0; step < 12 && _targetTimeZone.IsInvalidTime(probe); step++)
            {
                probe = probe.AddMinutes(15);
            }

            unspecified = probe;
        }

        return TimeZoneInfo.ConvertTimeToUtc(unspecified, _targetTimeZone);
    }

    private static string? ExtractETag(HttpResponseMessage response)
    {
        if (response.Headers.ETag is not null)
        {
            return response.Headers.ETag.ToString();
        }

        return response.Headers.TryGetValues("ETag", out var values)
            ? NullIfWhiteSpace(values.FirstOrDefault())
            : null;
    }

    private static string? ExtractLastModified(HttpResponseMessage response)
    {
        if (response.Content.Headers.LastModified is { } lastMod)
        {
            return lastMod.ToString("R");
        }

        return response.Content.Headers.TryGetValues("Last-Modified", out var values)
            ? NullIfWhiteSpace(values.FirstOrDefault())
            : null;
    }

    private static void PreservePreviousIcloudState(
        CalendarSnapshot? previousSnapshot,
        List<CalendarSourceInfo> sources,
        List<CalendarEventItem> events,
        bool clearValidators)
    {
        if (previousSnapshot is null)
        {
            return;
        }

        var icloudSources = previousSnapshot.Sources
            .Where(s => s.ProviderKind == CalendarProviderKind.IcloudCalDav)
            .Select(s => clearValidators ? s with { CTag = null } : s)
            .ToList();
        var icloudIds = new HashSet<string>(icloudSources.Select(s => s.Id), StringComparer.OrdinalIgnoreCase);

        sources.AddRange(icloudSources);
        events.AddRange(previousSnapshot.Events.Where(e => icloudIds.Contains(e.CalendarId)));
    }

    private static void PreserveRemainingPreviousIcloudEvents(
        IReadOnlyList<CalendarSourceInfo> calendarList,
        string processedId,
        Dictionary<string, CalendarSourceInfo> previousSourcesById,
        Dictionary<string, IReadOnlyList<CalendarEventItem>> previousEventsByCalendarId,
        List<CalendarSourceInfo> sources,
        List<CalendarEventItem> events,
        HashSet<string> disabledIds,
        bool clearValidators)
    {
        var startPreserving = false;
        foreach (var cal in calendarList)
        {
            if (string.Equals(cal.Id, processedId, StringComparison.OrdinalIgnoreCase))
            {
                startPreserving = true;
                continue;
            }

            if (!startPreserving)
            {
                continue;
            }

            var isEnabled = !disabledIds.Contains(cal.Id);
            previousSourcesById.TryGetValue(cal.Id, out var prevSource);
            sources.Add(cal with { IsEnabled = isEnabled, CTag = clearValidators ? null : prevSource?.CTag });
            if (isEnabled && previousEventsByCalendarId.TryGetValue(cal.Id, out var prevEvents))
            {
                events.AddRange(prevEvents);
            }
        }
    }

    private static int CompareCalendarItems(CalendarEventItem a, CalendarEventItem b)
    {
        var cmp = a.StartLocal.CompareTo(b.StartLocal);
        if (cmp != 0)
        {
            return cmp;
        }

        cmp = a.EndLocal.CompareTo(b.EndLocal);
        if (cmp != 0)
        {
            return cmp;
        }

        cmp = b.IsAllDay.CompareTo(a.IsAllDay);
        if (cmp != 0)
        {
            return cmp;
        }

        cmp = string.Compare(a.Title, b.Title, StringComparison.Ordinal);
        if (cmp != 0)
        {
            return cmp;
        }

        return string.Compare(a.Uid, b.Uid, StringComparison.Ordinal);
    }

    private static string? NullIfWhiteSpace(string? value)
        => string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    private static string SanitizeErrorMessage(string? message)
    {
        if (string.IsNullOrWhiteSpace(message))
        {
            return "Unknown error";
        }

        var queryIdx = message.IndexOf('?');
        return queryIdx >= 0 ? message[..queryIdx] + "?[redacted]" : message;
    }

    private sealed class RedirectSendResult(HttpResponseMessage response, Uri finalUri) : IDisposable
    {
        public HttpResponseMessage Response { get; } = response;
        public Uri FinalUri { get; } = finalUri;
        public void Dispose() => Response.Dispose();
    }

    private sealed record DiscoveryOutcome(
        bool Success,
        string? ErrorMessage,
        bool IsAuthError,
        bool IsUntrustedRedirect,
        Uri? PrincipalUri,
        Uri? CalendarHomeUri,
        IReadOnlyList<CalendarSourceInfo> Calendars)
    {
        public static DiscoveryOutcome AuthFailure(string message) => new(false, message, true, false, null, null, []);
        public static DiscoveryOutcome Failure(string message) => new(false, message, false, false, null, null, []);
        public static DiscoveryOutcome UntrustedRedirect(string message) => new(false, message, false, true, null, null, []);
    }

    private sealed record CalendarListOutcome(
        bool Success,
        bool IsAuthError,
        HttpStatusCode? StatusCode,
        string? ErrorMessage,
        Uri? FinalUri,
        IReadOnlyList<CalendarSourceInfo> Calendars);

    private sealed record ReportOutcome(
        bool Success,
        bool IsAuthError,
        string? ErrorMessage,
        IReadOnlyList<CalendarEventItem> Events);

    private sealed record SubscriptionOutcome(
        bool Succeeded,
        CalendarSourceInfo Source,
        IReadOnlyList<CalendarEventItem> Events,
        string? ErrorMessage);

    private sealed record IcloudSyncOutcome(
        List<CalendarSourceInfo> Sources,
        List<CalendarEventItem> Events,
        List<string> Errors,
        bool AuthFailed,
        bool AnySucceeded,
        bool AnyFailed,
        bool UsedFallback,
        string? DiscoveredPrincipalUrl,
        string? DiscoveredCalendarHomeUrl);
}
