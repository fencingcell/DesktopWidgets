namespace DesktopWidgets.Core.Services;

public static class AudioVolumeMath
{
    public static (int NewPercent, bool NewMuted) ApplyWheelStep(
        int currentPercent,
        bool isMuted,
        int wheelDelta,
        int stepPercent = 2)
    {
        var clamped = Math.Clamp(currentPercent, 0, 100);
        if (wheelDelta == 0)
        {
            return (clamped, isMuted);
        }

        var notches = wheelDelta > 0
            ? Math.Max(1, wheelDelta / 120)
            : -Math.Max(1, (-wheelDelta) / 120);

        var next = Math.Clamp(clamped + notches * Math.Max(1, stepPercent), 0, 100);
        var nextMuted = isMuted && wheelDelta < 0;
        return (next, nextMuted);
    }
}
