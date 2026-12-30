using DesktopWidgets.Core.Config;
using DesktopWidgets.Core.Search;
using Xunit;

namespace DesktopWidgets.Tests;

public sealed class SearchQueryRouterAndMatcherTests
{
    private static IReadOnlyList<AppIndexEntry> SampleCatalog() =>
    [
        new("app:vscode", "Visual Studio Code", @"C:\Program Files\VSCode\Code.exe", AppLaunchKind.FileOrShortcut, ExecutableAlias: "code"),
        new("app:terminal", "Windows Terminal", "Microsoft.WindowsTerminal_8wekyb3d8bbwe!App", AppLaunchKind.UwpAppUserModelId, ExecutableAlias: "wt"),
        new("app:wechat", "微信", @"C:\Apps\WeChat\WeChat.exe", AppLaunchKind.FileOrShortcut, ExecutableAlias: "WeChat"),
        new("app:calc", "计算器", "Microsoft.WindowsCalculator_8wekyb3d8bbwe!App", AppLaunchKind.UwpAppUserModelId, ExecutableAlias: "calc"),
        new("app:edge", "Microsoft Edge", @"C:\Apps\Edge\msedge.exe", AppLaunchKind.FileOrShortcut, ExecutableAlias: "msedge")
    ];

    [Fact]
    public void AppEntryMatcher_ScoresPrefixAcronymAliasAndUsageBoostCorrectly()
    {
        var now = new DateTimeOffset(2026, 12, 30, 12, 0, 0, TimeSpan.Zero);
        var catalog = SampleCatalog();

        var vsc = AppEntryMatcher.Rank("vsc", catalog, null, now);
        Assert.NotEmpty(vsc);
        Assert.Equal("app:vscode", vsc[0].Entry.AppKey);

        var wechat = AppEntryMatcher.Rank("wechat", catalog, null, now);
        Assert.NotEmpty(wechat);
        Assert.Equal("app:wechat", wechat[0].Entry.AppKey);

        // Usage frequency boost breaks ties / lifts preferred app.
        var peers = new List<AppIndexEntry>
        {
            new("app:alpha", "Notes Alpha", "alpha.exe", AppLaunchKind.FileOrShortcut),
            new("app:beta", "Notes Beta", "beta.exe", AppLaunchKind.FileOrShortcut)
        };
        var usage = new Dictionary<string, SearchUsageRecord>(StringComparer.OrdinalIgnoreCase)
        {
            ["app:beta"] = new("app:beta", 12, now.AddHours(-2))
        };
        var ranked = AppEntryMatcher.Rank("notes", peers, usage, now);
        Assert.Equal("app:beta", ranked[0].Entry.AppKey);
    }

    [Theory]
    [InlineData("g desktop widgets", "Google", "https://www.google.com/search?q=desktop%20widgets")]
    [InlineData("b wpf hlsl", "Bing", "https://www.bing.com/search?q=wpf%20hlsl")]
    [InlineData("bing wpf", "Bing", "https://www.bing.com/search?q=wpf")]
    [InlineData("bd 液态玻璃", "百度", "https://www.baidu.com/s?wd=%E6%B6%B2%E6%80%81%E7%8E%BB%E7%92%83")]
    [InlineData("gh dotnet runtime", "GitHub", "https://github.com/search?q=dotnet%20runtime")]
    [InlineData("bl wallpaper", "B站", "https://search.bilibili.com/all?keyword=wallpaper")]
    public void SearchQueryRouter_ExplicitEnginePrefixes_RouteDirectlyWithoutAppNoise(
        string query,
        string expectedBadge,
        string expectedUrl)
    {
        var cfg = new SearchConfig { DefaultEngine = SearchWebEngine.Bing };
        var output = SearchQueryRouter.BuildResults(query, cfg, SampleCatalog(), null, DateTimeOffset.UtcNow, AppLanguage.ZhCN);

        Assert.Equal(expectedBadge, output.ActiveEngineBadge);
        Assert.Single(output.Items);
        Assert.Equal(SearchResultKind.WebSearch, output.Items[0].Kind);
        Assert.Equal(expectedUrl, output.Items[0].ExecutionValue);
    }

    [Fact]
    public void SearchQueryRouter_CalculatorAppearsAtTopWithWebFallback()
    {
        var cfg = new SearchConfig { DefaultEngine = SearchWebEngine.Bing };
        var output = SearchQueryRouter.BuildResults("128 * 8", cfg, SampleCatalog(), null, DateTimeOffset.UtcNow, AppLanguage.ZhCN);

        Assert.True(output.Items.Count >= 2);
        Assert.Equal(SearchResultKind.Calculator, output.Items[0].Kind);
        Assert.Equal("1024", output.Items[0].ExecutionValue);
        Assert.Equal(SearchResultKind.WebSearch, output.Items[^1].Kind);
    }

    [Theory]
    [InlineData("github.com", true, "https://github.com")]
    [InlineData("https://example.com/docs?q=1", true, "https://example.com/docs?q=1")]
    [InlineData("http://localhost:3000/app", true, "http://localhost:3000/app")]
    [InlineData("localhost:5173", true, "http://localhost:5173")]
    [InlineData("javascript:alert(1)", false, "")]
    [InlineData("file:///C:/Windows/win.ini", false, "")]
    [InlineData("just plain text", false, "")]
    public void TryBuildSafeWebUrl_AllowsOnlyHttpAndHttpsAndRejectsUnsafeSchemes(
        string input,
        bool expectedOk,
        string expectedUrl)
    {
        var ok = SearchQueryRouter.TryBuildSafeWebUrl(input, out var normalized);
        Assert.Equal(expectedOk, ok);
        if (expectedOk)
        {
            Assert.Equal(expectedUrl, normalized);
        }
    }

    [Fact]
    public void BuildEngineSearchUrl_CustomTemplateEncodesQueryAndFallsBackIfUnsafe()
    {
        var custom = SearchQueryRouter.BuildEngineSearchUrl(
            SearchWebEngine.Custom,
            "https://example.com/search?q={query}",
            "c# & wpf");
        Assert.Equal("https://example.com/search?q=c%23%20%26%20wpf", custom);

        var unsafeFallback = SearchQueryRouter.BuildEngineSearchUrl(
            SearchWebEngine.Custom,
            "javascript:alert('{query}')",
            "test");
        Assert.StartsWith("https://www.bing.com/search?q=", unsafeFallback);
    }

    [Theory]
    [InlineData("Microsoft.WindowsTerminal_8wekyb3d8bbwe!App", true)]
    [InlineData("Microsoft.WindowsCalculator_8wekyb3d8bbwe!App", true)]
    [InlineData("Bad\" & calc.exe", false)]
    [InlineData("..\\evil", false)]
    [InlineData("", false)]
    public void IsValidAppUserModelId_ValidatesSafeCharactersOnly(string aumid, bool expected)
    {
        Assert.Equal(expected, SearchQueryRouter.IsValidAppUserModelId(aumid));
    }
}
