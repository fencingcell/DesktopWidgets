using System.Diagnostics;
using System.Runtime.InteropServices;
using DesktopWidgets.Core.Logging;
using DesktopWidgets.Core.Search;
using DesktopWidgets.Win32.Interop;
using DesktopWidgets.Win32.Shell;

namespace DesktopWidgets.Win32.Input;

public readonly record struct MonitorBoundsDip(
    double Left,
    double Top,
    double Width,
    double Height,
    int WorkLeftPx = 0,
    int WorkTopPx = 0,
    int WorkWidthPx = 1920,
    int WorkHeightPx = 1080);

public readonly record struct PullGestureDispatchState(
    PullGestureAction Action,
    PullGesturePhase Phase,
    double Progress,
    double VisualOffsetDp,
    bool IsArmed,
    bool TriggeredOnDesktop,
    MonitorBoundsDip MonitorWorkDip,
    double MonitorDpiScale);

/// <summary>
/// Runs a pure-observation WH_MOUSE_LL hook on a dedicated lightweight Win32 message thread,
/// detecting Middle-Mouse-Button hold-and-pull-down gestures and outside clicks while Spotlight is open.
/// Never suppresses any OS mouse event, ensuring zero stuck button states and zero cursor stalls.
/// </summary>
public sealed class MouseChordGestureHook : IDisposable
{
    private sealed record HookSettings(
        bool AllowGlobalTrigger,
        int TriggerDistanceDp,
        HashSet<string> ExcludedProcesses);

    private static readonly HashSet<string> DesktopShellClasses = new(StringComparer.OrdinalIgnoreCase)
    {
        "Progman",
        "WorkerW",
        "SHELLDLL_DefView"
    };

    private static readonly HashSet<string> WallpaperProcesses = new(StringComparer.OrdinalIgnoreCase)
    {
        "wallpaper32",
        "wallpaper64",
        "webwallpaper32"
    };

    private readonly FullscreenDetector _fullscreenDetector;
    private readonly uint _currentPid = (uint)Environment.ProcessId;
    private readonly PullSearchGestureMachine _machine = new();
    private readonly NativeMethods.LowLevelMouseProc _hookProc;
    private readonly object _lifecycleGate = new();

    private volatile HookSettings _settings = new(false, 84, new HashSet<string>(StringComparer.OrdinalIgnoreCase));
    private volatile bool _suspended;
    private volatile bool _overlayOpen;
    private long _overlayHwndRaw;
    private long _overlayOpenedTickMs;
    private volatile bool _disposed;

    private Thread? _hookThread;
    private uint _hookThreadId;
    private IntPtr _hookHandle;
    private ManualResetEventSlim? _startedEvent;

    // Owned exclusively by the dedicated hook thread (zero lock contention in callback).
    private IntPtr _targetHwnd;
    private double _activeDpiScale = 1.0;
    private MonitorBoundsDip _activeMonitorWorkDip = new(0, 0, 1920, 1080);
    private bool _triggeredOnDesktop = true;

    // Coalescing slot for high-rate PullUpdated frames so WPF Dispatcher is never flooded.
    private PullGestureDispatchState _latestPullState;
    private int _pullDispatchQueued;

    public event Action<PullGestureDispatchState>? GestureUpdated;
    public event Action? OutsideClickDetected;

    public MouseChordGestureHook(FullscreenDetector fullscreenDetector)
    {
        _fullscreenDetector = fullscreenDetector;
        _hookProc = HookCallback;
    }

    public bool IsRunning => Volatile.Read(ref _hookThreadId) != 0;

    public void UpdateSettings(bool allowGlobalTrigger, int triggerDistanceDp, IReadOnlyCollection<string>? excludedProcesses)
    {
        var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (excludedProcesses is not null)
        {
            foreach (var p in excludedProcesses)
            {
                if (!string.IsNullOrWhiteSpace(p))
                {
                    set.Add(p.Trim());
                }
            }
        }

        _settings = new HookSettings(allowGlobalTrigger, triggerDistanceDp, set);
    }

