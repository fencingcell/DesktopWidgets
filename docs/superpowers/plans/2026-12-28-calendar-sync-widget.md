# 日历同步小组件（Calendar Sync Widget）Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** Build the built-in **Calendar Sync Widget** (`WidgetId = "calendar"`) for DesktopWidgets, syncing iPhone iCloud calendars via direct CalDAV (with DPAPI-encrypted App-Specific Password) plus multi-source `.ics`/`webcal://` subscriptions into a 3-mode Dark Smoked Liquid Glass card (`MinimalMonth` with 2px colored micro-bars / `CompactAgenda` / `ExpandedMonthAgenda`).

**Architecture:** All domain models, RFC 5545 parsing, RRULE expansion, CalDAV XML/HTTP synchronization, local JSON cache, offline Chinese lunar calendar formatting, and 6×7 month/agenda projection live in pure `DesktopWidgets.Core` (`net10.0`, zero WPF/Win32 dependencies) with full offline xUnit TDD coverage. `DesktopWidgets.Win32` adds a zero-NuGet P/Invoke DPAPI credential protector (`crypt32.dll`), and `DesktopWidgets.App` delivers `CalendarWidget`, `WidgetManager` orchestration (instant disk-cache boot + background sync + 60s local clock tick + on-demand month window extension), `TrayController`, and a dedicated "Calendar Sync" page in `SettingsWindow`.

**Tech Stack:** .NET 10 (`net10.0` Core/Tests, `net10.0-windows10.0.22621.0` Win32/App), WPF, `System.Net.Http`, `System.Xml.Linq`, `System.Globalization.ChineseLunisolarCalendar`, Win32 `crypt32.dll` DPAPI, xUnit.

## Global Constraints

- `DesktopWidgets.Core` MUST have zero WPF, WinForms, or Win32 dependencies.
- Zero UAC (`asInvoker`) and zero external NuGet packages added to `Core`, `Win32`, or `App`.
- Keep `GeneralConfig.CurrentConfigVersion = 3` so existing users' themes and layouts are never reset; initialize `AppConfig.CalendarWidget` and `AppConfig.Calendar` safely inside `AppConfig.Normalize()`.
- Never persist plaintext iCloud App-Specific Passwords to disk or print credentials/private ICS query tokens in logs; `config.json` stores only DPAPI-protected Base64 (`ProtectedAppPasswordBase64`).
- Follow `PROJECT_GUIDE.md` typography rules: NO `DropShadowEffect` on `<= 12px` text; use `TabularBodyTextStyle` (`TextFormattingMode="Display"`, `NumeralAlignment="Tabular"`).
- Event action URLs MUST pass strict `http://` or `https://` scheme validation before `Process.Start`.
- Final gate: `dotnet build DesktopWidgets.sln -c Release -m:1` (0 warnings, 0 errors) and `dotnet test tests\DesktopWidgets.Tests\DesktopWidgets.Tests.csproj -c Release --no-build` (100% pass).

---

## File Map

- **Create**:
  - `src/DesktopWidgets.Core/Models/CalendarModels.cs` — immutable domain models, enums, discovery & projection records.
  - `src/DesktopWidgets.Core/Services/IcsParser.cs` — RFC 5545 line unfolding, property/parameter/escaping, `VTIMEZONE` & `VEVENT` parser, safe HTTP/HTTPS URL extraction.
  - `src/DesktopWidgets.Core/Services/RecurrenceExpander.cs` — `RRULE` (`DAILY/WEEKLY/MONTHLY/YEARLY`, `BYDAY`, `BYMONTHDAY`, `BYMONTH`, `COUNT`, `UNTIL`, `WKST`), `EXDATE`, `RECURRENCE-ID` override/cancel expansion with safety iteration cap.
  - `src/DesktopWidgets.Core/Services/CalDavXmlParser.cs` — WebDAV/CalDAV XML parser (`principal`, `calendar-home-set`, calendar metadata, `#RRGGBBAA` color normalization, `VEVENT` filter, `CTag`, `REPORT` responses).
  - `src/DesktopWidgets.Core/Services/CalDavSyncService.cs` — trusted-redirect CalDAV + ICS HTTP sync engine with `CTag` / `304 Not Modified` optimizations, per-source degradation, and `401` circuit-break.
  - `src/DesktopWidgets.Core/Services/CalendarCacheStore.cs` — atomic `.tmp` disk cache for `CalendarSnapshot` (portable-aware `%AppData%\DesktopWidgets\cache\calendar-cache.json`).
  - `src/DesktopWidgets.Core/Services/LunarDateFormatter.cs` — offline Chinese lunar formatter using `ChineseLunisolarCalendar`.
  - `src/DesktopWidgets.Core/Services/CalendarViewProjector.cs` — 6×7 month grid with up to 3 deduplicated color micro-bars per day, agenda sorting, upcoming preview, and imminent-event ambient glow resolver.
  - `src/DesktopWidgets.Win32/System/DpapiCredentialProtector.cs` — Win32 `crypt32.dll` DPAPI `CurrentUser` implementation of `ICredentialProtector`.
  - `src/DesktopWidgets.App/Views/CalendarWidget.xaml` & `CalendarWidget.xaml.cs` — 3-mode Liquid Glass widget (`MinimalMonth`, `CompactAgenda`, `ExpandedMonthAgenda`), micro-bar cells, accordion event details, ambient glow, unconfigured guide.
  - `tests/DesktopWidgets.Tests/IcsParserTests.cs`
  - `tests/DesktopWidgets.Tests/RecurrenceExpanderTests.cs`
  - `tests/DesktopWidgets.Tests/CalDavSyncServiceTests.cs`
  - `tests/DesktopWidgets.Tests/CalendarViewProjectorTests.cs`
- **Modify**:
  - `src/DesktopWidgets.Core/Config/AppConfig.cs` — add `CalendarWidget`, `CalendarConfig`, `IcloudCalDavConfig`, `IcsSubscriptionConfig`, `CalendarViewMode`, and `Normalize()` rules.
  - `src/DesktopWidgets.Core/Providers/IProviders.cs` — add `ICredentialProtector` and `ICalendarSyncService`.
  - `src/DesktopWidgets.Core/Localization/AppStrings.cs` — add ZhCN/EnUS strings for Calendar widget, tray, and Calendar Sync settings page.
  - `tests/DesktopWidgets.Tests/ConfigStoreTests.cs` — test `CalendarWidget`/`CalendarConfig` defaults, clamping, and v3 legacy compatibility.
  - `src/DesktopWidgets.App/Services/WidgetManager.cs` — wire lifecycle, disk cache fast-boot, sync timer, 60s clock timer, out-of-window month expansion, `OpenSettings(SettingsTab)`, password protection, and iCloud test discovery.
  - `src/DesktopWidgets.App/Services/TrayController.cs` — add Calendar toggle item in Widgets submenu.
  - `src/DesktopWidgets.App/Views/SettingsWindow.xaml` & `SettingsWindow.xaml.cs` — add `PasswordBox` dark style, 5th nav tab "Calendar Sync" (iCloud CalDAV + discovered calendar checklist + ICS subscriptions + display preferences), and Calendar row in Layout tab.

