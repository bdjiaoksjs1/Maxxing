namespace Maxxing.Services;

/// <summary>一条可被快速指令面板执行的条目。</summary>
public sealed record PaletteCommand(
    string Id,
    string Title,
    string Subtitle,
    string Glyph,
    string Keywords,
    string Shortcut = "");

/// <summary>指令面板的本地检索：先看标题/关键词，再允许按输入顺序做子序列匹配。</summary>
public static class CommandSearch
{
    public static int Score(string? query, string title, string keywords)
    {
        string q = (query ?? "").Trim().ToLowerInvariant();
        if (q.Length == 0) return 0;
        string t = (title ?? "").ToLowerInvariant();
        string k = (keywords ?? "").ToLowerInvariant();
        string hay = t + " " + k;
        int total = 0;
        foreach (string token in q.Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            int hit = TokenScore(token, t, k, hay);
            if (hit < 0) return -1;
            total += hit;
        }
        return total;
    }

    public static List<T> Filter<T>(IEnumerable<T> source, string? query, Func<T, string> title, Func<T, string> keywords)
    {
        var list = source.ToList();
        string q = (query ?? "").Trim();
        if (q.Length == 0) return list;
        return list.Select((item, index) => (item, index, score: Score(q, title(item), keywords(item))))
            .Where(x => x.score >= 0)
            .OrderByDescending(x => x.score)
            .ThenBy(x => x.index)
            .Select(x => x.item)
            .ToList();
    }

    private static int TokenScore(string token, string title, string keywords, string hay)
    {
        bool titleExact = string.Equals(title, token, StringComparison.Ordinal);
        bool titleStarts = title.StartsWith(token, StringComparison.Ordinal);
        int titleAt = title.IndexOf(token, StringComparison.Ordinal);
        int keyAt = keywords.IndexOf(token, StringComparison.Ordinal);
        if (titleExact) return 120;
        if (titleStarts) return 90;
        if (titleAt >= 0) return 64 - Math.Min(titleAt, 20);
        if (keyAt >= 0) return 44 - Math.Min(keyAt, 20);
        return IsSubsequenceInAnyWord(token, hay) ? 16 : -1;
    }

    private static bool IsSubsequenceInAnyWord(string needle, string text)
    {
        foreach (string word in text.Split(new[] { ' ', '\t', '\r', '\n', '/', ',', '、', '，' }, StringSplitOptions.RemoveEmptyEntries))
        {
            if (word.Length >= needle.Length && IsSubsequence(needle, word)) return true;
        }
        return false;
    }

    private static bool IsSubsequence(string needle, string haystack)
    {
        if (needle.Length == 0) return true;
        int j = 0;
        foreach (char c in haystack)
        {
            if (c == needle[j]) j++;
            if (j == needle.Length) return true;
        }
        return false;
    }
}

/// <summary>待办页「今日进度」的口径：今天到期/逾期未完成 + 今天完成或今天到期的已完成项。</summary>
public readonly record struct TodoProgressSnapshot(int Done, int Total, double Fraction, bool AllDone);

public static class TodoRhythm
{
    public static TodoProgressSnapshot TodayProgress(TodoData data, DateTime now)
    {
        int open = 0;
        int done = 0;
        foreach (var item in data.Items)
        {
            bool dueTodayOrEarlier = item.DueAt.HasValue && item.DueAt.Value.Date <= now.Date;
            bool dueToday = item.DueAt.HasValue && item.DueAt.Value.Date == now.Date;
            bool completedToday = item.CompletedAt.HasValue && item.CompletedAt.Value.Date == now.Date;
            if (!item.CompletedAt.HasValue)
            {
                if (dueTodayOrEarlier) open++;
            }
            else if (completedToday || dueToday)
            {
                done++;
            }
        }
        int total = open + done;
        double fraction = total > 0 ? Math.Clamp(done / (double)total, 0, 1) : 0;
        return new TodoProgressSnapshot(done, total, fraction, total > 0 && done == total);
    }
}
