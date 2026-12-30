using System.Net;
using System.Net.Http.Headers;
using System.Text;
using DesktopWidgets.Core.Models;
using DesktopWidgets.Core.Services;
using Xunit;

namespace DesktopWidgets.Tests;

public sealed class LyricsLookupTests : IDisposable
{
    private static readonly LyricsTrack Track = new("Sample Track", "Example Artist", "Sample Album", 180);
    private readonly string _folder = Directory.CreateTempSubdirectory("DesktopWidgetsLyrics").FullName;

    [Fact]
    public void LrcParsesRepeatedTimesTranslationsOffsetsAndSeeks()
    {
        var document = Assert.IsType<LyricsDocument>(LyricsDocument.Parse("""
            [ti:Sample Track]
            [00:12.5][00:03.125]Sample line A
            [00:03.125]文本示例 A
            [00:07.00]
            [offset:+125]
            """));

        Assert.True(document.IsTimed);
        Assert.Equal(new long[] { 3_000, 6_875, 12_375 }, document.Lines.Select(line => line.StartMilliseconds));
        Assert.Equal("Sample line A\n文本示例 A", document.Lines[0].Text);
        Assert.Equal(-1, document.FindActiveLine(TimeSpan.FromMilliseconds(2_999)));
        Assert.Equal(2, document.FindActiveLine(TimeSpan.FromSeconds(19)));
        Assert.Equal(0, document.FindActiveLine(TimeSpan.FromSeconds(3)));
        Assert.Equal(1, document.FindActiveLine(TimeSpan.FromSeconds(8)));
    }

    [Fact]
    public async Task LocalFileWinsBeforeAnyNetworkRequest()
    {
        await File.WriteAllTextAsync(Path.Combine(_folder, "Example Artist - Sample Track.lrc"), "[00:01]Sample line");
        using var http = new HttpClient(new FakeHandler(_ => throw new InvalidOperationException("Unexpected request")));

        var result = await new LyricsLookup(http).FindAsync(Track, _folder, null, CancellationToken.None);

        Assert.Equal(LyricsState.Ready, result.State);
        Assert.True(result.Document?.IsTimed);
        Assert.Equal("Sample line", Assert.Single(result.Document!.Lines).Text);
    }

    [Fact]
    public async Task LrclibNeedsNoKeyAndPersistsTheTimedResultForOfflineReuse()
    {
        var requests = 0;
        using var http = new HttpClient(new FakeHandler(uri =>
        {
            requests++;
            Assert.Equal("lrclib.net", uri.Host);
            Assert.Equal("/api/get", uri.AbsolutePath);
            Assert.Contains("track_name=Sample%20Track", uri.Query);
            Assert.Contains("artist_name=Example%20Artist", uri.Query);
            Assert.Contains("album_name=Sample%20Album", uri.Query);
            Assert.Contains("duration=180", uri.Query);
            return Lrclib("""
                {"id":9,"trackName":"Sample Track","artistName":"Example Artist","albumName":"Sample Album",
                 "duration":180.5,"syncedLyrics":"[00:01.30]Sample line A","plainLyrics":"Sample plain line"}
                """);
        }, request =>
        {
            Assert.Contains("DesktopWidgets/1.0", request.Headers.UserAgent.ToString());
            Assert.Null(request.Headers.Authorization);
        }));

        var first = await new LyricsLookup(http).FindAsync(Track, _folder, null, CancellationToken.None);
        Assert.Equal(LyricsState.Ready, first.State);
        Assert.Equal("LRCLIB", first.Document?.Attribution);
        var file = Assert.Single(Directory.GetFiles(Path.Combine(_folder, "lrclib"), "*.lrc"));
        Assert.Equal("[00:01.30]Sample line A", await File.ReadAllTextAsync(file));

        using var offline = new HttpClient(new FakeHandler(_ => throw new HttpRequestException("Offline")));
        var fromCache = await new LyricsLookup(offline).FindAsync(Track, _folder, null, CancellationToken.None);
        Assert.Equal(LyricsState.Ready, fromCache.State);
        Assert.Equal(first.Document!.Lines, fromCache.Document!.Lines);
        Assert.Equal(1, requests);

        await File.WriteAllTextAsync(Path.Combine(_folder, "Example Artist - Sample Track.lrc"), "[00:01]Manual sample");
        var manual = await new LyricsLookup(offline).FindAsync(Track, _folder, null, CancellationToken.None);
        Assert.Equal("Manual sample", Assert.Single(manual.Document!.Lines).Text);
        Assert.Equal("[00:01.30]Sample line A", await File.ReadAllTextAsync(file));
    }

