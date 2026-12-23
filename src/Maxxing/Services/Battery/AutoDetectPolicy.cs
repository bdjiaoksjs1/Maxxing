using System.Globalization;
using System.IO;
using System.Text;

namespace Maxxing.Services.Battery;

// 自动探测的安全阀：默认关闭自动探测，因为向未知设备发协议帧可能把设备一直唤醒、
// 锁死 HID 通道，甚至把固件升级器（bootloader）当成运行中的固件。Maxxing 为了“插上任意品牌
// 都能读到电量”默认保持自动探测开启，但必须带上这套硬排除 + 退避策略：
//   1. NeverProbe：索尼/微软/任天堂手柄与几个已知会被错帧打坏的产品，永不下发任何帧；
//   2. LooksLikeBootloader：名称含 boot/dfu/firmware/upgrade/updater 或独立词 isp/ota 的设备不碰；
//   3. 确认成功的协议族写入磁盘，重启后只问这个族；没确认的族按 立即、立即、5、10、20 分钟退避，
//      第六次以后每小时一次；只答“不在线/休眠”但没电量的族会被钉住（pin），其它族不得再碰；
//   4. 乱序/错帧排除表（AutoDetectNotCompx）里的产品永远不喂 Compx / Semico 帧。
public static class AutoDetectPolicy
{
    private sealed class Entry
    {
        public bool Confirmed;
        public int Misses;
        public long NextTrySeconds;
        public long LastAskSeconds;
    }

    private static readonly object Gate = new();
    private static readonly Dictionary<string, Entry> Memory = new(StringComparer.Ordinal);
    private static readonly Dictionary<(ushort Vid, ushort Pid), string> ConfirmedFamily = new();
    private static readonly Dictionary<(ushort Vid, ushort Pid), string> Pinned = new();
    private static readonly List<(ushort Vid, ushort Pid)> Pending = new();
    private static bool _loaded;

    /// <summary>单元测试可关闭持久化，避免污染真实数据目录。</summary>
    public static bool PersistenceEnabled { get; set; } = true;

    public static string MemoryPath => Path.Combine(BatteryStore.Dir, "autodetect-confirmed.tsv");

    public static long NowSeconds() => DateTimeOffset.UtcNow.ToUnixTimeSeconds();

    public static string Key(string family, ushort vid, ushort pid) =>
        string.Create(CultureInfo.InvariantCulture, $"{family}:{vid:X4}:{pid:X4}");

    // 自动探测的硬排除规则：型号名命中即跳过。
    public static bool NeverProbe(ushort vid, ushort pid)
    {
        if (vid == 0x054C || vid == 0x045E || vid == 0x057E) return true;  // 索尼 / 微软 / 任天堂手柄
        return (vid, pid) is (0x0ECB, 0x20D9)   // AKG N9 Hybrid Airoha 接收器：错帧会锁死 HID 通道直到重插
            or (0x03F0, 0x0D93)                 // HyperX Cloud Stinger 2 Wireless：连发查询会打掉接收器
            or (0x3554, 0xFA09) or (0x3554, 0xFB40) // BY 键盘接收器：每个请求都会把它唤醒
            or (0x1915, 0xAC0B);                // Sprime bootloader：电量帧绝不能到达
    }

    // 判断型号名是否像 bootloader。
    public static bool LooksLikeBootloader(string? productName)
    {
        if (string.IsNullOrEmpty(productName)) return false;
        string lower = productName.ToLowerInvariant();
        foreach (string part in new[] { "boot", "dfu", "firmware", "upgrade", "updater" })
            if (lower.Contains(part, StringComparison.Ordinal)) return true;
        // isp 也出现在 display 里，所以短词只按整词匹配。
        foreach (string word in new[] { "isp", "ota" })
        {
            int pos = lower.IndexOf(word, StringComparison.Ordinal);
            while (pos >= 0)
            {
                bool left = pos == 0 || !char.IsLetterOrDigit(lower[pos - 1]);
                bool right = pos + word.Length >= lower.Length || !char.IsLetterOrDigit(lower[pos + word.Length]);
                if (left && right) return true;
                pos = lower.IndexOf(word, pos + 1, StringComparison.Ordinal);
            }
        }
        return false;
    }

