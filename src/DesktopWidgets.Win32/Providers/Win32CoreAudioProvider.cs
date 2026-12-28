using System.Collections.Concurrent;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using DesktopWidgets.Core.Logging;
using DesktopWidgets.Core.Models;
using DesktopWidgets.Core.Providers;
using DesktopWidgets.Core.Services;
using DesktopWidgets.Win32.Interop;

namespace DesktopWidgets.Win32.Providers;

public sealed class Win32CoreAudioProvider : IAudioControlProvider
{
    private const uint ProcessQueryLimitedInformation = 0x1000;

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr OpenProcess(uint dwDesiredAccess, bool bInheritHandle, uint dwProcessId);

    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern bool QueryFullProcessImageName(IntPtr hProcess, uint dwFlags, StringBuilder lpExeName, ref uint lpdwSize);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool CloseHandle(IntPtr hObject);

    private sealed class NotificationBridge(Win32CoreAudioProvider owner) : IMMNotificationClient, IAudioEndpointVolumeCallback
    {
        public int OnDeviceStateChanged(string pwstrDeviceId, uint dwNewState)
        {
            owner.ScheduleRefresh(endpointsDirty: true, delayMs: 50);
            return 0;
        }

        public int OnDeviceAdded(string pwstrDeviceId)
        {
            owner.ScheduleRefresh(endpointsDirty: true, delayMs: 50);
            return 0;
        }

        public int OnDeviceRemoved(string pwstrDeviceId)
        {
            owner.ScheduleRefresh(endpointsDirty: true, delayMs: 50);
            return 0;
        }

        public int OnDefaultDeviceChanged(EDataFlow flow, ERole role, string? pwstrDefaultDeviceId)
        {
            if (role is ERole.Multimedia or ERole.Console or ERole.Communications)
            {
                owner.ScheduleRefresh(endpointsDirty: true, delayMs: 40);
            }
            return 0;
        }

        public int OnPropertyValueChanged(string pwstrDeviceId, PropertyKey key)
        {
            if (key.fmtid == CoreAudioGuids.PkeyDeviceFriendlyName.fmtid && key.pid == CoreAudioGuids.PkeyDeviceFriendlyName.pid)
            {
                owner.ScheduleRefresh(endpointsDirty: true, delayMs: 80);
            }
            return 0;
        }

        public int OnNotify(IntPtr pNotifyData)
        {
            owner.ScheduleRefresh(endpointsDirty: false, delayMs: 25);
            return 0;
        }
    }

    private readonly object _comLock = new();
    private readonly ConcurrentDictionary<string, string> _exeDescriptionCache = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<string, int> _pendingAppVolumes = new(StringComparer.OrdinalIgnoreCase);
    private readonly NotificationBridge _bridge;
    private readonly Timer _debounceTimer;
    private int _pendingMasterVolume = -1;
    private int _masterVolumeFlushRunning;
    private int _appVolumeFlushRunning;

    private IMMDeviceEnumerator? _enumerator;
    private IMMDevice? _activeRenderDevice;
    private IAudioEndpointVolume? _renderVolume;
    private IMMDevice? _activeCaptureDevice;
    private IAudioEndpointVolume? _captureVolume;

    private string _systemSoundsLabel = "System Sounds";
    private AudioStateSnapshot _current = AudioStateSnapshot.Empty;
    private int _endpointsDirty = 1;
    private int _includeSessions;
    private int _disposed;

    public event EventHandler<AudioStateSnapshot>? StateChanged;
    public AudioStateSnapshot Current => _current;

    public Win32CoreAudioProvider()
    {
        _bridge = new NotificationBridge(this);
        _debounceTimer = new Timer(_ => RunDebouncedRefresh(), null, Timeout.Infinite, Timeout.Infinite);
    }

