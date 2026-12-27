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
}
