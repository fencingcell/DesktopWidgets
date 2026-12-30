namespace DesktopWidgets.Core.Services;

public sealed class AdaptivePollingScheduler
{
    private bool _pauseEnabled;
    private bool _isFullscreenActive;
    private bool _sessionLocked;
    private bool _displayOff;
    private volatile bool _paused;

    public AdaptivePollingScheduler(bool pauseInFullscreen = true)
    {
        _pauseEnabled = pauseInFullscreen;
    }

    public bool PauseInFullscreen => _pauseEnabled;
    public bool IsFullscreenActive => _isFullscreenActive;
    public bool IsPaused => _paused;

    public event EventHandler<bool>? PauseStateChanged;

    public bool UpdateFullscreenState(bool active) => Update(ref _isFullscreenActive, active);
    public bool SetPauseInFullscreen(bool enabled) => Update(ref _pauseEnabled, enabled);
    public bool SetDisplayOff(bool off) => Update(ref _displayOff, off);
    public bool SetSessionLocked(bool locked) => Update(ref _sessionLocked, locked);

    private bool Update(ref bool field, bool value)
    {
        field = value;
        var paused = _sessionLocked || _displayOff || (_pauseEnabled && _isFullscreenActive);
        if (paused == _paused) return false;
        _paused = paused;
        PauseStateChanged?.Invoke(this, paused);
        return true;
    }
}
