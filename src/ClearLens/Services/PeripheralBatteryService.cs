using System.Globalization;
using System.IO;
using System.Text;
using ClearLens.Models;
using ClearLens.Services.Battery;

namespace ClearLens.Services;

/// <summary>
/// 外设电量服务（v2.7.0 起）：不再读取任何第三方快照，完全由 Maxxing 自己枚举 HID 集合并向设备查询。
/// 每个外层驱动见 Services\Battery\Drivers；设备状态机（宽限、休眠、最后已知值）、历史库、充电记录、
/// 估算与提醒都在这里编排。读不到就如实为空，绝不编造数字。
/// </summary>
public static class PeripheralBatteryService
{
    public const int PollIntervalSeconds = 30;
    private static readonly object Gate = new();

    private sealed class Entry
    {
        public DeviceStatus Status = new();
        public long LastSeenUnix;
        public int MissStreak;
        public DateTime LastSeenAt;
        public DateTime? LastFreshAt;
    }

    private static readonly Dictionary<string, Entry> Entries = new(StringComparer.OrdinalIgnoreCase);
    private static readonly Dictionary<string, long> LastFreshTick = new(StringComparer.OrdinalIgnoreCase);
    private static readonly Dictionary<string, BatteryInsights.ChargeTracker> Trackers = new(StringComparer.OrdinalIgnoreCase);
    private static readonly List<BatteryAlert> PendingAlerts = new();
    private static bool _notifyEnabled = true;

    public static bool NotifyEnabled { get => _notifyEnabled; set { _notifyEnabled = value; if (!value) { lock (Gate) PendingAlerts.Clear(); } } }
    public static int ChargeLimit { get; set; }

    public static string SnapshotPath => Path.Combine(BatteryStore.Dir, "status.json");
    public static string HistoryPath => BatteryStore.HistoryPath;

    public static List<BatteryAlert> DrainAlerts()
    {
        lock (Gate) { var l = PendingAlerts.ToList(); PendingAlerts.Clear(); return l; }
    }

    public static PeripheralSnapshot Load(int lowThreshold = 20, IReadOnlyDictionary<string, int>? alertOverrides = null)
    {
        lock (Gate)
        {
            var snap = new PeripheralSnapshot { ScanTime = DateTime.Now, LowThreshold = Math.Clamp(lowThreshold, 1, 100) };
            long nowUnix = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
            try
            {
                BatteryStore.EnsureLoaded();
                BatteryCharges.EnsureLoaded();
            }
            catch (Exception ex) { snap.ErrorNote = "读取本地电量历史失败：" + ex.Message; }

            PollResult poll;
            try { poll = BatteryEngine.PollAll(BatteryStore.StartupKeys); }
            catch (Exception ex)
            {
                snap.ErrorNote = "原生 HID 轮询失败：" + ex.Message;
                snap.SourcePath = BatteryStore.HistoryPath;
                return snap;
            }

            // ---------- 1. 状态机：本轮看到的刷新；本轮没看到但还在宽限期内保留；否则移除 ----------
            var liveKeys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var liveNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var s in poll.Devices)
            {
                if (string.IsNullOrEmpty(s.Key)) continue;
                liveKeys.Add(s.Key);
                if (!string.IsNullOrWhiteSpace(s.Name)) liveNames.Add(s.Name.Trim());
                bool confirmed = ReadingFreshness.Confirmed(s.Percent, s.Connected, s.Asleep);
                if (confirmed) LastFreshTick[s.Key] = Environment.TickCount64;  // 只有真实读数才推进新鲜度时间戳
                Entries.TryGetValue(s.Key, out var prev);
                Entries[s.Key] = new Entry
                {
                    Status = s, LastSeenUnix = nowUnix, MissStreak = 0, LastSeenAt = snap.ScanTime,
                    LastFreshAt = confirmed ? snap.ScanTime : prev?.LastFreshAt,
                };
            }
            foreach (string k in Entries.Keys.ToList())
            {
                if (liveKeys.Contains(k)) continue;
                var e = Entries[k];
                long graceSec = Math.Max(0, e.Status.GraceSec);
                long since = nowUnix - e.LastSeenUnix;
                // 宽限期只对“物理上还插着、只是协议暂时没应答”的设备生效（比如接收器还在、键盘休眠）；
                // 拔掉接收器或换掉鼠标后 VID/PID 已不在本轮枚举结果里，必须立刻移除，不能靠旧状态撑 30 分钟。
                bool stillAttached = e.Status.Vid == 0 || e.Status.Pid == 0
                                     || poll.PresentProducts.Contains((e.Status.Vid, e.Status.Pid));
                bool inGrace = stillAttached && graceSec > 0 && e.Status.Connected && since < Math.Max(graceSec, 2L * PollIntervalSeconds)
                               && !liveNames.Contains((e.Status.Name ?? "").Trim());
                if (inGrace)
                {
                    e.MissStreak++;
                    if (e.MissStreak >= 2)
                    {
                        e.Status.Percent = -1;
                        e.Status.Asleep = true;
                        e.Status.Charging = false;
                        e.Status.Full = false;
                    }
                }
                else { Entries.Remove(k); LastFreshTick.Remove(k); }
            }
            BatteryCharges.EndMissing(new HashSet<string>(Entries.Keys, StringComparer.OrdinalIgnoreCase), nowUnix);

            // ---------- 2. 生成 UI 模型 + 历史/分析/提醒 ----------
            var effective = Entries.Values.Select(e => e.Status).Where(s => s != null && !string.IsNullOrEmpty(s.Key)).ToList();
            var nameCounts = effective.GroupBy(s => (s.Name ?? "").Trim(), StringComparer.OrdinalIgnoreCase)
                .ToDictionary(g => g.Key, g => g.Count(), StringComparer.OrdinalIgnoreCase);
            var nameSeen = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);

