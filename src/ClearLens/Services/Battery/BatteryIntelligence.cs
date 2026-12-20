using System.Globalization;
using System.IO;
using System.Text;

namespace ClearLens.Services.Battery;

public enum RuntimeState { Ready, Charging, Stale, Insufficient, Flat }

public sealed class RuntimeEstimate
{
    public RuntimeState State = RuntimeState.Insufficient;
    public double HoursRemaining;
    public double PercentPerHour;
    public int SampleCount;
    public double ObservationHours;
}

public sealed class DrainRateResult
{
    public bool HasData;
    public double PercentPerHour;
    public double PercentPerDay;
    public double HoursRemaining;
    public double ObservationHours;
    public int PercentDropped;
    public int SampleCount;
    public bool IsMeasured;
    public string RateLabel = "";
    public string StatusReason = "";
}

public sealed class FullChargeRuntimeResult
{
    public bool HasEstimate;
    public double MostRecentHours;
    public double AverageHours;
    public int HistoricalSessions;
}

/// <summary>一次充电记录，字段与充电会话一致。</summary>
public sealed class ChargingSession
{
    public string DeviceKey = "";
    public string DeviceName = "";
    public long StartTime;
    public long EndTime;
    public int StartPercent = -1;
    public int EndPercent = -1;
    public int DurationMinutes;
    public bool Completed;

    public DateTime StartLocal => DateTimeOffset.FromUnixTimeSeconds(StartTime).LocalDateTime;
    public DateTime EndLocal => DateTimeOffset.FromUnixTimeSeconds(EndTime).LocalDateTime;
}

/// <summary>
/// 电量分析与充电记录，逻辑流程：
///  - 剩余续航：保守的“预计还能用多久”（至少 4 个点、2 小时、掉 3%、读数新鲜、连续放电段，充电/数据不足/掉电过慢过快都不给）
///  - 充电耗时：充电中预计多久充满（至少 10 分钟、涨 3%、速率 0.1–5%/分钟）
///  - 掉电速率、满电续航、充电会话记录
/// </summary>
public static class BatteryInsights
{
    public static RuntimeEstimate EstimateRuntime(List<BatteryPoint> input, long now)
    {
        var outEst = new RuntimeEstimate();
        if (input == null || input.Count == 0) return outEst;
        var points = input.OrderBy(p => p.Timestamp).ToList();
        var latest = points[^1];
        if (latest.Timestamp > now + 300 || now - latest.Timestamp > 3 * 3600) { outEst.State = RuntimeState.Stale; return outEst; }
        if (latest.Charging) { outEst.State = RuntimeState.Charging; return outEst; }
        if (latest.Percent == 0) { outEst.State = RuntimeState.Ready; outEst.SampleCount = 1; return outEst; }
        int start = points.Count - 1;
        while (start > 0)
        {
            var prev = points[start - 1];
            var cur = points[start];
            long gap = cur.Timestamp - prev.Timestamp;
            int diff = cur.Percent - prev.Percent;
            if (prev.Charging || cur.Charging || gap <= 0 || gap > 4 * 3600 || diff > 1 || diff < -25) break;
            start--;
        }
        outEst.SampleCount = points.Count - start;
        if (outEst.SampleCount < 4) return outEst;
        outEst.ObservationHours = (latest.Timestamp - points[start].Timestamp) / 3600.0;
        if (outEst.ObservationHours < 2.0) return outEst;
        int drop = points[start].Percent - latest.Percent;
        if (drop < 3) { outEst.State = RuntimeState.Flat; return outEst; }
        outEst.PercentPerHour = drop / outEst.ObservationHours;
        if (outEst.PercentPerHour < 0.02 || outEst.PercentPerHour > 12.0) { outEst.State = RuntimeState.Flat; return outEst; }
        outEst.HoursRemaining = latest.Percent / outEst.PercentPerHour;
        if (double.IsNaN(outEst.HoursRemaining) || double.IsInfinity(outEst.HoursRemaining) || outEst.HoursRemaining > 90.0 * 24.0) { outEst.State = RuntimeState.Flat; return outEst; }
        outEst.State = RuntimeState.Ready;
        return outEst;
    }