    [Fact]
    public async Task UsesTheMatchingRecordingFromLrclibSearchAndKeepsRecordingsSeparate()
    {
        using var http = new HttpClient(new FakeHandler(uri => uri.AbsolutePath switch
        {
            "/api/get" => Lrclib("{}", HttpStatusCode.NotFound),
            "/api/v2/search" => Lrclib("""
                [
                  {"id":1,"trackName":"Sample Track","artistName":"Example Artist","albumName":"Sample Album","duration":180,"hasSyncedLyrics":true},
                  {"id":2,"trackName":"Sample Track","artistName":"Example Artist","albumName":"Live Album","duration":205,"hasPlainLyrics":true}
                ]
                """),
            "/api/get/1" => Lrclib("""
                {"id":1,"trackName":"Sample Track","artistName":"Example Artist","albumName":"Sample Album","duration":180,"syncedLyrics":"[00:02]Studio sample"}
                """),
            "/api/get/2" => Lrclib("""
                {"id":2,"trackName":"Sample Track","artistName":"Example Artist","albumName":"Live Album","duration":205,"plainLyrics":"Live sample"}
                """),
            _ => throw new InvalidOperationException("Unexpected request")
        }));
        var lookup = new LyricsLookup(http);
        var studio = await lookup.FindAsync(Track, _folder, null, CancellationToken.None);
        var live = await lookup.FindAsync(Track with { Album = "Live Album", DurationSeconds = 205 }, _folder, null, CancellationToken.None);

        Assert.Equal("Studio sample", Assert.Single(studio.Document!.Lines).Text);
        Assert.Equal("Live sample", Assert.Single(live.Document!.Lines).Text);
        Assert.False(live.Document.IsTimed);
        Assert.Single(Directory.GetFiles(Path.Combine(_folder, "lrclib"), "*.lrc"));
        Assert.Single(Directory.GetFiles(Path.Combine(_folder, "lrclib"), "*.txt"));
    }

    [Fact]
    public async Task LrclibDoesNotCacheAConflictingOrAmbiguousRecording()
    {
        using var http = new HttpClient(new FakeHandler(uri =>
        {
            if (uri.AbsolutePath == "/api/get") return Lrclib("""
                {"id":3,"trackName":"Sample Track","artistName":"Example Artist","albumName":"Sample Album","duration":215,"syncedLyrics":"[00:01]Different recording"}
                """);
            Assert.Equal("/api/v2/search", uri.AbsolutePath);
            return Lrclib("""
                [
                  {"id":1,"trackName":"Sample Track","artistName":"Example Artist","albumName":"Sample Album","duration":180,"hasSyncedLyrics":true},
                  {"id":2,"trackName":"Sample Track","artistName":"Example Artist","albumName":"Sample Album","duration":180,"hasPlainLyrics":true}
                ]
                """);
        }));

        var result = await new LyricsLookup(http).FindAsync(Track, _folder, null, CancellationToken.None);
        Assert.Equal(LyricsState.NoMatch, result.State);
        Assert.False(Directory.Exists(Path.Combine(_folder, "lrclib")));
    }

    [Fact]
    public async Task AppleMusicCombinedCreditFindsClosestRecordingWithRepeatedArtist()
    {
        var track = Track with
        {
            Artist = "Example Artist — Sample Album",
            Album = string.Empty,
            SourceAppId = "AppleInc.AppleMusicWin_example!App"
        };
        using var http = new HttpClient(new FakeHandler(uri =>
        {
            if (uri.AbsolutePath is "/api/get" or "/api/v2/search")
            {
                Assert.Contains("artist_name=Example%20Artist", uri.Query);
                Assert.DoesNotContain("%E2%80%94", uri.Query);
            }

            return uri.AbsolutePath switch
            {
                "/api/get" => Lrclib("""
                    {"id":1,"trackName":"Sample Track","artistName":"Example Artist","albumName":"Sample Album","duration":178,"syncedLyrics":"[00:02]Shorter recording"}
                    """),
                "/api/v2/search" => Lrclib("""
                    [
                      {"id":1,"trackName":"Sample Track","artistName":"Example Artist","albumName":"Sample Album","duration":178,"hasSyncedLyrics":true},
                      {"id":2,"trackName":"Sample Track","artistName":"Example Artist/Example Artist","albumName":"Sample Album","duration":181,"hasSyncedLyrics":true},
                      {"id":3,"trackName":"Sample Track","artistName":"Example Artist/Guest Artist","albumName":"Sample Album","duration":180,"hasSyncedLyrics":true}
                    ]
                    """),
                "/api/get/2" => Lrclib("""
                    {"id":2,"trackName":"Sample Track","artistName":"Example Artist/Example Artist","albumName":"Sample Album","duration":181,"syncedLyrics":"[00:01]Closest recording"}
                    """),
                _ => throw new InvalidOperationException("Unexpected request")
            };
        }));

        var result = await new LyricsLookup(http).FindAsync(track, _folder, null, CancellationToken.None);

        Assert.Equal(LyricsState.Ready, result.State);
        Assert.Equal("Closest recording", Assert.Single(result.Document!.Lines).Text);
    }