            var alertInputs = new List<BatteryAlerts.Input>();
            long since30d = nowUnix - 30L * 24 * 3600;

            foreach (var st in effective)
            {
                string key = st.Key;
                string name = string.IsNullOrWhiteSpace(st.Name) ? "未知外设" : st.Name.Trim();
                string displayName = name;
                int dupTotal = nameCounts.TryGetValue(name, out int c) ? c : 1;
                if (dupTotal > 1)
                {
                    nameSeen.TryGetValue(name, out int idx);
                    idx++;
                    nameSeen[name] = idx;
                    displayName = name + " " + Circled(idx);
                }

                bool asleep = st.Asleep;
                bool connected = st.Connected;
                int pct = st.Percent;
                bool seenThisPoll = liveKeys.Contains(key);
                DateTime? lastKnownAt = null;
                // 本轮驱动没有返回这台设备（还在宽限期内保留旧值）时，旧百分比不能再冒充“实时读数”。
                bool fresh = seenThisPoll && ReadingFreshness.Confirmed(pct, connected, asleep);

                if (asleep || !connected || !seenThisPoll)
                {
                    var last = BatteryStore.Last(key);
                    if (pct < 0 && last != null) pct = last.Value.Percent;
                    // 休眠/未连接/本轮未应答时“最后读数时间”来自电量历史里的真实采样时间，而不是本轮轮询时间
                    if (last != null) lastKnownAt = DateTimeOffset.FromUnixTimeSeconds(last.Value.Timestamp).LocalDateTime;
                    else if (Entries.TryGetValue(key, out var en)) lastKnownAt = en.LastFreshAt ?? en.LastSeenAt;
                }
                string freshnessText = "";
                bool staleReading = false;
                long lastTick = LastFreshTick.TryGetValue(key, out long lt) ? lt : 0;
                long nowTick = Environment.TickCount64;
                var fstate = ReadingFreshness.Classify(lastTick, nowTick, PollIntervalSeconds * 1000L);
                if (!fresh && connected && !asleep && !st.Unsupported && lastTick > 0 &&
                    fstate is ReadingFreshnessState.Delayed or ReadingFreshnessState.Stale)
                {
                    long ageMin = Math.Max(1, ReadingFreshness.AgeMinutes(lastTick, nowTick));
                    if (fstate == ReadingFreshnessState.Stale) { freshnessText = $"读数已过期约 {ageMin} 分钟"; staleReading = true; }
                    else freshnessText = $"读数延迟约 {ageMin} 分钟";
                }

                // —— 历史采样与充电会话（只在“连着、醒着、有合法读数”时记）——
                if (fresh)
                {
                    try { BatteryStore.Record(key, pct, st.Charging, nowUnix); } catch { }
                }
                try { BatteryCharges.Observe(key, name, connected, asleep, st.Charging, st.Full, st.Percent, nowUnix); } catch { }

                var allPoints = BatteryStore.For(key, since30d, nowUnix);

                // —— 分析 ——
                var runtime = BatteryInsights.EstimateRuntime(allPoints, nowUnix);
                string estimateText = "";
                double runtimeHours = 0;
                if (fresh && !st.Charging && !st.Full && runtime.State == RuntimeState.Ready && runtime.HoursRemaining > 0)
                {
                    runtimeHours = runtime.HoursRemaining;
                    estimateText = $"预计还能用 {BatteryInsights.FormatHours(runtime.HoursRemaining)}";
                }

                var drain = BatteryInsights.DrainRate(allPoints, pct, st.Charging, nowUnix);
                string drainText = "";
                if (fresh && drain.HasData)
                {
                    string span = drain.ObservationHours >= 48 ? $"{drain.ObservationHours / 24:0.#} 天" : $"{drain.ObservationHours:0.#} 小时";
                    drainText = $"最近 {span}掉电 {drain.RateLabel}";
                }

                if (!Trackers.TryGetValue(key, out var tracker)) Trackers[key] = tracker = new BatteryInsights.ChargeTracker();
                tracker.Observe(fresh && st.Charging, pct, nowUnix);

                string chargeText = "";
                int minsToFull = -1;
                if (fresh)
                {
                    if (st.Full || (st.Charging && pct >= 100))
                    {
                        chargeText = "已充满";
                        minsToFull = 0;
                    }
                    else if (st.Charging)
                    {
                        minsToFull = tracker.MinutesToFull(nowUnix);
                        chargeText = minsToFull > 0 ? $"预计{BatteryInsights.ApproxMinutes(minsToFull)}充满" : "充电中，正在记录充电速度";
                    }
                }

                var sessions = BatteryCharges.For(key);
                string lastCharge = "";
                if (sessions.Count > 0) lastCharge = "上次充电：" + BatteryInsights.FormatChargeText(sessions[0]);

                string healthText = "";
                if (st.HasCapacity && st.DesignCapacityMwh > 0 && st.FullChargeCapacityMwh > 0)
                {
                    double h = Math.Clamp(st.FullChargeCapacityMwh * 100.0 / st.DesignCapacityMwh, 0, 150);
                    healthText = $"电池健康 {h:0}%（满充 {st.FullChargeCapacityMwh} / 设计 {st.DesignCapacityMwh} mWh）";
                }

                var dev = new PeripheralDevice
                {
                    Key = key,
                    Name = name,
                    DisplayName = displayName,
                    Kind = MapKind(st.Kind),
                    Via = MapVia(st.Via),
                    Percent = pct >= 0 && pct <= 100 ? pct : null,
                    Live = fresh,
                    Charging = st.Charging,
                    Full = st.Full,
                    Asleep = asleep,
                    Connected = connected,
                    Unsupported = st.Unsupported,
                    Low = connected && !st.Charging && pct >= 0 && pct <= snap.LowThreshold,
                    Detail = MapDetail(st.Detail, st.LevelText),
                    Driver = st.Driver,
                    Vid = st.Vid,
                    UpdatedAt = fresh ? snap.ScanTime : null,
                    LastKnownAt = lastKnownAt,
                    EstimateText = estimateText,
                    DrainText = drainText,
                    ChargeText = chargeText,
                    HealthText = healthText,
                    LastChargeText = lastCharge,
                    FreshnessText = freshnessText,
                    StaleReading = staleReading,
                    RuntimeHours = runtimeHours,
                    ChargeSessions = sessions.Take(12).ToList(),
                };
                foreach (var b in st.Batteries)
                {
                    if (b.Percent < 0 && !b.Charging) continue;
                    dev.Components.Add(new BatteryComponentInfo { Label = MapComponent(b.Name), Percent = b.Percent, Charging = b.Charging });
                }
                foreach (var p in allPoints)
                {
                    dev.History.Add(new BatterySample
                    {
                        Time = DateTimeOffset.FromUnixTimeSeconds(p.Timestamp).LocalDateTime,
                        Percent = p.Percent,
                        Charging = p.Charging,
                    });
                }
                snap.Devices.Add(dev);

                alertInputs.Add(new BatteryAlerts.Input
                {
                    Key = key, Name = displayName, Connected = connected, Asleep = asleep,
                    Charging = st.Charging, Full = st.Full, Percent = st.Percent,
                    RuntimeHours = runtimeHours, ChargeLimit = ChargeLimit,
                    AlertThreshold = alertOverrides != null && alertOverrides.TryGetValue(key, out int ov) ? ov : -2,
                });
            }

