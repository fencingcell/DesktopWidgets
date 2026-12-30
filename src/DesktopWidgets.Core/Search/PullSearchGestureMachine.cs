using DesktopWidgets.Core.Config;

namespace DesktopWidgets.Core.Search;

/// <summary>
/// Pure deterministic state machine for Middle-Mouse-Button hold-and-pull-down search gesture.
/// Pure observation only: never suppresses any OS mouse button or cursor movement event,
/// eliminating win32k.sys stuck-button or cursor-freeze failure modes completely.
/// </summary>
public sealed class PullSearchGestureMachine
{
    public const double DeadzoneDp = 16.0;
    public const double DownwardSlopeRatio = 1.35;
    public const double HysteresisDp = 14.0;
    public const double MaxVisualTravelDp = 52.0;
    public const double DampingConstantDp = 72.0;

    private double _triggerDistanceDp;
    private PullGesturePhase _phase = PullGesturePhase.Idle;
    private double _anchorX;
    private double _anchorY;

    public PullSearchGestureMachine(double triggerDistanceDp = SearchConfig.DefaultTriggerDistancePx)
    {
        _triggerDistanceDp = ClampTriggerDistance(triggerDistanceDp);
    }

    public PullGesturePhase Phase => _phase;

    /// <summary>
    /// Fast-path guard read by the low-level mouse hook on WM_MOUSEMOVE.
    /// False in Idle and Passthrough so normal cursor motion incurs near-zero overhead.
    /// </summary>
    public bool IsTrackingActive => _phase is not (PullGesturePhase.Idle or PullGesturePhase.Passthrough);

    public void UpdateTriggerDistance(double triggerDistanceDp)
    {
        _triggerDistanceDp = ClampTriggerDistance(triggerDistanceDp);
    }

    public static double ComputeRubberBandOffset(double rawDyDp)
    {
        if (rawDyDp <= 0.0 || double.IsNaN(rawDyDp) || double.IsInfinity(rawDyDp))
        {
            return 0.0;
        }

        return MaxVisualTravelDp * (1.0 - 1.0 / (1.0 + rawDyDp / DampingConstantDp));
    }

    public PullGestureUpdate OnMiddleDown(double xDp, double yDp, Func<bool> canStartPull)
    {
        if (canStartPull())
        {
            _anchorX = xDp;
            _anchorY = yDp;
            _phase = PullGesturePhase.MiddleDown;
            return NoOp(_phase);
        }

        _phase = PullGesturePhase.Passthrough;
        return NoOp(_phase);
    }

    public PullGestureUpdate OnMove(double xDp, double yDp)
    {
        switch (_phase)
        {
            case PullGesturePhase.MiddleDown:
            {
                var dx = xDp - _anchorX;
                var dy = yDp - _anchorY;
                var dist = double.Hypot(dx, dy);
                if (dist <= DeadzoneDp)
                {
                    return NoOp(_phase);
                }

                if (dy > 0.0 && dy >= Math.Abs(dx) * DownwardSlopeRatio)
                {
                    var rawDy = Math.Max(0.0, dy - DeadzoneDp);
                    var armed = rawDy >= _triggerDistanceDp;
                    _phase = armed ? PullGesturePhase.ArmedToCommit : PullGesturePhase.Pulling;
                    var progress = Math.Clamp(rawDy / _triggerDistanceDp, 0.0, 1.4);
                    var visualOffset = ComputeRubberBandOffset(rawDy);
                    return new PullGestureUpdate(
                        PullGestureAction.PullUpdated,
                        _phase,
                        progress,
                        visualOffset,
                        armed,
                        SendCancelMode: true);
                }

                _phase = PullGesturePhase.Passthrough;
                return NoOp(_phase);
            }

            case PullGesturePhase.Pulling:
            case PullGesturePhase.ArmedToCommit:
            {
                var rawDy = Math.Max(0.0, (yDp - _anchorY) - DeadzoneDp);
                var disarmThreshold = Math.Max(0.0, _triggerDistanceDp - HysteresisDp);
                var armed = _phase == PullGesturePhase.ArmedToCommit
                    ? rawDy >= disarmThreshold
                    : rawDy >= _triggerDistanceDp;

                _phase = armed ? PullGesturePhase.ArmedToCommit : PullGesturePhase.Pulling;
                var progress = Math.Clamp(rawDy / _triggerDistanceDp, 0.0, 1.4);
                var visualOffset = ComputeRubberBandOffset(rawDy);
                return new PullGestureUpdate(
                    PullGestureAction.PullUpdated,
                    _phase,
                    progress,
                    visualOffset,
                    armed,
                    SendCancelMode: false);
            }

            default:
                return NoOp(_phase);
        }
    }

    public PullGestureUpdate OnMiddleUp()
    {
        switch (_phase)
        {
            case PullGesturePhase.ArmedToCommit:
                _phase = PullGesturePhase.Idle;
                return new PullGestureUpdate(
                    PullGestureAction.Commit,
                    PullGesturePhase.Idle,
                    0.0,
                    0.0,
                    IsArmed: true,
                    SendCancelMode: false);

            case PullGesturePhase.Pulling:
                _phase = PullGesturePhase.Idle;
                return new PullGestureUpdate(
                    PullGestureAction.Cancel,
                    PullGesturePhase.Idle,
                    0.0,
                    0.0,
                    IsArmed: false,
                    SendCancelMode: false);

            default:
                _phase = PullGesturePhase.Idle;
                return NoOp(PullGesturePhase.Idle);
        }
    }

    public PullGestureUpdate Reset()
    {
        var wasVisual = _phase is PullGesturePhase.Pulling or PullGesturePhase.ArmedToCommit;
        _phase = PullGesturePhase.Idle;
        return new PullGestureUpdate(
            wasVisual ? PullGestureAction.Cancel : PullGestureAction.None,
            PullGesturePhase.Idle,
            0.0,
            0.0,
            IsArmed: false,
            SendCancelMode: false);
    }

    private static PullGestureUpdate NoOp(PullGesturePhase phase) =>
        new(PullGestureAction.None, phase, 0.0, 0.0, IsArmed: false, SendCancelMode: false);

    private static double ClampTriggerDistance(double value) =>
        Math.Clamp(double.IsFinite(value) ? value : SearchConfig.DefaultTriggerDistancePx,
            SearchConfig.MinTriggerDistancePx,
            SearchConfig.MaxTriggerDistancePx);
}