    public void Initialize(string systemSoundsLabel)
    {
        _systemSoundsLabel = string.IsNullOrWhiteSpace(systemSoundsLabel) ? "System Sounds" : systemSoundsLabel;

        lock (_comLock)
        {
            if (_disposed != 0 || _enumerator is not null) return;

            try
            {
                var enumType = Type.GetTypeFromCLSID(CoreAudioGuids.ClsidMMDeviceEnumerator);
                if (enumType is null)
                {
                    AppLogger.Warn("CoreAudio CLSID_MMDeviceEnumerator could not be resolved.");
                    return;
                }

                _enumerator = (IMMDeviceEnumerator?)Activator.CreateInstance(enumType);
                if (_enumerator is null) return;

                _enumerator.RegisterEndpointNotificationCallback(_bridge);
                RebindDefaultEndpointsLocked();
                RebuildSnapshotLocked(includeSessions: false);
                AppLogger.Info($"Win32CoreAudioProvider initialized. Active output: '{_current.ActiveDeviceShortName}', devices={_current.OutputDevices.Count}.");
            }
            catch (Exception ex)
            {
                AppLogger.Warn($"Win32CoreAudioProvider initialization failed: {ex.Message}");
            }
        }
    }

    public void SetSystemSoundsLabel(string systemSoundsLabel)
    {
        if (string.IsNullOrWhiteSpace(systemSoundsLabel)) return;
        _systemSoundsLabel = systemSoundsLabel;
        if (Volatile.Read(ref _includeSessions) == 1)
        {
            RefreshAll(includeSessions: true);
        }
    }

    public void RefreshAll(bool includeSessions)
    {
        Volatile.Write(ref _includeSessions, includeSessions ? 1 : 0);
        if (_disposed != 0) return;

        _ = Task.Run(() =>
        {
            AudioStateSnapshot? updated = null;
            lock (_comLock)
            {
                if (_disposed != 0 || _enumerator is null) return;
                if (Interlocked.Exchange(ref _endpointsDirty, 0) == 1)
                {
                    RebindDefaultEndpointsLocked();
                }
                updated = RebuildSnapshotLocked(includeSessions);
            }
            if (updated is not null)
            {
                StateChanged?.Invoke(this, updated);
            }
        });
    }

    public void SetMasterVolume(int percent)
    {
        Volatile.Write(ref _pendingMasterVolume, Math.Clamp(percent, 0, 100));
        if (Interlocked.CompareExchange(ref _masterVolumeFlushRunning, 1, 0) != 0)
        {
            return;
        }

        _ = Task.Run(() =>
        {
            try
            {
                while (_disposed == 0)
                {
                    var next = Interlocked.Exchange(ref _pendingMasterVolume, -1);
                    if (next < 0) break;

                    lock (_comLock)
                    {
                        if (_disposed != 0 || _renderVolume is null) break;
                        try
                        {
                            var ctx = Guid.Empty;
                            _renderVolume.SetMasterVolumeLevelScalar(next / 100.0f, ref ctx);
                        }
                        catch (Exception ex)
                        {
                            AppLogger.Warn($"SetMasterVolume failed: {ex.Message}");
                        }
                    }
                }
            }
            finally
            {
                Interlocked.Exchange(ref _masterVolumeFlushRunning, 0);
                if (_disposed == 0 && Volatile.Read(ref _pendingMasterVolume) >= 0)
                {
                    var retryVal = Interlocked.Exchange(ref _pendingMasterVolume, -1);
                    if (retryVal >= 0) SetMasterVolume(retryVal);
                }
            }
        });
    }

    public void SetMasterMute(bool muted)
    {
        _ = Task.Run(() =>
        {
            lock (_comLock)
            {
                if (_disposed != 0 || _renderVolume is null) return;
                try
                {
                    var ctx = Guid.Empty;
                    _renderVolume.SetMute(muted, ref ctx);
                }
                catch (Exception ex)
                {
                    AppLogger.Warn($"SetMasterMute failed: {ex.Message}");
                }
            }
        });
    }

    public void ToggleMasterMute()
    {
        _ = Task.Run(() =>
        {
            lock (_comLock)
            {
                if (_disposed != 0 || _renderVolume is null) return;
                try
                {
                    if (_renderVolume.GetMute(out var muted) == 0)
                    {
                        var ctx = Guid.Empty;
                        _renderVolume.SetMute(!muted, ref ctx);
                    }
                }
                catch (Exception ex)
                {
                    AppLogger.Warn($"ToggleMasterMute failed: {ex.Message}");
                }
            }
        });
    }

