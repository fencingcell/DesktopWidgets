using System.Globalization;
using System.Text.RegularExpressions;

namespace DesktopWidgets.Core.Models;

public sealed record LyricsTrack(string Title, string Artist, string Album, int DurationSeconds)
{
    public string SourceAppId { get; init; } = string.Empty;
}

public enum LyricsState { Loading, Ready, NoMatch, SourceUnavailable, TimedOut }

public sealed record LyricsResult(LyricsState State, LyricsDocument? Document = null);

public sealed record LyricLine(long StartMilliseconds, string Text);

public sealed partial record LyricsDocument(
    IReadOnlyList<LyricLine> Lines, bool IsTimed, string? Attribution, Uri? SourceUrl)
{
    public static LyricsDocument? Parse(string text, string? attribution = null, Uri? sourceUrl = null)
    {
        var timed = new List<LyricLine>();
        var plain = new List<LyricLine>();
        var offset = 0;
        foreach (var raw in text.Split('\n'))
        {
            var line = raw.Trim().TrimStart('\uFEFF');
            var tag = MetadataTag().Match(line);
            if (tag.Success)
            {
                if (tag.Groups[1].Value.Equals("offset", StringComparison.OrdinalIgnoreCase) &&
                    int.TryParse(tag.Groups[2].Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var value))
                    offset = value;
                continue;
            }

            var starts = new List<long>();
            var end = 0;
            for (var stamp = TimeTag().Match(line); stamp.Success && stamp.Index == end; stamp = stamp.NextMatch())
            {
                var minutes = int.Parse(stamp.Groups[1].ValueSpan, CultureInfo.InvariantCulture);
                var seconds = int.Parse(stamp.Groups[2].ValueSpan, CultureInfo.InvariantCulture);
                var fraction = stamp.Groups[3].Value.PadRight(3, '0');
                starts.Add(minutes * 60_000L + seconds * 1000L + int.Parse(fraction, CultureInfo.InvariantCulture));
                end += stamp.Length;
            }

            if (starts.Count != 0)
            {
                var words = line[end..].Trim();
                timed.AddRange(starts.Select(start => new LyricLine(start, words)));
            }
            else if (line.Length != 0)
            {
                plain.Add(new LyricLine(0, line));
            }
        }

        if (timed.Any(line => line.Text.Length > 0))
        {
            var lines = timed.GroupBy(line => line.StartMilliseconds - offset).OrderBy(group => group.Key)
                .Select(group => new LyricLine(group.Key, string.Join('\n',
                    group.Select(line => line.Text).Where(words => words.Length != 0).Distinct())))
                .ToArray();
            return new LyricsDocument(lines, true, attribution, sourceUrl);
        }

        return plain.Count == 0 ? null : new LyricsDocument(plain, false, attribution, sourceUrl);
    }

    public int FindActiveLine(TimeSpan position)
    {
        if (!IsTimed) return -1;
        var low = 0;
        var high = Lines.Count;
        while (low < high)
        {
            var middle = low + (high - low) / 2;
            if (Lines[middle].StartMilliseconds <= position.TotalMilliseconds) low = middle + 1;
            else high = middle;
        }
        return low - 1;
    }

    [GeneratedRegex(@"\[([0-9]{1,5}):([0-5][0-9])(?:[.:]([0-9]{1,3}))?\]")]
    private static partial Regex TimeTag();

    [GeneratedRegex(@"^\[([a-zA-Z]+):([^\]]*)\]$")]
    private static partial Regex MetadataTag();
}
