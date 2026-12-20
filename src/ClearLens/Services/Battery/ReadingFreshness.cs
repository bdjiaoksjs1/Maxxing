namespace ClearLens.Services.Battery;

// 只有“连着、醒着、真实 0–100 的读数”才推进时间戳；缺失/离线/缓存都不算新数据。
// 阈值随轮询间隔放大，避免轮询周期长时两次轮询之间就误报“过期”。
public enum ReadingFreshnessState { Unknown, Fresh, Delayed, Stale }

public static class ReadingFreshness
{
    public const long DelayedAfterMs = 3L * 60 * 1000;
    public const long StaleAfterMs = 10L * 60 * 1000;

    public static bool Confirmed(int percent, bool connected, bool asleep) =>
        connected && !asleep && percent >= 0 && percent <= 100;

    // 单调时钟（Environment.TickCount64）不受系统改时间影响；0 表示从未读到。
    public static long AgeMs(long lastTickMs, long nowTickMs) =>
        lastTickMs <= 0 || nowTickMs < lastTickMs ? 0 : nowTickMs - lastTickMs;

    public static long AgeMinutes(long lastTickMs, long nowTickMs) => AgeMs(lastTickMs, nowTickMs) / 60000;

    public static ReadingFreshnessState Classify(long lastTickMs, long nowTickMs, long pollMs)
    {
        if (lastTickMs <= 0) return ReadingFreshnessState.Unknown;
        long age = AgeMs(lastTickMs, nowTickMs);
        if (age >= Math.Max(StaleAfterMs, 3 * pollMs)) return ReadingFreshnessState.Stale;
        if (age >= Math.Max(DelayedAfterMs, 2 * pollMs)) return ReadingFreshnessState.Delayed;
        return ReadingFreshnessState.Fresh;
    }
}