    // 退避节奏：第 3 次失败起依次等待 5、10、20 分钟。
    public static long DelayAfterMisses(int misses)
    {
        if (misses <= 2) return 0;
        int doublings = Math.Min(misses - 3, 4);
        return 300L << doublings;
    }

    public static bool IsNotCompx(ushort vid, ushort pid) => AutoDetectNotCompx.Contains(vid, pid);

    private static void EnsureLoadedLocked()
    {
        if (_loaded) return;
        _loaded = true;
        if (!PersistenceEnabled) return;
        try
        {
            if (!File.Exists(MemoryPath)) return;
            foreach (string line in File.ReadAllLines(MemoryPath))
            {
                string[] f = line.Split('\t');
                if (f.Length < 4 || f[0].Length == 0) continue;
                if (!int.TryParse(f[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out int confirmed) || confirmed == 0) continue;
                if (!int.TryParse(f[2], NumberStyles.Integer, CultureInfo.InvariantCulture, out _)) continue;
                if (!long.TryParse(f[3], NumberStyles.Integer, CultureInfo.InvariantCulture, out _)) continue;
                Memory[f[0]] = new Entry { Confirmed = true };
                if (TryParseProduct(f[0], out ushort vid, out ushort pid, out string family))
                    ConfirmedFamily[(vid, pid)] = family;
            }
        }
        catch { }
    }

    private static bool TryParseProduct(string key, out ushort vid, out ushort pid, out string family)
    {
        vid = 0; pid = 0; family = "";
        string[] parts = key.Split(':');
        if (parts.Length < 3) return false;
        family = parts[0];
        return ushort.TryParse(parts[^2], NumberStyles.HexNumber, CultureInfo.InvariantCulture, out vid)
            && ushort.TryParse(parts[^1], NumberStyles.HexNumber, CultureInfo.InvariantCulture, out pid);
    }

    private static bool IsConfirmedLocked(string family, ushort vid, ushort pid)
    {
        if (ConfirmedFamily.TryGetValue((vid, pid), out string? f)) return f == family;
        return Memory.TryGetValue(Key(family, vid, pid), out Entry? e) && e.Confirmed;
    }

    public static bool IsConfirmed(string family, ushort vid, ushort pid)
    {
        lock (Gate) { EnsureLoadedLocked(); return IsConfirmedLocked(family, vid, pid); }
    }

    public static bool ShouldTry(string family, ushort vid, ushort pid, long now)
    {
        if (NeverProbe(vid, pid) || AutoDetectNotCompx.Contains(vid, pid) && (family == "compx" || family == "semico"))
            return false;
        lock (Gate)
        {
            EnsureLoadedLocked();
            if (Pinned.TryGetValue((vid, pid), out string? pin) && pin != family) return false;
            if (ConfirmedFamily.TryGetValue((vid, pid), out string? conf) && conf != family) return false;
            if (Memory.TryGetValue(Key(family, vid, pid), out Entry? e))
            {
                if (e.Confirmed) return true;
                if (now < e.NextTrySeconds) return false;
            }
            return true;
        }
    }

    // 记录本轮真的有候选被送进该族（不一定有匹配的 HID 布局）；CommitFamily 会统一结算。
    public static void NoteAttempt(string family, ushort vid, ushort pid)
    {
        lock (Gate)
        {
            var item = (vid, pid);
            if (!Pending.Contains(item)) Pending.Add(item);
        }
    }

    public static bool AskedRecently(string family, ushort vid, ushort pid, long now, long intervalSeconds)
    {
        lock (Gate)
        {
            EnsureLoadedLocked();
            if (!Memory.TryGetValue(Key(family, vid, pid), out Entry? e)) return false;
            return e.LastAskSeconds != 0 && now - e.LastAskSeconds < intervalSeconds;
        }
    }

    public static void Record(string family, ushort vid, ushort pid, bool answered, bool keepTrying, long now, bool persist = true)
    {
        lock (Gate)
        {
            EnsureLoadedLocked();
            if (NeverProbe(vid, pid)) return;
            string key = Key(family, vid, pid);
            if (!Memory.TryGetValue(key, out Entry? e)) { e = new Entry(); Memory[key] = e; }
            e.LastAskSeconds = now;
            if (e.Confirmed) return;
            if (answered)
            {
                e.Confirmed = true; e.Misses = 0; e.NextTrySeconds = 0;
                ConfirmedFamily[(vid, pid)] = family;
                Pinned.Remove((vid, pid));
                if (persist && PersistenceEnabled) SaveLocked();
            }
            else
            {
                e.Misses++;
                if (keepTrying) Pinned[(vid, pid)] = family;  // 答而不给电量：只允许这个族继续问
                // 超过 5 次以后: 未钉住的每小时一次；钉住（仅答“不在线/休眠”）的最多 20 分钟一次。
                if (!keepTrying && e.Misses >= 6) e.NextTrySeconds = now + 3600;
                else e.NextTrySeconds = now + DelayAfterMisses(keepTrying ? Math.Min(e.Misses, 5) : e.Misses);
            }
        }
    }

    public static void BeginPoll()
    {
        lock (Gate) { EnsureLoadedLocked(); Pending.Clear(); }
    }

    public static List<(ushort Vid, ushort Pid)> TakePending()
    {
        lock (Gate) { var r = new List<(ushort, ushort)>(Pending); Pending.Clear(); return r; }
    }

    // 每轮结束结算某个协议族的尝试结果：拿到真实 1..100 读数才算确认；只拿到休眠/不在线/无读数
    // 算“答了但没电量”，钉住该族；完全没应答记一次失败。已确认但本轮没应答的设备 Claim 住，
    // 让上层保留上次读数并进入宽限期，而不是掉进“未读到电量”的列表。
    public static void CommitFamily(PollContext ctx, string family, int outBefore, long now, bool persist = true)
    {
        var pending = TakePending();
        foreach (var (vid, pid) in pending)
        {
            if (AutoDetectPolicy.NeverProbe(vid, pid)) continue;
            bool any = false, level = false;
            for (int i = outBefore; i < ctx.Out.Count; i++)
            {
                var s = ctx.Out[i];
                if (s.Vid != vid || s.Pid != pid) continue;
                any = true;
                if (s.Connected && !s.Asleep && s.Percent >= 0) level = true;
            }
            if (level)
            {
                Record(family, vid, pid, true, false, now, persist);
            }
            else if (any)
            {
                // 有应答但没电量（休眠/接收器在但设备离线）：钉住这个族，别让别的协议族再发帧。
                lock (Gate) { Pinned[(vid, pid)] = family; }
                Record(family, vid, pid, false, true, now, persist);
            }
            else
            {
                bool known;
                lock (Gate) { EnsureLoadedLocked(); known = IsConfirmedLocked(family, vid, pid); }
                if (known) ctx.Claim(vid, pid);
                Record(family, vid, pid, false, false, now, persist);
            }
        }
    }

    public static void DropPending()
    {
        lock (Gate) Pending.Clear();
    }

    public static void ResetForTests()
    {
        lock (Gate) { Memory.Clear(); ConfirmedFamily.Clear(); Pinned.Clear(); Pending.Clear(); _loaded = false; }
    }

    public static void ReloadForTests()
    {
        lock (Gate) { Memory.Clear(); ConfirmedFamily.Clear(); Pinned.Clear(); Pending.Clear(); _loaded = false; }
    }

    private static void SaveLocked()
    {
        try
        {
            Directory.CreateDirectory(BatteryStore.Dir);
            string tmp = MemoryPath + ".tmp";
            var sb = new StringBuilder();
            foreach (var kv in Memory.OrderBy(k => k.Key, StringComparer.Ordinal))
                if (kv.Value.Confirmed)
                    sb.Append(kv.Key).Append("\t1\t0\t0\n");
            File.WriteAllText(tmp, sb.ToString(), new UTF8Encoding(false));
            File.Move(tmp, MemoryPath, overwrite: true);
        }
        catch { }
    }
}