    /// <summary>“~3 天 4 小时”“~5 小时”“不到 1 小时”。</summary>
    public static string FormatHours(double hours)
    {
        if (hours < 0 || double.IsNaN(hours) || double.IsInfinity(hours)) return "";
        if (hours < 1) return "不到 1 小时";
        if (hours >= 48)
        {
            int days = (int)(hours / 24);
            int rem = (int)Math.Round(hours - days * 24);
            if (rem >= 24) { days++; rem = 0; }
            return rem == 0 ? $"~{days} 天" : $"~{days} 天 {rem} 小时";
        }
        return $"~{Math.Round(hours):0} 小时";
    }

    /// <summary>紧凑版本（任务栏用）："~3d" / "~5h" / "&lt;1h"。</summary>
    public static string CompactRuntimeText(RuntimeEstimate f)
    {
        if (f.State != RuntimeState.Ready || double.IsNaN(f.HoursRemaining) || f.HoursRemaining < 0 || f.HoursRemaining > 90.0 * 24.0) return "";
        if (f.HoursRemaining > 0 && f.HoursRemaining < 1) return "<1h";
        if (f.HoursRemaining >= 48) return "~" + (long)Math.Round(f.HoursRemaining / 24.0) + "d";
        return "~" + (long)Math.Round(f.HoursRemaining) + "h";
    }

    public static DrainRateResult DrainRate(List<BatteryPoint> inputSamples, int currentPercent, bool isCharging, long now)
    {
        var r = new DrainRateResult();
        if (isCharging) { r.StatusReason = "正在充电"; return r; }
        if (inputSamples == null || inputSamples.Count == 0) { r.StatusReason = "数据不足"; return r; }
        var points = inputSamples.OrderBy(p => p.Timestamp).ToList();
        var latest = points[^1];
        if (now - latest.Timestamp > 3 * 3600) { r.StatusReason = "最近没有新读数"; return r; }
        if (latest.Charging) { r.StatusReason = "正在充电"; return r; }
        int start = points.Count - 1;
        while (start > 0)
        {
            var prev = points[start - 1];
            var cur = points[start];
            long gap = cur.Timestamp - prev.Timestamp;
            int diff = cur.Percent - prev.Percent;
            if (prev.Charging || cur.Charging || gap <= 0 || gap > 4 * 3600 || diff > 1 || diff < -25) break;
            start--;
        }
        r.SampleCount = points.Count - start;
        if (r.SampleCount < 3) { r.StatusReason = "数据不足"; return r; }
        r.ObservationHours = (latest.Timestamp - points[start].Timestamp) / 3600.0;
        if (r.ObservationHours < 1.0) { r.StatusReason = "观察时间太短"; return r; }
        r.PercentDropped = points[start].Percent - latest.Percent;
        if (r.PercentDropped < 2) { r.StatusReason = "掉电还不明显"; return r; }
        r.PercentPerHour = r.PercentDropped / r.ObservationHours;
        if (r.PercentPerHour < 0.05 || r.PercentPerHour > 15.0) { r.StatusReason = "掉电速率超出正常范围"; return r; }
        r.PercentPerDay = r.PercentPerHour * 24.0;
        int effPct = currentPercent >= 0 ? currentPercent : latest.Percent;
        r.HoursRemaining = effPct > 0 ? effPct / r.PercentPerHour : 0.0;
        r.HasData = true;
        r.IsMeasured = r.SampleCount >= 4 && r.ObservationHours >= 2.0;
        r.RateLabel = string.Format(CultureInfo.InvariantCulture, "{0:0.0}%/小时（约 {1:0.0}%/天）", r.PercentPerHour, r.PercentPerDay);
        return r;
    }