    public void SetSuspended(bool suspended)
    {
        _suspended = suspended;
        if (suspended)
        {
            ResetGesture();
        }
    }

    public void SetOverlayOpen(bool isOpen, IntPtr overlayHwnd = default)
    {
        Volatile.Write(ref _overlayHwndRaw, isOpen ? overlayHwnd.ToInt64() : 0L);
        if (isOpen)
        {
            Volatile.Write(ref _overlayOpenedTickMs, Environment.TickCount64);
        }
        _overlayOpen = isOpen;
    }

    public void ResetGesture()
    {
        var tid = Volatile.Read(ref _hookThreadId);
        if (tid != 0)
        {
            NativeMethods.PostThreadMessage(tid, NativeMethods.WM_APP_GESTURE_RESET, IntPtr.Zero, IntPtr.Zero);
        }
    }

    public void Start()
    {
        lock (_lifecycleGate)
        {
            if (_disposed || _hookThread is not null) return;

            _startedEvent = new ManualResetEventSlim(false);
            _hookThread = new Thread(HookThreadMain)
            {
                Name = "DesktopWidgets.MouseHook",
                IsBackground = true,
                Priority = ThreadPriority.AboveNormal
            };
            _hookThread.Start();
            _startedEvent.Wait(TimeSpan.FromSeconds(2));
        }
    }

    public void Stop()
    {
        Thread? threadToJoin;
        lock (_lifecycleGate)
        {
            threadToJoin = _hookThread;
            _hookThread = null;
            var tid = Volatile.Read(ref _hookThreadId);
            if (tid != 0)
            {
                NativeMethods.PostThreadMessage(tid, NativeMethods.WM_QUIT, IntPtr.Zero, IntPtr.Zero);
            }
        }

        if (threadToJoin is not null && threadToJoin.IsAlive && threadToJoin != Thread.CurrentThread)
        {
            threadToJoin.Join(TimeSpan.FromMilliseconds(800));
        }

        lock (_lifecycleGate)
        {
            _startedEvent?.Dispose();
            _startedEvent = null;
        }
    }

    public static (MonitorBoundsDip WorkAreaDip, double DpiScale, bool CursorOnDesktop) QueryCursorContext()
    {
        if (!NativeMethods.GetCursorPos(out var pt))
        {
            return (new MonitorBoundsDip(0, 0, 1920, 1080), 1.0, true);
        }

        var (workDip, dpiScale) = GetMonitorWorkAreaDip(pt);
        var hwnd = NativeMethods.WindowFromPoint(pt);
        var onDesktop = IsDesktopBlankAreaWindow(hwnd, (uint)Environment.ProcessId);
        return (workDip, dpiScale, onDesktop);
    }

    private void HookThreadMain()
    {
        _hookThreadId = NativeMethods.GetCurrentThreadId();
        IntPtr hook = IntPtr.Zero;
        try
        {
            var module = NativeMethods.GetModuleHandle(null);
            hook = NativeMethods.SetWindowsHookEx(NativeMethods.WH_MOUSE_LL, _hookProc, module, 0);
            _hookHandle = hook;
            if (hook == IntPtr.Zero)
            {
                AppLogger.Warn($"MouseChordGestureHook installation failed (Win32 error {Marshal.GetLastWin32Error()}).");
                return;
            }

            AppLogger.Info("MouseChordGestureHook (Middle-Button Pull) installed on dedicated Win32 message thread.");
            _startedEvent?.Set();

            while (NativeMethods.GetMessage(out var msg, IntPtr.Zero, 0, 0) > 0)
            {
                if (msg.message == NativeMethods.WM_APP_GESTURE_RESET)
                {
                    var reset = _machine.Reset();
                    _targetHwnd = IntPtr.Zero;
                    if (reset.Action == PullGestureAction.Cancel)
                    {
                        EmitImmediate(reset);
                    }
                    continue;
                }

                NativeMethods.TranslateMessage(ref msg);
                NativeMethods.DispatchMessage(ref msg);
            }
        }
        catch (Exception ex)
        {
            AppLogger.Error("MouseChordGestureHook thread terminated unexpectedly", ex);
        }
        finally
        {
            if (hook != IntPtr.Zero)
            {
                NativeMethods.UnhookWindowsHookEx(hook);
            }
            _hookHandle = IntPtr.Zero;
            Volatile.Write(ref _hookThreadId, 0);
            _startedEvent?.Set();
        }
    }

