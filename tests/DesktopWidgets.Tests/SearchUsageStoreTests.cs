using DesktopWidgets.Core.Search;
using Xunit;

namespace DesktopWidgets.Tests;

public sealed class SearchUsageStoreTests : IDisposable
{
    private readonly string _tempDir;

    public SearchUsageStoreTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), "dw_search_usage_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_tempDir);
    }

    public void Dispose()
    {
        try { Directory.Delete(_tempDir, recursive: true); } catch { }
    }

    [Fact]
    public void RecordLaunch_PersistsAtomicallyAndReloadsOnlyAppKeyCounts()
    {
        var path = Path.Combine(_tempDir, "search-usage.json");
        var store = new SearchUsageStore(path);
        var t1 = new DateTimeOffset(2026, 12, 30, 8, 0, 0, TimeSpan.Zero);
        var t2 = t1.AddMinutes(5);

        store.RecordLaunch("app:vscode", t1);
        store.RecordLaunch("app:vscode", t2);
        store.RecordLaunch("app:terminal", t2);

        var reloaded = new SearchUsageStore(path).Load();
        Assert.Equal(2, reloaded.Count);
        Assert.Equal(2, reloaded["app:vscode"].LaunchCount);
        Assert.Equal(t2, reloaded["app:vscode"].LastUsedUtc);
        Assert.Equal(1, reloaded["app:terminal"].LaunchCount);

        var rawJson = File.ReadAllText(path);
        Assert.DoesNotContain("query", rawJson, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Load_WhenCorruptJson_RecoversEmptyWithoutThrowing()
    {
        var path = Path.Combine(_tempDir, "search-usage.json");
        File.WriteAllText(path, "{ invalid json");

        var store = new SearchUsageStore(path);
        var snapshot = store.Load();
        Assert.Empty(snapshot);
    }
}
