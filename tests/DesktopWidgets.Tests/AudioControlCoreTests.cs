using DesktopWidgets.Core.Models;
using DesktopWidgets.Core.Services;
using Xunit;

namespace DesktopWidgets.Tests;

public sealed class AudioControlCoreTests
{
    [Theory]
    [InlineData(3, "耳机 (WH-1000XM5 Stereo)", "WH-1000XM5 Stereo", AudioDeviceKind.Bluetooth)]
    [InlineData(5, "耳麦 (AirPods Pro Hands-Free AG Audio)", "AirPods Pro", AudioDeviceKind.Bluetooth)]
    [InlineData(9, "ROG PG27AQN (NVIDIA High Definition Audio)", "ROG PG27AQN", AudioDeviceKind.Monitor)]
    [InlineData(1, "扬声器 (Realtek(R) Audio)", "Realtek(R) Audio", AudioDeviceKind.Speakers)]
    [InlineData(3, "Headphones (High Definition Audio Device)", "High Definition Audio Device", AudioDeviceKind.Headphones)]
    [InlineData(5, "Headset Earphone (HyperX Cloud II)", "HyperX Cloud II", AudioDeviceKind.Headset)]
    [InlineData(8, "Realtek Digital Output (Realtek(R) Audio)", "Realtek(R) Audio", AudioDeviceKind.Digital)]
    public void AudioDeviceClassifier_ClassifiesEndpointKindAccurately(
        int formFactor, string friendlyName, string deviceDesc, AudioDeviceKind expected)
    {
        var actual = AudioDeviceClassifier.Classify(formFactor, friendlyName, deviceDesc);
        Assert.Equal(expected, actual);
    }

    [Theory]
    [InlineData("耳机 (WH-1000XM5 Stereo)", "WH-1000XM5 Stereo", "WH-1000XM5")]
    [InlineData("扬声器 (Realtek(R) Audio)", "Realtek(R) Audio", "Realtek Audio")]
    [InlineData("ROG PG27AQN (NVIDIA High Definition Audio)", "ROG PG27AQN", "ROG PG27AQN")]
    [InlineData("Speakers (2- USB Audio Device)", "2- USB Audio Device", "USB Audio Device")]
    [InlineData("Headset Earphone (AirPods Pro Hands-Free AG Audio)", "AirPods Pro", "AirPods Pro")]
    public void AudioDeviceClassifier_CleansVerboseWindowsNames(
        string friendlyName, string deviceDesc, string expectedShortName)
    {
        var actual = AudioDeviceClassifier.CleanDeviceShortName(friendlyName, deviceDesc);
        Assert.Equal(expectedShortName, actual);
    }

    [Fact]
    public void AudioSessionAggregator_GroupsMultiTabBrowserAndPlacesSystemSoundsLast()
    {
        var raw = new List<RawAudioSession>
        {
            new("sys-1", 0, "", "System", "@%SystemRoot%\\System32\\AudioSrv.Dll,-202", IsSystemSounds: true, IsActive: false, Volume: 0.40f, IsMuted: false),
            new("chrome-1", 101, @"C:\Program Files\Google\Chrome\chrome.exe", "chrome", "Google Chrome", IsSystemSounds: false, IsActive: true, Volume: 0.60f, IsMuted: false),
            new("chrome-2", 102, @"C:\Program Files\Google\Chrome\chrome.exe", "chrome", "", IsSystemSounds: false, IsActive: false, Volume: 0.60f, IsMuted: true),
            new("cloud-1", 205, @"D:\Apps\cloudmusic.exe", "cloudmusic", "网易云音乐", IsSystemSounds: false, IsActive: true, Volume: 0.82f, IsMuted: false),
            new("steam-1", 300, @"C:\Steam\steamwebhelper.exe", "steamwebhelper", "Steam", IsSystemSounds: false, IsActive: false, Volume: 0.50f, IsMuted: true),
        };

        var items = AudioSessionAggregator.Aggregate(raw, "系统声音");

        Assert.Equal(4, items.Count);

        // Active apps come first (Chrome + 网易云音乐), then inactive (Steam), then System Sounds last
        Assert.True(items[0].IsActive);
        Assert.True(items[1].IsActive);
        Assert.False(items[2].IsActive);
        Assert.Equal("Steam", items[2].DisplayName);
        Assert.True(items[3].IsSystemSounds);
        Assert.Equal("系统声音", items[3].DisplayName);
        Assert.Equal(40, items[3].VolumePercent);

        // Chrome sessions merged into one group; muted only if ALL child sessions are muted
        var chrome = items.Single(x => x.DisplayName == "Google Chrome");
        Assert.Equal(2, chrome.SessionIds.Count);
        Assert.Equal(60, chrome.VolumePercent);
        Assert.False(chrome.IsMuted);
    }

    [Fact]
    public void AudioSessionAggregator_CleansResourceStyleDisplayNameFallbackToProcessName()
    {
        var raw = new List<RawAudioSession>
        {
            new("s1", 400, @"C:\Games\eldenring.exe", "eldenring", "@%SystemRoot%\\something.dll,-10", IsSystemSounds: false, IsActive: true, Volume: 0.75f, IsMuted: false),
        };

        var items = AudioSessionAggregator.Aggregate(raw, "System Sounds");

        Assert.Single(items);
        Assert.Equal("Eldenring", items[0].DisplayName);
        Assert.Equal(75, items[0].VolumePercent);
    }

    [Fact]
    public void AudioVolumeMath_ApplyWheelStep_ClampsAndUnmutesOnScrollUp()
    {
        var (volUp, mutedUp) = AudioVolumeMath.ApplyWheelStep(50, isMuted: true, wheelDelta: 120, stepPercent: 2);
        Assert.Equal(52, volUp);
        Assert.False(mutedUp);

        var (volDown, mutedDown) = AudioVolumeMath.ApplyWheelStep(1, isMuted: false, wheelDelta: -120, stepPercent: 2);
        Assert.Equal(0, volDown);
        Assert.False(mutedDown);

        var (volClamp, _) = AudioVolumeMath.ApplyWheelStep(99, isMuted: false, wheelDelta: 240, stepPercent: 2);
        Assert.Equal(100, volClamp);
    }
}
