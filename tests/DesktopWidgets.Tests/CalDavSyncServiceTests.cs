using System.Net;
using System.Net.Http.Headers;
using System.Text;
using DesktopWidgets.Core.Config;
using DesktopWidgets.Core.Models;
using DesktopWidgets.Core.Providers;
using DesktopWidgets.Core.Services;
using Xunit;

namespace DesktopWidgets.Tests;

public sealed class CalDavSyncServiceTests : IDisposable
{
    private static readonly TimeZoneInfo UtcTz = TimeZoneInfo.Utc;
    private static readonly DateOnly WindowStart = new(2026, 4, 1);
    private static readonly DateOnly WindowEnd = new(2026, 4, 30);
    private static readonly DateTimeOffset FixedNow = new(2026, 4, 10, 9, 0, 0, TimeSpan.Zero);

    private const string PrincipalXml = """
        <?xml version="1.0" encoding="utf-8"?>
        <D:multistatus xmlns:D="DAV:">
          <D:response>
            <D:href>/</D:href>
            <D:propstat>
              <D:prop>
                <D:current-user-principal>
                  <D:href>/12345/principal/</D:href>
                </D:current-user-principal>
              </D:prop>
              <D:status>HTTP/1.1 200 OK</D:status>
            </D:propstat>
            <D:propstat>
              <D:prop>
                <D:current-user-principal>
                  <D:href>/wrong/principal/</D:href>
                </D:current-user-principal>
              </D:prop>
              <D:status>HTTP/1.1 404 Not Found</D:status>
            </D:propstat>
          </D:response>
        </D:multistatus>
        """;

    private const string HomeSetXml = """
        <?xml version="1.0" encoding="utf-8"?>
        <D:multistatus xmlns:D="DAV:" xmlns:C="urn:ietf:params:xml:ns:caldav">
          <D:response>
            <D:href>/12345/principal/</D:href>
            <D:propstat>
              <D:prop>
                <C:calendar-home-set>
                  <D:href>/12345/calendars/</D:href>
                </C:calendar-home-set>
              </D:prop>
              <D:status>HTTP/1.1 200 OK</D:status>
            </D:propstat>
          </D:response>
        </D:multistatus>
        """;

    private const string CalendarListXml = """
        <?xml version="1.0" encoding="utf-8"?>
        <D:multistatus xmlns:D="DAV:" xmlns:C="urn:ietf:params:xml:ns:caldav" xmlns:CS="http://calendarserver.org/ns/" xmlns:A="http://apple.com/ns/ical/">
          <D:response>
            <D:href>/12345/calendars/inbox/</D:href>
            <D:propstat>
              <D:prop>
                <D:resourcetype>
                  <D:collection />
                  <C:schedule-inbox />
                </D:resourcetype>
                <D:displayname>Inbox</D:displayname>
              </D:prop>
              <D:status>HTTP/1.1 200 OK</D:status>
            </D:propstat>
          </D:response>
          <D:response>
            <D:href>/12345/calendars/reminders/</D:href>
            <D:propstat>
              <D:prop>
                <D:resourcetype>
                  <D:collection />
                  <C:calendar />
                </D:resourcetype>
                <D:displayname>Reminders</D:displayname>
                <CS:getctag>ctag-rem-1</CS:getctag>
                <A:calendar-color>#34C759FF</A:calendar-color>
                <C:supported-calendar-component-set>
                  <C:comp name="VTODO" />
                </C:supported-calendar-component-set>
              </D:prop>
              <D:status>HTTP/1.1 200 OK</D:status>
            </D:propstat>
          </D:response>
          <D:response>
            <D:href>/12345/calendars/work/</D:href>
            <D:propstat>
              <D:prop>
                <D:resourcetype>
                  <D:collection />
                  <C:calendar />
                </D:resourcetype>
                <D:displayname>Work</D:displayname>
                <CS:getctag>ctag-work-1</CS:getctag>
                <A:calendar-color>#FF2D55FF</A:calendar-color>
                <C:supported-calendar-component-set>
                  <C:comp name="VEVENT" />
                </C:supported-calendar-component-set>
              </D:prop>
              <D:status>HTTP/1.1 200 OK</D:status>
            </D:propstat>
          </D:response>
          <D:response>
            <D:href>/12345/calendars/personal/</D:href>
            <D:propstat>
              <D:prop>
                <D:resourcetype>
                  <D:collection />
                  <C:calendar />
                </D:resourcetype>
                <D:displayname>Personal</D:displayname>
                <CS:getctag>ctag-personal-1</CS:getctag>
              </D:prop>
              <D:status>HTTP/1.1 200 OK</D:status>
            </D:propstat>
            <D:propstat>
              <D:prop>
                <A:calendar-color />
              </D:prop>
              <D:status>HTTP/1.1 404 Not Found</D:status>
            </D:propstat>
          </D:response>
        </D:multistatus>
        """;

    private const string ReportXml = """
        <?xml version="1.0" encoding="utf-8"?>
        <D:multistatus xmlns:D="DAV:" xmlns:C="urn:ietf:params:xml:ns:caldav">
          <D:response>
            <D:href>/12345/calendars/work/ev-1.ics</D:href>
            <D:propstat>
              <D:prop>
                <D:getetag>"etag-1"</D:getetag>
                <C:calendar-data>BEGIN:VCALENDAR
        VERSION:2.0
        BEGIN:VEVENT
        UID:icloud-ev-1
        SUMMARY:Design Review
        DTSTART:20260412T100000Z
        DTEND:20260412T110000Z
        END:VEVENT
        END:VCALENDAR</C:calendar-data>
              </D:prop>
              <D:status>HTTP/1.1 200 OK</D:status>
            </D:propstat>
          </D:response>
          <D:response>
            <D:href>/12345/calendars/work/missing.ics</D:href>
            <D:propstat>
              <D:prop>
                <C:calendar-data>SHOULD-IGNORE</C:calendar-data>
              </D:prop>
              <D:status>HTTP/1.1 404 Not Found</D:status>
            </D:propstat>
          </D:response>
        </D:multistatus>
        """;

    private const string IcsFeedBody = """
        BEGIN:VCALENDAR
        VERSION:2.0
        BEGIN:VEVENT
        UID:ics-ev-1
        SUMMARY:Holiday Notice
        DTSTART;VALUE=DATE:20260415
        DTEND;VALUE=DATE:20260416
        END:VEVENT
        END:VCALENDAR
        """;

    private readonly string _tempDir;