---

### Task 1: Core Config, Domain Models, Interfaces & Bilingual Strings

**Files:**
- Create: `src/DesktopWidgets.Core/Models/CalendarModels.cs`
- Modify: `src/DesktopWidgets.Core/Config/AppConfig.cs`
- Modify: `src/DesktopWidgets.Core/Providers/IProviders.cs`
- Modify: `src/DesktopWidgets.Core/Localization/AppStrings.cs`
- Test: `tests/DesktopWidgets.Tests/ConfigStoreTests.cs`
- Test: `tests/DesktopWidgets.Tests/LocalizationTests.cs`

**Interfaces:**
- Consumes: `RgbColor` from `DesktopWidgets.Core.Services`.
- Produces:
  - `CalendarViewMode`, `IcloudCalDavConfig`, `IcsSubscriptionConfig`, `CalendarConfig`, `AppConfig.CalendarWidget`, `AppConfig.Calendar`.
  - `CalendarProviderKind`, `CalendarSyncState`, `CalendarSourceInfo`, `CalendarEventItem`, `CalendarSnapshot`, `CalendarDiscoveryResult`, `CalendarMonthCell`, `CalendarMonthGrid`, `CalendarAgendaProjection`.
  - `ICredentialProtector`, `ICalendarSyncService`.
  - All Calendar `LocalizedStrings` keys in `AppStrings.ZhCN` and `AppStrings.EnUS`.

- [ ] **Step 1: Add failing config tests in `tests/DesktopWidgets.Tests/ConfigStoreTests.cs`**

Add assertions to `Load_WhenMissing_CreatesNormalizedDefaultConfig`, `SaveAndLoad_NormalizesOutOfRangeValues`, and `Load_LegacyV3ConfigWithoutSunMoon_PreservesSettingsAndEnablesSunMoon`:

```csharp
// In Load_WhenMissing_CreatesNormalizedDefaultConfig:
Assert.True(cfg.CalendarWidget.Enabled);
Assert.False(cfg.CalendarWidget.ClickThroughWhenLocked);
Assert.Equal(CalendarViewMode.MinimalMonth, cfg.Calendar.DefaultViewMode);
Assert.Equal(15, cfg.Calendar.RefreshMinutes);
Assert.Equal(7, cfg.Calendar.UpcomingDays);
Assert.True(cfg.Calendar.WeekStartsOnMonday);
Assert.True(cfg.Calendar.ShowLunarDate);
Assert.True(cfg.Calendar.EnableImminentGlow);

// In SaveAndLoad_NormalizesOutOfRangeValues:
cfg.Calendar.RefreshMinutes = 1;
cfg.Calendar.UpcomingDays = 99;
cfg.Calendar.Subscriptions.Add(new IcsSubscriptionConfig
{
    Id = "",
    Name = "  ",
    Url = "  webcal://example.com/holidays.ics  ",
    ColorHex = "invalid"
});
// After reload:
Assert.Equal(5, reloaded.Calendar.RefreshMinutes);
Assert.Equal(30, reloaded.Calendar.UpcomingDays);
Assert.Single(reloaded.Calendar.Subscriptions);
Assert.False(string.IsNullOrWhiteSpace(reloaded.Calendar.Subscriptions[0].Id));
Assert.Equal("ICS Calendar", reloaded.Calendar.Subscriptions[0].Name);
Assert.Equal("webcal://example.com/holidays.ics", reloaded.Calendar.Subscriptions[0].Url);
Assert.Equal("#38BDF8", reloaded.Calendar.Subscriptions[0].ColorHex);

// In Load_LegacyV3ConfigWithoutSunMoon_PreservesSettingsAndEnablesSunMoon:
Assert.True(cfg.CalendarWidget.Enabled);
Assert.False(cfg.CalendarWidget.ClickThroughWhenLocked);
Assert.NotNull(cfg.Calendar);
Assert.NotNull(cfg.Calendar.Icloud);
Assert.Equal(15, cfg.Calendar.RefreshMinutes);
```

- [ ] **Step 2: Run test to verify RED**

Run: `dotnet test tests\DesktopWidgets.Tests\DesktopWidgets.Tests.csproj --filter ConfigStoreTests`
Expected: FAIL to compile (`CalendarWidget`, `CalendarViewMode`, `IcsSubscriptionConfig` not defined).

- [ ] **Step 3: Create `src/DesktopWidgets.Core/Models/CalendarModels.cs`**

```csharp
using System.Text.Json.Serialization;
using DesktopWidgets.Core.Services;

namespace DesktopWidgets.Core.Models;

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum CalendarProviderKind
{
    IcloudCalDav,
    IcsSubscription
}

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum CalendarSyncState
{
    Unconfigured,
    Syncing,
    Synced,
    OfflineCached,
    AuthFailed,
    Error
}

public sealed record CalendarSourceInfo(
    string Id,
    string Name,
    string ColorHex,
    CalendarProviderKind ProviderKind,
    string? CTag = null,
    string? HttpETag = null,
    string? LastModified = null,
    bool IsEnabled = true);

public sealed record CalendarEventItem(
    string Uid,
    string CalendarId,
    string CalendarName,
    string CalendarColorHex,
    string Title,
    DateTimeOffset StartLocal,
    DateTimeOffset EndLocal,
    bool IsAllDay,
    string? Location = null,
    string? Description = null,
    string? ActionUrl = null,
    string? SourceHref = null,
    string? ETag = null);

public sealed record CalendarSnapshot(
    CalendarSyncState SyncState,
    string? StatusMessage,
    DateTimeOffset? LastSyncedUtc,
    DateOnly WindowStart,
    DateOnly WindowEnd,
    IReadOnlyList<CalendarSourceInfo> Sources,
    IReadOnlyList<CalendarEventItem> Events,
    string? DiscoveredPrincipalUrl = null,
    string? DiscoveredCalendarHomeUrl = null);

public sealed record CalendarDiscoveryResult(
    bool Success,
    string? ErrorMessage,
    bool IsAuthError,
    string? PrincipalUrl,
    string? CalendarHomeUrl,
    IReadOnlyList<CalendarSourceInfo> Calendars);

public sealed record CalendarMonthCell(
    DateOnly Date,
    bool IsCurrentMonth,
    bool IsToday,
    bool IsSelected,
    int EventCount,
    IReadOnlyList<string> BarColorHexes);

public sealed record CalendarMonthGrid(
    int Year,
    int Month,
    bool WeekStartsOnMonday,
    IReadOnlyList<CalendarMonthCell> Cells);

public sealed record CalendarAgendaProjection(
    DateOnly TargetDate,
    IReadOnlyList<CalendarEventItem> DayEvents,
    CalendarEventItem? NextUpcomingEvent,
    int UpcomingAdditionalCount,
    CalendarEventItem? ImminentEvent,
    bool IsImminentInProgress,
    TimeSpan? TimeUntilImminent,
    RgbColor? ImminentGlowColor);
```

