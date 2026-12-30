using System.Diagnostics;
using DesktopWidgets.Core.Logging;

namespace DesktopWidgets.App.Services;

/// <summary>Opt-in, process-local comparison. No identifying data or pixel dumps.</summary>
internal sealed class BackdropDiagnostics(string mode)
{
    private long _start = Stopwatch.GetTimestamp();
    private int _requests, _attempts, _captures, _submits, _busySkips, _invalidated, _peakInFlight;
    private int _inFlight;
    private long _bytes;
    private double _captureMs, _queueMs, _writeMs;
    public bool Freeze => mode == "freeze";
    public bool CaptureOnly => mode == "capture";

    public static BackdropDiagnostics? Create()
    {
        var value = Environment.GetEnvironmentVariable("DESKTOPWIDGETS_PERF");
        return value is "measure" or "freeze" or "capture" ? new(value) : null;
    }

    public void Request(bool busy)
    {
        var elapsed = Stopwatch.GetElapsedTime(_start).TotalSeconds;
        if (elapsed >= 15)
        {
            AppLogger.Info(FormattableString.Invariant(
                $"BackdropPerf {mode} s={elapsed:F2} requests={_requests} attempts={_attempts} captured={_captures} submitted={_submits} busySkips={_busySkips} invalidated={_invalidated} peakInFlight={_peakInFlight} bytes={_bytes} captureMs={_captureMs:F2} queueMs={_queueMs:F2} writeMs={_writeMs:F2}"));
            _requests = _attempts = _captures = _submits = 0;
            _busySkips = _invalidated = 0;
            _peakInFlight = _inFlight;
            _bytes = 0;
            _captureMs = _queueMs = _writeMs = 0;
            _start = Stopwatch.GetTimestamp();
        }
        _requests++;
        if (busy) _busySkips++;
    }

    public void Acquired() => _peakInFlight = Math.Max(_peakInFlight, ++_inFlight);
    public void Released() => _inFlight--;

    public void Captured(long start, long end, bool valid, bool current)
    {
        _attempts++;
        if (valid) _captures++;
        if (!current) _invalidated++;
        _captureMs += Stopwatch.GetElapsedTime(start, end).TotalMilliseconds;
        _queueMs += Stopwatch.GetElapsedTime(end).TotalMilliseconds;
    }

    public void Submitted(long start, long bytes)
    {
        _submits++;
        _bytes += bytes;
        _writeMs += Stopwatch.GetElapsedTime(start).TotalMilliseconds;
    }
}
