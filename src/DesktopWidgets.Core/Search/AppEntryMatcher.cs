using System.Text;

namespace DesktopWidgets.Core.Search;

/// <summary>
/// Pure fuzzy app matcher supporting exact prefix, word/camelCase acronyms,
/// executable alias matching, ordered subsequences, and frequency + recency decay boosts.
/// </summary>
public static class AppEntryMatcher
{
    public static IReadOnlyList<AppMatchResult> Rank(
        string query,
        IReadOnlyList<AppIndexEntry> catalog,
        IReadOnlyDictionary<string, SearchUsageRecord>? usage,
        DateTimeOffset nowUtc,
        int maxResults = 6)
    {
        if (string.IsNullOrWhiteSpace(query) || catalog.Count == 0 || maxResults <= 0)
        {
            return [];
        }

        var trimmed = query.Trim();
        var lowered = trimmed.ToLowerInvariant();
        var compactQuery = StripSeparators(lowered);
        var scored = new List<AppMatchResult>();

        foreach (var entry in catalog)
        {
            var baseScore = ScoreEntry(entry, lowered, compactQuery);
            if (baseScore <= 0) continue;

            var boost = ComputeUsageBoost(entry.AppKey, usage, nowUtc);
            scored.Add(new AppMatchResult(entry, baseScore + boost));
        }

        if (scored.Count == 0) return [];

        scored.Sort((a, b) =>
        {
            var cmp = b.Score.CompareTo(a.Score);
            if (cmp != 0) return cmp;
            cmp = a.Entry.DisplayName.Length.CompareTo(b.Entry.DisplayName.Length);
            if (cmp != 0) return cmp;
            return StringComparer.OrdinalIgnoreCase.Compare(a.Entry.DisplayName, b.Entry.DisplayName);
        });

        if (scored.Count > maxResults)
        {
            scored.RemoveRange(maxResults, scored.Count - maxResults);
        }

        return scored;
    }

    private static double ScoreEntry(AppIndexEntry entry, string loweredQuery, string compactQuery)
    {
        var best = ScoreCandidateText(entry.DisplayName, loweredQuery, compactQuery, aliasPenalty: 0.0);

        if (!string.IsNullOrWhiteSpace(entry.ExecutableAlias))
        {
            var aliasText = entry.ExecutableAlias.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)
                ? entry.ExecutableAlias[..^4]
                : entry.ExecutableAlias;
            var aliasScore = ScoreCandidateText(aliasText, loweredQuery, compactQuery, aliasPenalty: 25.0);
            if (aliasScore > best) best = aliasScore;
        }

        return best;
    }

    private static double ScoreCandidateText(string text, string loweredQuery, string compactQuery, double aliasPenalty)
    {
        if (string.IsNullOrWhiteSpace(text)) return 0;

        var loweredText = text.ToLowerInvariant();
        var lengthPenalty = Math.Min(40.0, text.Length * 0.45);

        if (string.Equals(loweredText, loweredQuery, StringComparison.Ordinal))
        {
            return 1000.0 - aliasPenalty;
        }

        if (loweredText.StartsWith(loweredQuery, StringComparison.Ordinal))
        {
            return 840.0 - lengthPenalty - aliasPenalty;
        }

        var acronym = BuildAcronym(text);
        if (acronym.Length > 0 && compactQuery.Length > 0)
        {
            if (string.Equals(acronym, compactQuery, StringComparison.Ordinal))
            {
                return 760.0 - lengthPenalty * 0.5 - aliasPenalty;
            }
            if (acronym.StartsWith(compactQuery, StringComparison.Ordinal))
            {
                return 700.0 - lengthPenalty * 0.5 - aliasPenalty;
            }
        }

        var idx = loweredText.IndexOf(loweredQuery, StringComparison.Ordinal);
        if (idx >= 0)
        {
            var isWordBoundary = idx == 0 || !char.IsLetterOrDigit(loweredText[idx - 1]);
            var baseSub = isWordBoundary ? 620.0 : 520.0;
            return baseSub - Math.Min(60.0, idx * 2.5) - lengthPenalty * 0.4 - aliasPenalty;
        }

        if (compactQuery.Length >= 2)
        {
            var compactText = StripSeparators(loweredText);
            if (TryScoreSubsequence(compactText, compactQuery, out var subScore))
            {
                return subScore - aliasPenalty;
            }
        }

        return 0;
    }

    private static bool TryScoreSubsequence(string text, string query, out double score)
    {
        score = 0;
        if (query.Length > text.Length) return false;

        var ti = 0;
        var firstMatch = -1;
        var prevMatch = -1;
        var consecutive = 0;

        for (var qi = 0; qi < query.Length; qi++)
        {
            var found = text.IndexOf(query[qi], ti);
            if (found < 0) return false;

            if (firstMatch < 0) firstMatch = found;
            if (prevMatch >= 0 && found == prevMatch + 1) consecutive++;
            prevMatch = found;
            ti = found + 1;
        }

        var span = Math.Max(1, prevMatch - firstMatch + 1);
        var density = (double)query.Length / span;
        score = 260.0 + density * 110.0 + consecutive * 14.0 - Math.Min(40.0, firstMatch * 2.0);
        return true;
    }

    private static string BuildAcronym(string text)
    {
        var sb = new StringBuilder();
        var takeNext = true;
        char prev = '\0';

        foreach (var ch in text)
        {
            if (char.IsLetterOrDigit(ch))
            {
                var isCamelStart = prev != '\0' && char.IsLower(prev) && char.IsUpper(ch);
                if (takeNext || isCamelStart)
                {
                    sb.Append(char.ToLowerInvariant(ch));
                    takeNext = false;
                }
            }
            else
            {
                takeNext = true;
            }

            prev = ch;
        }

        return sb.ToString();
    }

    private static string StripSeparators(string input)
    {
        var sb = new StringBuilder(input.Length);
        foreach (var ch in input)
        {
            if (char.IsLetterOrDigit(ch))
            {
                sb.Append(ch);
            }
        }
        return sb.ToString();
    }

    private static double ComputeUsageBoost(
        string appKey,
        IReadOnlyDictionary<string, SearchUsageRecord>? usage,
        DateTimeOffset nowUtc)
    {
        if (usage is null || !usage.TryGetValue(appKey, out var record) || record.LaunchCount <= 0)
        {
            return 0.0;
        }

        var daysAgo = Math.Max(0.0, (nowUtc - record.LastUsedUtc).TotalDays);
        var recencyDecay = 1.0 / (1.0 + daysAgo / 14.0);
        return Math.Min(180.0, Math.Log2(record.LaunchCount + 1.0) * 45.0 * recencyDecay);
    }
}
