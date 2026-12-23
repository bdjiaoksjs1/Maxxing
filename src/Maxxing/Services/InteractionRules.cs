namespace Maxxing.Services;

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