- [ ] **Step 4: Update `src/DesktopWidgets.Core/Config/AppConfig.cs`, `Providers/IProviders.cs`, and `Localization/AppStrings.cs`**

In `AppConfig.cs`:
- Add `[JsonConverter(typeof(JsonStringEnumConverter))] public enum CalendarViewMode { MinimalMonth, CompactAgenda, ExpandedMonthAgenda }`.
- Add `IcloudCalDavConfig`, `IcsSubscriptionConfig`, `CalendarConfig`.
- Add `CalendarWidget` (`Enabled = true, ClickThroughWhenLocked = false`) and `Calendar` (`new()`) on `AppConfig`.
- Update `Normalize()` to null-coalesce `CalendarWidget` and `Calendar`, set `CalendarWidget.ClickThroughWhenLocked = false` in v1/v2 migration block, clamp `RefreshMinutes` (`5..120`), `UpcomingDays` (`1..30`), trim `AppleId`/URLs, deduplicate `DisabledCalendarIds` and `Subscriptions` IDs, and validate `ColorHex` via `HexColorRegex()` (fallback `"#38BDF8"`).

In `IProviders.cs`:
```csharp
public interface ICredentialProtector
{
    string Protect(string plaintext);
    string? Unprotect(string protectedBase64);
}

public interface ICalendarSyncService
{
    Task<CalendarDiscoveryResult> TestAndDiscoverIcloudAsync(
        string appleId,
        string appPassword,
        CancellationToken ct = default);

    Task<CalendarSnapshot> SyncAsync(
        CalendarConfig config,
        DateOnly windowStart,
        DateOnly windowEnd,
        CalendarSnapshot? previousSnapshot,
        bool forceRefresh = false,
        CancellationToken ct = default);
}
```

In `AppStrings.cs`:
- Add all Calendar widget strings (`CalendarTitle`, `CalendarToday`, `CalendarAllDay`, `CalendarNoEventsDay`, `CalendarUnconfiguredHint`, `CalendarOpenSettingsAction`, `CalendarSyncing`, `CalendarAuthFailed`, `CalendarOfflineFormat`, `CalendarInProgressTag`, `CalendarInMinutesFormat`, `CalendarTomorrow`, `CalendarDayCountFormat`, `CalendarShowMoreFormat`, `CalendarCollapseEvents`, `CalendarRefreshTip`, `CalendarSwitchToAgendaTip`, `CalendarSwitchToMonthTip`, `CalendarExpandAgendaTip`, `CalendarCollapseAgendaTip`, `CalendarWeekdaysMon`, `CalendarWeekdaysSun`, `CalendarMonthHeaderFormat`, `CalendarDayHeaderFormat`), Tray string (`TrayCalendar`), and Settings strings (`NavCalendar`, `PageCalendarTitle`, `SecIcloudCalDav`, `SecIcloudCalDavDesc`, `LblIcloudEnable`, `LblAppleId`, `LblAppPassword`, `LblAppPasswordSavedHint`, `LblAppPasswordGuide`, `BtnOpenAppleId`, `BtnTestIcloud`, `LblDiscoveredCalendars`, `LblNoCalendarsHint`, `SecIcsSubscriptions`, `SecIcsSubscriptionsDesc`, `BtnAddIcs`, `BtnRemoveIcs`, `LblIcsName`, `LblIcsUrl`, `LblIcsColor`, `SecCalendarDisplay`, `SecCalendarDisplayDesc`, `LblCalendarDefaultView`, `OptViewMinimalMonth`, `OptViewCompactAgenda`, `OptViewExpanded`, `LblCalendarRefreshMin`, `LblCalendarUpcomingDays`, `LblWeekStartsMonday`, `LblShowLunar`, `LblEnableImminentGlow`, `RowCalendarName`, `CalendarTestTesting`, `CalendarTestSuccessFormat`, `CalendarTestAuthFailed`, `CalendarTestErrorFormat`) to `LocalizedStrings`, `ZhCN`, and `EnUS`.

- [ ] **Step 5: Run tests to verify GREEN**

Run: `dotnet test tests\DesktopWidgets.Tests\DesktopWidgets.Tests.csproj --filter "ConfigStoreTests|LocalizationTests"`
Expected: PASS (0 warnings, all ZhCN/EnUS properties non-empty).

---

### Task 2: RFC 5545 iCalendar Parser (`IcsParser`)

**Files:**
- Create: `src/DesktopWidgets.Core/Services/IcsParser.cs`
- Create: `tests/DesktopWidgets.Tests/IcsParserTests.cs`

**Interfaces:**
- Produces:
  - `ParsedVEvent` record (`Uid`, `Summary`, `Start`, `End`, `IsAllDay`, `StartTzId`, `RRule`, `ExDates`, `RecurrenceId`, `IsCancelled`, `Location`, `Description`, `ActionUrl`, `SourceHref`, `ETag`).
  - `IcsDateValue` record (`DateTimeOffset Value`, `bool IsAllDay`, `bool IsFloating`, `string? TzId`).
  - `IcsParser.Parse(string icsContent, TimeZoneInfo? targetTimeZone = null, string? sourceHref = null, string? etag = null) -> IReadOnlyList<ParsedVEvent>`.
  - `IcsParser.ExtractSafeActionUrl(string? explicitUrl, string? location, string? description) -> string?`.

- [ ] **Step 1: Write failing tests in `tests/DesktopWidgets.Tests/IcsParserTests.cs`**

Cover:
1. Line unfolding (`\r\n ` and `\n\t`) + RFC text unescaping (`\,`, `\;`, `\\`, `\n` / `\N`) + UTF-8 Chinese summary/location/description.
2. All-day single-day (`DTSTART;VALUE=DATE:20261228`, `DTEND;VALUE=DATE:20261229`) and missing `DTEND` fallback (`+1 day`).
3. Timed events with UTC `Z` (`20261228T060000Z` → `14:00+08:00` in `Asia/Shanghai`), explicit `TZID=Asia/Shanghai`, `TZID=America/New_York`, embedded `VTIMEZONE` custom `TZID=Custom/Plus0530`, floating local time, and `DURATION:PT1H30M` / `P2D`.
4. Safe action URL extraction: accepts `https://meet.example.com/abc` from `URL` or embedded in `DESCRIPTION`, trims trailing punctuation `).`, and rejects `file:///C:/Windows/cmd.exe`, `javascript:alert(1)`, `cmd://evil`.
5. `EXDATE`, `RECURRENCE-ID`, `STATUS:CANCELLED` parsing.
6. Malformed/truncated ICS input returns partial valid events or empty list without throwing.

- [ ] **Step 2: Run test to verify RED**

Run: `dotnet test tests\DesktopWidgets.Tests\DesktopWidgets.Tests.csproj --filter IcsParserTests`
Expected: FAIL to compile (`IcsParser` not defined).

