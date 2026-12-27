namespace DesktopWidgets.Core.Services;

public sealed class NetworkSpeedCalculator
{
    private readonly double _smoothingAlpha;
    private bool _hasBaseline;
    private long _prevRxBytes;
    private long _prevTxBytes;
    private DateTimeOffset _prevTimestamp;
    private double _smoothedRx;
    private double _smoothedTx;

    public NetworkSpeedCalculator(double smoothingAlpha = 0.55)
    {
        _smoothingAlpha = Math.Clamp(smoothingAlpha, 0.1, 1.0);
    }

    public (double DownloadBytesPerSec, double UploadBytesPerSec) Update(
        long totalReceivedBytes,
        long totalSentBytes,
        DateTimeOffset timestampUtc)
    {
        if (!_hasBaseline)
        {
            _prevRxBytes = totalReceivedBytes;
            _prevTxBytes = totalSentBytes;
            _prevTimestamp = timestampUtc;
            _hasBaseline = true;
            return (0.0, 0.0);
        }

        var elapsedSeconds = (timestampUtc - _prevTimestamp).TotalSeconds;
        var rxDelta = totalReceivedBytes - _prevRxBytes;
        var txDelta = totalSentBytes - _prevTxBytes;

        _prevRxBytes = totalReceivedBytes;
        _prevTxBytes = totalSentBytes;
        _prevTimestamp = timestampUtc;

        if (elapsedSeconds <= 0.05 || rxDelta < 0 || txDelta < 0)
        {
            return (_smoothedRx, _smoothedTx);
        }

        var rawRx = rxDelta / elapsedSeconds;
        var rawTx = txDelta / elapsedSeconds;

        _smoothedRx = _smoothedRx <= 0.0 ? rawRx : (_smoothingAlpha * rawRx) + ((1.0 - _smoothingAlpha) * _smoothedRx);
        _smoothedTx = _smoothedTx <= 0.0 ? rawTx : (_smoothingAlpha * rawTx) + ((1.0 - _smoothingAlpha) * _smoothedTx);

        if (_smoothedRx < 1.0) _smoothedRx = 0.0;
        if (_smoothedTx < 1.0) _smoothedTx = 0.0;

        return (_smoothedRx, _smoothedTx);
    }

    public void Reset()
    {
        _hasBaseline = false;
        _smoothedRx = 0.0;
        _smoothedTx = 0.0;
    }

    public static string FormatRate(double bytesPerSec)
    {
        if (double.IsNaN(bytesPerSec) || double.IsInfinity(bytesPerSec) || bytesPerSec <= 0)
        {
            return "0 B/s";
        }

        const double kb = 1024.0;
        const double mb = kb * 1024.0;
        const double gb = mb * 1024.0;

        if (bytesPerSec >= gb)
        {
            return $"{bytesPerSec / gb:0.00} GB/s";
        }
        if (bytesPerSec >= mb)
        {
            return bytesPerSec >= 100 * mb
                ? $"{bytesPerSec / mb:0} MB/s"
                : $"{bytesPerSec / mb:0.0} MB/s";
        }
        if (bytesPerSec >= kb)
        {
            return bytesPerSec >= 100 * kb
                ? $"{bytesPerSec / kb:0} KB/s"
                : $"{bytesPerSec / kb:0.0} KB/s";
        }

        return $"{bytesPerSec:0} B/s";
    }
}