    public static FullChargeRuntimeResult FullChargeRuntime(List<BatteryPoint> inputSamples, long now)
    {
        var result = new FullChargeRuntimeResult();
        if (inputSamples == null || inputSamples.Count == 0) return result;
        var points = inputSamples.OrderBy(p => p.Timestamp).ToList();
        var runtimes = new List<double>();
        int segStart = 0;
        for (int i = 1; i < points.Count; i++)
        {
            var prev = points[i - 1];
            var cur = points[i];
            long gap = cur.Timestamp - prev.Timestamp;
            int diff = cur.Percent - prev.Percent;
            bool segBreak = prev.Charging || cur.Charging || gap > 4 * 3600 || diff > 1 || diff < -25;
            if (segBreak || i == points.Count - 1)
            {
                int segEnd = segBreak ? i - 1 : i;
                if (segEnd > segStart)
                {
                    double durHrs = (points[segEnd].Timestamp - points[segStart].Timestamp) / 3600.0;
                    int drop = points[segStart].Percent - points[segEnd].Percent;
                    if (durHrs >= 2.0 && drop >= 4 && (segEnd - segStart + 1) >= 4)
                    {
                        double rate = drop / durHrs;
                        if (rate >= 0.05 && rate <= 15.0)
                        {
                            double full = 100.0 / rate;
                            if (full >= 4.0 && full <= 90.0 * 24.0) runtimes.Add(full);
                        }
                    }
                }
                segStart = i;
            }
        }
        if (runtimes.Count == 0)
        {
            var drain = DrainRate(inputSamples, 100, false, now);
            if (drain.HasData && drain.PercentPerHour > 0.05)
            {
                double rt = 100.0 / drain.PercentPerHour;
                if (rt >= 4.0 && rt <= 90.0 * 24.0) runtimes.Add(rt);
            }
        }
        if (runtimes.Count > 0)
        {
            result.HasEstimate = true;
            result.HistoricalSessions = runtimes.Count;
            result.MostRecentHours = runtimes[^1];
            result.AverageHours = runtimes.Average();
        }
        return result;
    }

    /// <summary>充电进度跟踪器。</summary>
    public sealed class ChargeTracker
    {
        public long StartTime;
        public int StartPercent = -1;
        public int LastPercent = -1;

        public void Observe(bool charging, int percent, long now)
        {
            if (!charging || percent < 0 || percent > 100) { StartPercent = -1; LastPercent = -1; StartTime = 0; return; }
            if (StartPercent < 0 || percent < LastPercent) { StartTime = now; StartPercent = percent; }
            LastPercent = percent;
        }

        /// <summary>距离充满的分钟数；-1 表示暂时算不出来。</summary>
        public int MinutesToFull(long now)
        {
            if (StartPercent < 0 || LastPercent < 0) return -1;
            if (LastPercent >= 100) return 0;
            long elapsed = now - StartTime;
            int rise = LastPercent - StartPercent;
            if (elapsed < 10 * 60 || rise < 3) return -1;
            double perMinute = rise * 60.0 / elapsed;
            if (perMinute < 0.1 || perMinute > 5.0) return -1;
            int minutes = (int)((100 - LastPercent) / perMinute + 0.5);
            return minutes > 24 * 60 ? -1 : minutes;
        }

        public bool WarnedShortRuntime;
        public bool ShouldWarnShortRuntime(double hoursRemaining, bool charging, int percent, int lowThreshold)
        {
            if (charging) { WarnedShortRuntime = false; return false; }
            if (WarnedShortRuntime || hoursRemaining <= 0 || hoursRemaining >= 12.0 || percent < 0) return false;
            if (lowThreshold >= 0 && percent <= lowThreshold) return false;
            WarnedShortRuntime = true;
            return true;
        }
    }

    public static string ApproxMinutes(int mins)
    {
        if (mins < 1) return "不到 1 分钟";
        if (mins < 60) return $"约 {mins} 分钟";
        int h = mins / 60, m = mins % 60;
        return m >= 25 ? $"约 {h + 1} 小时" : m < 5 ? $"约 {h} 小时" : $"约 {h} 小时 {m} 分";
    }