    public void ToggleMicrophoneMute()
    {
        _ = Task.Run(() =>
        {
            AudioStateSnapshot? updated = null;
            lock (_comLock)
            {
                if (_disposed != 0 || _captureVolume is null) return;
                try
                {
                    if (_captureVolume.GetMute(out var muted) == 0)
                    {
                        var ctx = Guid.Empty;
                        _captureVolume.SetMute(!muted, ref ctx);
                        updated = RebuildSnapshotLocked(Volatile.Read(ref _includeSessions) == 1);
                    }
                }
                catch (Exception ex)
                {
                    AppLogger.Warn($"ToggleMicrophoneMute failed: {ex.Message}");
                }
            }
            if (updated is not null)
            {
                StateChanged?.Invoke(this, updated);
            }
        });
    }

    public void SwitchOutputDevice(string deviceId)
    {
        if (string.IsNullOrWhiteSpace(deviceId)) return;

        _ = Task.Run(() =>
        {
            AudioStateSnapshot? updated = null;
            lock (_comLock)
            {
                if (_disposed != 0 || _enumerator is null) return;

                IPolicyConfig? policy = null;
                try
                {
                    var policyType = Type.GetTypeFromCLSID(CoreAudioGuids.ClsidPolicyConfigClient);
                    if (policyType is null) return;

                    policy = (IPolicyConfig?)Activator.CreateInstance(policyType);
                    if (policy is null) return;

                    policy.SetDefaultEndpoint(deviceId, ERole.Console);
                    policy.SetDefaultEndpoint(deviceId, ERole.Multimedia);
                    policy.SetDefaultEndpoint(deviceId, ERole.Communications);

                    RebindDefaultEndpointsLocked();
                    updated = RebuildSnapshotLocked(Volatile.Read(ref _includeSessions) == 1);
                }
                catch (Exception ex)
                {
                    AppLogger.Warn($"SwitchOutputDevice failed for '{deviceId}': {ex.Message}");
                }
                finally
                {
                    ReleaseCom(policy);
                }
            }

            if (updated is not null)
            {
                StateChanged?.Invoke(this, updated);
            }
        });
    }

    public void SetAppGroupVolume(string groupKey, int percent)
    {
        if (string.IsNullOrWhiteSpace(groupKey)) return;
        _pendingAppVolumes[groupKey] = Math.Clamp(percent, 0, 100);
        if (Interlocked.CompareExchange(ref _appVolumeFlushRunning, 1, 0) != 0)
        {
            return;
        }

        _ = Task.Run(() =>
        {
            try
            {
                while (_disposed == 0 && !_pendingAppVolumes.IsEmpty)
                {
                    foreach (var key in _pendingAppVolumes.Keys.ToList())
                    {
                        if (!_pendingAppVolumes.TryRemove(key, out var targetPercent)) continue;
                        var scalar = targetPercent / 100.0f;
                        lock (_comLock)
                        {
                            if (_disposed != 0 || _activeRenderDevice is null) break;
                            ApplyToSessionGroupLocked(key, vol =>
                            {
                                var ctx = Guid.Empty;
                                vol.SetMasterVolume(scalar, ref ctx);
                            });
                        }
                    }
                }
            }
            finally
            {
                Interlocked.Exchange(ref _appVolumeFlushRunning, 0);
                if (_disposed == 0 && !_pendingAppVolumes.IsEmpty)
                {
                    foreach (var kv in _pendingAppVolumes)
                    {
                        SetAppGroupVolume(kv.Key, kv.Value);
                        break;
                    }
                }
            }
        });
    }

    public void SetAppGroupMute(string groupKey, bool muted)
    {
        if (string.IsNullOrWhiteSpace(groupKey)) return;

        _ = Task.Run(() =>
        {
            AudioStateSnapshot? updated = null;
            lock (_comLock)
            {
                if (_disposed != 0 || _activeRenderDevice is null) return;
                ApplyToSessionGroupLocked(groupKey, vol =>
                {
                    var ctx = Guid.Empty;
                    vol.SetMute(muted, ref ctx);
                });
                updated = RebuildSnapshotLocked(includeSessions: true);
            }
            if (updated is not null)
            {
                StateChanged?.Invoke(this, updated);
            }
        });
    }