    [Fact]
    public async Task AppleMusicCombinedCreditUsesBothExistingLocalNamingConventions()
    {
        var track = Track with
        {
            Artist = "Example Artist — Sample Album",
            Album = string.Empty,
            SourceAppId = "AppleInc.AppleMusicWin_example!App"
        };
        var normalPath = Path.Combine(_folder, "Example Artist - Sample Track.lrc");
        var legacyPath = Path.Combine(_folder, "Example Artist — Sample Album - Sample Track.lrc");
        using var http = new HttpClient(new FakeHandler(_ => throw new InvalidOperationException("Unexpected request")));
        var lookup = new LyricsLookup(http);

        await File.WriteAllTextAsync(normalPath, "[00:01]Normal filename");
        var normal = await lookup.FindAsync(track, _folder, null, CancellationToken.None);
        Assert.Equal(LyricsState.Ready, normal.State);
        Assert.Equal("Normal filename", Assert.Single(normal.Document!.Lines).Text);

        File.Delete(normalPath);
        try
        {
            await File.WriteAllTextAsync(legacyPath, "[00:01]Legacy filename");
            var legacy = await lookup.FindAsync(track, _folder, null, CancellationToken.None);
            Assert.Equal(LyricsState.Ready, legacy.State);
            Assert.Equal("Legacy filename", Assert.Single(legacy.Document!.Lines).Text);
        }
        finally
        {
            File.Delete(legacyPath);
        }
    }

    [Fact]
    public async Task LrclibHonorsRetryAfterWhenSkippingTracks()
    {
        var calls = 0;
        using var http = new HttpClient(new FakeHandler(_ =>
        {
            calls++;
            var response = Lrclib("{}", HttpStatusCode.TooManyRequests);
            response.Headers.RetryAfter = new RetryConditionHeaderValue(TimeSpan.FromMinutes(2));
            return response;
        }));
        var lookup = new LyricsLookup(http);

        Assert.Equal(LyricsState.SourceUnavailable,
            (await lookup.FindAsync(Track, _folder, null, CancellationToken.None)).State);
        Assert.Equal(LyricsState.SourceUnavailable,
            (await lookup.FindAsync(Track with { Title = "Another Sample" }, _folder, null, CancellationToken.None)).State);
        Assert.Equal(1, calls);
    }

    [Fact]
    public async Task LrclibSignatureTimeoutStillTriesTheCatalogSearch()
    {
        using var http = new HttpClient(new FakeHandler(uri => uri.AbsolutePath switch
        {
            "/api/get" => throw new TaskCanceledException("Signature lookup timed out"),
            "/api/v2/search" => Lrclib("""
                [{"id":1,"trackName":"Sample Track","artistName":"Example Artist","albumName":"Sample Album","duration":180,"hasSyncedLyrics":true}]
                """),
            "/api/get/1" => Lrclib("""
                {"id":1,"trackName":"Sample Track","artistName":"Example Artist","albumName":"Sample Album","duration":180,"syncedLyrics":"[00:01]Sample line"}
                """),
            _ => throw new InvalidOperationException("Unexpected request")
        }));

        var result = await new LyricsLookup(http).FindAsync(Track, _folder, null, CancellationToken.None);

        Assert.Equal(LyricsState.Ready, result.State);
        Assert.True(result.Document?.IsTimed);
    }

