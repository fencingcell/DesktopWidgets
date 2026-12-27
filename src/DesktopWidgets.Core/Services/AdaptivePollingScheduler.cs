namespace DesktopWidgets.Core.Services;

public sealed class AdaptivePollingScheduler
{
    private bool _pauseEnabled;
    private bool _isFullscreenActive;

    public AdaptivePollingScheduler(bool pauseInFullscreen = true)
    {
        _pauseEnabled = pauseInFullscreen;
    }

    public bool PauseInFullscreen => _pauseEnabled;
    public bool IsFullscreenActive => _isFullscreenActive;
    public bool IsPaused => _pauseEnabled && _isFullscreenActive;

    public event EventHandler<bool>? PauseStateChanged;

    public bool UpdateFullscreenState(bool isFullscreenActive)
    {
        var prevPaused = IsPaused;
        _isFullscreenActive = isFullscreenActive;
        var nowPaused = IsPaused;

        if (prevPaused != nowPaused)
        {
            PauseStateChanged?.Invoke(this, nowPaused);
            return true;
        }

        return false;
    }

    public bool SetPauseInFullscreen(bool enabled)
    {
        var prevPaused = IsPaused;
        _pauseEnabled = enabled;
        var nowPaused = IsPaused;

        if (prevPaused != nowPaused)
        {
            PauseStateChanged?.Invoke(this, nowPaused);
            return true;
        }

        return false;
    }
}
