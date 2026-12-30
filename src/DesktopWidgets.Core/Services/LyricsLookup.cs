using System.Globalization;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using DesktopWidgets.Core.Models;

namespace DesktopWidgets.Core.Services;

public sealed class LyricsLookup(HttpClient? httpClient = null, string clientVersion = "1.0",
    Func<string, string>? toSimplifiedChinese = null, Func<string, string>? toTraditionalChinese = null)
{
    private const int MaxLyricsFileBytes = 256 * 1024;
    private static readonly HttpClient SharedHttpClient = CreateHttpClient(6);
    private static readonly HttpClient SharedLrclibHttpClient = CreateHttpClient(12);

    private readonly HttpClient _http = httpClient ?? SharedHttpClient;
    private readonly LrclibLyricsClient _lrclib = new(httpClient ?? SharedLrclibHttpClient, clientVersion,
        toSimplifiedChinese, toTraditionalChinese);

    private static HttpClient CreateHttpClient(int timeoutSeconds) => new(new HttpClientHandler { AllowAutoRedirect = false })
    {
        Timeout = TimeSpan.FromSeconds(timeoutSeconds),
        MaxResponseContentBufferSize = 1024 * 1024
    };

    public async Task<LyricsResult> FindAsync(LyricsTrack track, string localFolder, string? apiKey, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(track.Title) || string.IsNullOrWhiteSpace(track.Artist))
            return new(LyricsState.NoMatch);

        var originalArtist = track.Artist;
        track = SplitAppleMusicCredits(track);
        var fileName = SafeFileName($"{track.Artist} - {track.Title}.lrc");
        var local = await ReadLyricsFileAsync(Path.Combine(localFolder, fileName), ct).ConfigureAwait(false);
        if (local is not null && LyricsDocument.Parse(local) is { } manualDocument)
            return new(LyricsState.Ready, manualDocument);
        if (originalArtist != track.Artist)
        {
            var legacyName = SafeFileName($"{originalArtist} - {track.Title}.lrc");
            var legacy = await ReadLyricsFileAsync(Path.Combine(localFolder, legacyName), ct).ConfigureAwait(false);
            if (legacy is not null && LyricsDocument.Parse(legacy) is { } legacyDocument)
                return new(LyricsState.Ready, legacyDocument);
        }

        var cachePath = GetCachePath(localFolder, track);
        foreach (var extension in new[] { ".lrc", ".txt" })
        {
            var cached = await ReadLyricsFileAsync(cachePath + extension, ct).ConfigureAwait(false);
            if (cached is not null && LrclibLyricsClient.Parse(cached) is { } cachedDocument)
                return new(LyricsState.Ready, cachedDocument);
        }

        var lrclibState = LyricsState.NoMatch;
        try
        {
            if (await _lrclib.FindAsync(track, ct).ConfigureAwait(false) is { } match)
            {
                var extension = match.Document.IsTimed ? ".lrc" : ".txt";
                await SaveLyricsFileAsync(cachePath + extension, match.Text, ct).ConfigureAwait(false);
                return new(LyricsState.Ready, match.Document);
            }
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            lrclibState = LyricsState.TimedOut;
        }
        catch (Exception ex) when (ex is HttpRequestException or JsonException or InvalidOperationException)
        {
            lrclibState = LyricsState.SourceUnavailable;
        }

        if (string.IsNullOrWhiteSpace(apiKey)) return new(lrclibState);
        var fallback = await FindMusixmatchAsync(track, apiKey, ct).ConfigureAwait(false);
        return fallback.State == LyricsState.NoMatch ? new(lrclibState) : fallback;
    }

    private static LyricsTrack SplitAppleMusicCredits(LyricsTrack track)
    {
        if (!track.SourceAppId.StartsWith("AppleInc.AppleMusicWin_", StringComparison.OrdinalIgnoreCase)) return track;

        // Apple Music for Windows can publish "Artist — Album" in Artist and omit AlbumTitle.
        const string separator = " — ";
        var split = track.Artist.IndexOf(separator, StringComparison.Ordinal);
        if (!string.IsNullOrWhiteSpace(track.Album))
        {
            var suffix = separator + track.Album;
            if (!track.Artist.EndsWith(suffix, StringComparison.OrdinalIgnoreCase)) return track;
            split = track.Artist.Length - suffix.Length;
        }
        if (split <= 0) return track;

        var artist = track.Artist[..split].Trim();
        var album = track.Artist[(split + separator.Length)..].Trim();
        return artist.Length > 0 && album.Length > 0 ? track with { Artist = artist, Album = album } : track;
    }

    private async Task<LyricsResult> FindMusixmatchAsync(LyricsTrack track, string apiKey, CancellationToken ct)
    {
        try
        {
            var search = await GetBodyAsync("track.search", apiKey, ct,
                ("q_track", track.Title), ("q_artist", track.Artist), ("page_size", "15")).ConfigureAwait(false);
            if (search is null || !search.Value.TryGetProperty("track_list", out var tracks))
                return new(LyricsState.NoMatch);

            var candidate = SelectCandidate(track, tracks);
            if (candidate is not { } match) return new(LyricsState.NoMatch);
            var id = match.Id.ToString(CultureInfo.InvariantCulture);
            var source = match.Url ?? new Uri("https://www.musixmatch.com/");
            JsonElement? subtitles;
            try
            {
                subtitles = await GetBodyAsync("track.subtitle.get", apiKey, ct,
                    ("track_id", id), ("subtitle_format", "lrc")).ConfigureAwait(false);
            }
            catch (HttpRequestException ex) when (ex.StatusCode is HttpStatusCode.Unauthorized or
                HttpStatusCode.Forbidden or HttpStatusCode.PaymentRequired)
            {
                subtitles = null;
            }
            var document = ReadDocument(subtitles, "subtitle", "subtitle_body", "subtitle_copyright", source);
            if (document is null)
            {
                var plain = await GetBodyAsync("track.lyrics.get", apiKey, ct, ("track_id", id)).ConfigureAwait(false);
                document = ReadDocument(plain, "lyrics", "lyrics_body", "lyrics_copyright", source);
            }

            return document is null ? new(LyricsState.NoMatch) : new(LyricsState.Ready, document);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            return new(LyricsState.SourceUnavailable);
        }
        catch (Exception ex) when (ex is HttpRequestException or JsonException or InvalidOperationException or ArgumentException)
        {
            // The request URI carries the API key. Keep provider exceptions out of logs and UI.
            return new(LyricsState.SourceUnavailable);
        }
    }

    private static string SafeFileName(string name)
    {
        var invalid = Path.GetInvalidFileNameChars();
        return string.Concat(name.Select(character => invalid.Contains(character) ? '_' : character));
    }

    private static string GetCachePath(string folder, LyricsTrack track)
    {
        // The same artist and song can have several recordings. Keep the version in the cache identity.
        var identity = JsonSerializer.Serialize(new
        {
            Title = Normalize(track.Title),
            Artist = Normalize(track.Artist),
            Album = Normalize(track.Album),
            track.DurationSeconds
        });
        var hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(identity)));
        var name = SafeFileName($"{track.Artist} - {track.Title}");
        if (name.Length > 60) name = name[..(char.IsHighSurrogate(name[59]) ? 59 : 60)];
        return Path.Combine(folder, "lrclib", $"{name} [{hash[..24]}]");
    }

    private static async Task<string?> ReadLyricsFileAsync(string path, CancellationToken ct)
    {
        try
        {
            var file = new FileInfo(path);
            if (file.Exists && file.Length <= MaxLyricsFileBytes)
                return await File.ReadAllTextAsync(path, ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            // Files may be moved or replaced while a song starts.
        }

        return null;
    }

    private static async Task SaveLyricsFileAsync(string path, string text, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (Encoding.UTF8.GetByteCount(text) > MaxLyricsFileBytes) return;
        var temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            await File.WriteAllTextAsync(temp, text, ct).ConfigureAwait(false);
            ct.ThrowIfCancellationRequested();
            File.Move(temp, path, overwrite: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            // A cache write failure shouldn't hide the lyrics that were already matched.
        }
        finally
        {
            try { File.Delete(temp); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException) { }
        }
    }

    private async Task<JsonElement?> GetBodyAsync(string method, string apiKey, CancellationToken ct,
        params (string Key, string Value)[] values)
    {
        var query = string.Join('&', values.Append((Key: "apikey", Value: apiKey))
            .Select(pair => $"{pair.Key}={Uri.EscapeDataString(pair.Value)}"));
        var uri = new Uri($"https://api.musixmatch.com/ws/1.1/{method}?{query}");
        using var response = await _http.GetAsync(uri, ct).ConfigureAwait(false);
        if (response.StatusCode == HttpStatusCode.NotFound) return null;
        response.EnsureSuccessStatusCode();
        using var payload = JsonDocument.Parse(await response.Content.ReadAsByteArrayAsync(ct).ConfigureAwait(false));
        if (payload.RootElement.ValueKind != JsonValueKind.Object ||
            !payload.RootElement.TryGetProperty("message", out var message) || message.ValueKind != JsonValueKind.Object ||
            !message.TryGetProperty("header", out var header))
            throw new JsonException("Invalid lyrics service response.");
        var status = ReadInt(header, "status_code");
        if (status == 404) return null;
        if (status != 200 || !message.TryGetProperty("body", out var body))
            throw new HttpRequestException("Lyrics service rejected the request.", null, (HttpStatusCode)status);
        return body.ValueKind == JsonValueKind.Object ? body.Clone() : null;
    }

    private static Candidate? SelectCandidate(LyricsTrack track, JsonElement results)
    {
        if (results.ValueKind != JsonValueKind.Array) return null;
        var matches = new List<Candidate>();
        foreach (var item in results.EnumerateArray())
        {
            if (!item.TryGetProperty("track", out var entry) || ReadInt(entry, "restricted") == 1 ||
                ReadInt(entry, "instrumental") == 1 || !SameText(ReadString(entry, "track_name"), track.Title) ||
                !SameText(ReadString(entry, "artist_name"), track.Artist)) continue;

            var id = ReadInt(entry, "track_id");
            if (id <= 0) continue;
            var duration = ReadInt(entry, "track_length");
            var hasDuration = track.DurationSeconds > 0 && duration > 0;
            var delta = hasDuration ? Math.Abs((long)duration - track.DurationSeconds) : 0;
            if (delta > 5) continue;

            var sameAlbum = track.Album.Length > 0 && SameText(ReadString(entry, "album_name"), track.Album);
            if (!sameAlbum && !hasDuration && track.Album.Length > 0) continue;
            var commonId = ReadInt(entry, "commontrack_id");
            var score = (sameAlbum ? 20 : 0) + (hasDuration ? 10 - (int)delta : 0);
            matches.Add(new Candidate(id, commonId > 0 ? commonId : id, score, ReadSourceUrl(entry)));
        }

        var ranked = matches.OrderByDescending(match => match.Score).ToArray();
        if (ranked.Length == 0) return null;
        var best = ranked[0];
        return ranked.Skip(1).Any(match => match.Score == best.Score && match.RecordingId != best.RecordingId)
            ? null : best;
    }

    private static LyricsDocument? ReadDocument(JsonElement? body, string node, string text, string copyright, Uri source)
    {
        if (body is not { } value || !value.TryGetProperty(node, out var content) || ReadInt(content, "restricted") == 1)
            return null;
        var credit = ReadString(content, copyright);
        return LyricsDocument.Parse(ReadString(content, text),
            credit.Length > 0 ? $"Musixmatch · {credit}" : "Musixmatch", source);
    }

    internal static bool SameText(string a, string b) => Normalize(a) == Normalize(b);

    private static string Normalize(string value) => value.Trim().Normalize(NormalizationForm.FormKC).ToUpperInvariant();

    private static Uri? ReadSourceUrl(JsonElement entry)
        => Uri.TryCreate(ReadString(entry, "track_share_url"), UriKind.Absolute, out var uri) &&
           uri.Scheme == Uri.UriSchemeHttps &&
           (uri.IdnHost == "musixmatch.com" || uri.IdnHost.EndsWith(".musixmatch.com", StringComparison.Ordinal)) ? uri : null;

    private static string ReadString(JsonElement element, string name)
        => element.ValueKind == JsonValueKind.Object && element.TryGetProperty(name, out var value) &&
           value.ValueKind == JsonValueKind.String ? value.GetString() ?? string.Empty : string.Empty;

    private static int ReadInt(JsonElement element, string name)
        => element.ValueKind == JsonValueKind.Object && element.TryGetProperty(name, out var value) &&
           value.ValueKind == JsonValueKind.Number && value.TryGetInt32(out var number) ? number : 0;

    private sealed record Candidate(int Id, int RecordingId, int Score, Uri? Url);
}