- [ ] **Step 3: Implement `src/DesktopWidgets.Core/Services/IcsParser.cs`**

Key implementation details:
- Unfold lines by scanning `\r\n` / `\n` followed by `' '` or `'\t'`.
- Track component stack (`VCALENDAR`, `VTIMEZONE`, `STANDARD`, `DAYLIGHT`, `VEVENT`, `VALARM` — strictly ignore `VALARM` properties like `SUMMARY`/`DESCRIPTION`/`DURATION` so alarm fields never overwrite the parent `VEVENT`!).
- Parse `TZOFFSETTO` inside `VTIMEZONE`/`STANDARD` as fallback offset map by `TZID`.
- Resolve `TZID` via `TimeZoneInfo.TryFindSystemTimeZoneById(tzid, out var tz)` (works for both IANA and Windows IDs on .NET 10), else `vtimezoneOffsets`, else `targetTimeZone ?? TimeZoneInfo.Local`.
- Parse ISO 8601 `DURATION` (`[+-]?P(?:(\d+)W)?(?:(\d+)D)?(?:T(?:(\d+)H)?(?:(\d+)M)?(?:(\d+)S)?)?`).
- Validate `ActionUrl` using `Uri.TryCreate(..., UriKind.Absolute, out var uri)` and require `uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps`.

- [ ] **Step 4: Run tests to verify GREEN**

Run: `dotnet test tests\DesktopWidgets.Tests\DesktopWidgets.Tests.csproj --filter IcsParserTests`
Expected: PASS.

---

### Task 3: Recurrence Expander (`RecurrenceExpander`)

**Files:**
- Create: `src/DesktopWidgets.Core/Services/RecurrenceExpander.cs`
- Create: `tests/DesktopWidgets.Tests/RecurrenceExpanderTests.cs`

**Interfaces:**
- Consumes: `ParsedVEvent` from `IcsParser`, `CalendarEventItem` from `CalendarModels`.
- Produces:
  - `RecurrenceExpander.Expand(IReadOnlyList<ParsedVEvent> rawEvents, string calendarId, string calendarName, string calendarColorHex, DateOnly windowStart, DateOnly windowEnd, TimeZoneInfo? targetTimeZone = null) -> IReadOnlyList<CalendarEventItem>`.

- [ ] **Step 1: Write failing tests in `tests/DesktopWidgets.Tests/RecurrenceExpanderTests.cs`**

Cover:
1. Single non-recurring event inside window, outside window (excluded), and multi-day event overlapping window boundary (included).
2. `FREQ=DAILY;INTERVAL=2;COUNT=5` produces exact 5 occurrences.
3. `FREQ=WEEKLY;BYDAY=MO,WE,FR;UNTIL=20261231T235959Z` produces exact Mon/Wed/Fri occurrences with `WKST=SU` vs `MO`.
4. `FREQ=MONTHLY;BYDAY=2MO` (second Monday), `FREQ=MONTHLY;BYDAY=-1FR` (last Friday), and `FREQ=MONTHLY;BYMONTHDAY=-1` (last day of month, including Feb 28/29).
5. `FREQ=YEARLY;BYMONTH=12;BYMONTHDAY=25` produces Christmas in window.
6. `EXDATE` excludes matching single occurrence (both timed and all-day).
7. `RECURRENCE-ID` replaces one modified occurrence with updated title/time, and another `RECURRENCE-ID` with `STATUS:CANCELLED` removes that single occurrence while keeping remaining instances intact.
8. Standalone `STATUS:CANCELLED` event is excluded.
9. Pathological `RRULE` (e.g., `FREQ=DAILY;INTERVAL=1` starting in year 1900 without `UNTIL`) terminates cleanly within safety cap without hanging or OOM.

- [ ] **Step 2: Run test to verify RED**

Run: `dotnet test tests\DesktopWidgets.Tests\DesktopWidgets.Tests.csproj --filter RecurrenceExpanderTests`
Expected: FAIL to compile (`RecurrenceExpander` not defined).

- [ ] **Step 3: Implement `src/DesktopWidgets.Core/Services/RecurrenceExpander.cs`**

Key implementation details:
- Group `rawEvents` by `Uid` (`StringComparer.Ordinal`).
- Separate master events (`RecurrenceId is null`) and override events (`RecurrenceId is not null`).
- For a master with `RRULE`:
  - Parse `FREQ`, `INTERVAL` (clamp `>= 1`), `COUNT`, `UNTIL`, `BYDAY` (optional ordinal `±1..5` + `SU..SA`), `BYMONTHDAY` (`±1..31`), `BYMONTH` (`1..12`), `WKST`.
  - Generate occurrence start instants chronologically in the event's source timezone (preserving wall-clock local time across DST boundaries!) then convert to `targetTimeZone` using `TimeZoneInfo.ConvertTime`.
  - Fast-forward safely when `COUNT` is not specified and `DTSTART` is years before `windowStart` (jump directly to near `windowStart` for `DAILY/WEEKLY/MONTHLY/YEARLY` so old repeating birthdays from 1995 still expand cleanly in 2026 without hitting the 5,000-iteration safety cap!).
  - Apply `EXDATE` exclusion check and `RECURRENCE-ID` override replacement/cancellation.
  - Keep instances overlapping `[windowStart 00:00, (windowEnd + 1 day) 00:00)`.
- Emit orphan `RECURRENCE-ID` overrides (when server returned only an override inside the window without the master) if non-cancelled and overlapping window.

- [ ] **Step 4: Run tests to verify GREEN**

Run: `dotnet test tests\DesktopWidgets.Tests\DesktopWidgets.Tests.csproj --filter RecurrenceExpanderTests`
Expected: PASS.

---

### Task 4: CalDAV XML Parser, Sync Service & Local Disk Cache

**Files:**
- Create: `src/DesktopWidgets.Core/Services/CalDavXmlParser.cs`
- Create: `src/DesktopWidgets.Core/Services/CalDavSyncService.cs`
- Create: `src/DesktopWidgets.Core/Services/CalendarCacheStore.cs`
- Create: `tests/DesktopWidgets.Tests/CalDavSyncServiceTests.cs`

**Interfaces:**
- Consumes: `AppConfig` (`CalendarConfig`), `ICredentialProtector`, `ICalendarSyncService`, `IcsParser`, `RecurrenceExpander`.
- Produces:
  - `CalDavXmlParser`: `ExtractCurrentUserPrincipalHref`, `ExtractCalendarHomeSetHref`, `ParseCalendarList`, `ParseReportItems`, `NormalizeAppleColorHex`.
  - `CalDavSyncService : ICalendarSyncService, IDisposable`.
  - `CalendarCacheStore`: `Load() -> CalendarSnapshot?`, `Save(CalendarSnapshot snapshot)`, `ResolveDefaultPath() -> string`.

- [ ] **Step 1: Write failing tests in `tests/DesktopWidgets.Tests/CalDavSyncServiceTests.cs`**

