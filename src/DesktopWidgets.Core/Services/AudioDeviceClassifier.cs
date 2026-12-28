using System.Text.RegularExpressions;
using DesktopWidgets.Core.Models;

namespace DesktopWidgets.Core.Services;

public static partial class AudioDeviceClassifier
{
    // Windows EndpointFormFactor constants from mmdeviceapi.h
    private const int FormFactorSpeakers = 1;
    private const int FormFactorLineLevel = 2;
    private const int FormFactorHeadphones = 3;
    private const int FormFactorHeadset = 5;
    private const int FormFactorSpdif = 8;
    private const int FormFactorDigitalAudioDisplayDevice = 9;

    private static readonly HashSet<string> GenericPrefixes = new(StringComparer.OrdinalIgnoreCase)
    {
        "扬声器",
        "耳机",
        "耳麦",
        "头戴式耳机",
        "线路输出",
        "Speakers",
        "Speaker",
        "Headphones",
        "Headphone",
        "Headset",
        "Headset Earphone",
        "Earphone",
        "Line Out",
        "Audio Output"
    };

    private static readonly string[] BluetoothKeywords =
    [
        "bluetooth", "bt ", "hands-free", "a2dp", "stereo", "airpods", "wh-1000",
        "wf-1000", "buds", "bose qc", "beats", "freebuds", "soundcore", "蓝牙"
    ];

    private static readonly string[] MonitorKeywords =
    [
        "nvidia high definition", "amd high definition", "intel(r) display",
        "display audio", "hdmi", "displayport", "monitor", "显示器"
    ];

    public static AudioDeviceKind Classify(int endpointFormFactor, string? friendlyName, string? deviceDesc)
    {
        var combined = $"{friendlyName} {deviceDesc}";

        if (ContainsAny(combined, BluetoothKeywords))
        {
            return AudioDeviceKind.Bluetooth;
        }

        if (endpointFormFactor == FormFactorDigitalAudioDisplayDevice || ContainsAny(combined, MonitorKeywords))
        {
            return AudioDeviceKind.Monitor;
        }

        return endpointFormFactor switch
        {
            FormFactorHeadset => AudioDeviceKind.Headset,
            FormFactorHeadphones => AudioDeviceKind.Headphones,
            FormFactorSpdif => AudioDeviceKind.Digital,
            FormFactorSpeakers or FormFactorLineLevel => AudioDeviceKind.Speakers,
            _ => InferFromName(combined)
        };
    }

    public static string CleanDeviceShortName(string? friendlyName, string? deviceDesc)
    {
        var raw = string.IsNullOrWhiteSpace(friendlyName) ? (deviceDesc ?? string.Empty) : friendlyName.Trim();
        if (string.IsNullOrWhiteSpace(raw))
        {
            return "Audio";
        }

        var chosen = raw;
        var openIdx = raw.IndexOf('(');
        if (openIdx > 0 && raw.EndsWith(')'))
        {
            var outer = raw[..openIdx].Trim();
            var inner = raw[(openIdx + 1)..^1].Trim();
            if (!string.IsNullOrWhiteSpace(inner) && GenericPrefixes.Contains(outer))
            {
                chosen = inner;
            }
            else if (!string.IsNullOrWhiteSpace(outer))
            {
                chosen = outer;
            }
        }

        chosen = LeadingDeviceIndexRegex().Replace(chosen, string.Empty);
        chosen = TrademarkRegex().Replace(chosen, string.Empty);
        chosen = BluetoothSuffixRegex().Replace(chosen, string.Empty);
        chosen = MultiSpaceRegex().Replace(chosen, " ").Trim(' ', '-', '·');

        return string.IsNullOrWhiteSpace(chosen) ? raw : chosen;
    }

    private static AudioDeviceKind InferFromName(string text)
    {
        if (text.Contains("headset", StringComparison.OrdinalIgnoreCase) || text.Contains("耳麦", StringComparison.Ordinal))
            return AudioDeviceKind.Headset;
        if (text.Contains("headphone", StringComparison.OrdinalIgnoreCase) || text.Contains("耳机", StringComparison.Ordinal))
            return AudioDeviceKind.Headphones;
        if (text.Contains("spdif", StringComparison.OrdinalIgnoreCase) || text.Contains("digital", StringComparison.OrdinalIgnoreCase) || text.Contains("光纤", StringComparison.Ordinal))
            return AudioDeviceKind.Digital;
        if (text.Contains("speaker", StringComparison.OrdinalIgnoreCase) || text.Contains("扬声器", StringComparison.Ordinal) || text.Contains("音箱", StringComparison.Ordinal))
            return AudioDeviceKind.Speakers;
        return AudioDeviceKind.Unknown;
    }

    private static bool ContainsAny(string text, string[] keywords)
    {
        foreach (var k in keywords)
        {
            if (text.Contains(k, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }
        return false;
    }

    [GeneratedRegex(@"^\d+\-\s*", RegexOptions.CultureInvariant)]
    private static partial Regex LeadingDeviceIndexRegex();

    [GeneratedRegex(@"\(R\)|\(TM\)|®|™", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex TrademarkRegex();

    [GeneratedRegex(@"\s+(Hands-Free AG Audio|Hands-Free|Stereo|A2DP|Audio Sink)$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex BluetoothSuffixRegex();

    [GeneratedRegex(@"\s{2,}", RegexOptions.CultureInvariant)]
    private static partial Regex MultiSpaceRegex();
}
