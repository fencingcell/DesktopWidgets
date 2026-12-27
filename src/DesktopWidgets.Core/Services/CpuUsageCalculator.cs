namespace DesktopWidgets.Core.Services;

public sealed class CpuUsageCalculator
{
    private bool _hasBaseline;
    private ulong _prevIdle;
    private ulong _prevKernel;
    private ulong _prevUser;

    public double Update(ulong idleTicks, ulong kernelTicks, ulong userTicks)
    {
        if (!_hasBaseline)
        {
            _prevIdle = idleTicks;
            _prevKernel = kernelTicks;
            _prevUser = userTicks;
            _hasBaseline = true;
            return 0.0;
        }

        if (idleTicks < _prevIdle || kernelTicks < _prevKernel || userTicks < _prevUser)
        {
            _prevIdle = idleTicks;
            _prevKernel = kernelTicks;
            _prevUser = userTicks;
            return 0.0;
        }

        var idleDelta = idleTicks - _prevIdle;
        var kernelDelta = kernelTicks - _prevKernel;
        var userDelta = userTicks - _prevUser;

        _prevIdle = idleTicks;
        _prevKernel = kernelTicks;
        _prevUser = userTicks;

        // Windows GetSystemTimes kernel time includes idle time.
        var totalDelta = kernelDelta + userDelta;
        if (totalDelta == 0)
        {
            return 0.0;
        }

        var busyDelta = totalDelta > idleDelta ? totalDelta - idleDelta : 0UL;
        var percent = (double)busyDelta / totalDelta * 100.0;
        return Math.Clamp(Math.Round(percent, 1), 0.0, 100.0);
    }

    public void Reset() => _hasBaseline = false;
}
