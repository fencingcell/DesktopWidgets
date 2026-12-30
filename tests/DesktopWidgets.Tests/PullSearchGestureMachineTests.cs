using DesktopWidgets.Core.Search;
using Xunit;

namespace DesktopWidgets.Tests;

public sealed class PullSearchGestureMachineTests
{
    [Fact]
    public void MiddleButtonHoldAndPullDownPastThreshold_CommitsImmediatelyOnRelease()
    {
        var machine = new PullSearchGestureMachine(triggerDistanceDp: 84);

        var down = machine.OnMiddleDown(500, 200, () => true);
        Assert.Equal(PullGesturePhase.MiddleDown, down.Phase);
        Assert.Equal(PullGestureAction.None, down.Action);
        Assert.True(machine.IsTrackingActive);

        // Inside 16dp deadzone -> no UI update yet (normal middle-click stays untouched).
        var m0 = machine.OnMove(503, 214);
        Assert.Equal(PullGestureAction.None, m0.Action);
        Assert.Equal(PullGesturePhase.MiddleDown, m0.Phase);

        // Cross deadzone downward -> Pulling starts and emits SendCancelMode once.
        var m1 = machine.OnMove(504, 228);
        Assert.Equal(PullGestureAction.PullUpdated, m1.Action);
        Assert.Equal(PullGesturePhase.Pulling, m1.Phase);
        Assert.True(m1.SendCancelMode);
        Assert.False(m1.IsArmed);
        Assert.True(m1.VisualOffsetDp > 0);

        // Further move down -> no repeated SendCancelMode, visual offset increases.
        var m2 = machine.OnMove(505, 260);
        Assert.Equal(PullGesturePhase.Pulling, m2.Phase);
        Assert.False(m2.SendCancelMode);
        Assert.True(m2.VisualOffsetDp > m1.VisualOffsetDp);

        // Cross threshold: rawDy = (306 - 200) - 16 = 90 >= 84 -> ArmedToCommit.
        var m3 = machine.OnMove(506, 306);
        Assert.Equal(PullGestureAction.PullUpdated, m3.Action);
        Assert.Equal(PullGesturePhase.ArmedToCommit, m3.Phase);
        Assert.True(m3.IsArmed);
        Assert.True(m3.Progress >= 1.0);

        // Release middle button -> immediate Commit and return to Idle.
        var up = machine.OnMiddleUp();
        Assert.Equal(PullGestureAction.Commit, up.Action);
        Assert.Equal(PullGesturePhase.Idle, up.Phase);
        Assert.False(machine.IsTrackingActive);
    }

    [Fact]
    public void ShortMiddleClickWithoutDrag_ReturnsIdleWithNoAction()
    {
        var machine = new PullSearchGestureMachine();

        machine.OnMiddleDown(400, 300, () => true);
        machine.OnMove(402, 305); // within 16dp deadzone
        var up = machine.OnMiddleUp();

        Assert.Equal(PullGestureAction.None, up.Action);
        Assert.Equal(PullGesturePhase.Idle, up.Phase);
        Assert.False(machine.IsTrackingActive);
    }

    [Fact]
    public void HorizontalOrUpwardMiddleDrag_CancelsIntoPassthroughWithoutTriggering()
    {
        var machine = new PullSearchGestureMachine();

        machine.OnMiddleDown(500, 500, () => true);
        var horiz = machine.OnMove(540, 508);
        Assert.Equal(PullGesturePhase.Passthrough, horiz.Phase);
        Assert.Equal(PullGestureAction.None, horiz.Action);
        Assert.False(machine.IsTrackingActive);
        Assert.Equal(PullGestureAction.None, machine.OnMiddleUp().Action);

        machine.OnMiddleDown(500, 500, () => true);
        var up = machine.OnMove(500, 470);
        Assert.Equal(PullGesturePhase.Passthrough, up.Phase);
        Assert.Equal(PullGestureAction.None, machine.OnMiddleUp().Action);
    }

    [Fact]
    public void HysteresisAndPullBackCancel_PreventsThresholdFlickerAndCancelsCleanly()
    {
        var machine = new PullSearchGestureMachine(triggerDistanceDp: 84);

        machine.OnMiddleDown(500, 100, () => true);

        // rawDy = (202 - 100) - 16 = 86 >= 84 -> ArmedToCommit.
        var armed = machine.OnMove(500, 202);
        Assert.Equal(PullGesturePhase.ArmedToCommit, armed.Phase);
        Assert.True(armed.IsArmed);

        // Slight jitter upward to rawDy = 76 (>= 84 - 14 = 70) -> remains armed.
        var jitter = machine.OnMove(500, 192);
        Assert.Equal(PullGesturePhase.ArmedToCommit, jitter.Phase);
        Assert.True(jitter.IsArmed);

        // Pull back to rawDy = 68 (< 70) -> disarms back to Pulling.
        var disarmed = machine.OnMove(500, 184);
        Assert.Equal(PullGesturePhase.Pulling, disarmed.Phase);
        Assert.False(disarmed.IsArmed);

        // Release while disarmed -> Cancel.
        var cancel = machine.OnMiddleUp();
        Assert.Equal(PullGestureAction.Cancel, cancel.Action);
        Assert.Equal(PullGesturePhase.Idle, cancel.Phase);
    }

    [Fact]
    public void CanStartPullFalse_StaysPassthrough()
    {
        var machine = new PullSearchGestureMachine();

        var d = machine.OnMiddleDown(100, 100, () => false);
        Assert.Equal(PullGesturePhase.Passthrough, d.Phase);
        Assert.False(machine.IsTrackingActive);

        var move = machine.OnMove(100, 300);
        Assert.Equal(PullGesturePhase.Passthrough, move.Phase);
        Assert.Equal(PullGestureAction.None, move.Action);
        Assert.Equal(PullGesturePhase.Idle, machine.OnMiddleUp().Phase);
    }

    [Fact]
    public void RubberBandOffset_IsStrictlyMonotonicAndBounded()
    {
        Assert.Equal(0.0, PullSearchGestureMachine.ComputeRubberBandOffset(0));
        Assert.Equal(0.0, PullSearchGestureMachine.ComputeRubberBandOffset(-10));

        var prev = 0.0;
        foreach (var rawDy in new[] { 10.0, 30.0, 60.0, 84.0, 160.0, 500.0, 2000.0 })
        {
            var offset = PullSearchGestureMachine.ComputeRubberBandOffset(rawDy);
            Assert.True(offset > prev, $"Expected offset({rawDy})={offset} > {prev}");
            Assert.True(offset < PullSearchGestureMachine.MaxVisualTravelDp);
            prev = offset;
        }
    }

    [Fact]
    public void ResetMidPull_EmitsCancelAndReturnsIdle()
    {
        var machine = new PullSearchGestureMachine(triggerDistanceDp: 80);

        machine.OnMiddleDown(300, 100, () => true);
        machine.OnMove(300, 150);
        Assert.Equal(PullGesturePhase.Pulling, machine.Phase);

        var reset = machine.Reset();
        Assert.Equal(PullGestureAction.Cancel, reset.Action);
        Assert.Equal(PullGesturePhase.Idle, reset.Phase);
        Assert.False(machine.IsTrackingActive);
    }
}