Use a lightweight `FakeCredentialProtector` and `StubHttpMessageHandler` to test:
1. `CalDavXmlParser` parses realistic Apple iCloud `PROPFIND` principal, `calendar-home-set`, calendar list (normalizes `#FF2D55FF` → `#FF2D55`, keeps `VEVENT` calendar, skips `VTODO`-only Reminders calendar and non-calendar inbox), and `REPORT` items (`href`, `etag`, `calendar-data`).
2. `TestAndDiscoverIcloudAsync` follows `301` redirect from `https://caldav.icloud.com/` → `https://p123-caldav.icloud.com/12345/principal/` while preserving `Authorization: Basic`, discovers home-set and calendars cleanly.
3. Redirect security: redirect from `https://caldav.icloud.com/` to untrusted `https://evil.example.com/` strips `Authorization` header (never leaks password!).
4. `SyncAsync` CTag optimization: second sync with same `CTag` and same window skips `REPORT` HTTP call and reuses previous events; `forceRefresh: true` forces re-download.
5. `SyncAsync` ICS subscription: converts `webcal://example.com/cal.ics` → `https://example.com/cal.ics`, sends `If-None-Match` on second sync, handles `304 Not Modified` without re-parsing, and merges with iCloud events.
6. `SyncAsync` per-source isolation: when one ICS subscription returns `500`, its previous cached events are preserved while healthy sources still update cleanly.
7. `SyncAsync` auth failure: `401 Unauthorized` returns `SyncState == CalendarSyncState.AuthFailed` while preserving previous cached events.
8. `CalendarCacheStore`: atomic save/load round-trip and corrupt JSON graceful null fallback.

- [ ] **Step 2: Run test to verify RED**

Run: `dotnet test tests\DesktopWidgets.Tests\DesktopWidgets.Tests.csproj --filter CalDavSyncServiceTests`
Expected: FAIL to compile (`CalDavXmlParser`, `CalDavSyncService`, `CalendarCacheStore` not defined).

- [ ] **Step 3: Implement `CalDavXmlParser.cs`, `CalDavSyncService.cs`, and `CalendarCacheStore.cs`**

Key implementation details:
- `CalDavXmlParser`:
  - Namespaces: `DAV = "DAV:"`, `CALDAV = "urn:ietf:params:xml:ns:caldav"`, `CS = "http://calendarserver.org/ns/"`, `APPLE = "http://apple.com/ns/ical/"`.
  - Only accept `<response>` nodes whose `<propstat>` has `200` status.
  - Stable fallback color palette (`#38BDF8`, `#A78BFA`, `#34D399`, `#FB923C`, `#F472B6`, `#FBBF24`) hashed by calendar Href when Apple color is absent.
- `CalDavSyncService`:
  - `HttpClientHandler { AllowAutoRedirect = false, AutomaticDecompression = DecompressionMethods.All }` (when no custom handler injected), timeout 15s per request, `User-Agent: DesktopWidgets/1.0`.
  - `IsTrustedAuthRedirect(Uri original, Uri target)`: `target.Scheme == Uri.UriSchemeHttps` AND (`original.Host == target.Host` OR (`original.Host.EndsWith(".icloud.com") || original.Host == "icloud.com"`) AND `target.Host.EndsWith(".icloud.com")`).
  - Log sanitization: never log password, auth header, or URL query string (`uri.GetLeftPart(UriPartial.Path)` only!).
  - When neither iCloud (enabled + non-empty AppleId + decrypted password) nor any enabled ICS subscription with non-empty URL is configured, return `CalendarSyncState.Unconfigured`.
- `CalendarCacheStore`:
  - Same portable detection as `ConfigStore` (`File.Exists(Path.Combine(AppContext.BaseDirectory, "config.json"))`).
  - Atomic `.tmp` → `File.Move(..., overwrite: true)`.

- [ ] **Step 4: Run tests to verify GREEN**

Run: `dotnet test tests\DesktopWidgets.Tests\DesktopWidgets.Tests.csproj --filter CalDavSyncServiceTests`
Expected: PASS.

---

### Task 5: Calendar View Projector & Offline Lunar Formatter

**Files:**
- Create: `src/DesktopWidgets.Core/Services/LunarDateFormatter.cs`
- Create: `src/DesktopWidgets.Core/Services/CalendarViewProjector.cs`
- Create: `tests/DesktopWidgets.Tests/CalendarViewProjectorTests.cs`

**Interfaces:**
- Consumes: `CalendarEventItem`, `CalendarMonthCell`, `CalendarMonthGrid`, `CalendarAgendaProjection`, `RgbColor`.
- Produces:
  - `LunarDateFormatter.FormatShort(DateOnly date) -> string` (e.g., `"十一月十九"`, `"闰六月初一"`).
  - `CalendarViewProjector.BuildMonthGrid(int year, int month, DateOnly today, DateOnly selectedDate, bool weekStartsOnMonday, IReadOnlyList<CalendarEventItem> events) -> CalendarMonthGrid`.
  - `CalendarViewProjector.BuildAgenda(DateOnly targetDate, DateTimeOffset nowLocal, int upcomingDays, bool enableImminentGlow, IReadOnlyList<CalendarEventItem> events) -> CalendarAgendaProjection`.
  - `CalendarViewProjector.ParseHexToRgb(string? hex) -> RgbColor?`.

- [ ] **Step 1: Write failing tests in `tests/DesktopWidgets.Tests/CalendarViewProjectorTests.cs`**

Cover:
1. `LunarDateFormatter.FormatShort`: verifies known Gregorian → Chinese lunar dates (e.g., `2026-02-17` → `"正月初一"`, `2026-12-28` → `"十一月二十"`, out-of-range year `1800-01-01` safely returns `""`).
2. `BuildMonthGrid` (Monday-start vs Sunday-start): always returns exactly 42 cells, marks `IsCurrentMonth`, `IsToday`, `IsSelected` accurately.
3. Multi-day event spans every covered day cell; exclusive midnight end (`00:00` next day) does NOT bleed onto the next day.
4. `BarColorHexes` per cell deduplicates colors and caps at 3 colors in priority order (all-day first, then chronological).
5. `BuildAgenda`: sorts all-day events first then by `StartLocal`; computes `NextUpcomingEvent` and `UpcomingAdditionalCount` within `upcomingDays`; triggers `ImminentEvent` and non-null `ImminentGlowColor` when an event is in-progress OR starts within 60 minutes (and returns `null` when > 60 minutes away or `enableImminentGlow == false`, and ignores all-day events for imminent countdown glow).

- [ ] **Step 2: Run test to verify RED**

Run: `dotnet test tests\DesktopWidgets.Tests\DesktopWidgets.Tests.csproj --filter CalendarViewProjectorTests`
Expected: FAIL to compile (`LunarDateFormatter`, `CalendarViewProjector` not defined).

- [ ] **Step 3: Implement `LunarDateFormatter.cs` and `CalendarViewProjector.cs`**

