using DesktopWidgets.Core.Logging;
using DesktopWidgets.Win32.Interop;

namespace DesktopWidgets.Win32.Windowing;

/// <summary>
/// Watches Windows shell foreground/minimize events so desktop widgets remain visible
/// across Win+D (Show Desktop) on Windows 11 24H2/25H2, even when desktop icons are hidden.
/// </summary>
public sealed class DesktopPinGuard : IDisposable
{
    private readonly Action<Action> _dispatchToUi;
    private readonly object _gate = new();
    private readonly HashSet<IntPtr> _registeredHandles = [];
    private readonly NativeMethods.WinEventDelegate _foregroundDelegate;
    private readonly NativeMethods.WinEventDelegate _minimizeDelegate;
    private IntPtr _foregroundHook;
    private IntPtr _minimizeHook;
    private bool _disposed;

    public DesktopPinGuard(Action<Action> dispatchToUi)
    {
        _dispatchToUi = dispatchToUi;
        _foregroundDelegate = OnForegroundChanged;
        _minimizeDelegate = OnMinimizeStart;
    }

    public void Start()
    {
        if (_disposed || _foregroundHook != IntPtr.Zero) return;

        _foregroundHook = NativeMethods.SetWinEventHook(
            NativeMethods.EVENT_SYSTEM_FOREGROUND,
            NativeMethods.EVENT_SYSTEM_FOREGROUND,
            IntPtr.Zero,
            _foregroundDelegate,
            0,
            0,
            NativeMethods.WINEVENT_OUTOFCONTEXT);

        _minimizeHook = NativeMethods.SetWinEventHook(
            NativeMethods.EVENT_SYSTEM_MINIMIZESTART,
            NativeMethods.EVENT_SYSTEM_MINIMIZESTART,
            IntPtr.Zero,
            _minimizeDelegate,
            0,
            0,
            NativeMethods.WINEVENT_OUTOFCONTEXT);

        AppLogger.Info($"DesktopPinGuard hooks installed (fg={_foregroundHook != IntPtr.Zero}, min={_minimizeHook != IntPtr.Zero}).");
    }

    public void Register(IntPtr hwnd)
    {
        if (hwnd == IntPtr.Zero) return;
        lock (_gate)
        {
            _registeredHandles.Add(hwnd);
        }
    }

    public void Unregister(IntPtr hwnd)
    {
        lock (_gate)
        {
            _registeredHandles.Remove(hwnd);
        }
    }

    public IReadOnlyList<IntPtr> GetRegisteredHandles()
    {
        lock (_gate)
        {
            return _registeredHandles.ToList();
        }
    }

    public void ReassertAll()
    {
        var handles = GetRegisteredHandles();
        foreach (var hwnd in handles)
        {
            DesktopWindowHost.RestoreAndPinBottom(hwnd);
        }
    }

    private void OnForegroundChanged(
        IntPtr hWinEventHook,
        uint eventType,
        IntPtr hwnd,
        int idObject,
        int idChild,
        uint dwEventThread,
        uint dwmsEventTime)
    {
        if (_disposed || hwnd == IntPtr.Zero) return;

        var cls = NativeMethods.GetWindowClassName(hwnd);
        if (string.Equals(cls, "Progman", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(cls, "WorkerW", StringComparison.OrdinalIgnoreCase))
        {
            ScheduleRestoreBurst();
        }
    }

    private void OnMinimizeStart(
        IntPtr hWinEventHook,
        uint eventType,
        IntPtr hwnd,
        int idObject,
        int idChild,
        uint dwEventThread,
        uint dwmsEventTime)
    {
        if (_disposed || hwnd == IntPtr.Zero) return;

        bool isOurs;
        lock (_gate)
        {
            isOurs = _registeredHandles.Contains(hwnd);
        }

        if (isOurs)
        {
            ScheduleRestoreBurst();
        }
    }

    private void ScheduleRestoreBurst()
    {
        _dispatchToUi(ReassertAll);
        _ = Task.Run(async () =>
        {
            await Task.Delay(70).ConfigureAwait(false);
            if (!_disposed) _dispatchToUi(ReassertAll);
            await Task.Delay(160).ConfigureAwait(false);
            if (!_disposed) _dispatchToUi(ReassertAll);
        });
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;

        if (_foregroundHook != IntPtr.Zero)
        {
            NativeMethods.UnhookWinEvent(_foregroundHook);
            _foregroundHook = IntPtr.Zero;
        }
        if (_minimizeHook != IntPtr.Zero)
        {
            NativeMethods.UnhookWinEvent(_minimizeHook);
            _minimizeHook = IntPtr.Zero;
        }
    }
}