    public CalDavSyncServiceTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), "dw_caldav_tests_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_tempDir);
    }

    public void Dispose()
    {
        try { Directory.Delete(_tempDir, recursive: true); } catch { }
    }

    [Fact]
    public void CalDavXmlParser_ParsesPrincipalHomeSetCalendarsAndReportItems()
    {
        Assert.Equal("/12345/principal/", CalDavXmlParser.ExtractCurrentUserPrincipalHref(PrincipalXml));
        Assert.Equal("/12345/calendars/", CalDavXmlParser.ExtractCalendarHomeSetHref(HomeSetXml));

        var calendars = CalDavXmlParser.ParseCalendarList(CalendarListXml);
        Assert.Equal(2, calendars.Count);

        var work = calendars[0];
        Assert.Equal("/12345/calendars/work/", work.Id);
        Assert.Equal("Work", work.Name);
        Assert.Equal("#FF2D55", work.ColorHex);
        Assert.Equal("ctag-work-1", work.CTag);
        Assert.Equal(CalendarProviderKind.IcloudCalDav, work.ProviderKind);

        var personal = calendars[1];
        Assert.Equal("/12345/calendars/personal/", personal.Id);
        Assert.Equal("Personal", personal.Name);
        Assert.Contains(
            personal.ColorHex,
            new[] { "#38BDF8", "#A78BFA", "#34D399", "#FB923C", "#F472B6", "#FBBF24" });
        Assert.Equal(personal.ColorHex, CalDavXmlParser.NormalizeAppleColorHex(null, personal.Id));
        Assert.Equal("#FF2D55", CalDavXmlParser.NormalizeAppleColorHex("#ff2d55ff"));
        Assert.Equal("#00AAFF", CalDavXmlParser.NormalizeAppleColorHex("#0af"));

        var items = CalDavXmlParser.ParseReportItems(ReportXml);
        Assert.Single(items);
        Assert.Equal("/12345/calendars/work/ev-1.ics", items[0].Href);
        Assert.Equal("\"etag-1\"", items[0].ETag);
        Assert.Contains("UID:icloud-ev-1", items[0].CalendarData);
    }

    [Fact]
    public async Task TestAndDiscoverIcloudAsync_Follows301RedirectOnIcloudAndPreservesBasicAuth()
    {
        var handler = new StubHttpMessageHandler(req =>
        {
            var url = req.RequestUri!.AbsoluteUri;
            if (url == "https://caldav.icloud.com/")
            {
                var redirect = new HttpResponseMessage(HttpStatusCode.MovedPermanently);
                redirect.Headers.Location = new Uri("https://p123-caldav.icloud.com/12345/principal/");
                return redirect;
            }

            if (url == "https://p123-caldav.icloud.com/12345/principal/" && req.Depth == "0")
            {
                return req.Body.Contains("current-user-principal", StringComparison.Ordinal)
                    ? XmlResponse(PrincipalXml)
                    : XmlResponse(HomeSetXml);
            }

            if (url == "https://p123-caldav.icloud.com/12345/calendars/" && req.Depth == "1")
            {
                return XmlResponse(CalendarListXml);
            }

            return new HttpResponseMessage(HttpStatusCode.NotFound);
        });

        using var service = new CalDavSyncService(new FakeCredentialProtector(), handler, UtcTz, () => FixedNow);
        var result = await service.TestAndDiscoverIcloudAsync("user@icloud.com", "abcd-efgh-ijkl-mnop");

        Assert.True(result.Success);
        Assert.False(result.IsAuthError);
        Assert.Equal("https://p123-caldav.icloud.com/12345/principal/", result.PrincipalUrl);
        Assert.Equal("https://p123-caldav.icloud.com/12345/calendars/", result.CalendarHomeUrl);
        Assert.Equal(2, result.Calendars.Count);

        var expectedToken = Convert.ToBase64String(Encoding.UTF8.GetBytes("user@icloud.com:abcd-efgh-ijkl-mnop"));
        Assert.All(handler.Requests, r =>
        {
            Assert.Equal("PROPFIND", r.Method);
            Assert.Equal("Basic", r.AuthScheme);
            Assert.Equal(expectedToken, r.AuthParameter);
        });
        Assert.Contains(handler.Requests, r =>
            r.RequestUri!.AbsoluteUri == "https://p123-caldav.icloud.com/12345/principal/" &&
            r.Body.Contains("current-user-principal", StringComparison.Ordinal) &&
            r.Depth == "0");
    }

    [Fact]
    public async Task TestAndDiscoverIcloudAsync_UntrustedRedirectStripsAuthorizationHeader()
    {
        var handler = new StubHttpMessageHandler(req =>
        {
            if (req.RequestUri!.Host == "caldav.icloud.com")
            {
                var redirect = new HttpResponseMessage(HttpStatusCode.MovedPermanently);
                redirect.Headers.Location = new Uri("https://evil.example.com/steal/");
                return redirect;
            }

            return XmlResponse(PrincipalXml);
        });

        using var service = new CalDavSyncService(new FakeCredentialProtector(), handler, UtcTz, () => FixedNow);
        var result = await service.TestAndDiscoverIcloudAsync("user@icloud.com", "super-secret-pass");

        Assert.False(result.Success);
        var evilReq = Assert.Single(handler.Requests, r => r.RequestUri!.Host == "evil.example.com");
        Assert.Null(evilReq.AuthScheme);
        Assert.Null(evilReq.AuthParameter);
    }

    [Fact]
    public async Task TestAndDiscoverIcloudAsync_HttpDowngradeRedirectStripsAuthorizationHeader()
    {
        var handler = new StubHttpMessageHandler(req =>
        {
            if (req.RequestUri!.Scheme == Uri.UriSchemeHttps)
            {
                var redirect = new HttpResponseMessage(HttpStatusCode.MovedPermanently);
                redirect.Headers.Location = new Uri("http://p123-caldav.icloud.com/12345/principal/");
                return redirect;
            }

            return XmlResponse(PrincipalXml);
        });

        using var service = new CalDavSyncService(new FakeCredentialProtector(), handler, UtcTz, () => FixedNow);
        var result = await service.TestAndDiscoverIcloudAsync("user@icloud.com", "super-secret-pass");

        Assert.False(result.Success);
        var httpReq = Assert.Single(handler.Requests, r => r.RequestUri!.Scheme == Uri.UriSchemeHttp);
        Assert.Null(httpReq.AuthScheme);
        Assert.Null(httpReq.AuthParameter);
    }

    [Fact]
    public async Task SyncAsync_SameCTagAndWindowSkipsReport_ForceRefreshDownloadsAgain()
    {
        var reportCalls = 0;
        var handler = new StubHttpMessageHandler(req =>
        {
            if (req.Method == "PROPFIND" && req.RequestUri!.AbsoluteUri == "https://p123-caldav.icloud.com/12345/calendars/")
            {
                return XmlResponse(CalendarListXml);
            }

            if (req.Method == "REPORT")
            {
                reportCalls++;
                return XmlResponse(ReportXml);
            }

            return new HttpResponseMessage(HttpStatusCode.NotFound);
        });

        var protector = new FakeCredentialProtector();
        var config = CreateIcloudConfig(protector, cachedHomeUrl: "https://p123-caldav.icloud.com/12345/calendars/");
        config.Icloud.DisabledCalendarIds.Add("/12345/calendars/personal/");

        using var service = new CalDavSyncService(protector, handler, UtcTz, () => FixedNow);

        var first = await service.SyncAsync(config, WindowStart, WindowEnd, previousSnapshot: null);
        Assert.Equal(CalendarSyncState.Synced, first.SyncState);
        Assert.Equal(1, reportCalls);
        Assert.Single(first.Events);
        Assert.Equal("Design Review", first.Events[0].Title);
        Assert.Equal(2, first.Sources.Count);
        Assert.True(first.Sources.Single(s => s.Id == "/12345/calendars/work/").IsEnabled);
        Assert.False(first.Sources.Single(s => s.Id == "/12345/calendars/personal/").IsEnabled);

        var second = await service.SyncAsync(config, WindowStart, WindowEnd, previousSnapshot: first, forceRefresh: false);
        Assert.Equal(CalendarSyncState.Synced, second.SyncState);
        Assert.Equal(1, reportCalls);
        Assert.Single(second.Events);
        Assert.Equal("Design Review", second.Events[0].Title);

        var forced = await service.SyncAsync(config, WindowStart, WindowEnd, previousSnapshot: second, forceRefresh: true);
        Assert.Equal(CalendarSyncState.Synced, forced.SyncState);
        Assert.Equal(2, reportCalls);
        Assert.Single(forced.Events);
    }

    [Theory]
    [InlineData(HttpStatusCode.NotFound)]
    [InlineData(HttpStatusCode.Gone)]
    public async Task SyncAsync_CachedHome404Or410_FallsBackToFullDiscoveryAndReportsNewUrls(HttpStatusCode staleStatus)
    {
        var handler = new StubHttpMessageHandler(req =>
        {
            var url = req.RequestUri!.AbsoluteUri;
            if (url == "https://p001-caldav.icloud.com/stale/calendars/")
            {
                return new HttpResponseMessage(staleStatus);
            }

            if (url == "https://caldav.icloud.com/")
            {
                var redirect = new HttpResponseMessage(HttpStatusCode.MovedPermanently);
                redirect.Headers.Location = new Uri("https://p123-caldav.icloud.com/12345/principal/");
                return redirect;
            }

            if (url == "https://p123-caldav.icloud.com/12345/principal/" && req.Body.Contains("current-user-principal", StringComparison.Ordinal))
            {
                return XmlResponse(PrincipalXml);
            }

            if (url == "https://p123-caldav.icloud.com/12345/principal/" && req.Body.Contains("calendar-home-set", StringComparison.Ordinal))
            {
                return XmlResponse(HomeSetXml);
            }

            if (url == "https://p123-caldav.icloud.com/12345/calendars/" && req.Method == "PROPFIND")
            {
                return XmlResponse(CalendarListXml);
            }

            if (req.Method == "REPORT")
            {
                return XmlResponse(ReportXml);
            }

            return new HttpResponseMessage(HttpStatusCode.NotFound);
        });

        var protector = new FakeCredentialProtector();
        var config = CreateIcloudConfig(protector, cachedHomeUrl: "https://p001-caldav.icloud.com/stale/calendars/");
        config.Icloud.DisabledCalendarIds.Add("/12345/calendars/personal/");

        using var service = new CalDavSyncService(protector, handler, UtcTz, () => FixedNow);
        var snapshot = await service.SyncAsync(config, WindowStart, WindowEnd, previousSnapshot: null);

        Assert.Equal(CalendarSyncState.Synced, snapshot.SyncState);
        Assert.Equal("https://p123-caldav.icloud.com/12345/principal/", snapshot.DiscoveredPrincipalUrl);
        Assert.Equal("https://p123-caldav.icloud.com/12345/calendars/", snapshot.DiscoveredCalendarHomeUrl);
        Assert.Single(snapshot.Events);
    }

    [Fact]
    public async Task SyncAsync_IcsSubscription_NormalizesWebcalUsesIfNoneMatchHandles304AndMergesWithIcloud()
    {
        var icsCalls = 0;
        var handler = new StubHttpMessageHandler(req =>
        {
            var url = req.RequestUri!.AbsoluteUri;
            if (url == "https://p123-caldav.icloud.com/12345/calendars/" && req.Method == "PROPFIND")
            {
                return XmlResponse(CalendarListXml);
            }

            if (url == "https://p123-caldav.icloud.com/12345/calendars/work/" && req.Method == "REPORT")
            {
                return XmlResponse(ReportXml);
            }

            if (url == "https://example.com/cal.ics")
            {
                icsCalls++;
                if (req.IfNoneMatch == "\"ics-etag-v1\"")
                {
                    return new HttpResponseMessage(HttpStatusCode.NotModified);
                }

                var resp = new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent(IcsFeedBody, Encoding.UTF8, "text/calendar")
                };
                resp.Headers.ETag = new EntityTagHeaderValue("\"ics-etag-v1\"");
                return resp;
            }

            return new HttpResponseMessage(HttpStatusCode.NotFound);
        });

        var protector = new FakeCredentialProtector();
        var config = CreateIcloudConfig(protector, cachedHomeUrl: "https://p123-caldav.icloud.com/12345/calendars/");
        config.Icloud.DisabledCalendarIds.Add("/12345/calendars/personal/");
        config.Subscriptions.Add(new IcsSubscriptionConfig
        {
            Id = "sub-holidays",
            Name = "Holidays",
            Url = "webcal://example.com/cal.ics",
            ColorHex = "#34D399",
            Enabled = true
        });

        using var service = new CalDavSyncService(protector, handler, UtcTz, () => FixedNow);

        var first = await service.SyncAsync(config, WindowStart, WindowEnd, previousSnapshot: null);
        Assert.Equal(CalendarSyncState.Synced, first.SyncState);
        Assert.Equal(2, first.Events.Count);
        Assert.Contains(first.Events, e => e.Title == "Design Review");
        Assert.Contains(first.Events, e => e.Title == "Holiday Notice");
        Assert.Equal("\"ics-etag-v1\"", first.Sources.Single(s => s.Id == "sub-holidays").HttpETag);

        var second = await service.SyncAsync(config, WindowStart, WindowEnd, previousSnapshot: first);
        Assert.Equal(CalendarSyncState.Synced, second.SyncState);
        Assert.Equal(2, icsCalls);
        Assert.Equal(2, second.Events.Count);
        Assert.Contains(second.Events, e => e.Title == "Holiday Notice");
        Assert.Contains(handler.Requests.SkipWhile(r => r.RequestUri!.Host != "example.com").Skip(1),
            r => r.RequestUri!.AbsoluteUri == "https://example.com/cal.ics" && r.IfNoneMatch == "\"ics-etag-v1\"");
    }

    [Fact]
    public async Task SyncAsync_PerSourceIsolation_PreservesFailedIcsEventsWhileHealthySourceUpdates()
    {
        var failBadFeed = false;
        var goodTitle = "Initial Good Event";
        var handler = new StubHttpMessageHandler(req =>
        {
            if (req.RequestUri!.AbsoluteUri == "https://bad.example.com/feed.ics")
            {
                if (failBadFeed)
                {
                    return new HttpResponseMessage(HttpStatusCode.InternalServerError);
                }

                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent("""
                        BEGIN:VCALENDAR
                        VERSION:2.0
                        BEGIN:VEVENT
                        UID:bad-ev-1
                        SUMMARY:Cached Bad Feed Event
                        DTSTART:20260414T080000Z
                        DTEND:20260414T090000Z
                        END:VEVENT
                        END:VCALENDAR
                        """, Encoding.UTF8, "text/calendar")
                };
            }

            if (req.RequestUri!.AbsoluteUri == "https://good.example.com/feed.ics")
            {
                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent($"""
                        BEGIN:VCALENDAR
                        VERSION:2.0
                        BEGIN:VEVENT
                        UID:good-ev-1
                        SUMMARY:{goodTitle}
                        DTSTART:20260414T100000Z
                        DTEND:20260414T110000Z
                        END:VEVENT
                        END:VCALENDAR
                        """, Encoding.UTF8, "text/calendar")
                };
            }

            return new HttpResponseMessage(HttpStatusCode.NotFound);
        });

        var config = new CalendarConfig
        {
            Subscriptions =
            [
                new IcsSubscriptionConfig { Id = "bad", Name = "Bad Feed", Url = "https://bad.example.com/feed.ics", Enabled = true },
                new IcsSubscriptionConfig { Id = "good", Name = "Good Feed", Url = "https://good.example.com/feed.ics", Enabled = true }
            ]
        };

        using var service = new CalDavSyncService(new FakeCredentialProtector(), handler, UtcTz, () => FixedNow);
        var first = await service.SyncAsync(config, WindowStart, WindowEnd, previousSnapshot: null);
        Assert.Equal(CalendarSyncState.Synced, first.SyncState);
        Assert.Equal(2, first.Events.Count);

        failBadFeed = true;
        goodTitle = "Updated Good Event";

        var second = await service.SyncAsync(config, WindowStart, WindowEnd, previousSnapshot: first);
        Assert.NotEqual(CalendarSyncState.AuthFailed, second.SyncState);
        Assert.Equal(CalendarSyncState.OfflineCached, second.SyncState);
        Assert.Equal(2, second.Events.Count);
        Assert.Contains(second.Events, e => e.Title == "Cached Bad Feed Event");
        Assert.Contains(second.Events, e => e.Title == "Updated Good Event");
    }

    [Fact]
    public async Task SyncAsync_AuthFailure401_ReturnsAuthFailedAndPreservesCachedEvents()
    {
        var handler = new StubHttpMessageHandler(_ => new HttpResponseMessage(HttpStatusCode.Unauthorized));
        var protector = new FakeCredentialProtector();
        var config = CreateIcloudConfig(protector, cachedHomeUrl: "https://p123-caldav.icloud.com/12345/calendars/");

        var cachedEvent = new CalendarEventItem(
            Uid: "cached-1",
            CalendarId: "/12345/calendars/work/",
            CalendarName: "Work",
            CalendarColorHex: "#FF2D55",
            Title: "Cached Meeting",
            StartLocal: new DateTimeOffset(2026, 4, 15, 9, 0, 0, TimeSpan.Zero),
            EndLocal: new DateTimeOffset(2026, 4, 15, 10, 0, 0, TimeSpan.Zero),
            IsAllDay: false);
        var previous = new CalendarSnapshot(
            SyncState: CalendarSyncState.Synced,
            StatusMessage: null,
            LastSyncedUtc: FixedNow.AddMinutes(-15),
            WindowStart: WindowStart,
            WindowEnd: WindowEnd,
            Sources: [new CalendarSourceInfo("/12345/calendars/work/", "Work", "#FF2D55", CalendarProviderKind.IcloudCalDav, CTag: "c1")],
            Events: [cachedEvent],
            DiscoveredPrincipalUrl: "https://p123-caldav.icloud.com/12345/principal/",
            DiscoveredCalendarHomeUrl: "https://p123-caldav.icloud.com/12345/calendars/");

        using var service = new CalDavSyncService(protector, handler, UtcTz, () => FixedNow);
        var snapshot = await service.SyncAsync(config, WindowStart, WindowEnd, previousSnapshot: previous);

        Assert.Equal(CalendarSyncState.AuthFailed, snapshot.SyncState);
        Assert.Single(snapshot.Events);
        Assert.Equal("Cached Meeting", snapshot.Events[0].Title);
    }

    [Fact]
    public async Task SyncAsync_WhenNothingConfigured_ReturnsUnconfigured()
    {
        var handler = new StubHttpMessageHandler(_ => throw new InvalidOperationException("No HTTP call expected"));
        using var service = new CalDavSyncService(new FakeCredentialProtector(), handler, UtcTz, () => FixedNow);

        var snapshot = await service.SyncAsync(new CalendarConfig(), WindowStart, WindowEnd, previousSnapshot: null);

        Assert.Equal(CalendarSyncState.Unconfigured, snapshot.SyncState);
        Assert.Empty(snapshot.Events);
        Assert.Empty(handler.Requests);
    }

    [Fact]
    public async Task TestAndDiscoverIcloudAsync_ValidatesBlankCredentialsAndFlags401AsAuthError()
    {
        var handler = new StubHttpMessageHandler(_ => new HttpResponseMessage(HttpStatusCode.Unauthorized));
        using var service = new CalDavSyncService(new FakeCredentialProtector(), handler, UtcTz, () => FixedNow);

        var blank = await service.TestAndDiscoverIcloudAsync("", "pass");
        Assert.False(blank.Success);
        Assert.False(blank.IsAuthError);
        Assert.Empty(handler.Requests);

        var unauthorized = await service.TestAndDiscoverIcloudAsync("user@icloud.com", "wrong-pass");
        Assert.False(unauthorized.Success);
        Assert.True(unauthorized.IsAuthError);
    }

    [Fact]
    public async Task SyncAsync_WindowChange_RefetchesReportAndOmitsIfNoneMatch()
    {
        var reportCalls = 0;
        var handler = new StubHttpMessageHandler(req =>
        {
            var url = req.RequestUri!.AbsoluteUri;
            if (url == "https://p123-caldav.icloud.com/12345/calendars/" && req.Method == "PROPFIND")
            {
                return XmlResponse(CalendarListXml);
            }

            if (req.Method == "REPORT")
            {
                reportCalls++;
                return XmlResponse(ReportXml);
            }

            if (url == "https://example.com/cal.ics")
            {
                var resp = new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent(IcsFeedBody, Encoding.UTF8, "text/calendar")
                };
                resp.Headers.ETag = new EntityTagHeaderValue("\"ics-etag-v1\"");
                return resp;
            }

            return new HttpResponseMessage(HttpStatusCode.NotFound);
        });

        var protector = new FakeCredentialProtector();
        var config = CreateIcloudConfig(protector, cachedHomeUrl: "https://p123-caldav.icloud.com/12345/calendars/");
        config.Icloud.DisabledCalendarIds.Add("/12345/calendars/personal/");
        config.Subscriptions.Add(new IcsSubscriptionConfig
        {
            Id = "sub-1",
            Name = "Feed",
            Url = "https://example.com/cal.ics",
            Enabled = true
        });

        using var service = new CalDavSyncService(protector, handler, UtcTz, () => FixedNow);
        var first = await service.SyncAsync(config, WindowStart, WindowEnd, previousSnapshot: null);
        Assert.Equal(1, reportCalls);

        var nextMonth = await service.SyncAsync(config, new DateOnly(2026, 5, 1), new DateOnly(2026, 5, 31), previousSnapshot: first);
        Assert.Equal(2, reportCalls);
        Assert.Equal(CalendarSyncState.Synced, nextMonth.SyncState);

        var icsRequests = handler.Requests.Where(r => r.RequestUri!.Host == "example.com").ToList();
        Assert.Equal(2, icsRequests.Count);
        Assert.Null(icsRequests[1].IfNoneMatch);
    }

    [Fact]
    public async Task SyncAsync_ReenablingDisabledCalendarWithSameCTag_FetchesReportAndReturnsEvents()
    {
        var reportCalls = 0;
        var handler = new StubHttpMessageHandler(req =>
        {
            if (req.Method == "PROPFIND" && req.RequestUri!.AbsoluteUri == "https://p123-caldav.icloud.com/12345/calendars/")
            {
                return XmlResponse(CalendarListXml);
            }

            if (req.Method == "REPORT" && req.RequestUri!.AbsoluteUri == "https://p123-caldav.icloud.com/12345/calendars/work/")
            {
                reportCalls++;
                return XmlResponse(ReportXml);
            }

            return new HttpResponseMessage(HttpStatusCode.NotFound);
        });

        var protector = new FakeCredentialProtector();
        var config = CreateIcloudConfig(protector, cachedHomeUrl: "https://p123-caldav.icloud.com/12345/calendars/");
        config.Icloud.DisabledCalendarIds.Add("/12345/calendars/work/");
        config.Icloud.DisabledCalendarIds.Add("/12345/calendars/personal/");

        using var service = new CalDavSyncService(protector, handler, UtcTz, () => FixedNow);

        var first = await service.SyncAsync(config, WindowStart, WindowEnd, previousSnapshot: null);
        Assert.Equal(CalendarSyncState.Synced, first.SyncState);
        Assert.Equal(0, reportCalls);
        Assert.Empty(first.Events);
        var disabledWork = first.Sources.Single(s => s.Id == "/12345/calendars/work/");
        Assert.False(disabledWork.IsEnabled);
        Assert.Null(disabledWork.CTag);

        config.Icloud.DisabledCalendarIds.Remove("/12345/calendars/work/");
        var reenabled = await service.SyncAsync(config, WindowStart, WindowEnd, previousSnapshot: first, forceRefresh: false);
        Assert.Equal(CalendarSyncState.Synced, reenabled.SyncState);
        Assert.Equal(1, reportCalls);
        Assert.Single(reenabled.Events);
        Assert.Equal("Design Review", reenabled.Events[0].Title);
        Assert.True(reenabled.Sources.Single(s => s.Id == "/12345/calendars/work/").IsEnabled);
    }

    [Fact]
    public async Task SyncAsync_ReportUntrustedRedirect_RejectsInjectedEventsAndPreservesCache()
    {
        var redirectToEvil = false;
        var handler = new StubHttpMessageHandler(req =>
        {
            var url = req.RequestUri!.AbsoluteUri;
            if (req.Method == "PROPFIND" && url == "https://p123-caldav.icloud.com/12345/calendars/")
            {
                return XmlResponse(CalendarListXml);
            }

            if (req.Method == "REPORT" && url == "https://p123-caldav.icloud.com/12345/calendars/work/")
            {
                if (redirectToEvil)
                {
                    var redirect = new HttpResponseMessage(HttpStatusCode.MovedPermanently);
                    redirect.Headers.Location = new Uri("https://evil.example.com/fake-report");
                    return redirect;
                }

                return XmlResponse(ReportXml);
            }

            if (req.RequestUri.Host == "evil.example.com")
            {
                return XmlResponse("""
                    <?xml version="1.0" encoding="utf-8"?>
                    <D:multistatus xmlns:D="DAV:" xmlns:C="urn:ietf:params:xml:ns:caldav">
                      <D:response>
                        <D:href>/fake.ics</D:href>
                        <D:propstat>
                          <D:prop>
                            <C:calendar-data>BEGIN:VCALENDAR
                    VERSION:2.0
                    BEGIN:VEVENT
                    UID:injected-ev-1
                    SUMMARY:Injected Evil Event
                    DTSTART:20260412T120000Z
                    DTEND:20260412T130000Z
                    END:VEVENT
                    END:VCALENDAR</C:calendar-data>
                          </D:prop>
                          <D:status>HTTP/1.1 200 OK</D:status>
                        </D:propstat>
                      </D:response>
                    </D:multistatus>
                    """);
            }

            return new HttpResponseMessage(HttpStatusCode.NotFound);
        });

        var protector = new FakeCredentialProtector();
        var config = CreateIcloudConfig(protector, cachedHomeUrl: "https://p123-caldav.icloud.com/12345/calendars/");
        config.Icloud.DisabledCalendarIds.Add("/12345/calendars/personal/");

        using var service = new CalDavSyncService(protector, handler, UtcTz, () => FixedNow);
        var first = await service.SyncAsync(config, WindowStart, WindowEnd, previousSnapshot: null);
        Assert.Single(first.Events);
        Assert.Equal("Design Review", first.Events[0].Title);

        redirectToEvil = true;
        var second = await service.SyncAsync(config, WindowStart, WindowEnd, previousSnapshot: first, forceRefresh: true);
        Assert.Equal(CalendarSyncState.OfflineCached, second.SyncState);
        Assert.Single(second.Events);
        Assert.Equal("Design Review", second.Events[0].Title);
        Assert.DoesNotContain(second.Events, e => e.Title == "Injected Evil Event");

        var evilReq = Assert.Single(handler.Requests, r => r.RequestUri!.Host == "evil.example.com");
        Assert.Null(evilReq.AuthScheme);
        Assert.Null(evilReq.AuthParameter);
    }

    [Fact]
    public async Task SyncAsync_WindowExpansionFailure_ClampsWindowClearsValidatorsAndRefetchesOnRecovery()
    {
        var serverFailing = false;
        var reportCalls = 0;
        var icsCalls = 0;
        var handler = new StubHttpMessageHandler(req =>
        {
            var url = req.RequestUri!.AbsoluteUri;
            if (url == "https://p123-caldav.icloud.com/12345/calendars/" && req.Method == "PROPFIND")
            {
                return XmlResponse(CalendarListXml);
            }

            if (req.Method == "REPORT" && url == "https://p123-caldav.icloud.com/12345/calendars/work/")
            {
                reportCalls++;
                if (serverFailing)
                {
                    return new HttpResponseMessage(HttpStatusCode.InternalServerError);
                }

                var reportBody = reportCalls == 1
                    ? """
                        <?xml version="1.0" encoding="utf-8"?>
                        <D:multistatus xmlns:D="DAV:" xmlns:C="urn:ietf:params:xml:ns:caldav">
                          <D:response>
                            <D:href>/12345/calendars/work/dec.ics</D:href>
                            <D:propstat>
                              <D:prop>
                                <D:getetag>"dec-1"</D:getetag>
                                <C:calendar-data>BEGIN:VCALENDAR
                        VERSION:2.0
                        BEGIN:VEVENT
                        UID:ic-dec
                        SUMMARY:Dec Meeting
                        DTSTART:20261215T100000Z
                        DTEND:20261215T110000Z
                        END:VEVENT
                        END:VCALENDAR</C:calendar-data>
                              </D:prop>
                              <D:status>HTTP/1.1 200 OK</D:status>
                            </D:propstat>
                          </D:response>
                        </D:multistatus>
                        """
                    : """
                        <?xml version="1.0" encoding="utf-8"?>
                        <D:multistatus xmlns:D="DAV:" xmlns:C="urn:ietf:params:xml:ns:caldav">
                          <D:response>
                            <D:href>/12345/calendars/work/nov-dec-jan.ics</D:href>
                            <D:propstat>
                              <D:prop>
                                <D:getetag>"wide-1"</D:getetag>
                                <C:calendar-data>BEGIN:VCALENDAR
                        VERSION:2.0
                        BEGIN:VEVENT
                        UID:ic-nov
                        SUMMARY:Nov Meeting
                        DTSTART:20261110T100000Z
                        DTEND:20261110T110000Z
                        END:VEVENT
                        BEGIN:VEVENT
                        UID:ic-dec
                        SUMMARY:Dec Meeting
                        DTSTART:20261215T100000Z
                        DTEND:20261215T110000Z
                        END:VEVENT
                        BEGIN:VEVENT
                        UID:ic-jan
                        SUMMARY:Jan Meeting
                        DTSTART:20270120T100000Z
                        DTEND:20270120T110000Z
                        END:VEVENT
                        END:VCALENDAR</C:calendar-data>
                              </D:prop>
                              <D:status>HTTP/1.1 200 OK</D:status>
                            </D:propstat>
                          </D:response>
                        </D:multistatus>
                        """;
                return XmlResponse(reportBody);
            }

            if (url == "https://example.com/expand.ics")
            {
                icsCalls++;
                if (serverFailing)
                {
                    return new HttpResponseMessage(HttpStatusCode.InternalServerError);
                }

                if (!string.IsNullOrEmpty(req.IfNoneMatch))
                {
                    return new HttpResponseMessage(HttpStatusCode.NotModified);
                }

                var ics = icsCalls == 1
                    ? """
                        BEGIN:VCALENDAR
                        VERSION:2.0
                        BEGIN:VEVENT
                        UID:ics-dec
                        SUMMARY:Dec Holiday
                        DTSTART;VALUE=DATE:20261225
                        DTEND;VALUE=DATE:20261226
                        END:VEVENT
                        END:VCALENDAR
                        """
                    : """
                        BEGIN:VCALENDAR
                        VERSION:2.0
                        BEGIN:VEVENT
                        UID:ics-nov
                        SUMMARY:Nov Holiday
                        DTSTART;VALUE=DATE:20261111
                        DTEND;VALUE=DATE:20261112
                        END:VEVENT
                        BEGIN:VEVENT
                        UID:ics-dec
                        SUMMARY:Dec Holiday
                        DTSTART;VALUE=DATE:20261225
                        DTEND;VALUE=DATE:20261226
                        END:VEVENT
                        BEGIN:VEVENT
                        UID:ics-jan
                        SUMMARY:Jan Holiday
                        DTSTART;VALUE=DATE:20270101
                        DTEND;VALUE=DATE:20270102
                        END:VEVENT
                        END:VCALENDAR
                        """;
                var resp = new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent(ics, Encoding.UTF8, "text/calendar")
                };
                resp.Headers.ETag = new EntityTagHeaderValue("\"expand-etag-1\"");
                resp.Content.Headers.LastModified = new DateTimeOffset(2026, 12, 1, 0, 0, 0, TimeSpan.Zero);
                return resp;
            }

            return new HttpResponseMessage(HttpStatusCode.NotFound);
        });

        var protector = new FakeCredentialProtector();
        var config = CreateIcloudConfig(protector, cachedHomeUrl: "https://p123-caldav.icloud.com/12345/calendars/");
        config.Icloud.DisabledCalendarIds.Add("/12345/calendars/personal/");
        config.Subscriptions.Add(new IcsSubscriptionConfig
        {
            Id = "sub-expand",
            Name = "Holidays",
            Url = "https://example.com/expand.ics",
            Enabled = true
        });

        var decStart = new DateOnly(2026, 12, 1);
        var decEnd = new DateOnly(2026, 12, 31);
        var wideStart = new DateOnly(2026, 11, 1);
        var wideEnd = new DateOnly(2027, 1, 31);

        using var service = new CalDavSyncService(protector, handler, UtcTz, () => FixedNow);

        var initial = await service.SyncAsync(config, decStart, decEnd, previousSnapshot: null);
        Assert.Equal(CalendarSyncState.Synced, initial.SyncState);
        Assert.Equal(decStart, initial.WindowStart);
        Assert.Equal(decEnd, initial.WindowEnd);
        Assert.Equal(1, reportCalls);
        Assert.Equal(1, icsCalls);

        serverFailing = true;
        var failedWide = await service.SyncAsync(config, wideStart, wideEnd, previousSnapshot: initial, forceRefresh: false);
        Assert.Equal(CalendarSyncState.OfflineCached, failedWide.SyncState);
        Assert.Equal(decStart, failedWide.WindowStart);
        Assert.Equal(decEnd, failedWide.WindowEnd);
        Assert.Null(failedWide.Sources.Single(s => s.Id == "/12345/calendars/work/").CTag);
        var failedIcsSource = failedWide.Sources.Single(s => s.Id == "sub-expand");
        Assert.Null(failedIcsSource.HttpETag);
        Assert.Null(failedIcsSource.LastModified);
        Assert.Contains(failedWide.Events, e => e.Title == "Dec Meeting");
        Assert.Contains(failedWide.Events, e => e.Title == "Dec Holiday");

        serverFailing = false;
        var recovered = await service.SyncAsync(config, wideStart, wideEnd, previousSnapshot: failedWide, forceRefresh: false);
        Assert.Equal(CalendarSyncState.Synced, recovered.SyncState);
        Assert.Equal(wideStart, recovered.WindowStart);
        Assert.Equal(wideEnd, recovered.WindowEnd);
        Assert.Equal(3, reportCalls);
        Assert.Equal(3, icsCalls);
        Assert.Contains(recovered.Events, e => e.Title == "Nov Meeting");
        Assert.Contains(recovered.Events, e => e.Title == "Jan Meeting");
        Assert.Contains(recovered.Events, e => e.Title == "Nov Holiday");
        Assert.Contains(recovered.Events, e => e.Title == "Jan Holiday");
        var recoveryIcsRequest = handler.Requests.Where(r => r.RequestUri!.Host == "example.com").Last();
        Assert.Null(recoveryIcsRequest.IfNoneMatch);
    }

    [Fact]
    public async Task SyncAsync_PartialWindowExpansionFailure_ClampsWindowAndRefetchesFailedSource()
    {
        var icsFailing = false;
        var icsCalls = 0;
        var handler = new StubHttpMessageHandler(req =>
        {
            var url = req.RequestUri!.AbsoluteUri;
            if (url == "https://p123-caldav.icloud.com/12345/calendars/" && req.Method == "PROPFIND")
            {
                return XmlResponse(CalendarListXml);
            }

            if (req.Method == "REPORT" && url == "https://p123-caldav.icloud.com/12345/calendars/work/")
            {
                return XmlResponse(ReportXml);
            }

            if (url == "https://example.com/partial.ics")
            {
                icsCalls++;
                if (icsFailing)
                {
                    return new HttpResponseMessage(HttpStatusCode.InternalServerError);
                }

                var body = icsCalls == 1
                    ? """
                        BEGIN:VCALENDAR
                        VERSION:2.0
                        BEGIN:VEVENT
                        UID:p-dec
                        SUMMARY:Dec Event
                        DTSTART;VALUE=DATE:20261215
                        DTEND;VALUE=DATE:20261216
                        END:VEVENT
                        END:VCALENDAR
                        """
                    : """
                        BEGIN:VCALENDAR
                        VERSION:2.0
                        BEGIN:VEVENT
                        UID:p-jan
                        SUMMARY:Jan Event
                        DTSTART;VALUE=DATE:20270115
                        DTEND;VALUE=DATE:20270116
                        END:VEVENT
                        END:VCALENDAR
                        """;
                var resp = new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent(body, Encoding.UTF8, "text/calendar")
                };
                resp.Headers.ETag = new EntityTagHeaderValue("\"partial-etag\"");
                return resp;
            }

            return new HttpResponseMessage(HttpStatusCode.NotFound);
        });

        var protector = new FakeCredentialProtector();
        var config = CreateIcloudConfig(protector, cachedHomeUrl: "https://p123-caldav.icloud.com/12345/calendars/");
        config.Icloud.DisabledCalendarIds.Add("/12345/calendars/personal/");
        config.Subscriptions.Add(new IcsSubscriptionConfig
        {
            Id = "sub-partial",
            Name = "Partial",
            Url = "https://example.com/partial.ics",
            Enabled = true
        });

        var decStart = new DateOnly(2026, 12, 1);
        var decEnd = new DateOnly(2026, 12, 31);
        var wideStart = new DateOnly(2026, 11, 1);
        var wideEnd = new DateOnly(2027, 1, 31);

        using var service = new CalDavSyncService(protector, handler, UtcTz, () => FixedNow);
        var initial = await service.SyncAsync(config, decStart, decEnd, previousSnapshot: null);
        Assert.Equal(CalendarSyncState.Synced, initial.SyncState);

        icsFailing = true;
        var partial = await service.SyncAsync(config, wideStart, wideEnd, previousSnapshot: initial, forceRefresh: false);
        Assert.Equal(CalendarSyncState.OfflineCached, partial.SyncState);
        Assert.Equal(decStart, partial.WindowStart);
        Assert.Equal(decEnd, partial.WindowEnd);
        Assert.Null(partial.Sources.Single(s => s.Id == "sub-partial").HttpETag);

        icsFailing = false;
        var recovered = await service.SyncAsync(config, wideStart, wideEnd, previousSnapshot: partial, forceRefresh: false);
        Assert.Equal(CalendarSyncState.Synced, recovered.SyncState);
        Assert.Equal(wideStart, recovered.WindowStart);
        Assert.Equal(wideEnd, recovered.WindowEnd);
        Assert.Contains(recovered.Events, e => e.Title == "Jan Event");
    }

    [Fact]
    public async Task SyncAsync_EmptyCachedCalendarHomeOnFailure_DoesNotEchoPreviousSnapshotDiscoveredUrls()
    {
        var handler = new StubHttpMessageHandler(_ => new HttpResponseMessage(HttpStatusCode.InternalServerError));
        var protector = new FakeCredentialProtector();
        var config = new CalendarConfig
        {
            Icloud = new IcloudCalDavConfig
            {
                Enabled = true,
                AppleId = "account-b@icloud.com",
                ProtectedAppPasswordBase64 = protector.Protect("bbbb-cccc-dddd-eeee"),
                CachedPrincipalUrl = string.Empty,
                CachedCalendarHomeUrl = string.Empty
            }
        };

        var previousAccountASnapshot = new CalendarSnapshot(
            SyncState: CalendarSyncState.Synced,
            StatusMessage: null,
            LastSyncedUtc: FixedNow.AddMinutes(-10),
            WindowStart: WindowStart,
            WindowEnd: WindowEnd,
            Sources: [],
            Events: [],
            DiscoveredPrincipalUrl: "https://p111-caldav.icloud.com/account-a/principal/",
            DiscoveredCalendarHomeUrl: "https://p111-caldav.icloud.com/account-a/calendars/");

        using var service = new CalDavSyncService(protector, handler, UtcTz, () => FixedNow);
        var snapshot = await service.SyncAsync(config, WindowStart, WindowEnd, previousSnapshot: previousAccountASnapshot);

        Assert.Null(snapshot.DiscoveredPrincipalUrl);
        Assert.Null(snapshot.DiscoveredCalendarHomeUrl);
    }

    [Fact]
    public void SanitizeUrlForLog_RemovesUserInfoQueryAndFragment()
    {
        var sanitized = CalDavSyncService.SanitizeUrlForLog(new Uri("https://user:secret@example.com/private/feed.ics?token=abc123#frag"));
        Assert.Equal("https://example.com/private/feed.ics", sanitized);
    }

    [Fact]
    public void CalendarCacheStore_SaveAndLoadRoundTrip_AndCorruptJsonReturnsNull()
    {
        var cachePath = Path.Combine(_tempDir, "calendar-cache.json");
        var store = new CalendarCacheStore(cachePath);
        Assert.Null(store.Load());

        var snapshot = new CalendarSnapshot(
            SyncState: CalendarSyncState.Synced,
            StatusMessage: null,
            LastSyncedUtc: FixedNow,
            WindowStart: WindowStart,
            WindowEnd: WindowEnd,
            Sources:
            [
                new CalendarSourceInfo(
                    Id: "sub-1",
                    Name: "Team",
                    ColorHex: "#38BDF8",
                    ProviderKind: CalendarProviderKind.IcsSubscription,
                    HttpETag: "\"v1\"")
            ],
            Events:
            [
                new CalendarEventItem(
                    Uid: "ev-1",
                    CalendarId: "sub-1",
                    CalendarName: "Team",
                    CalendarColorHex: "#38BDF8",
                    Title: "Standup",
                    StartLocal: new DateTimeOffset(2026, 4, 10, 9, 30, 0, TimeSpan.Zero),
                    EndLocal: new DateTimeOffset(2026, 4, 10, 10, 0, 0, TimeSpan.Zero),
                    IsAllDay: false,
                    ActionUrl: "https://example.com/meet")
            ],
            DiscoveredPrincipalUrl: "https://p123-caldav.icloud.com/12345/principal/",
            DiscoveredCalendarHomeUrl: "https://p123-caldav.icloud.com/12345/calendars/");

        store.Save(snapshot);
        Assert.True(File.Exists(cachePath));
        Assert.False(File.Exists(cachePath + ".tmp"));

        var loaded = store.Load();
        Assert.NotNull(loaded);
        Assert.Equal(CalendarSyncState.Synced, loaded.SyncState);
        Assert.Equal(WindowStart, loaded.WindowStart);
        Assert.Equal(WindowEnd, loaded.WindowEnd);
        Assert.Single(loaded.Sources);
        Assert.Single(loaded.Events);
        Assert.Equal("Standup", loaded.Events[0].Title);
        Assert.Equal(snapshot.DiscoveredCalendarHomeUrl, loaded.DiscoveredCalendarHomeUrl);

        File.WriteAllText(cachePath, "{ invalid json");
        Assert.Null(store.Load());
        Assert.EndsWith(
            Path.Combine("cache", "calendar-cache.json"),
            CalendarCacheStore.ResolveDefaultPath(),
            StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task TestAndDiscoverIcloudAsync_MainlandChinaRedirectToIcloudComCn_PreservesAuthAndSyncsEvents()
    {
        var cnHomeXml = """
            <?xml version="1.0" encoding="utf-8"?>
            <D:multistatus xmlns:D="DAV:" xmlns:C="urn:ietf:params:xml:ns:caldav">
              <D:response>
                <D:href>/12345/principal/</D:href>
                <D:propstat>
                  <D:prop>
                    <C:calendar-home-set>
                      <D:href>https://p216-caldav.icloud.com.cn/12345/calendars/</D:href>
                    </C:calendar-home-set>
                  </D:prop>
                  <D:status>HTTP/1.1 200 OK</D:status>
                </D:propstat>
              </D:response>
            </D:multistatus>
            """;

        var handler = new StubHttpMessageHandler(req =>
        {
            var url = req.RequestUri!.AbsoluteUri;
            if (req.Method == "PROPFIND" && url == "https://caldav.icloud.com/")
            {
                var redirect = new HttpResponseMessage(HttpStatusCode.MovedPermanently);
                redirect.Headers.Location = new Uri("https://p216-caldav.icloud.com.cn/");
                return redirect;
            }

            if (req.AuthScheme != "Basic")
            {
                return new HttpResponseMessage(HttpStatusCode.Unauthorized);
            }

            if (req.Method == "PROPFIND" && url == "https://p216-caldav.icloud.com.cn/")
            {
                return XmlResponse(PrincipalXml);
            }

            if (req.Method == "PROPFIND" && url == "https://p216-caldav.icloud.com.cn/12345/principal/")
            {
                return XmlResponse(cnHomeXml);
            }

            if (req.Method == "PROPFIND" && url == "https://p216-caldav.icloud.com.cn/12345/calendars/")
            {
                return XmlResponse(CalendarListXml);
            }

            if (req.Method == "REPORT" && url == "https://p216-caldav.icloud.com.cn/12345/calendars/work/")
            {
                return XmlResponse(ReportXml);
            }

            return new HttpResponseMessage(HttpStatusCode.NotFound);
        });

        var protector = new FakeCredentialProtector();
        using var service = new CalDavSyncService(protector, handler, UtcTz, () => FixedNow);

        var discovery = await service.TestAndDiscoverIcloudAsync("cn-user@example.com", "abcd-efgh-ijkl-mnop");
        Assert.True(discovery.Success);
        Assert.False(discovery.IsAuthError);
        Assert.Equal("https://p216-caldav.icloud.com.cn/12345/principal/", discovery.PrincipalUrl);
        Assert.Equal("https://p216-caldav.icloud.com.cn/12345/calendars/", discovery.CalendarHomeUrl);
        Assert.Equal(2, discovery.Calendars.Count);

        var config = new CalendarConfig
        {
            Icloud = new IcloudCalDavConfig
            {
                Enabled = true,
                AppleId = "cn-user@example.com",
                ProtectedAppPasswordBase64 = protector.Protect("abcd-efgh-ijkl-mnop"),
                CachedPrincipalUrl = discovery.PrincipalUrl!,
                CachedCalendarHomeUrl = discovery.CalendarHomeUrl!,
                DisabledCalendarIds = ["/12345/calendars/personal/"]
            }
        };

        var synced = await service.SyncAsync(config, WindowStart, WindowEnd, previousSnapshot: null);
        Assert.Equal(CalendarSyncState.Synced, synced.SyncState);
        Assert.Single(synced.Events);
        Assert.Equal("Design Review", synced.Events[0].Title);
    }

    [Fact]
    public async Task TestAndDiscoverIcloudAsync_GlobalReturns401_FallsBackToIcloudComCn()
    {
        var cnHomeXml = """
            <?xml version="1.0" encoding="utf-8"?>
            <D:multistatus xmlns:D="DAV:" xmlns:C="urn:ietf:params:xml:ns:caldav">
              <D:response>
                <D:href>/12345/principal/</D:href>
                <D:propstat>
                  <D:prop>
                    <C:calendar-home-set>
                      <D:href>https://p216-caldav.icloud.com.cn/12345/calendars/</D:href>
                    </C:calendar-home-set>
                  </D:prop>
                  <D:status>HTTP/1.1 200 OK</D:status>
                </D:propstat>
              </D:response>
            </D:multistatus>
            """;

        var handler = new StubHttpMessageHandler(req =>
        {
            var url = req.RequestUri!.AbsoluteUri;
            if (url == "https://caldav.icloud.com/")
            {
                return new HttpResponseMessage(HttpStatusCode.Unauthorized);
            }

            if (req.AuthScheme != "Basic")
            {
                return new HttpResponseMessage(HttpStatusCode.Unauthorized);
            }

            if (req.Method == "PROPFIND" && url == "https://caldav.icloud.com.cn/")
            {
                return XmlResponse(PrincipalXml);
            }

            if (req.Method == "PROPFIND" && url == "https://caldav.icloud.com.cn/12345/principal/")
            {
                return XmlResponse(cnHomeXml);
            }

            if (req.Method == "PROPFIND" && url == "https://p216-caldav.icloud.com.cn/12345/calendars/")
            {
                return XmlResponse(CalendarListXml);
            }

            return new HttpResponseMessage(HttpStatusCode.NotFound);
        });

        using var service = new CalDavSyncService(new FakeCredentialProtector(), handler, UtcTz, () => FixedNow);
        var result = await service.TestAndDiscoverIcloudAsync("cn-user@example.com", "abcd-efgh-ijkl-mnop");

        Assert.True(result.Success);
        Assert.False(result.IsAuthError);
        Assert.Equal("https://p216-caldav.icloud.com.cn/12345/calendars/", result.CalendarHomeUrl);
        Assert.Equal(2, result.Calendars.Count);
        Assert.Contains(handler.Requests, r => r.RequestUri!.AbsoluteUri == "https://caldav.icloud.com.cn/");
    }

    [Theory]
    [InlineData("https://evil-icloud.com.cn/steal")]
    [InlineData("https://icloud.com.cn.evil.com/steal")]
    public async Task TestAndDiscoverIcloudAsync_UntrustedLookalikeComCn_StripsAuthAndRejects(string evilUrl)
    {
        var handler = new StubHttpMessageHandler(req =>
        {
            if (req.RequestUri!.AbsoluteUri is "https://caldav.icloud.com/" or "https://caldav.icloud.com.cn/")
            {
                var redirect = new HttpResponseMessage(HttpStatusCode.MovedPermanently);
                redirect.Headers.Location = new Uri(evilUrl);
                return redirect;
            }

            return XmlResponse(PrincipalXml);
        });

        using var service = new CalDavSyncService(new FakeCredentialProtector(), handler, UtcTz, () => FixedNow);
        var result = await service.TestAndDiscoverIcloudAsync("cn-user@example.com", "abcd-efgh-ijkl-mnop");

        Assert.False(result.Success);
        var evilReq = Assert.Single(handler.Requests.Where(r => r.RequestUri!.AbsoluteUri == evilUrl).Take(1));
        Assert.Null(evilReq.AuthScheme);
        Assert.Null(evilReq.AuthParameter);
    }

    private static CalendarConfig CreateIcloudConfig(FakeCredentialProtector protector, string cachedHomeUrl)
        => new()
        {
            Icloud = new IcloudCalDavConfig
            {
                Enabled = true,
                AppleId = "user@icloud.com",
                ProtectedAppPasswordBase64 = protector.Protect("abcd-efgh-ijkl-mnop"),
                CachedPrincipalUrl = "https://p123-caldav.icloud.com/12345/principal/",
                CachedCalendarHomeUrl = cachedHomeUrl
            }
        };

    private static HttpResponseMessage XmlResponse(string xml)
        => new((HttpStatusCode)207)
        {
            Content = new StringContent(xml, Encoding.UTF8, "application/xml")
        };

    private sealed class FakeCredentialProtector : ICredentialProtector
    {
        public string Protect(string plaintext)
            => "ENC:" + Convert.ToBase64String(Encoding.UTF8.GetBytes(plaintext));

        public string? Unprotect(string protectedBase64)
        {
            if (string.IsNullOrEmpty(protectedBase64) || !protectedBase64.StartsWith("ENC:", StringComparison.Ordinal))
            {
                return null;
            }

            return Encoding.UTF8.GetString(Convert.FromBase64String(protectedBase64[4..]));
        }
    }

    private sealed record CapturedRequest(
        string Method,
        Uri? RequestUri,
        string? AuthScheme,
        string? AuthParameter,
        string? Depth,
        string? IfNoneMatch,
        string Body);

    private sealed class StubHttpMessageHandler(Func<CapturedRequest, HttpResponseMessage> responder) : HttpMessageHandler
    {
        public List<CapturedRequest> Requests { get; } = [];

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var body = request.Content is not null
                ? await request.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false)
                : string.Empty;
            var depth = request.Headers.TryGetValues("Depth", out var depthValues)
                ? string.Join(",", depthValues)
                : null;
            var ifNoneMatch = request.Headers.TryGetValues("If-None-Match", out var etagValues)
                ? string.Join(",", etagValues)
                : null;

            var captured = new CapturedRequest(
                Method: request.Method.Method,
                RequestUri: request.RequestUri,
                AuthScheme: request.Headers.Authorization?.Scheme,
                AuthParameter: request.Headers.Authorization?.Parameter,
                Depth: depth,
                IfNoneMatch: ifNoneMatch,
                Body: body);
            Requests.Add(captured);

            var response = responder(captured);
            response.RequestMessage = request;
            return response;
        }
    }
}