Key implementation details:
- `LunarDateFormatter` uses `ChineseLunisolarCalendar`, handles `GetLeapMonth(lunarYear)` index adjustment cleanly (`month == leapMonth` → `"闰" + MonthNames[month - 1]`, `month > leapMonth` → `MonthNames[month - 1]`).
- `CalendarViewProjector`:
  - `EventCoversDate(ev, date)`: an event with `StartLocal`..`EndLocal` covers `date` iff `StartLocal < nextDayStart && EndLocal > dayStart` (for zero-duration events where `EndLocal == StartLocal`, `DateOnly.FromDateTime(StartLocal.DateTime) == date`).
  - `ImminentGlowColor`: gently lifts dark calendar colors (`luminance < 0.35`) so the GPU liquid glass glow stays legible on dark wallpapers while keeping hue faithful.

- [ ] **Step 4: Run tests to verify GREEN**

Run: `dotnet test tests\DesktopWidgets.Tests\DesktopWidgets.Tests.csproj --filter CalendarViewProjectorTests`
Expected: PASS.

---

### Task 6: Win32 DPAPI Credential Protector (`DpapiCredentialProtector`)

**Files:**
- Create: `src/DesktopWidgets.Win32/System/DpapiCredentialProtector.cs`

**Interfaces:**
- Consumes: `ICredentialProtector` from `DesktopWidgets.Core.Providers`, `AppLogger`.
- Produces: `DpapiCredentialProtector : ICredentialProtector` using native `crypt32.dll` (`CryptProtectData` / `CryptUnprotectData`).

- [ ] **Step 1: Implement `src/DesktopWidgets.Win32/System/DpapiCredentialProtector.cs`**

```csharp
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using DesktopWidgets.Core.Logging;
using DesktopWidgets.Core.Providers;

namespace DesktopWidgets.Win32.System;

public sealed class DpapiCredentialProtector : ICredentialProtector
{
    private const uint CryptProtectUiForbidden = 0x1;
    private static readonly byte[] AppEntropy = Encoding.UTF8.GetBytes("DesktopWidgets.Calendar.DPAPI.v1");

    [StructLayout(LayoutKind.Sequential)]
    private struct DataBlob
    {
        public int CbData;
        public IntPtr PbData;
    }

    [DllImport("crypt32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CryptProtectData(
        ref DataBlob pDataIn,
        string? szDataDescr,
        ref DataBlob pOptionalEntropy,
        IntPtr pvReserved,
        IntPtr pPromptStruct,
        uint dwFlags,
        out DataBlob pDataOut);

    [DllImport("crypt32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CryptUnprotectData(
        ref DataBlob pDataIn,
        IntPtr ppszDataDescr,
        ref DataBlob pOptionalEntropy,
        IntPtr pvReserved,
        IntPtr pPromptStruct,
        uint dwFlags,
        out DataBlob pDataOut);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr LocalFree(IntPtr hMem);

    public string Protect(string plaintext)
    {
        if (string.IsNullOrEmpty(plaintext)) return string.Empty;
        var plainBytes = Encoding.UTF8.GetBytes(plaintext);
        var inBlob = default(DataBlob);
        var entropyBlob = default(DataBlob);
        var outBlob = default(DataBlob);

        try
        {
            inBlob = AllocBlob(plainBytes);
            entropyBlob = AllocBlob(AppEntropy);
            if (!CryptProtectData(ref inBlob, "DesktopWidgets Calendar", ref entropyBlob, IntPtr.Zero, IntPtr.Zero, CryptProtectUiForbidden, out outBlob))
            {
                throw new CryptographicException($"CryptProtectData failed with Win32 error {Marshal.GetLastWin32Error()}.");
            }

            var protectedBytes = new byte[outBlob.CbData];
            Marshal.Copy(outBlob.PbData, protectedBytes, 0, outBlob.CbData);
            return Convert.ToBase64String(protectedBytes);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(plainBytes);
            FreeHGlobalBlob(ref inBlob);
            FreeHGlobalBlob(ref entropyBlob);
            if (outBlob.PbData != IntPtr.Zero) LocalFree(outBlob.PbData);
        }
    }

    public string? Unprotect(string protectedBase64)
    {
        if (string.IsNullOrWhiteSpace(protectedBase64)) return null;
        byte[] cipherBytes;
        try
        {
            cipherBytes = Convert.FromBase64String(protectedBase64);
        }
        catch (FormatException)
        {
            return null;
        }

        var inBlob = default(DataBlob);
        var entropyBlob = default(DataBlob);
        var outBlob = default(DataBlob);
        byte[]? plainBytes = null;

        try
        {
            inBlob = AllocBlob(cipherBytes);
            entropyBlob = AllocBlob(AppEntropy);
            if (!CryptUnprotectData(ref inBlob, IntPtr.Zero, ref entropyBlob, IntPtr.Zero, IntPtr.Zero, CryptProtectUiForbidden, out outBlob))
            {
                AppLogger.Warn($"DPAPI CryptUnprotectData failed with Win32 error {Marshal.GetLastWin32Error()}.");
                return null;
            }

            plainBytes = new byte[outBlob.CbData];
            Marshal.Copy(outBlob.PbData, plainBytes, 0, outBlob.CbData);
            return Encoding.UTF8.GetString(plainBytes);
        }
        catch (Exception ex)
        {
            AppLogger.Warn($"DPAPI Unprotect failed: {ex.Message}");
            return null;
        }
        finally
        {
            if (plainBytes is not null) CryptographicOperations.ZeroMemory(plainBytes);
            FreeHGlobalBlob(ref inBlob);
            FreeHGlobalBlob(ref entropyBlob);
            if (outBlob.PbData != IntPtr.Zero) LocalFree(outBlob.PbData);
        }
    }

    private static DataBlob AllocBlob(byte[] bytes)
    {
        var ptr = Marshal.AllocHGlobal(bytes.Length);
        Marshal.Copy(bytes, 0, ptr, bytes.Length);
        return new DataBlob { CbData = bytes.Length, PbData = ptr };
    }

    private static void FreeHGlobalBlob(ref DataBlob blob)
    {
        if (blob.PbData != IntPtr.Zero)
        {
            Marshal.FreeHGlobal(blob.PbData);
            blob.PbData = IntPtr.Zero;
            blob.CbData = 0;
        }
    }
}
```

- [ ] **Step 2: Build `DesktopWidgets.Win32` to verify 0 warnings / 0 errors**

Run: `dotnet build src\DesktopWidgets.Win32\DesktopWidgets.Win32.csproj -c Release`
Expected: Build succeeded, 0 warnings, 0 errors.

---

### Task 7: Liquid Glass Calendar Widget UI (`CalendarWidget.xaml` & `CalendarWidget.xaml.cs`)

**Files:**
- Create: `src/DesktopWidgets.App/Views/CalendarWidget.xaml`
- Create: `src/DesktopWidgets.App/Views/CalendarWidget.xaml.cs`

