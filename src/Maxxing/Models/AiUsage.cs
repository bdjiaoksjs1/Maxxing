using System.Text.Json.Serialization;

namespace Maxxing.Models;

public enum UsagePlatform { WorkBuddy, DeepSeek, Doubao }

/// <summary>统一额度卡片 / 任务栏胶囊使用的平台状态。</summary>
public enum QuotaState { Ok, NotConfigured, Error }

/// <summary>一个额度窗口（5 小时、每周、某模型每日配额，或余额/用量明细）。</summary>
public sealed class QuotaWindow
{
    public string Label { get; set; } = "";
    /// <summary>是否带有可量化的剩余百分比（余额/用量明细为 false）。</summary>
    public bool HasPercent { get; set; }
    public double RemainingPercent { get; set; }
    public double UsedPercent { get; set; }
    public DateTime? ResetAt { get; set; }
    public string Detail { get; set; } = "";

    [JsonIgnore] public string ValueText => HasPercent ? $"{Math.Clamp(RemainingPercent, 0, 100):0.#}%" : Detail;
    [JsonIgnore] public string MetaText
    {
        get
        {
            var parts = new List<string>();
            if (HasPercent) parts.Add($"已用 {Math.Clamp(UsedPercent, 0, 100):0.#}%");
            if (!string.IsNullOrEmpty(Detail)) parts.Add(Detail);
            if (ResetAt.HasValue)
            {
                var left = ResetAt.Value - DateTime.Now;
                parts.Add(left.TotalMinutes > 0
                    ? (left.TotalHours >= 1 ? $"{left.TotalHours:0.#} 小时后重置" : $"{Math.Max(1, left.TotalMinutes):0} 分钟后重置")
                    : "即将重置");
            }
            return string.Join(" · ", parts);
        }
    }
}

/// <summary>单个 AI 平台的额度快照，供 AI 额度页与任务栏胶囊共用。</summary>
public sealed class ProviderQuota
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    public string ShortName { get; set; } = "";
    public string Badge { get; set; } = "";
    public string Glyph { get; set; } = "\uE8F1";
    public string AccentHex { get; set; } = "#2F6BFF";
    public string SoftHex { get; set; } = "#E8F0FF";
    public QuotaState State { get; set; } = QuotaState.NotConfigured;
    public string StatusText { get; set; } = "";
    public string Headline { get; set; } = "—";
    public string HeadlineLabel { get; set; } = "";
    public double? Percent { get; set; }
    public string Plan { get; set; } = "";
    public string DetailLine { get; set; } = "";
    public string Hint { get; set; } = "";
    public DateTime? UpdatedAt { get; set; }
    public List<QuotaWindow> Windows { get; set; } = new();

    [JsonIgnore] public bool IsLive => State == QuotaState.Ok;
    /// <summary>数据来自联网检测（而不是 WorkBuddy / DeepSeek Harness 本机文件）。</summary>
    [JsonIgnore] public bool NetworkLive { get; set; }
    /// <summary>联网失败后沿用的上次缓存，不是本次新取到的结果。</summary>
    [JsonIgnore] public bool IsStaleCache { get; set; }
    [JsonIgnore] public string CapsuleText => $"{ShortName} {Headline}";
    [JsonIgnore] public string TooltipText
    {
        get
        {
            var lines = new List<string> { $"{Name} · {StatusText}" + (Plan.Length > 0 ? $" · {Plan}" : "") };
            if (HeadlineLabel.Length > 0 || Headline != "—") lines.Add($"{HeadlineLabel} {Headline}".Trim());
            foreach (var w in Windows) lines.Add($"{w.Label}：{w.ValueText}" + (w.MetaText.Length > 0 ? $"（{w.MetaText}）" : ""));
            if (DetailLine.Length > 0) lines.Add(DetailLine);
            if (Hint.Length > 0) lines.Add(Hint);
            return string.Join("\n", lines);
        }
    }
}

/// <summary>网络探测得到的平台额度（Codex / Gemini / 豆包方舟），带抓取时间用于磁盘缓存。</summary>
public sealed class NetworkQuotaResult
{
    public string Id { get; set; } = "";
    public DateTime FetchedAt { get; set; }
    public QuotaState State { get; set; } = QuotaState.NotConfigured;
    public string StatusText { get; set; } = "";
    public string Headline { get; set; } = "—";
    public string HeadlineLabel { get; set; } = "";
    public double? Percent { get; set; }
    public string Plan { get; set; } = "";
    public string DetailLine { get; set; } = "";
    public string Hint { get; set; } = "";
    /// <summary>本次联网没有成功，内容是沿用上次成功抓取（FetchedAt 保持当时时间）。</summary>
    public bool IsStale { get; set; }
    public List<QuotaWindow> Windows { get; set; } = new();
}