    public void ToggleAppGroupMute(string groupKey)
    {
        if (string.IsNullOrWhiteSpace(groupKey)) return;

        _ = Task.Run(() =>
        {
            AudioStateSnapshot? updated = null;
            lock (_comLock)
            {
                if (_disposed != 0 || _activeRenderDevice is null) return;

                var currentlyMuted = _current.AppSessions
                    .FirstOrDefault(s => string.Equals(s.GroupKey, groupKey, StringComparison.OrdinalIgnoreCase))
                    ?.IsMuted ?? false;

                ApplyToSessionGroupLocked(groupKey, vol =>
                {
                    var ctx = Guid.Empty;
                    vol.SetMute(!currentlyMuted, ref ctx);
                });
                updated = RebuildSnapshotLocked(includeSessions: true);
            }
            if (updated is not null)
            {
                StateChanged?.Invoke(this, updated);
            }
        });
    }

    private void ScheduleRefresh(bool endpointsDirty, int delayMs)
    {
        if (_disposed != 0) return;
        if (endpointsDirty)
        {
            Volatile.Write(ref _endpointsDirty, 1);
        }

        try
        {
            _debounceTimer.Change(delayMs, Timeout.Infinite);
        }
        catch { }
    }

    private void RunDebouncedRefresh()
    {
        if (_disposed != 0) return;

        AudioStateSnapshot? updated = null;
        lock (_comLock)
        {
            if (_disposed != 0 || _enumerator is null) return;
            try
            {
                if (Interlocked.Exchange(ref _endpointsDirty, 0) == 1)
                {
                    RebindDefaultEndpointsLocked();
                }
                updated = RebuildSnapshotLocked(Volatile.Read(ref _includeSessions) == 1);
            }
            catch (Exception ex)
            {
                AppLogger.Warn($"CoreAudio debounced refresh error: {ex.Message}");
            }
        }

        if (updated is not null)
        {
            StateChanged?.Invoke(this, updated);
        }
    }

    private void RebindDefaultEndpointsLocked()
    {
        UnbindRenderEndpointLocked();
        UnbindCaptureEndpointLocked();

        if (_enumerator is null) return;

        // Default playback device (Multimedia fallback Console)
        IMMDevice? render = null;
        if (_enumerator.GetDefaultAudioEndpoint(EDataFlow.Render, ERole.Multimedia, out render) != 0 || render is null)
        {
            _enumerator.GetDefaultAudioEndpoint(EDataFlow.Render, ERole.Console, out render);
        }

        if (render is not null)
        {
            _activeRenderDevice = render;
            var iidVol = CoreAudioGuids.IidIAudioEndpointVolume;
            if (render.Activate(ref iidVol, CoreAudioGuids.ClsCtxAll, IntPtr.Zero, out var volObj) == 0 &&
                volObj is IAudioEndpointVolume vol)
            {
                _renderVolume = vol;
                _renderVolume.RegisterControlChangeNotify(_bridge);
            }
        }

        // Default capture microphone (Communications fallback Console)
        IMMDevice? capture = null;
        if (_enumerator.GetDefaultAudioEndpoint(EDataFlow.Capture, ERole.Communications, out capture) != 0 || capture is null)
        {
            _enumerator.GetDefaultAudioEndpoint(EDataFlow.Capture, ERole.Console, out capture);
        }

        if (capture is not null)
        {
            _activeCaptureDevice = capture;
            var iidVol = CoreAudioGuids.IidIAudioEndpointVolume;
            if (capture.Activate(ref iidVol, CoreAudioGuids.ClsCtxAll, IntPtr.Zero, out var capVolObj) == 0 &&
                capVolObj is IAudioEndpointVolume capVol)
            {
                _captureVolume = capVol;
                _captureVolume.RegisterControlChangeNotify(_bridge);
            }
        }
    }