**Interfaces:**
- Consumes: `WidgetWindowBase`, `CalendarConfig`, `CalendarSnapshot`, `CalendarViewProjector`, `LunarDateFormatter`, `AppStrings`, `GlassTheme.xaml` brushes/styles.
- Produces:
  - `CalendarWidget : WidgetWindowBase` (`WidgetId = "calendar"`).
  - Events: `RefreshRequested`, `OpenSettingsRequested`, `ViewModeChanged(CalendarViewMode)`, `DateRangeNeeded(DateOnly start, DateOnly end)`.
  - Methods: `ApplyLanguage(AppLanguage)`, `ApplyCalendarConfig(CalendarConfig)`, `UpdateSnapshot(CalendarSnapshot)`, `SetSyncing(bool)`, `RefreshClock(DateTimeOffset)`.

- [ ] **Step 1: Create `src/DesktopWidgets.App/Views/CalendarWidget.xaml`**

Key structural elements:
- Root `<Border x:Name="CardRootBorder" Style="{StaticResource CardRootBorderStyle}">` with ambient glow fallback overlay `<Border x:Name="AmbientGlowOverlay" CornerRadius="{DynamicResource CardInnerCornerRadius}" IsHitTestVisible="False" />`, `LiquidLensSheenBrush`, and `TopCausticBrush`.
- **Outer Header Row** (`Margin="14,12,14,8"`):
  - Left: `HeaderDateText` (`TabularBodyTextStyle`, `FontSize="12"`, `FontWeight="SemiBold"`, `Foreground="{DynamicResource PrimaryTextBrush}"`) + optional `HeaderLunarText` (`FontSize="10.5"`, `Foreground="{DynamicResource MutedTextBrush}"`).
  - Right: 3 compact `22×22` ghost icon `<Button>`s (all `Focusable="False"`):
    1. `RefreshButton` (vector refresh path + subtle spin animation while syncing)
    2. `SwitchModeButton` (vector agenda/grid icon toggling `MinimalMonth` ↔ `CompactAgenda`)
    3. `ExpandToggleButton` (vector chevron toggling `MinimalMonth` ↔ `ExpandedMonthAgenda`, collapsed when in `CompactAgenda`).
- **Month Calendar Section (`MonthSectionBorder`, `InnerGlassPillStyle`, `Padding="8,8"`)** — visible in `MinimalMonth` & `ExpandedMonthAgenda`:
  - Top bar: `<Button x:Name="PrevMonthButton">` (`‹`), `MonthTitleText` (`2026年12月` / `Dec 2026`), `<Button x:Name="TodayButton">` (`今天` / `Today`, subtly highlighted when viewing non-current month), `<Button x:Name="NextMonthButton">` (`›`).
  - 7-column `UniformGrid` for weekday headers (`WeekdayHeaderGrid`).
  - 6×7 `UniformGrid` (`MonthCellsGrid`) dynamically populated with crisp `Button` cells:
    - Day number (`FontSize="11"`, `TabularBodyTextStyle`);
    - Today circular/capsule accent indicator & Selected day translucent pill indicator;
    - Bottom `StackPanel Orientation="Horizontal"` rendering 1–3 rounded `2px`-tall `Border` micro-bars (`12×2`, `6×2`, or `4.5×2`, `CornerRadius="1"`, colored from `BarColorHexes`).
- **Agenda Section (`AgendaSectionPanel`)** — visible in `CompactAgenda` & `ExpandedMonthAgenda`:
  - Selected day sub-header (`AgendaHeaderText`, visible in `ExpandedMonthAgenda`) + subtle sync status badge (`StatusBadgeText` for `AuthFailed` / `OfflineCached`).
  - Unconfigured guided pill (`UnconfiguredPanel` with button raising `OpenSettingsRequested`).
  - `ScrollViewer` (`MaxHeight="240"`, `VerticalScrollBarVisibility="Auto"`) hosting `AgendaItemsPanel` (`StackPanel`):
    - Each event rendered as an interactive `<Button>` (transparent hover-rounded template) containing:
      - `3px` rounded vertical color bar (`CalendarColorHex`)
      - Left/top time readout (`TabularBodyTextStyle`, `FontSize="11"`) + event `Title` (`FontSize="11.5"`, `PrimaryTextBrush`) + optional imminent badge (`进行中` / `25m后`)
      - Accordion detail panel (visible when `ev == _expandedEventKey`): Location line, Description summary (trimmed to max 3 lines), and clickable `ActionUrl` button (`http/https` validated before `Process.Start`).
    - When `dayEvents.Count > 4` and not expanded, show compact "展开全部 (共 N 项)" toggle button.
  - Upcoming preview footer (`UpcomingFooterText`, visible in `CompactAgenda` when `NextUpcomingEvent != null`).

- [ ] **Step 2: Create `src/DesktopWidgets.App/Views/CalendarWidget.xaml.cs`**

Key behaviors:
- State fields: `_viewMode`, `_displayYear`, `_displayMonth`, `_selectedDate`, `_expandedEventKey`, `_showAllDayEvents`, `_snapshot`, `_config`, `_language`, `_lastRenderedToday`.
- Clicking a day cell in `MinimalMonth` selects that day, sets `_viewMode = CalendarViewMode.ExpandedMonthAgenda`, renders immediately (causing `WidgetWindowBase.SizeChanged` → `VerticalCollisionResolver` smooth push-down!). Clicking the already-selected day in `ExpandedMonthAgenda` collapses back to `MinimalMonth`.
- Clicking `PrevMonth` / `NextMonth` updates `_displayYear`/`_displayMonth`, renders immediately from cache, and raises `DateRangeNeeded` if month edges fall outside `_snapshot.WindowStart..WindowEnd`.
- `SyncAmbientGlow(RgbColor? glowRgb)` calls `SetLensAmbientGlow(glowRgb, centerX: 0.25, centerY: 0.35, radiusScale: 1.05, strengthScale: 0.52)` and sets matching subtle radial `AmbientGlowOverlay` (or clears both when `null`).
- `RefreshClock(DateTimeOffset nowLocal)`: if `DateOnly.FromDateTime(nowLocal.DateTime) != _lastRenderedToday`, advances `_selectedDate` & `_displayYear/_displayMonth` if user was on the previous today, then re-renders countdowns & ambient glow without touching the network.

- [ ] **Step 3: Build `DesktopWidgets.App` to verify clean XAML + C# compilation**

Run: `dotnet build src\DesktopWidgets.App\DesktopWidgets.App.csproj -c Release`
Expected: Build succeeded (CalendarWidget compiles cleanly, 0 warnings).

---

### Task 8: Full App Wiring (`WidgetManager`, `TrayController`, `SettingsWindow`) & Release Verification

**Files:**
- Modify: `src/DesktopWidgets.App/Services/WidgetManager.cs`
- Modify: `src/DesktopWidgets.App/Services/TrayController.cs`
- Modify: `src/DesktopWidgets.App/Views/SettingsWindow.xaml`
- Modify: `src/DesktopWidgets.App/Views/SettingsWindow.xaml.cs`

