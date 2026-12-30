using DesktopWidgets.Core.Services;
using Xunit;

namespace DesktopWidgets.Tests;

public sealed class CaptureGateTests
{
    [Fact]
    public void FrameCannotBeOverwrittenWhileUiWaitsOrAfterInvalidation()
    {
        var gate = new CaptureGate();
        Assert.True(gate.TryBegin(out var old));
        for (int i = 0; i < 8; i++) Assert.False(gate.TryBegin(out _));
        gate.Invalidate();
        Assert.False(gate.IsCurrent(old));
        Assert.False(gate.TryBegin(out _));
        gate.End();
        Assert.True(gate.TryBegin(out var next));
        Assert.True(gate.IsCurrent(next));
        gate.End();
    }
}