    private AudioStateSnapshot RebuildSnapshotLocked(bool includeSessions)
    {
        string activeRenderId = string.Empty;
        string activeFullName = string.Empty;
        string activeShortName = string.Empty;
        var activeKind = AudioDeviceKind.Unknown;
        int masterVolPercent = 0;
        bool masterMuted = false;

        if (_activeRenderDevice is not null)
        {
            try
            {
                _activeRenderDevice.GetId(out activeRenderId);
                var (friendly, desc, formFactor) = ReadDeviceProperties(_activeRenderDevice);
                activeFullName = string.IsNullOrWhiteSpace(friendly) ? desc : friendly;
                activeShortName = AudioDeviceClassifier.CleanDeviceShortName(friendly, desc);
                activeKind = AudioDeviceClassifier.Classify(formFactor, friendly, desc);
            }
            catch { }
        }

        if (_renderVolume is not null)
        {
            try
            {
                if (_renderVolume.GetMasterVolumeLevelScalar(out var scalar) == 0)
                {
                    masterVolPercent = (int)Math.Round(Math.Clamp(scalar, 0f, 1f) * 100.0);
                }
                if (_renderVolume.GetMute(out var muted) == 0)
                {
                    masterMuted = muted;
                }
            }
            catch { }
        }

        bool hasMic = false;
        string micName = string.Empty;
        bool micMuted = false;

        if (_activeCaptureDevice is not null && _captureVolume is not null)
        {
            try
            {
                hasMic = true;
                var (friendly, desc, _) = ReadDeviceProperties(_activeCaptureDevice);
                micName = AudioDeviceClassifier.CleanDeviceShortName(friendly, desc);
                if (_captureVolume.GetMute(out var muted) == 0)
                {
                    micMuted = muted;
                }
            }
            catch
            {
                hasMic = false;
            }
        }

        var devices = EnumerateActiveOutputDevicesLocked(activeRenderId);
        var sessions = includeSessions
            ? EnumerateAppSessionsLocked()
            : _current.AppSessions;

        _current = new AudioStateSnapshot(
            HasOutputDevice: !string.IsNullOrEmpty(activeRenderId),
            ActiveDeviceId: activeRenderId,
            ActiveDeviceShortName: activeShortName,
            ActiveDeviceFullName: activeFullName,
            ActiveDeviceKind: activeKind,
            MasterVolumePercent: masterVolPercent,
            IsMasterMuted: masterMuted,
            HasMicrophone: hasMic,
            MicrophoneName: micName,
            IsMicrophoneMuted: micMuted,
            OutputDevices: devices,
            AppSessions: sessions);

        return _current;
    }

    private IReadOnlyList<AudioOutputDevice> EnumerateActiveOutputDevicesLocked(string activeRenderId)
    {
        if (_enumerator is null) return [];

        var list = new List<AudioOutputDevice>();
        IMMDeviceCollection? collection = null;
        try
        {
            if (_enumerator.EnumAudioEndpoints(EDataFlow.Render, CoreAudioGuids.DeviceStateActive, out collection) != 0 ||
                collection is null)
            {
                return list;
            }

            collection.GetCount(out var count);
            for (uint i = 0; i < count; i++)
            {
                IMMDevice? dev = null;
                try
                {
                    if (collection.Item(i, out dev) != 0 || dev is null) continue;
                    dev.GetId(out var id);
                    var (friendly, desc, formFactor) = ReadDeviceProperties(dev);
                    var fullName = string.IsNullOrWhiteSpace(friendly) ? desc : friendly;
                    var shortName = AudioDeviceClassifier.CleanDeviceShortName(friendly, desc);
                    var kind = AudioDeviceClassifier.Classify(formFactor, friendly, desc);
                    var isDef = string.Equals(id, activeRenderId, StringComparison.OrdinalIgnoreCase);

                    list.Add(new AudioOutputDevice(id, fullName, shortName, kind, isDef));
                }
                catch { }
                finally
                {
                    ReleaseCom(dev);
                }
            }
        }
        catch (Exception ex)
        {
            AppLogger.Warn($"EnumerateActiveOutputDevices failed: {ex.Message}");
        }
        finally
        {
            ReleaseCom(collection);
        }

        return list
            .OrderByDescending(d => d.IsDefault)
            .ThenBy(d => d.ShortName, StringComparer.CurrentCultureIgnoreCase)
            .ToList();
    }

