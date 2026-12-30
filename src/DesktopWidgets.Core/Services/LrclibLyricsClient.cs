using System.Globalization;
using System.Net;
using System.Text.Json;
using DesktopWidgets.Core.Models;

namespace DesktopWidgets.Core.Services;

internal sealed class LrclibLyricsClient(HttpClient http, string clientVersion,
    Func<string, string>? toSimplifiedChinese, Func<string, string>? toTraditionalChinese)
{
    private const int MatchingAlbumScore = 10;
    private static readonly Uri Homepage = new("https://lrclib.net/");
    private long _retryAfterUtcTicks;

    internal sealed record Match(string Text, LyricsDocument Document);

    public static LyricsDocument? Parse(string text) => LyricsDocument.Parse(text, "LRCLIB", Homepage);

    public async Task<Match?> FindAsync(LyricsTrack track, CancellationToken cancellationToken)
    {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        deadline.CancelAfter(TimeSpan.FromSeconds(20));
        var ct = deadline.Token;
        var query = $"track_name={Uri.EscapeDataString(track.Title)}&artist_name={Uri.EscapeDataString(track.Artist)}";
        Match? exactMatch = null;
        var exactScore = 0;
        if (track.DurationSeconds is > 0 and <= 3600 && !string.IsNullOrWhiteSpace(track.Album))
        {
            var duration = track.DurationSeconds.ToString(CultureInfo.InvariantCulture);
            var exact = await ReadSignatureAsync($"api/get?{query}&album_name={Uri.EscapeDataString(track.Album)}&duration={duration}", ct)
                .ConfigureAwait(false);
            if (exact is { ValueKind: JsonValueKind.Object } entry && MatchScore(track, entry) is { } score &&
                SameText(track.Album, ReadString(entry, "albumName")) &&
                ReadMatch(entry) is { } match)
            {
                if (score >= MatchingAlbumScore - 1) return match;
                // The signature endpoint will accept a two-second gap. Search for a closer version first.
                exactMatch = match;
                exactScore = score;
            }
        }

        try
        {
            var best = await SearchAsync(track, query, allowRomanizedArtist: false, ct).ConfigureAwait(false);
            var usedTitleSearch = false;
            if (best.Length == 0 && exactMatch is null && track.DurationSeconds > 0 && !string.IsNullOrWhiteSpace(track.Album))
            {
                usedTitleSearch = true;
                var alternate = track.Title;
                if (HasChinese(track.Title))
                {
                    var traditional = toTraditionalChinese?.Invoke(track.Title) ?? track.Title;
                    alternate = traditional != track.Title ? traditional : toSimplifiedChinese?.Invoke(track.Title) ?? track.Title;
                }
                best = await SearchAsync(track, $"track_name={Uri.EscapeDataString(alternate)}",
                    allowRomanizedArtist: true, ct).ConfigureAwait(false);
                if (best.Length == 0 && alternate != track.Title)
                    best = await SearchAsync(track, $"track_name={Uri.EscapeDataString(track.Title)}",
                        allowRomanizedArtist: true, ct).ConfigureAwait(false);
            }
            if (best.Length == 0 || best.Length == 2 && best[0].Score == best[1].Score ||
                exactMatch is not null && best[0].Score <= exactScore) return exactMatch;

            var id = best[0].Id;
            var selected = await ReadAsync($"api/get/{id.ToString(CultureInfo.InvariantCulture)}", ct).ConfigureAwait(false);
            return selected is { ValueKind: JsonValueKind.Object } record && ReadId(record) == id &&
                MatchScore(track, record, usedTitleSearch) >= best[0].Score ? ReadMatch(record) ?? exactMatch : exactMatch;
        }
        catch (Exception ex) when (exactMatch is not null && !ct.IsCancellationRequested &&
            ex is HttpRequestException or JsonException or OperationCanceledException)
        {
            return exactMatch;
        }
    }

    private async Task<JsonElement?> ReadSignatureAsync(string path, CancellationToken ct)
    {
        try
        {
            return await ReadAsync(path, ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (!ct.IsCancellationRequested && (ex is OperationCanceledException or JsonException ||
            ex is HttpRequestException httpError && httpError.StatusCode != HttpStatusCode.TooManyRequests))
        {
            // A slow or failed signature lookup can still be recovered through the catalog search.
            return null;
        }
    }

    private async Task<(int Id, int Score)[]> SearchAsync(LyricsTrack track, string query, bool allowRomanizedArtist, CancellationToken ct)
    {
        var results = await ReadAsync($"api/v2/search?{query}", ct).ConfigureAwait(false);
        if (results is not { ValueKind: JsonValueKind.Array } matches) return [];
        return matches.EnumerateArray()
            .Where(entry => HasFlag(entry, "hasSyncedLyrics") || HasFlag(entry, "hasPlainLyrics"))
            .Select(entry => (Id: ReadId(entry), Score: MatchScore(track, entry, allowRomanizedArtist)))
            .Where(candidate => candidate.Id > 0 && candidate.Score.HasValue)
            .Select(candidate => (candidate.Id, Score: candidate.Score!.Value))
            .Distinct()
            .OrderByDescending(candidate => candidate.Score)
            .Take(2)
            .ToArray();
    }

    private async Task<JsonElement?> ReadAsync(string path, CancellationToken ct)
    {
        if (DateTimeOffset.UtcNow.UtcTicks < Volatile.Read(ref _retryAfterUtcTicks))
            throw new HttpRequestException("LRCLIB rate limit is active.", null, HttpStatusCode.TooManyRequests);

        using var request = new HttpRequestMessage(HttpMethod.Get, new Uri(Homepage, path));
        request.Headers.UserAgent.ParseAdd($"DesktopWidgets/{clientVersion} (+https://github.com/fencingcell/DesktopWidgets)");
        using var response = await http.SendAsync(request, ct).ConfigureAwait(false);
        if (response.StatusCode == HttpStatusCode.NotFound) return null;
        if (response.StatusCode == HttpStatusCode.TooManyRequests)
        {
            var retryAfter = response.Headers.RetryAfter;
            var now = DateTimeOffset.UtcNow;
            var until = retryAfter?.Date ?? now.Add(retryAfter?.Delta ?? TimeSpan.FromMinutes(1));
            Volatile.Write(ref _retryAfterUtcTicks, until.UtcTicks);
        }

        response.EnsureSuccessStatusCode();
        using var json = JsonDocument.Parse(await response.Content.ReadAsByteArrayAsync(ct).ConfigureAwait(false));
        return json.RootElement.Clone();
    }

    private int? MatchScore(LyricsTrack track, JsonElement entry, bool allowRomanizedArtist = false)
    {
        if (HasFlag(entry, "instrumental") || !SameText(track.Title, ReadString(entry, "trackName"))) return null;

        var albumKnown = !string.IsNullOrWhiteSpace(track.Album);
        var sameAlbum = albumKnown && SameText(track.Album, ReadString(entry, "albumName"));
        double difference = 0;
        if (track.DurationSeconds > 0)
        {
            if (!entry.TryGetProperty("duration", out var value) || value.ValueKind != JsonValueKind.Number ||
                !value.TryGetDouble(out var duration) || duration <= 0) return null;
            difference = Math.Abs(duration - track.DurationSeconds);
            if (difference > 2) return null;
        }
        else if (albumKnown && !sameAlbum)
        {
            return null;
        }

        var creditedArtist = ReadString(entry, "artistName");
        var sameArtist = SameArtist(track.Artist, creditedArtist);
        if (!sameArtist && (!allowRomanizedArtist || !sameAlbum || track.DurationSeconds <= 0 ||
            difference > 1 || !IsChineseLatinPair(track.Artist, creditedArtist))) return null;

        return (sameAlbum ? MatchingAlbumScore : 0) - (int)Math.Round(difference, MidpointRounding.AwayFromZero) -
            (sameArtist ? 0 : 20);
    }

    private bool SameArtist(string expected, string actual)
    {
        if (SameText(expected, actual)) return true;
        // Some records duplicate the same performer in the artist field. Preserve distinct collaborator credits.
        var credits = actual.Split(['/', ','], StringSplitOptions.TrimEntries);
        return credits.Length > 1 && credits.All(artist => SameText(expected, artist));
    }

    private bool SameText(string left, string right)
        => LyricsLookup.SameText(left, right) || toSimplifiedChinese is not null && HasChinese(left) && HasChinese(right) &&
           LyricsLookup.SameText(toSimplifiedChinese(left), toSimplifiedChinese(right));

    private static bool IsChineseLatinPair(string left, string right) =>
        HasChinese(left) ? HasLatinOnly(right) : HasChinese(right) && HasLatinOnly(left);

    private static bool HasChinese(string value) => value.Any(character => character is >= '\u3400' and <= '\u9fff');

    private static bool HasLatinOnly(string value) => !HasChinese(value) && value.Any(char.IsAsciiLetter);

    private static Match? ReadMatch(JsonElement entry)
    {
        var synced = ReadString(entry, "syncedLyrics");
        if (Parse(synced) is { IsTimed: true } timed) return new(synced, timed);

        var plain = ReadString(entry, "plainLyrics");
        return Parse(plain) is { } document ? new(plain, document) : null;
    }

    private static int ReadId(JsonElement entry)
        => entry.ValueKind == JsonValueKind.Object && entry.TryGetProperty("id", out var id) &&
           id.ValueKind == JsonValueKind.Number && id.TryGetInt32(out var value) ? value : 0;

    private static string ReadString(JsonElement entry, string property)
        => entry.ValueKind == JsonValueKind.Object && entry.TryGetProperty(property, out var value) &&
           value.ValueKind == JsonValueKind.String ? value.GetString() ?? string.Empty : string.Empty;

    private static bool HasFlag(JsonElement entry, string property)
        => entry.ValueKind == JsonValueKind.Object && entry.TryGetProperty(property, out var value) &&
           value.ValueKind == JsonValueKind.True;
}