    private unsafe IntPtr HookCallback(int nCode, IntPtr wParam, IntPtr lParam)
    {
        if (nCode < 0 || lParam == IntPtr.Zero)
        {
            return NativeMethods.CallNextHookEx(_hookHandle, nCode, wParam, lParam);
        }

        var msg = unchecked((int)wParam.ToInt64());

        // Hot path: 99.9%+ of cursor moves exit in 1 branch without reading structs or calling Win32 APIs.
        if (msg == NativeMethods.WM_MOUSEMOVE)
        {
            if (!_machine.IsTrackingActive)
            {
                return NativeMethods.CallNextHookEx(_hookHandle, nCode, wParam, lParam);
            }

            var moveInfo = *(NativeMethods.MSLLHOOKSTRUCT*)lParam;
            if ((moveInfo.flags & (NativeMethods.LLMHF_INJECTED | NativeMethods.LLMHF_LOWER_IL_INJECTED)) == 0)
            {
                var dpi = _activeDpiScale > 0.1 ? _activeDpiScale : 1.0;
                var update = _machine.OnMove(moveInfo.pt.X / dpi, moveInfo.pt.Y / dpi);
                DispatchMachineUpdate(update);
            }

            return NativeMethods.CallNextHookEx(_hookHandle, nCode, wParam, lParam);
        }

        // When Spotlight is open, any Left/Right/Middle click outside its bounds dismisses it immediately.
        if (msg is NativeMethods.WM_LBUTTONDOWN or NativeMethods.WM_RBUTTONDOWN)
        {
            if (_overlayOpen)
            {
                var clickInfo = *(NativeMethods.MSLLHOOKSTRUCT*)lParam;
                if ((clickInfo.flags & (NativeMethods.LLMHF_INJECTED | NativeMethods.LLMHF_LOWER_IL_INJECTED)) == 0)
                {
                    CheckAndEmitOutsideClick(clickInfo.pt);
                }
            }
            return NativeMethods.CallNextHookEx(_hookHandle, nCode, wParam, lParam);
        }

        if (msg == NativeMethods.WM_MBUTTONDOWN)
        {
            var info = *(NativeMethods.MSLLHOOKSTRUCT*)lParam;
            if ((info.flags & (NativeMethods.LLMHF_INJECTED | NativeMethods.LLMHF_LOWER_IL_INJECTED)) == 0)
            {
                if (_overlayOpen)
                {
                    CheckAndEmitOutsideClick(info.pt);
                }
                else if (!_suspended)
                {
                    var cfg = _settings;
                    _machine.UpdateTriggerDistance(cfg.TriggerDistanceDp);

                    var (workDip, dpiScale) = GetMonitorWorkAreaDip(info.pt);
                    _activeMonitorWorkDip = workDip;
                    _activeDpiScale = dpiScale;

                    var scale = dpiScale > 0.1 ? dpiScale : 1.0;
                    var update = _machine.OnMiddleDown(
                        info.pt.X / scale,
                        info.pt.Y / scale,
                        () => EvaluateCanStartPull(info.pt, cfg));
                    DispatchMachineUpdate(update);
                }
            }

            return NativeMethods.CallNextHookEx(_hookHandle, nCode, wParam, lParam);
        }

        if (msg == NativeMethods.WM_MBUTTONUP)
        {
            var info = *(NativeMethods.MSLLHOOKSTRUCT*)lParam;
            if ((info.flags & (NativeMethods.LLMHF_INJECTED | NativeMethods.LLMHF_LOWER_IL_INJECTED)) == 0)
            {
                var update = _machine.OnMiddleUp();
                _targetHwnd = IntPtr.Zero;
                DispatchMachineUpdate(update);
            }

            return NativeMethods.CallNextHookEx(_hookHandle, nCode, wParam, lParam);
        }

        return NativeMethods.CallNextHookEx(_hookHandle, nCode, wParam, lParam);
    }

