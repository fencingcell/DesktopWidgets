namespace DesktopWidgets.Core.Models;

public enum AudioDeviceKind
{
    Speakers,
    Headphones,
    Headset,
    Bluetooth,
    Monitor,
    Digital,
    Unknown
}

public sealed record AudioOutputDevice(
    string Id,
    string FriendlyName,
    string ShortName,
    AudioDeviceKind Kind,
    bool IsDefault);

public sealed record RawAudioSession(
    string SessionId,
    int ProcessId,
    string ExecutablePath,
    string ProcessName,
    string DisplayName,
    bool IsSystemSounds,
    bool IsActive,
    float Volume,
    bool IsMuted);

public sealed record AudioAppVolumeItem(
    string GroupKey,
    string DisplayName,
    string? ExecutablePath,
    bool IsSystemSounds,
    bool IsActive,
    int VolumePercent,
    bool IsMuted,
    IReadOnlyList<string> SessionIds);

public sealed record AudioStateSnapshot(
    bool HasOutputDevice,
    string ActiveDeviceId,
    string ActiveDeviceShortName,
    string ActiveDeviceFullName,
    AudioDeviceKind ActiveDeviceKind,
    int MasterVolumePercent,
    bool IsMasterMuted,
    bool HasMicrophone,
    string MicrophoneName,
    bool IsMicrophoneMuted,
    IReadOnlyList<AudioOutputDevice> OutputDevices,
    IReadOnlyList<AudioAppVolumeItem> AppSessions)
{
    public static AudioStateSnapshot Empty { get; } = new(
        HasOutputDevice: false,
        ActiveDeviceId: string.Empty,
        ActiveDeviceShortName: string.Empty,
        ActiveDeviceFullName: string.Empty,
        ActiveDeviceKind: AudioDeviceKind.Unknown,
        MasterVolumePercent: 0,
        IsMasterMuted: false,
        HasMicrophone: false,
        MicrophoneName: string.Empty,
        IsMicrophoneMuted: false,
        OutputDevices: [],
        AppSessions: []);
}