    [Fact]
    public async Task LrclibUsesAlbumAndDurationToMatchAcrossChineseAndRomanizedCredits()
    {
        var track = new LyricsTrack("样例歌曲", "某位歌手", "样例专辑", 245);
        using var http = new HttpClient(new FakeHandler(uri =>
        {
            if (uri.AbsolutePath == "/api/get") return Lrclib("{}", HttpStatusCode.NotFound);
            if (uri.AbsolutePath == "/api/v2/search")
            {
                var query = Uri.UnescapeDataString(uri.Query);
                if (query.Contains("artist_name=", StringComparison.Ordinal)) return Lrclib("[]");
                Assert.Contains("track_name=樣例歌曲", query);
                return Lrclib("""
                    [
                      {"id":1,"trackName":"樣例歌曲","artistName":"Example Performer","albumName":"樣例專輯","duration":245,"hasSyncedLyrics":true},
                      {"id":2,"trackName":"樣例歌曲","artistName":"Cover Performer","albumName":"Different Album","duration":245,"hasSyncedLyrics":true},
                      {"id":3,"trackName":"樣例歌曲","artistName":"Another Performer","albumName":"樣例專輯","duration":250,"hasSyncedLyrics":true}
                    ]
                    """);
            }
            Assert.Equal("/api/get/1", uri.AbsolutePath);
            return Lrclib("""
                {"id":1,"trackName":"樣例歌曲","artistName":"Example Performer","albumName":"樣例專輯","duration":245,"syncedLyrics":"[00:01]Sample line"}
                """);
        }));
        var lookup = new LyricsLookup(http,
            toSimplifiedChinese: text => text.Replace('樣', '样').Replace('專', '专').Replace('輯', '辑'),
            toTraditionalChinese: text => text.Replace('样', '樣').Replace('专', '專').Replace('辑', '輯'));

        var result = await lookup.FindAsync(track, _folder, null, CancellationToken.None);

        Assert.Equal(LyricsState.Ready, result.State);
        Assert.True(result.Document?.IsTimed);
    }

