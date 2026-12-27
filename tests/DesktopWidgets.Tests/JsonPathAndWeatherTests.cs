using System.Net;
using System.Text;
using System.Text.Json;
using DesktopWidgets.Core.Config;
using DesktopWidgets.Core.Services;
using Xunit;

namespace DesktopWidgets.Tests;

public sealed class JsonPathAndWeatherTests
{
    private sealed class StubHttpHandler(Func<HttpRequestMessage, HttpResponseMessage> responder) : HttpMessageHandler
    {
        public int CallCount { get; private set; }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            CallCount++;
            return Task.FromResult(responder(request));
        }
    }

    [Fact]
    public void JsonPathExtractor_ExtractsNestedObjectsArraysAndHandlesMissing()
    {
        using var doc = JsonDocument.Parse("""
        {
          "data": {
            "items": [
              { "name": "BTC", "price": 98765.432 },
              { "name": "ETH", "active": true }
            ]
          }
        }
        """);

        Assert.Equal("BTC", JsonPathExtractor.Extract(doc.RootElement, "data.items[0].name"));
        Assert.Equal("98765.43", JsonPathExtractor.Extract(doc.RootElement, "$.data.items[0].price"));
        Assert.Equal("true", JsonPathExtractor.Extract(doc.RootElement, "DATA.ITEMS[1].ACTIVE"));
        Assert.Null(JsonPathExtractor.Extract(doc.RootElement, "data.items[5].price"));
        Assert.Null(JsonPathExtractor.Extract(doc.RootElement, "data.missing.field"));
    }

    [Fact]
    public void WmoWeatherCodeMapper_MapsKnownAndUnknownCodes()
    {
        Assert.Equal(("晴朗", "☀"), WmoWeatherCodeMapper.Map(0));
        Assert.Equal(("雷暴", "⛈"), WmoWeatherCodeMapper.Map(95));
        Assert.Equal(("未知", "☁"), WmoWeatherCodeMapper.Map(999));
    }

    [Fact]
    public async Task CustomApiClient_ReturnsCachedStaleSnapshotAndAppliesBackoffOnError()
    {
        var now = DateTimeOffset.UtcNow;
        var shouldFail = false;
        var handler = new StubHttpHandler(_ =>
        {
            if (shouldFail)
            {
                return new HttpResponseMessage(HttpStatusCode.ServiceUnavailable);
            }
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent("""{"ticker":{"price":123.4}}""", Encoding.UTF8, "application/json")
            };
        });

        var client = new CustomApiClient(new HttpClient(handler), () => now);
        var cfg = new CustomApiWidgetConfig
        {
            Id = "api1",
            Title = "行情",
            Url = "https://example.local/ticker",
            Fields = [new CustomApiFieldMapping { Label = "价格", JsonPath = "ticker.price", Prefix = "$", Suffix = " USD" }]
        };

        var ok = await client.FetchAsync(cfg);
        Assert.False(ok.IsStale);
        Assert.Equal("$123.4 USD", ok.Values[0].FormattedValue);

        // Next call fails -> returns cached value marked stale
        shouldFail = true;
        var stale = await client.FetchAsync(cfg);
        Assert.True(stale.IsStale);
        Assert.Equal("$123.4 USD", stale.Values[0].FormattedValue);
        Assert.Equal(2, handler.CallCount);

        // Immediate retry within backoff skips HTTP call and keeps stale cache
        var backoffCached = await client.FetchAsync(cfg);
        Assert.True(backoffCached.IsStale);
        Assert.Equal(2, handler.CallCount);
    }
}