/// <summary>一次会话/任务维度的真实用量记录。WorkBuddy 为额度，DeepSeek 为 token 计数。</summary>
public sealed class UsageSession
{
    public UsagePlatform Platform { get; set; }
    public string SessionId { get; set; } = "";
    public string Title { get; set; } = "";
    public DateTime LastActive { get; set; }
    public int Turns { get; set; }

    // WorkBuddy：平台额度
    public decimal? Credits { get; set; }

    // DeepSeek：真实 token
    public long InputTokens { get; set; }
    public long OutputTokens { get; set; }
    public long CacheReadTokens { get; set; }
    public long CacheWriteTokens { get; set; }
    public decimal? EstimatedCostUsd { get; set; }
    public string Model { get; set; } = "";

    [JsonIgnore] public long TotalTokens => InputTokens + OutputTokens + CacheReadTokens + CacheWriteTokens;
    [JsonIgnore] public string TimeText => LastActive.ToString("MM-dd HH:mm");
    [JsonIgnore] public string RelativeActiveText => LastActive.Date == DateTime.Today ? $"今天 {LastActive:HH:mm}" : LastActive.ToString("MM-dd HH:mm");
}

/// <summary>豆包目前没有公开的个人额度 API，本地也不落单任务消耗；采用用户手动记账，绝不编造数字。</summary>
public sealed class ManualUsageEntry
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public DateTime Date { get; set; } = DateTime.Today;
    public string TaskName { get; set; } = "";
    public decimal Amount { get; set; }
    public string Note { get; set; } = "";

    [JsonIgnore] public string DateText => Date.ToString("yyyy-MM-dd");
    [JsonIgnore] public string AmountText => AiUsageMath.FormatCredit(Amount);
}

public sealed class AiUsageSnapshot
{
    public DateTime ScannedAt { get; set; } = DateTime.Now;
    public List<UsageSession> WorkBuddySessions { get; set; } = new();
    public List<UsageSession> DeepSeekSessions { get; set; } = new();
    public List<ManualUsageEntry> DoubaoEntries { get; set; } = new();

    public string WorkBuddyError { get; set; } = "";
    public string DeepSeekError { get; set; } = "";
    public string DoubaoError { get; set; } = "";

    public decimal? WorkBuddyBalanceRemaining { get; set; }
    public decimal? WorkBuddyBalanceTotal { get; set; }
    public string WorkBuddyBalanceUpdated { get; set; } = "";
    public decimal? DeepSeekBalanceCny { get; set; }
    public DateTime? DeepSeekBalanceAt { get; set; }
    public bool DeepSeekCostEstimated { get; set; }
    public string DeepSeekPriceModel { get; set; } = "";

    /// <summary>Codex / Gemini / 豆包方舟的探测结果（网络或缓存）。</summary>
    public List<NetworkQuotaResult> NetworkQuotas { get; set; } = new();
    /// <summary>统一后的平台卡片列表：WorkBuddy、DeepSeek、豆包、Codex、Gemini。</summary>
    public List<ProviderQuota> Quotas { get; set; } = new();
}

public static class AiUsageMath
{
    public static DateTime WeekStart(DateTime now)
    {
        var d = now.Date;
        int offset = ((int)d.DayOfWeek + 6) % 7; // 周一为一周开始
        return d.AddDays(-offset);
    }

    public static string FormatCredit(decimal v) => v >= 1000 ? v.ToString("N2") : v.ToString("0.##");
    public static string FormatTokens(long n)
    {
        if (n >= 100_000_000) return (n / 100_000_000.0).ToString("0.##") + " 亿";
        if (n >= 10_000) return (n / 10_000.0).ToString("0.##") + " 万";
        return n.ToString("N0");
    }
    public static string FormatUsd(decimal v) => "$" + v.ToString("0.####");

    public static decimal WorkBuddySum(IEnumerable<UsageSession> sessions, DateTime? from = null)
        => sessions.Where(s => from == null || s.LastActive >= from.Value).Sum(s => s.Credits ?? 0m);

    public static (long Total, long Input, long Output, long CacheRead, decimal Cost) DeepSeekSum(IEnumerable<UsageSession> sessions, DateTime? from = null)
    {
        long total = 0, input = 0, output = 0, cache = 0;
        decimal cost = 0;
        foreach (var s in sessions)
        {
            if (from != null && s.LastActive < from.Value) continue;
            total += s.TotalTokens;
            input += s.InputTokens;
            output += s.OutputTokens;
            cache += s.CacheReadTokens + s.CacheWriteTokens;
            cost += s.EstimatedCostUsd ?? 0m;
        }
        return (total, input, output, cache, cost);
    }

    public static decimal DoubaoSum(IEnumerable<ManualUsageEntry> entries, DateTime? from = null)
        => entries.Where(e => from == null || e.Date.Date >= from.Value.Date).Sum(e => e.Amount);
}