    [Fact]
    public async Task CancelledLookupDoesNotLeaveACacheFile()
    {
        using var cancel = new CancellationTokenSource();
        using var http = new HttpClient(new FakeHandler(_ =>
        {
            cancel.Cancel();
            return Lrclib("""
                {"id":9,"trackName":"Sample Track","artistName":"Example Artist","albumName":"Sample Album",
                 "duration":180,"syncedLyrics":"[00:01.30]Sample line A"}
                """);
        }));

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            new LyricsLookup(http).FindAsync(Track, _folder, null, cancel.Token));
        Assert.Empty(Directory.EnumerateFiles(_folder, "*", SearchOption.AllDirectories));
    }

    [Fact]
    public async Task CacheWriteFailureStillReturnsTheMatchedLyrics()
    {
        var blockedDirectory = Path.Combine(_folder, "lrclib");
        await File.WriteAllTextAsync(blockedDirectory, "A file occupies the cache folder name.");
        using var http = new HttpClient(new FakeHandler(_ => Lrclib("""
            {"id":9,"trackName":"Sample Track","artistName":"Example Artist","albumName":"Sample Album",
             "duration":180,"syncedLyrics":"[00:01.30]Sample line A"}
            """)));

        try
        {
            var result = await new LyricsLookup(http).FindAsync(Track, _folder, null, CancellationToken.None);
            Assert.Equal(LyricsState.Ready, result.State);
            Assert.Equal("Sample line A", Assert.Single(result.Document!.Lines).Text);
            Assert.Equal("A file occupies the cache folder name.", await File.ReadAllTextAsync(blockedDirectory));
        }
        finally
        {
            File.Delete(blockedDirectory);
        }
    }

    [Fact]
    public async Task SelectsMatchingRecordingAndUsesItsTimedLyrics()
    {
        using var http = new HttpClient(new FakeHandler(uri =>
        {
            if (uri.Host == "lrclib.net") return Lrclib("{}", HttpStatusCode.NotFound);
            if (uri.AbsolutePath.EndsWith("track.search", StringComparison.Ordinal))
            {
                Assert.Contains("q_track=Sample%20Track", uri.Query);
                return Body("""
                    {"track_list":[
                      {"track":{"track_id":1,"commontrack_id":11,"track_name":"Sample Track","artist_name":"Example Artist","album_name":"Live Album","track_length":205}},
                      {"track":{"track_id":2,"commontrack_id":22,"track_name":"Sample Track","artist_name":"Example Artist","album_name":"Sample Album","track_length":180,"track_share_url":"https://www.musixmatch.com/"}}
                    ]}
                    """);
            }

            Assert.EndsWith("track.subtitle.get", uri.AbsolutePath);
            Assert.Contains("track_id=2", uri.Query);
            Assert.Contains("subtitle_format=lrc", uri.Query);
            return Body("""
                {"subtitle":{"subtitle_body":"[00:08.12]Sample line A\n[00:14.5]Sample line B","subtitle_copyright":"Example credit"}}
                """);
        }));

        var result = await new LyricsLookup(http).FindAsync(Track, _folder, "example-key", CancellationToken.None);

        Assert.Equal(LyricsState.Ready, result.State);
        Assert.True(result.Document?.IsTimed);
        Assert.Equal("Musixmatch · Example credit", result.Document?.Attribution);
        Assert.Equal(1, result.Document!.FindActiveLine(TimeSpan.FromSeconds(16)));
    }

    [Fact]
    public async Task RejectsDistinctRecordingsWithEqualEvidence()
    {
        using var http = new HttpClient(new FakeHandler(uri =>
        {
            if (uri.Host == "lrclib.net") return Lrclib("{}", HttpStatusCode.NotFound);
            Assert.EndsWith("track.search", uri.AbsolutePath);
            return Body("""
                {"track_list":[
                  {"track":{"track_id":1,"commontrack_id":11,"track_name":"Sample Track","artist_name":"Example Artist","album_name":"Sample Album","track_length":180}},
                  {"track":{"track_id":2,"commontrack_id":22,"track_name":"Sample Track","artist_name":"Example Artist","album_name":"Sample Album","track_length":180}}
                ]}
                """);
        }));

        var result = await new LyricsLookup(http).FindAsync(Track, _folder, "example-key", CancellationToken.None);

        Assert.Equal(LyricsState.NoMatch, result.State);
    }

    [Fact]
    public async Task MissingTimedLyricsFallBackToPlainText()
    {
        using var http = new HttpClient(new FakeHandler(uri => uri.AbsolutePath.Split('/')[^1] switch
        {
            "get" or "search" => Lrclib("{}", HttpStatusCode.NotFound),
            "track.search" => Body("""
                {"track_list":[{"track":{"track_id":1,"track_name":"Sample Track","artist_name":"Example Artist","album_name":"Sample Album"}}]}
                """),
            "track.subtitle.get" => Body("[]", 404),
            "track.lyrics.get" => Body("""
                {"lyrics":{"lyrics_body":"Sample line A\nSample line B"}}
                """),
            _ => throw new InvalidOperationException("Unexpected request")
        }));

        var result = await new LyricsLookup(http).FindAsync(Track, _folder, "example-key", CancellationToken.None);

        Assert.Equal(LyricsState.Ready, result.State);
        Assert.False(result.Document?.IsTimed);
        Assert.Equal(-1, result.Document!.FindActiveLine(TimeSpan.FromSeconds(16)));
    }

    [Fact]
    public async Task DistinguishesNoMatchFromProviderFailure()
    {
        using var http = new HttpClient(new FakeHandler(uri => uri.Host == "lrclib.net"
            ? Lrclib("{}", HttpStatusCode.NotFound) : Body("[]", 401)));
        var lookup = new LyricsLookup(http);

        Assert.Equal(LyricsState.NoMatch,
            (await lookup.FindAsync(Track, _folder, null, CancellationToken.None)).State);
        Assert.Equal(LyricsState.SourceUnavailable,
            (await lookup.FindAsync(Track, _folder, "example-key", CancellationToken.None)).State);
    }

    private static HttpResponseMessage Body(string body, int providerStatus = 200)
        => new(HttpStatusCode.OK)
        {
            Content = new StringContent($$$"""{"message":{"header":{"status_code":{{{providerStatus}}}},"body":{{{body}}}}}""",
                Encoding.UTF8, "application/json")
        };

    private static HttpResponseMessage Lrclib(string body, HttpStatusCode status = HttpStatusCode.OK)
        => new(status) { Content = new StringContent(body, Encoding.UTF8, "application/json") };

    public void Dispose()
    {
        File.Delete(Path.Combine(_folder, "Example Artist - Sample Track.lrc"));
        var cache = Path.Combine(_folder, "lrclib");
        if (Directory.Exists(cache))
        {
            foreach (var file in Directory.EnumerateFiles(cache)) File.Delete(file);
            Directory.Delete(cache);
        }
        Directory.Delete(_folder);
    }

    private sealed class FakeHandler(Func<Uri, HttpResponseMessage> respond, Action<HttpRequestMessage>? inspect = null) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            inspect?.Invoke(request);
            return Task.FromResult(respond(request.RequestUri!));
        }
    }
}