    private void DispatchMachineUpdate(PullGestureUpdate update)
    {
        if (update.SendCancelMode && _targetHwnd != IntPtr.Zero)
        {
            NativeMethods.PostMessage(_targetHwnd, NativeMethods.WM_CANCELMODE, IntPtr.Zero, IntPtr.Zero);
        }

        if (update.Action == PullGestureAction.PullUpdated)
        {
            EmitCoalescedPull(update);
        }
        else if (update.Action is PullGestureAction.Commit or PullGestureAction.Cancel)
        {
            EmitImmediate(update);
        }
    }

    private bool EvaluateCanStartPull(NativeMethods.POINT pt, HookSettings cfg)
    {
        if (_suspended || _overlayOpen) return false;

        var hwnd = NativeMethods.WindowFromPoint(pt);
        _targetHwnd = hwnd;

        // Never hijack interactions on DesktopWidgets' own cards or settings window.
        if (IsOwnProcessWindow(hwnd, _currentPid))
        {
            return false;
        }

        var onDesktop = IsDesktopBlankAreaWindow(hwnd, _currentPid);
        _triggeredOnDesktop = onDesktop;

        if (!cfg.AllowGlobalTrigger)
        {
            return onDesktop;
        }

        if (onDesktop)
        {
            return true;
        }

        // Global mode over a regular window: respect fullscreen games and excluded process list.
        if (_fullscreenDetector.IsFullscreenActive())
        {
            return false;
        }

        if (cfg.ExcludedProcesses.Count > 0)
        {
            var procName = TryGetWindowProcessName(hwnd);
            if (!string.IsNullOrWhiteSpace(procName) && cfg.ExcludedProcesses.Contains(procName))
            {
                return false;
            }
        }

        return true;
    }

    private void CheckAndEmitOutsideClick(NativeMethods.POINT pt)
    {
        var hwndRaw = Volatile.Read(ref _overlayHwndRaw);
        if (hwndRaw == 0) return;

        var openedAt = Volatile.Read(ref _overlayOpenedTickMs);
        if (Environment.TickCount64 - openedAt < 120) return;

        var overlayHwnd = new IntPtr(hwndRaw);
        if (NativeMethods.GetWindowRect(overlayHwnd, out var rect))
        {
            var inside = pt.X >= rect.Left && pt.X < rect.Right &&
                         pt.Y >= rect.Top && pt.Y < rect.Bottom;
            if (inside) return;
        }

        ThreadPool.UnsafeQueueUserWorkItem(static state =>
        {
            var self = (MouseChordGestureHook)state!;
            if (!self._disposed)
            {
                self.OutsideClickDetected?.Invoke();
            }
        }, this);
    }

    private void EmitCoalescedPull(PullGestureUpdate update)
    {
        _latestPullState = BuildDispatchState(update);
        if (Interlocked.Exchange(ref _pullDispatchQueued, 1) == 0)
        {
            ThreadPool.UnsafeQueueUserWorkItem(static state =>
            {
                var self = (MouseChordGestureHook)state!;
                Interlocked.Exchange(ref self._pullDispatchQueued, 0);
                if (!self._disposed)
                {
                    self.GestureUpdated?.Invoke(self._latestPullState);
                }
            }, this);
        }
    }

