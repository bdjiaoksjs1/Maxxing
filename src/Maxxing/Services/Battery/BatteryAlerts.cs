namespace Maxxing.Services.Battery;

public enum BatteryAlertKind { Low, Critical, Emergency, Charged, ChargeLimit, ShortRuntime }

public sealed class BatteryAlert
{
    public string Key = "";
    public string Name = "";
    public BatteryAlertKind Kind;
    public string Title = "";
    public string Text = "";
}

/// <summary>低电、充满、充电上限、短续航提醒，规则采用闩锁设计。</summary>
public static class BatteryAlerts
{
    private sealed class Latch
    {
        public bool Low, Critical, Emergency;
        public bool ChargedWarned;
        public bool LimitWarned;
        public bool ShortWarned;
        public int PrevPercent = -1;
    }

    private static readonly object Gate = new();
    private static readonly Dictionary<string, Latch> Latches = new(StringComparer.OrdinalIgnoreCase);

    public sealed class Input
    {
        public string Key = "";
        public string Name = "";
        public bool Connected = true;
        public bool Asleep;
        public bool Charging;
        public bool Full;
        public int Percent = -1;
        public double RuntimeHours; // 0 = 未知
        public int ChargeLimit;     // 0 = 未开启上限提醒，否则 80/85/90
        public int AlertThreshold = -2; // -2 = 跟随全局；-1 = 本设备关闭；5..40 = 本设备自定义阈值
    }

    /// <summary>清空所有闩锁（例如用户改了阈值后调用，下次轮询重新判定）。</summary>
    public static void ResetAll() { lock (Gate) Latches.Clear(); }

    public static void Reset(string key) { lock (Gate) Latches.Remove(key); }

    public static List<BatteryAlert> Evaluate(IEnumerable<Input> inputs, int threshold)
    {
        var alerts = new List<BatteryAlert>();
        lock (Gate)
        {
            foreach (var d in inputs)
            {
                if (string.IsNullOrEmpty(d.Key)) continue;
                if (!Latches.TryGetValue(d.Key, out var st)) { st = new Latch(); Latches[d.Key] = st; }
                if (!d.Connected)
                {
                    // 断开：重置本次充电的告警状态，保留低电闩锁（同一轮放电不重复提醒）
                    st.ChargedWarned = false;
                    st.LimitWarned = false;
                    st.PrevPercent = -1;
                    continue;
                }
                if (d.Asleep) continue;
                int pct = d.Percent;
                bool charging = d.Charging || d.Full;

                if (charging)
                {
                    // 开始/继续充电：低电与短续航闩锁等充满或拔掉后由百分比复位
                    st.Low = st.Critical = st.Emergency = false;
                    st.ShortWarned = false;
                    if (pct >= 0)
                    {
                        if (!st.ChargedWarned && st.PrevPercent >= 0 && st.PrevPercent < 100 && (d.Full || pct >= 100))
                        {
                            st.ChargedWarned = true;
                            alerts.Add(new BatteryAlert { Key = d.Key, Name = d.Name, Kind = BatteryAlertKind.Charged, Title = "充满电了", Text = $"{d.Name} 已经充满（100%），可以拔掉充电线了。" });
                        }
                        if (d.ChargeLimit > 0 && !st.LimitWarned && pct >= d.ChargeLimit && pct < 100)
                        {
                            st.LimitWarned = true;
                            alerts.Add(new BatteryAlert { Key = d.Key, Name = d.Name, Kind = BatteryAlertKind.ChargeLimit, Title = "到充电上限了", Text = $"{d.Name} 已充到 {pct}%，到了设定的 {d.ChargeLimit}% 上限。" });
                        }
                        st.PrevPercent = pct;
                    }
                }
                else
                {
                    st.ChargedWarned = false;
                    st.LimitWarned = false;
                    if (pct >= 0 && pct <= 100)
                    {
// 每设备覆盖：全局默认 + 单设备禁用/自定义阈值。
                        int thresholdHere = d.AlertThreshold == -2 ? threshold : d.AlertThreshold;
                        if (thresholdHere > 0)
                        {
                            if (pct > thresholdHere + 10)
                            {
                                st.Low = st.Critical = st.Emergency = false;
                                st.ShortWarned = false;
                            }
                            else if (pct <= 5 && !st.Emergency)
                            {
                                st.Emergency = st.Critical = st.Low = true;
                                alerts.Add(new BatteryAlert { Key = d.Key, Name = d.Name, Kind = BatteryAlertKind.Emergency, Title = "电量快没了", Text = $"{d.Name} 只剩 {pct}%，请马上充电。" });
                            }
                            else if (pct <= 10 && thresholdHere > 10 && !st.Critical)
                            {
                                st.Critical = st.Low = true;
                                alerts.Add(new BatteryAlert { Key = d.Key, Name = d.Name, Kind = BatteryAlertKind.Critical, Title = "电量很低", Text = $"{d.Name} 只剩 {pct}%，尽快充电。" });
                            }
                            else if (pct <= thresholdHere && !st.Low)
                            {
                                st.Low = true;
                                alerts.Add(new BatteryAlert { Key = d.Key, Name = d.Name, Kind = BatteryAlertKind.Low, Title = "该充电了", Text = $"{d.Name} 还剩 {pct}%，已低于 {thresholdHere}% 提醒线。" });
                            }
                        }
                        if (!st.ShortWarned && d.RuntimeHours > 0 && d.RuntimeHours < 12.0 && pct > thresholdHere && thresholdHere > 0)
                        {
                            st.ShortWarned = true;
                            alerts.Add(new BatteryAlert { Key = d.Key, Name = d.Name, Kind = BatteryAlertKind.ShortRuntime, Title = "续航偏短", Text = $"{d.Name} 按最近使用估算只能再用{BatteryInsights.FormatHours(d.RuntimeHours)}（当前 {pct}%）。" });
                        }
                        st.PrevPercent = pct;
                    }
                }
            }
        }
        return alerts;
    }
}