    private IReadOnlyList<AudioAppVolumeItem> EnumerateAppSessionsLocked()
    {
        if (_activeRenderDevice is null) return [];

        var rawList = new List<RawAudioSession>();
        IAudioSessionManager2? mgr = null;
        IAudioSessionEnumerator? enumerator = null;
        try
        {
            var iidMgr = CoreAudioGuids.IidIAudioSessionManager2;
            if (_activeRenderDevice.Activate(ref iidMgr, CoreAudioGuids.ClsCtxAll, IntPtr.Zero, out var mgrObj) != 0 ||
                mgrObj is not IAudioSessionManager2 manager)
            {
                return [];
            }
            mgr = manager;

            if (mgr.GetSessionEnumerator(out enumerator) != 0 || enumerator is null)
            {
                return [];
            }

            enumerator.GetCount(out var count);
            for (var i = 0; i < count; i++)
            {
                IAudioSessionControl? ctrl = null;
                try
                {
                    if (enumerator.GetSession(i, out ctrl) != 0 || ctrl is null) continue;
                    if (ctrl.GetState(out var state) != 0 || state == AudioSessionState.Expired) continue;

                    var raw = BuildRawSession(ctrl, state);
                    if (raw is not null)
                    {
                        rawList.Add(raw);
                    }
                }
                catch { }
                finally
                {
                    ReleaseCom(ctrl);
                }
            }
        }
        catch (Exception ex)
        {
            AppLogger.Warn($"EnumerateAppSessions failed: {ex.Message}");
        }
        finally
        {
            ReleaseCom(enumerator);
            ReleaseCom(mgr);
        }

        return AudioSessionAggregator.Aggregate(rawList, _systemSoundsLabel);
    }

    private void ApplyToSessionGroupLocked(string groupKey, Action<ISimpleAudioVolume> applyAction)
    {
        if (_activeRenderDevice is null) return;

        IAudioSessionManager2? mgr = null;
        IAudioSessionEnumerator? enumerator = null;
        try
        {
            var iidMgr = CoreAudioGuids.IidIAudioSessionManager2;
            if (_activeRenderDevice.Activate(ref iidMgr, CoreAudioGuids.ClsCtxAll, IntPtr.Zero, out var mgrObj) != 0 ||
                mgrObj is not IAudioSessionManager2 manager)
            {
                return;
            }
            mgr = manager;

            if (mgr.GetSessionEnumerator(out enumerator) != 0 || enumerator is null)
            {
                return;
            }

            enumerator.GetCount(out var count);
            for (var i = 0; i < count; i++)
            {
                IAudioSessionControl? ctrl = null;
                try
                {
                    if (enumerator.GetSession(i, out ctrl) != 0 || ctrl is null) continue;
                    if (ctrl.GetState(out var state) != 0 || state == AudioSessionState.Expired) continue;

                    var raw = BuildRawSession(ctrl, state);
                    if (raw is null) continue;

                    var key = AudioSessionAggregator.ComputeGroupKey(raw);
                    if (!string.Equals(key, groupKey, StringComparison.OrdinalIgnoreCase)) continue;

                    if (ctrl is ISimpleAudioVolume simpleVol)
                    {
                        applyAction(simpleVol);
                    }
                }
                catch { }
                finally
                {
                    ReleaseCom(ctrl);
                }
            }
        }
        catch (Exception ex)
        {
            AppLogger.Warn($"ApplyToSessionGroup failed for '{groupKey}': {ex.Message}");
        }
        finally
        {
            ReleaseCom(enumerator);
            ReleaseCom(mgr);
        }
    }

    private RawAudioSession? BuildRawSession(IAudioSessionControl ctrl, AudioSessionState state)
    {
        if (ctrl is not IAudioSessionControl2 ctrl2 || ctrl is not ISimpleAudioVolume vol)
        {
            return null;
        }

        ctrl2.GetSessionInstanceIdentifier(out var instanceId);
        ctrl2.GetProcessId(out var pid);
        var isSystem = ctrl2.IsSystemSoundsSession() == 0 || pid == 0;
        ctrl.GetDisplayName(out var sessionDisplay);

        vol.GetMasterVolume(out var level);
        vol.GetMute(out var muted);

        var exePath = string.Empty;
        var procName = string.Empty;
        var friendlyName = sessionDisplay ?? string.Empty;

        if (!isSystem)
        {
            (exePath, procName, var fileDesc) = ResolveProcessInfo(pid);
            if (!string.IsNullOrWhiteSpace(fileDesc) &&
                (string.IsNullOrWhiteSpace(friendlyName) || friendlyName.StartsWith('@')))
            {
                friendlyName = fileDesc;
            }
        }

        return new RawAudioSession(
            SessionId: instanceId ?? $"pid:{pid}",
            ProcessId: unchecked((int)pid),
            ExecutablePath: exePath,
            ProcessName: procName,
            DisplayName: friendlyName,
            IsSystemSounds: isSystem,
            IsActive: state == AudioSessionState.Active,
            Volume: Math.Clamp(level, 0f, 1f),
            IsMuted: muted);
    }