            // ---------- 3. 提醒 ----------
            if (_notifyEnabled)
            {
                try
                {
                    var alerts = BatteryAlerts.Evaluate(alertInputs, snap.LowThreshold);
                    if (alerts.Count > 0) PendingAlerts.AddRange(alerts);
                }
                catch { }
            }

            // ---------- 4. 快照元数据 ----------
            // DataUpdated 只表示“最近一次真正从设备读到新读数的时间”，休眠缓存不会推进它
            DateTime? latestReading = null;
            foreach (var d in snap.Devices)
            {
                var t = d.Live ? d.UpdatedAt : d.LastKnownAt;
                if (t.HasValue && (!latestReading.HasValue || t.Value > latestReading.Value)) latestReading = t.Value;
            }
            snap.DataUpdated = latestReading;
            snap.SourceName = "Maxxing 原生 HID 直读";
            snap.SourcePath = BatteryStore.HistoryPath;
            snap.PollMs = poll.ElapsedMs;
            snap.VendorDrivers = poll.VendorDrivers;
            snap.TotalDrivers = poll.TotalDrivers;
            snap.HidCollections = poll.CollectionCount;
            snap.HistoryPoints = BatteryStore.TotalCount;
            snap.ImportedLegacy = BatteryStore.ImportedLegacy;
            snap.SourceNote = $"Maxxing 自己枚举本机 HID 集合（本次 {poll.CollectionCount} 个）并直接向设备发查询，逐个调用 {poll.TotalDrivers} 个驱动，其中 {poll.VendorDrivers} 个品牌协议驱动；本轮耗时 {poll.ElapsedMs} 毫秒。";
            if (snap.Devices.Count == 0)
            {
                snap.ErrorNote = "这一轮没有读到任何外设电量。" +
                                 (poll.Errors.Count > 0 ? "出错：" + string.Join("；", poll.Errors.Take(3)) + "。" : "") +
                                 "无线设备休眠、关机或接收器没插时可能暂时没有读数；软件每 30 秒会自动再查一次。";
            }
            else if (poll.Errors.Count > 0)
            {
                snap.ErrorNote = "部分驱动出错：" + string.Join("；", poll.Errors.Take(3));
            }
            return snap;
        }
    }

    private static string Circled(int n) => n >= 1 && n <= 10 ? ((char)(0x2460 + n - 1)).ToString() : $"#{n}";

    private static PeripheralKind MapKind(DeviceKind k) => k switch
    {
        DeviceKind.Mouse => PeripheralKind.Mouse,
        DeviceKind.Headset => PeripheralKind.Headset,
        DeviceKind.Keyboard => PeripheralKind.Keyboard,
        DeviceKind.Gamepad => PeripheralKind.Controller,
        DeviceKind.Phone => PeripheralKind.Phone,
        DeviceKind.Microphone => PeripheralKind.Microphone,
        DeviceKind.Speaker => PeripheralKind.Speaker,
        _ => PeripheralKind.Other,
    };

    private static string MapVia(string via)
    {
        if (string.IsNullOrWhiteSpace(via)) return "";
        return via.Trim().ToLowerInvariant() switch
        {
            "2.4 ghz receiver" => "2.4 GHz 接收器",
            "2.4ghz receiver" => "2.4 GHz 接收器",
            "usb receiver" => "USB 接收器",
            "usb cable" => "USB 有线",
            "bluetooth" or "bluetooth le" => "蓝牙",
            "hid" => "HID",
            "xinput" => "XInput",
            _ => via.Trim(),
        };
    }

    private static string MapDetail(string detail, string levelText)
    {
        var parts = new List<string>();
        if (!string.IsNullOrWhiteSpace(detail)) parts.Add(detail.Trim());
        if (!string.IsNullOrWhiteSpace(levelText))
        {
            parts.Add(levelText.Trim().ToLowerInvariant() switch { "low" => "电量低", "full" => "电量满", _ => levelText.Trim() });
        }
        return string.Join(" · ", parts);
    }

    private static string MapComponent(string name)
    {
        return (name ?? "").Trim().ToLowerInvariant() switch
        {
            "left" or "l" or "left bud" or "left earbud" => "左耳",
            "right" or "r" or "right bud" or "right earbud" => "右耳",
            "case" or "charging case" or "box" => "充电盒",
            "" => "电池",
            _ => name!.Trim(),
        };
    }

    // ==================== 历史编解码（TSV 行格式，供记录、单测与导入导出复用） ====================

    /// <summary>把 UTF-32 字符码十六进制串解码成设备 key，例如 0000006D... → mchose:v9pro2。</summary>
    public static string DecodeHistoryKey(string hex)
    {
        if (string.IsNullOrWhiteSpace(hex)) return "";
        hex = hex.Trim();
        if (hex.Length % 8 != 0) return "";
        var sb = new StringBuilder(hex.Length / 8);
        for (int i = 0; i < hex.Length; i += 8)
        {
            if (!uint.TryParse(hex.AsSpan(i, 8), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out uint code)) return "";
            if (code > 0 && code <= 0x10FFFF) sb.Append(char.ConvertFromUtf32((int)code));
        }
        return sb.ToString();
    }

    public static Dictionary<string, List<BatterySample>> ParseBatteryHistory(string path)
    {
        var map = new Dictionary<string, List<BatterySample>>(StringComparer.OrdinalIgnoreCase);
        if (!File.Exists(path)) return map;
        try
        {
            foreach (var line in File.ReadLines(path))
            {
                var cols = line.Split('\t');
                if (cols.Length < 3) continue;
                if (!long.TryParse(cols[0].Trim(), out long unix)) continue;
                string key = cols[1].Trim();
                if (key.StartsWith("0x", StringComparison.OrdinalIgnoreCase)) key = key[2..];
                if (key.Length > 0 && key.Length % 8 == 0 && key.All(Uri.IsHexDigit))
                {
                    string decoded = DecodeHistoryKey(key);
                    if (decoded.Length > 0) key = decoded;
                }
                if (key.Length == 0) continue;
                if (!int.TryParse(cols[2].Trim(), out int pct)) continue;
                pct = Math.Clamp(pct, 0, 100);
                bool charging = cols.Length > 3 && cols[3].Trim() is "1" or "true" or "True";
                DateTime time;
                try { time = DateTimeOffset.FromUnixTimeSeconds(unix).LocalDateTime; } catch { continue; }
                if (!map.TryGetValue(key, out var list)) map[key] = list = new List<BatterySample>();
                if (list.Count > 0 && list[^1].Time == time && list[^1].Percent == pct) { list[^1].Charging |= charging; continue; }
                list.Add(new BatterySample { Time = time, Percent = pct, Charging = charging });
            }
            foreach (var list in map.Values)
            {
                list.Sort((a, b) => a.Time.CompareTo(b.Time));
                if (list.Count > 4000) list.RemoveRange(0, list.Count - 4000);
            }
        }
        catch { }
        return map;
    }

    // ==================== CSV 导出 ====================

    /// <summary>生成默认导出文件名：带设备名（单设备）或“全部设备”，避免桌面上多个时间戳文件分不清内容。</summary>
    public static string SuggestCsvFileName(PeripheralSnapshot snap)
    {
        string who = snap.Devices.Count == 1 ? SanitizeFileName(snap.Devices[0].Title) : "全部设备";
        if (who.Length == 0) who = "全部设备";
        return $"Maxxing-外设电量-{who}-{DateTime.Now:yyyyMMdd-HHmm}.csv";
    }

    private static string SanitizeFileName(string? name)
    {
        string s = (name ?? "").Trim();
        foreach (char c in System.IO.Path.GetInvalidFileNameChars()) s = s.Replace(c, '_');
        s = s.Replace(' ', '_').Trim('_', '.');
        return s.Length > 24 ? s[..24] : s;
    }

    public static string ExportCsv(PeripheralSnapshot snap, string path)
    {
        if (string.IsNullOrWhiteSpace(path)) throw new ArgumentException("导出路径为空");
        string? dir = Path.GetDirectoryName(path);
        if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
        var sb = new StringBuilder();
        sb.AppendLine("设备,类型,来源驱动,连接方式,当前电量(%),状态,充电中,更新时间,24小时统计,7天统计,掉电速率,预计可用,充电估计,电池健康,充电次数,上次充电,分部件电量");
        foreach (var d in snap.Devices)
        {
            sb.AppendLine(string.Join(",",
                Csv(d.Title), Csv(d.KindLabel), Csv(d.Driver), Csv(d.Via),
                d.Percent.HasValue ? d.Percent.Value.ToString(CultureInfo.InvariantCulture) : "",
                Csv(d.StatusLabel), d.Charging ? "是" : "否",
                Csv((d.UpdatedAt ?? snap.DataUpdated)?.ToString("yyyy-MM-dd HH:mm:ss") ?? ""),
                Csv(d.HistorySummary24h), Csv(d.HistorySummary7d),
                Csv(d.DrainText), Csv(d.EstimateText), Csv(d.ChargeText), Csv(d.HealthText),
                d.ChargeSessions.Count.ToString(CultureInfo.InvariantCulture), Csv(d.LastChargeText),
                Csv(string.Join(" ", d.Components.Select(c => $"{c.Label} {c.Percent}%")))));
        }
        File.WriteAllText(path, sb.ToString(), new UTF8Encoding(encoderShouldEmitUTF8Identifier: true));
        return path;
    }

    public static string Csv(string? value)
    {
        string s = (value ?? "").Replace("\r", " ").Replace("\n", " ");
        return s.Contains(',') || s.Contains('"') ? "\"" + s.Replace("\"", "\"\"") + "\"" : s;
    }
}
