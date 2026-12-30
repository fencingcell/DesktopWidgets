using System.Runtime.InteropServices;
using DesktopWidgets.Core.Logging;
using DesktopWidgets.Win32.Interop;

namespace DesktopWidgets.Win32.Input;

/// <summary>
/// Zero-UAC global keyboard shortcut listener using RegisterHotKey on a dedicated lightweight Win32 message thread.
/// </summary>
public sealed class GlobalHotkeyService : IDisposable
{
    private const int HotkeyId = 0x5350; // "SP"

    private readonly object _gate = new();
    private Thread? _thread;
    private uint _threadId;
    private bool _disposed;

    public event Action? HotkeyPressed;

    public bool TryRegister(string gesture, out string? errorReason)
    {
        errorReason = null;
        Unregister();

        if (!TryParseGesture(gesture, out var modifiers, out var vk))
        {
            errorReason = $"Unsupported shortcut format: {gesture}";
            return false;
        }

        lock (_gate)
        {
            if (_disposed) return false;

            using var ready = new ManualResetEventSlim(false);
            var registered = false;
            var lastError = 0;

            _thread = new Thread(() =>
            {
                _threadId = NativeMethods.GetCurrentThreadId();
                var ok = NativeMethods.RegisterHotKey(IntPtr.Zero, HotkeyId, modifiers | NativeMethods.MOD_NOREPEAT, vk);
                registered = ok;
                if (!ok)
                {
                    lastError = Marshal.GetLastWin32Error();
                    Volatile.Write(ref _threadId, 0);
                    ready.Set();
                    return;
                }

                ready.Set();
                try
                {
                    while (NativeMethods.GetMessage(out var msg, IntPtr.Zero, 0, 0) > 0)
                    {
                        if (msg.message == NativeMethods.WM_HOTKEY && msg.wParam.ToInt32() == HotkeyId)
                        {
                            ThreadPool.UnsafeQueueUserWorkItem(static state =>
                            {
                                var self = (GlobalHotkeyService)state!;
                                if (!self._disposed)
                                {
                                    self.HotkeyPressed?.Invoke();
                                }
                            }, this);
                        }
                    }
                }
                finally
                {
                    NativeMethods.UnregisterHotKey(IntPtr.Zero, HotkeyId);
                    Volatile.Write(ref _threadId, 0);
                }
            })
            {
                Name = "DesktopWidgets.GlobalHotkey",
                IsBackground = true
            };

            _thread.Start();
            ready.Wait(TimeSpan.FromSeconds(2));

            if (!registered)
            {
                _thread = null;
                errorReason = $"RegisterHotKey failed (Win32 error {lastError})";
                AppLogger.Warn($"GlobalHotkeyService could not register '{gesture}': {errorReason}");
                return false;
            }

            AppLogger.Info($"GlobalHotkeyService registered '{gesture}'.");
            return true;
        }
    }

    public void Unregister()
    {
        Thread? toJoin;
        lock (_gate)
        {
            toJoin = _thread;
            _thread = null;
            var tid = Volatile.Read(ref _threadId);
            if (tid != 0)
            {
                NativeMethods.PostThreadMessage(tid, NativeMethods.WM_QUIT, IntPtr.Zero, IntPtr.Zero);
            }
        }

        if (toJoin is not null && toJoin.IsAlive && toJoin != Thread.CurrentThread)
        {
            toJoin.Join(TimeSpan.FromMilliseconds(500));
        }
    }

    public static bool TryParseGesture(string? gesture, out uint modifiers, out uint virtualKey)
    {
        modifiers = 0;
        virtualKey = 0;
        if (string.IsNullOrWhiteSpace(gesture)) return false;

        var parts = gesture.Split('+', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (parts.Length < 2) return false;

        foreach (var raw in parts)
        {
            switch (raw.ToUpperInvariant())
            {
                case "ALT":
                    modifiers |= NativeMethods.MOD_ALT;
                    break;
                case "CTRL":
                case "CONTROL":
                    modifiers |= NativeMethods.MOD_CONTROL;
                    break;
                case "SHIFT":
                    modifiers |= NativeMethods.MOD_SHIFT;
                    break;
                case "WIN":
                case "WINDOWS":
                    modifiers |= NativeMethods.MOD_WIN;
                    break;
                default:
                    if (virtualKey != 0 || !TryMapVirtualKey(raw, out virtualKey))
                    {
                        return false;
                    }
                    break;
            }
        }

        return modifiers != 0 && virtualKey != 0;
    }

    private static bool TryMapVirtualKey(string token, out uint vk)
    {
        vk = 0;
        var upper = token.ToUpperInvariant();
        if (upper == "SPACE") { vk = 0x20; return true; }
        if (upper == "TAB") { vk = 0x09; return true; }
        if (upper is "OEM3" or "~" or "`") { vk = 0xC0; return true; }

        if (upper.Length == 1)
        {
            var ch = upper[0];
            if (ch is >= 'A' and <= 'Z' or >= '0' and <= '9')
            {
                vk = ch;
                return true;
            }
        }

        if (upper.StartsWith('F') && int.TryParse(upper[1..], out var fn) && fn is >= 1 and <= 12)
        {
            vk = (uint)(0x70 + (fn - 1));
            return true;
        }

        return false;
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        Unregister();
    }
}