    private (string ExePath, string ProcName, string FileDesc) ResolveProcessInfo(uint pid)
    {
        var exePath = TryGetProcessExePath(pid);
        var procName = string.Empty;
        var fileDesc = string.Empty;

        if (!string.IsNullOrWhiteSpace(exePath))
        {
            procName = Path.GetFileNameWithoutExtension(exePath);
            fileDesc = _exeDescriptionCache.GetOrAdd(exePath, path =>
            {
                try
                {
                    var info = FileVersionInfo.GetVersionInfo(path);
                    var desc = info.FileDescription?.Trim();
                    if (!string.IsNullOrWhiteSpace(desc)) return desc;
                    var prod = info.ProductName?.Trim();
                    if (!string.IsNullOrWhiteSpace(prod)) return prod;
                }
                catch { }
                return string.Empty;
            });
        }
        else
        {
            try
            {
                using var proc = Process.GetProcessById(unchecked((int)pid));
                procName = proc.ProcessName;
            }
            catch { }
        }

        return (exePath, procName, fileDesc);
    }

    private static string TryGetProcessExePath(uint pid)
    {
        if (pid == 0) return string.Empty;
        var hProcess = OpenProcess(ProcessQueryLimitedInformation, false, pid);
        if (hProcess == IntPtr.Zero) return string.Empty;

        try
        {
            var sb = new StringBuilder(512);
            var size = (uint)sb.Capacity;
            return QueryFullProcessImageName(hProcess, 0, sb, ref size) ? sb.ToString() : string.Empty;
        }
        finally
        {
            CloseHandle(hProcess);
        }
    }

    private static (string FriendlyName, string DeviceDesc, int FormFactor) ReadDeviceProperties(IMMDevice device)
    {
        IPropertyStore? store = null;
        try
        {
            if (device.OpenPropertyStore(CoreAudioGuids.StgmRead, out store) != 0 || store is null)
            {
                return (string.Empty, string.Empty, 0);
            }

            var friendly = CoreAudioNative.ReadStringProperty(store, CoreAudioGuids.PkeyDeviceFriendlyName);
            var desc = CoreAudioNative.ReadStringProperty(store, CoreAudioGuids.PkeyDeviceDesc);
            var formFactor = CoreAudioNative.ReadUInt32Property(store, CoreAudioGuids.PkeyAudioEndpointFormFactor);
            return (friendly, desc, formFactor);
        }
        finally
        {
            ReleaseCom(store);
        }
    }

    private void UnbindRenderEndpointLocked()
    {
        if (_renderVolume is not null)
        {
            try { _renderVolume.UnregisterControlChangeNotify(_bridge); } catch { }
            ReleaseCom(_renderVolume);
            _renderVolume = null;
        }
        ReleaseCom(_activeRenderDevice);
        _activeRenderDevice = null;
    }

    private void UnbindCaptureEndpointLocked()
    {
        if (_captureVolume is not null)
        {
            try { _captureVolume.UnregisterControlChangeNotify(_bridge); } catch { }
            ReleaseCom(_captureVolume);
            _captureVolume = null;
        }
        ReleaseCom(_activeCaptureDevice);
        _activeCaptureDevice = null;
    }

    private static void ReleaseCom(object? comObj)
    {
        if (comObj is not null && Marshal.IsComObject(comObj))
        {
            try { Marshal.ReleaseComObject(comObj); } catch { }
        }
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0) return;

        _debounceTimer.Dispose();
        lock (_comLock)
        {
            UnbindRenderEndpointLocked();
            UnbindCaptureEndpointLocked();
            if (_enumerator is not null)
            {
                try { _enumerator.UnregisterEndpointNotificationCallback(_bridge); } catch { }
                ReleaseCom(_enumerator);
                _enumerator = null;
            }
        }
    }
}
