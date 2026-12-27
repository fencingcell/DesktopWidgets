using System.Collections.Concurrent;
using System.Text.Json;
using DesktopWidgets.Core.Config;
using DesktopWidgets.Core.Logging;
using DesktopWidgets.Core.Models;
using DesktopWidgets.Core.Providers;

namespace DesktopWidgets.Core.Services;

public sealed class CustomApiClient : ICustomApiClient
{
    private sealed class CacheEntry
    {
        public CustomApiSnapshot? LastGood { get; set; }
        public int ConsecutiveFailures { get; set; }
        public DateTimeOffset NextAllowedAttemptUtc { get; set; }
    }

    private readonly HttpClient _http;
    private readonly Func<DateTimeOffset> _clock;
    private readonly ConcurrentDictionary<string, CacheEntry> _cache = new(StringComparer.OrdinalIgnoreCase);

    public CustomApiClient(HttpClient? httpClient = null, Func<DateTimeOffset>? clock = null)
    {
        _http = httpClient ?? new HttpClient { Timeout = TimeSpan.FromSeconds(5) };
        _clock = clock ?? (() => DateTimeOffset.UtcNow);
    }

    public Task<CustomApiSnapshot> FetchAsync(CustomApiWidgetConfig config, CancellationToken ct = default)
        => FetchInternalAsync(config, bypassBackoff: false, ct);

    public Task<CustomApiSnapshot> TestFetchAsync(CustomApiWidgetConfig config, CancellationToken ct = default)
        => FetchInternalAsync(config, bypassBackoff: true, ct);

    private async Task<CustomApiSnapshot> FetchInternalAsync(
        CustomApiWidgetConfig config,
        bool bypassBackoff,
        CancellationToken ct)
    {
        var now = _clock();
        var entry = _cache.GetOrAdd(config.Id, _ => new CacheEntry());

        if (string.IsNullOrWhiteSpace(config.Url) || !Uri.TryCreate(config.Url, UriKind.Absolute, out var uri))
        {
            return BuildFailureSnapshot(config, entry, now, "未配置有效 URL");
        }

        if (!bypassBackoff && now < entry.NextAllowedAttemptUtc && entry.LastGood is not null)
        {
            return entry.LastGood with { IsStale = true };
        }

        try
        {
            using var req = new HttpRequestMessage(HttpMethod.Get, uri);
            foreach (var (key, value) in config.Headers)
            {
                if (!string.IsNullOrWhiteSpace(key))
                {
                    req.Headers.TryAddWithoutValidation(key.Trim(), value ?? string.Empty);
                }
            }

            using var resp = await _http.SendAsync(req, ct).ConfigureAwait(false);
            resp.EnsureSuccessStatusCode();

            await using var stream = await resp.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
            using var doc = await JsonDocument.ParseAsync(stream, cancellationToken: ct).ConfigureAwait(false);

            var values = new List<CustomApiFieldValue>(config.Fields.Count);
            foreach (var field in config.Fields)
            {
                var extracted = JsonPathExtractor.Extract(doc.RootElement, field.JsonPath);
                var formatted = extracted is null
                    ? "--"
                    : $"{field.Prefix}{extracted}{field.Suffix}";
                values.Add(new CustomApiFieldValue(
                    string.IsNullOrWhiteSpace(field.Label) ? field.JsonPath : field.Label,
                    formatted));
            }

            var snapshot = new CustomApiSnapshot(
                WidgetId: config.Id,
                Title: config.Title,
                Values: values,
                UpdatedAtUtc: now,
                IsStale: false,
                LastError: null);

            entry.LastGood = snapshot;
            entry.ConsecutiveFailures = 0;
            entry.NextAllowedAttemptUtc = now;
            return snapshot;
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            entry.ConsecutiveFailures++;
            var backoffSec = Math.Min(300, (int)Math.Pow(2, Math.Min(entry.ConsecutiveFailures, 8)) * 5);
            entry.NextAllowedAttemptUtc = now.AddSeconds(backoffSec);
            AppLogger.Warn($"CustomApi '{config.Title}' ({config.Url}) failed (#{entry.ConsecutiveFailures}, backoff {backoffSec}s): {ex.Message}");
            return BuildFailureSnapshot(config, entry, now, ex.Message);
        }
    }

    private static CustomApiSnapshot BuildFailureSnapshot(
        CustomApiWidgetConfig config,
        CacheEntry entry,
        DateTimeOffset now,
        string error)
    {
        if (entry.LastGood is not null)
        {
            return entry.LastGood with { IsStale = true, LastError = error };
        }

        var emptyValues = config.Fields
            .Select(f => new CustomApiFieldValue(string.IsNullOrWhiteSpace(f.Label) ? f.JsonPath : f.Label, "--"))
            .ToList();

        return new CustomApiSnapshot(
            WidgetId: config.Id,
            Title: config.Title,
            Values: emptyValues,
            UpdatedAtUtc: now,
            IsStale: true,
            LastError: error);
    }
}
