namespace DesktopWidgets.Core.Services;

/// <summary>Dispatcher-owned. Busy includes the time a frame is waiting for the UI.</summary>
public sealed class CaptureGate
{
    private long _generation;
    public bool Busy { get; private set; }

    public bool TryBegin(out long generation)
    {
        generation = _generation;
        if (Busy) return false;
        Busy = true;
        return true;
    }

    public void Invalidate() => _generation++;
    public bool IsCurrent(long generation) => Busy && generation == _generation;
    public void End() => Busy = false;
}