    /// <summary>充电记录结论文案：只有真正到 100% 才算“已充满”；终点低于起点（如 100→99）标为电量回落/校准。</summary>
    public static string ChargeOutcomeLabel(ChargingSession s)
    {
        if (s.EndPercent >= 100) return "已充满";
        if (s.EndPercent < s.StartPercent) return "充电结束 · 电量回落/校准";
        return "充电结束 · 未充满";
    }

    public static string FormatChargeText(ChargingSession s)
    {
        string dur;
        if (s.DurationMinutes >= 60)
        {
            int h = s.DurationMinutes / 60, m = s.DurationMinutes % 60;
            dur = m > 0 ? $"{h} 小时 {m} 分钟" : $"{h} 小时";
        }
        else dur = $"{Math.Max(1, s.DurationMinutes)} 分钟";
        return $"{ChargeOutcomeLabel(s)} · {s.StartPercent}% → {s.EndPercent}%（{dur}，{s.StartLocal:MM-dd HH:mm}）";
    }
}

/// <summary>
/// 充电记录库：%LOCALAPPDATA%\Maxxing\battery\charges.tsv（TSV 文本格式）。
/// 追踪逻辑：设备连着、醒着、在充电就开始一段会话；
/// 停止充电时若持续 ≥60 秒就落一条记录（≥98% 或上报满电视为充满）。
/// </summary>
public static class BatteryCharges
{
    private const int MaxSessions = 500;
    private static readonly object Gate = new();
    private static bool _loaded;
    private static readonly List<ChargingSession> Sessions = new();
    private sealed class Active
    {
        public string Name = "";
        public long StartTime, LastTime;
        public int StartPercent, LastPercent;
        public bool ReportedFull;
    }
    private static readonly Dictionary<string, Active> ActiveCharges = new(StringComparer.OrdinalIgnoreCase);

    public static string ChargesPath => Path.Combine(BatteryStore.Dir, "charges.tsv");

    public static void EnsureLoaded()
    {
        lock (Gate)
        {
            if (_loaded) return;
            _loaded = true;
            try
            {
                if (!File.Exists(ChargesPath)) return;
                bool cleaned = false;
                foreach (string raw in File.ReadLines(ChargesPath))
                {
                    string line = raw.TrimEnd('\r');
                    if (line.Length == 0) continue;
                    var cols = line.Split('\t');
                    if (cols.Length < 8) continue;
                    if (!long.TryParse(cols[0], out long st) || !long.TryParse(cols[1], out long en)) continue;
                    string key = BatteryStore.UnhexKey(cols[2]);
                    if (key.Length == 0) continue;
                    string name = BatteryStore.UnhexKey(cols[3]);
                    if (!int.TryParse(cols[4], out int sp) || !int.TryParse(cols[5], out int ep) || !int.TryParse(cols[6], out int dur)) continue;
                    bool storedCompleted = cols[7].Trim() == "1";
                    // 历史清洗：端点没到 100% 的“已充满”记录（例如 100→99）一律改回未充满，界面按回落/校准显示
                    bool completed = storedCompleted && ep >= 100;
                    if (storedCompleted && !completed) cleaned = true;
                    Sessions.Add(new ChargingSession
                    {
                        DeviceKey = key, DeviceName = name, StartTime = st, EndTime = en,
                        StartPercent = sp, EndPercent = ep, DurationMinutes = dur, Completed = completed
                    });
                }
                if (Sessions.Count > MaxSessions) Sessions.RemoveRange(0, Sessions.Count - MaxSessions);
                if (cleaned) SaveLocked();
            }
            catch { }
        }
    }

    private static void SaveLocked()
    {
        try
        {
            Directory.CreateDirectory(BatteryStore.Dir);
            var sb = new StringBuilder();
            foreach (var s in Sessions)
            {
                sb.Append(s.StartTime).Append('\t').Append(s.EndTime).Append('\t')
                  .Append(BatteryStore.HexKey(s.DeviceKey)).Append('\t')
                  .Append(BatteryStore.HexKey(s.DeviceName)).Append('\t')
                  .Append(s.StartPercent).Append('\t').Append(s.EndPercent).Append('\t')
                  .Append(s.DurationMinutes).Append('\t').Append(s.Completed ? '1' : '0').Append('\n');
            }
            string tmp = ChargesPath + ".tmp";
            File.WriteAllText(tmp, sb.ToString(), new UTF8Encoding(false));
            File.Move(tmp, ChargesPath, true);
        }
        catch { }
    }