    private void EmitImmediate(PullGestureUpdate update)
    {
        var snapshot = BuildDispatchState(update);
        ThreadPool.UnsafeQueueUserWorkItem(static state =>
        {
            var (self, payload) = ((MouseChordGestureHook, PullGestureDispatchState))state!;
            if (!self._disposed)
            {
                self.GestureUpdated?.Invoke(payload);
            }
        }, (this, snapshot));
    }

    private PullGestureDispatchState BuildDispatchState(PullGestureUpdate update) =>
        new(
            update.Action,
            update.Phase,
            update.Progress,
            update.VisualOffsetDp,
            update.IsArmed,
            _triggeredOnDesktop,
            _activeMonitorWorkDip,
            _activeDpiScale);

    private static bool IsOwnProcessWindow(IntPtr hwnd, uint currentPid)
    {
        if (hwnd == IntPtr.Zero) return false;
        NativeMethods.GetWindowThreadProcessId(hwnd, out var pid);
        return pid == currentPid;
    }

    public static bool IsDesktopBlankAreaWindow(IntPtr hwnd, uint currentPid)
    {
        if (hwnd == IntPtr.Zero) return true;
        if (IsOwnProcessWindow(hwnd, currentPid)) return false;

        var cls = NativeMethods.GetWindowClassName(hwnd);
        if (DesktopShellClasses.Contains(cls))
        {
            return true;
        }

        var root = NativeMethods.GetAncestor(hwnd, NativeMethods.GA_ROOT);
        var rootCls = root != IntPtr.Zero ? NativeMethods.GetWindowClassName(root) : string.Empty;
        if (DesktopShellClasses.Contains(rootCls))
        {
            return true;
        }

        var procName = TryGetWindowProcessName(root != IntPtr.Zero ? root : hwnd);
        if (!string.IsNullOrWhiteSpace(procName) && WallpaperProcesses.Contains(procName))
        {
            return true;
        }

        return false;
    }

    private static string? TryGetWindowProcessName(IntPtr hwnd)
    {
        if (hwnd == IntPtr.Zero) return null;
        NativeMethods.GetWindowThreadProcessId(hwnd, out var pid);
        if (pid == 0) return null;
        try
        {
            using var proc = Process.GetProcessById((int)pid);
            return proc.ProcessName;
        }
        catch
        {
            return null;
        }
    }

    private static (MonitorBoundsDip WorkDip, double DpiScale) GetMonitorWorkAreaDip(NativeMethods.POINT pt)
    {
        var hMonitor = NativeMethods.MonitorFromPoint(pt, NativeMethods.MONITOR_DEFAULTTONEAREST);
        if (hMonitor == IntPtr.Zero)
        {
            return (new MonitorBoundsDip(0, 0, 1920, 1080), 1.0);
        }

        double dpiScale = 1.0;
        try
        {
            if (NativeMethods.GetDpiForMonitor(hMonitor, NativeMethods.MDT_EFFECTIVE_DPI, out var dpiX, out _) == 0 &&
                dpiX >= 48 && dpiX <= 480)
            {
                dpiScale = dpiX / 96.0;
            }
        }
        catch { }

        var info = new NativeMethods.MONITORINFO { cbSize = Marshal.SizeOf<NativeMethods.MONITORINFO>() };
        if (!NativeMethods.GetMonitorInfo(hMonitor, ref info))
        {
            return (new MonitorBoundsDip(0, 0, 1920 / dpiScale, 1080 / dpiScale), dpiScale);
        }

        var rc = info.rcWork;
        var widthPx = Math.Max(320, rc.Right - rc.Left);
        var heightPx = Math.Max(240, rc.Bottom - rc.Top);
        return (
            new MonitorBoundsDip(
                rc.Left / dpiScale,
                rc.Top / dpiScale,
                Math.Max(320, widthPx / dpiScale),
                Math.Max(240, heightPx / dpiScale),
                rc.Left,
                rc.Top,
                widthPx,
                heightPx),
            dpiScale);
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        Stop();
    }
}