**Interfaces:**
- Consumes: `DpapiCredentialProtector`, `CalDavSyncService`, `CalendarCacheStore`, `CalendarWidget`, `CalendarConfig`, `CalendarSnapshot`.
- Produces:
  - `SettingsSection` enum (`Appearance`, `WeatherApi`, `Calendar`, `Wireless`, `Layout`) and `WidgetManager.OpenSettings(SettingsSection initialSection = SettingsSection.Appearance)` (if window already open, calls `SelectSection(initialSection)` before `Activate()`).
  - `WidgetManager.TestIcloudCalendarAsync(string appleId, string? plainPasswordOverride, string? protectedPasswordFallback, CancellationToken ct = default)` & `WidgetManager.ProtectCalendarPassword(string plaintext)`.
  - Full lifecycle integration in `WidgetManager`, tray submenu toggle, and Settings "Calendar Sync" page.

- [ ] **Step 1: Wire `TrayController.cs`**
  - Add `_calendarItem = CreateToggleItem("Calendar", "calendar");` to `_widgetsMenu`.
  - Sync `_calendarItem.Text = s.TrayCalendar;` and `_calendarItem.Checked = config.CalendarWidget.Enabled;` inside `SyncState`.

- [ ] **Step 2: Wire `WidgetManager.cs`**
  - Instantiate `_credentialProtector = new DpapiCredentialProtector()`, `_calendarSyncService = new CalDavSyncService(_credentialProtector)`, `_calendarCacheStore = new CalendarCacheStore()`.
  - Add `_calendarWidget`, `_lastCalendarSnapshot`, `_calendarSyncTimer`, `_calendarClockTimer`, `_isSyncingCalendar`, `_calendarAuthPaused`, `_calendarWindowStart`, `_calendarWindowEnd`.
  - In `Start()`: load cached snapshot immediately via `_calendarCacheStore.Load()`, initialize `_calendarWindowStart = today.AddDays(-45)`, `_calendarWindowEnd = today.AddDays(95)`, push cached snapshot to `_calendarWidget` before first network sync, start `_calendarSyncTimer` (`_config.Calendar.RefreshMinutes`) and `_calendarClockTimer` (`60s`).
  - Wire 6 lifecycle points:
    1. `ToggleBuiltInWidget`: `case "calendar": _config.CalendarWidget.Enabled = enabled; break;`
    2. `ReconcileAllWidgets`: create/update/close `_calendarWidget`, hook `RefreshRequested`, `OpenSettingsRequested` (`OpenSettings(SettingsSection.Calendar)`), `ViewModeChanged` (save `DefaultViewMode` to config), and `DateRangeNeeded` (expand window + trigger sync).
    3. `GetAllOpenWidgets`: include `_calendarWidget`.
    4. `GetPlacementForWidget`: `"calendar" => _config.CalendarWidget`.
    5. `ResetRightStackLayout`: clear `_config.CalendarWidget.Left / Top`.
    6. `EstimateDefaultHeight`: `"calendar" => 196`.
  - Also wire `ApplyLanguageToAllOpenWidgets`, `RefreshAllDataAsync`, `ApplyConfig` (reset `_calendarAuthPaused = false`, update `_calendarSyncTimer.Interval`, trigger sync), and `Dispose()` (stop timers, dispose `_calendarSyncService`).
  - Inside `RefreshCalendarAsync(bool forceRefresh)`: respect `_scheduler.IsPaused` (unless `forceRefresh`) and `_calendarAuthPaused` (unless `forceRefresh`); persist any newly discovered `DiscoveredPrincipalUrl`/`DiscoveredCalendarHomeUrl` back into `_config.Calendar.Icloud`; save successful/offline snapshots to `_calendarCacheStore`; if `SyncState == AuthFailed`, set `_calendarAuthPaused = true`.

- [ ] **Step 3: Add "Calendar Sync" tab & Layout row to `SettingsWindow.xaml` and `SettingsWindow.xaml.cs`**
  - Add dark `PasswordBox` style matching `TextBox` in `SettingsWindow.xaml` resources.
  - Add 5th left-rail navigation item `NavCalendarRadio` (`&#xE787;`, "日历同步 / Calendar Sync").
  - Add `CalendarPage` (`ScrollViewer`, `Visibility="Collapsed"`) with 3 styled `SettingCardStyle` cards:
    1. **iCloud CalDAV**: `IcloudEnabledCheck`, `IcloudAppleIdBox`, `IcloudPasswordBox` (with saved-state hint text; leaving empty preserves existing `ProtectedAppPasswordBase64`), `OpenAppleIdButton` (`https://account.apple.com`), `TestIcloudButton`, status line `IcloudTestStatusText`, and `DiscoveredCalendarsPanel` (checkbox toggles with native color dot populated from cached snapshot sources or live test result).
    2. **ICS Subscriptions**: `IcsSubListBox` + Add/Delete buttons + right/inline editor (`IcsNameBox`, `IcsUrlBox`, `IcsColorBox` + preset color swatches, `IcsEnabledCheck`).
    3. **Display & Refresh**: `CalendarDefaultViewCombo`, `CalendarRefreshBox`, `CalendarUpcomingDaysBox`, `CalendarWeekMonCheck`, `CalendarLunarCheck`, `CalendarImminentGlowCheck`.
  - Add Calendar row (`CalendarEnabledCheck`, `CalendarClickThroughCheck`) to `LayoutPage` ("卡片与布局").
  - In `SettingsWindow.xaml.cs`:
    - Add optional `SettingsSection initialSection = SettingsSection.Appearance` parameter to constructor & `SelectSection(SettingsSection)` method.
    - Bind & save all Calendar fields cleanly; encrypt new password via `_manager.ProtectCalendarPassword(IcloudPasswordBox.Password)` only when `IcloudPasswordBox.Password` is non-empty (if user explicitly clears iCloud Apple ID or disables, keep behavior predictable).
    - Wire `OnTestIcloudClick` to run `_manager.TestIcloudCalendarAsync(appleId, plainPasswordOverride, _draft.Calendar.Icloud.ProtectedAppPasswordBase64, ct)` and populate discovered calendars + `CachedPrincipalUrl`/`CachedCalendarHomeUrl` on `_draft`.

- [ ] **Step 4: Run Full Release Build & Test Verification Gate**

```powershell
# 1. Stop any running DesktopWidgets instance
Stop-Process -Name DesktopWidgets -Force -ErrorAction SilentlyContinue

# 2. Build entire solution in Release (MUST be 0 warnings, 0 errors)
dotnet build DesktopWidgets.sln -c Release -m:1

# 3. Run full xUnit test suite (MUST be 100% pass)
dotnet test tests\DesktopWidgets.Tests\DesktopWidgets.Tests.csproj -c Release --no-build
```

Expected:
- Build: `0 Warning(s), 0 Error(s)`
- Tests: `Passed! - Failed: 0` (all existing tests + all new Calendar Core tests pass).
