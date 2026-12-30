using DesktopWidgets.Core.Services;
using Xunit;

namespace DesktopWidgets.Tests;

public sealed class AdaptivePollingSchedulerTests
{
    [Fact]
    public void PausesAndResumesWhenFullscreenChanges()
    {
        var scheduler = new AdaptivePollingScheduler(pauseInFullscreen: true);
        var events = new List<bool>();
        scheduler.PauseStateChanged += (_, paused) => events.Add(paused);

        Assert.False(scheduler.IsPaused);
        Assert.True(scheduler.UpdateFullscreenState(true));
        Assert.True(scheduler.IsPaused);
        Assert.False(scheduler.UpdateFullscreenState(true)); // no duplicate event
        Assert.True(scheduler.SetPauseInFullscreen(false));
        Assert.False(scheduler.IsPaused);
        Assert.Equal([true, false], events);
    }

    [Theory]
    [InlineData("Shell_TrayWnd", "explorer", 2, false, false)]      // Closing TaskMgr -> taskbar + QUNS_BUSY must NOT pause!
    [InlineData("WorkerW", "wallpaper64", 2, true, false)]          // Wallpaper Engine desktop layer must NOT pause!
    [InlineData("Chrome_WidgetWin_1", "chrome", 2, false, false)]   // Normal / maximized browser with QUNS_BUSY must NOT pause!
    [InlineData("UnrealWindow", "GameClient", 3, false, true)]      // Exclusive D3D fullscreen game (QUNS=3) MUST pause!
    [InlineData("UnityWndClass", "GameClient", 5, true, true)]      // Borderless fullscreen game covering monitor MUST pause!
    public void FullscreenRules_AvoidsFalsePausesOnDesktopAndPausesForRealGames(
        string cls, string proc, int quns, bool coversMonitor, bool expected)
    {
        var actual = FullscreenRules.ShouldTreatAsFullscreen(
            hasForegroundWindow: true,
            isOwnProcess: false,
            foregroundClassName: cls,
            foregroundProcessName: proc,
            qunsState: quns,
            foregroundCoversFullMonitor: coversMonitor);

        Assert.Equal(expected, actual);
    }

    [Fact]
    public void PauseReasonsComposeAndResumeOnce()
    {
        var scheduler = new AdaptivePollingScheduler();
        var events = new List<bool>();
        scheduler.PauseStateChanged += (_, paused) => events.Add(paused);
        scheduler.SetSessionLocked(true);
        scheduler.SetDisplayOff(true);
        scheduler.SetDisplayOff(true);
        scheduler.UpdateFullscreenState(true);
        scheduler.SetSessionLocked(false);
        scheduler.SetPauseInFullscreen(false);
        Assert.True(scheduler.IsPaused);
        scheduler.SetDisplayOff(false);
        Assert.False(scheduler.IsPaused);
        Assert.Equal([true, false], events);
    }
}