    /// <summary>每轮轮询对每台设备调用一次。</summary>
    public static void Observe(string key, string name, bool connected, bool asleep, bool charging, bool full, int percent, long now)
    {
        EnsureLoaded();
        lock (Gate)
        {
            bool isCharging = connected && !asleep && charging;
            if (isCharging)
            {
                if (!ActiveCharges.TryGetValue(key, out var c))
                {
                    c = new Active
                    {
                        Name = name, StartTime = now, LastTime = now,
                        StartPercent = percent >= 0 ? percent : 0,
                        LastPercent = percent >= 0 ? percent : 0,
                        ReportedFull = full || percent >= 100,
                    };
                    ActiveCharges[key] = c;
                }
                else
                {
                    c.LastTime = now;
                    if (percent >= 0) c.LastPercent = percent;
                    if (full || percent >= 100) c.ReportedFull = true;
                }
            }
            else if (ActiveCharges.TryGetValue(key, out var c))
            {
                long durSec = now - c.StartTime;
                if (durSec >= 60 && c.StartPercent >= 0)
                {
                    int endPct = percent >= 0 ? percent : c.LastPercent;
                    Sessions.Add(new ChargingSession
                    {
                        DeviceKey = key, DeviceName = c.Name.Length > 0 ? c.Name : name,
                        StartTime = c.StartTime, EndTime = now,
                        StartPercent = c.StartPercent, EndPercent = endPct,
                        DurationMinutes = (int)(durSec / 60),
                        // 只有真正到 100% 才算充满；端点 99% 或低于起点（100→99 回落）都不算
                        Completed = endPct >= 100,
                    });
                    if (Sessions.Count > MaxSessions) Sessions.RemoveAt(0);
                    SaveLocked();
                }
                ActiveCharges.Remove(key);
            }
        }
    }

    /// <summary>设备已经从轮询结果里消失时，把它的进行中充电会话收尾，避免永远挂着。</summary>
    public static void EndMissing(HashSet<string> presentKeys, long now)
    {
        EnsureLoaded();
        lock (Gate)
        {
            foreach (string key in ActiveCharges.Keys.Where(k => !presentKeys.Contains(k)).ToList())
            {
                var c = ActiveCharges[key];
                long durSec = now - c.StartTime;
                if (durSec >= 60 && c.StartPercent >= 0)
                {
                    Sessions.Add(new ChargingSession
                    {
                        DeviceKey = key, DeviceName = c.Name, StartTime = c.StartTime, EndTime = now,
                        StartPercent = c.StartPercent, EndPercent = c.LastPercent,
                        DurationMinutes = (int)(durSec / 60),
                        Completed = c.LastPercent >= 100,
                    });
                    if (Sessions.Count > MaxSessions) Sessions.RemoveAt(0);
                    SaveLocked();
                }
                ActiveCharges.Remove(key);
            }
        }
    }

    public static List<ChargingSession> For(string key)
    {
        EnsureLoaded();
        lock (Gate) return Sessions.Where(s => string.Equals(s.DeviceKey, key, StringComparison.OrdinalIgnoreCase)).OrderByDescending(s => s.StartTime).ToList();
    }

    public static List<ChargingSession> All()
    {
        EnsureLoaded();
        lock (Gate) return Sessions.OrderByDescending(s => s.StartTime).ToList();
    }

    public static void Clear(string key)
    {
        EnsureLoaded();
        lock (Gate)
        {
            if (Sessions.RemoveAll(s => string.Equals(s.DeviceKey, key, StringComparison.OrdinalIgnoreCase)) > 0) SaveLocked();
        }
    }

    public static void ClearAll()
    {
        EnsureLoaded();
        lock (Gate) { Sessions.Clear(); SaveLocked(); }
    }
}