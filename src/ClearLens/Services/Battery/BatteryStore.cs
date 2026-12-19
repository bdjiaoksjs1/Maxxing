using System.Globalization;
using System.IO;
using System.Text;

namespace ClearLens.Services.Battery;

/// <summary>一条电量采样（时间戳为 UTC Unix 秒）。</summary>
public readonly record struct BatteryPoint(string Key, long Timestamp, int Percent, bool Charging);

/// <summary>
/// Maxxing 自己的电量历史库：%LOCALAPPDATA%\Maxxing\battery\history.tsv。
/// 文件格式与 BatteryHub 相同（时间戳 \t UTF-32 码点十六进制 key \t 电量 \t 是否充电），
/// 采样规则照搬 history_model.h：同一设备 60 秒内不重复记；普通情况 30 分钟一条；状态改变（充电标记变化）最快 60 秒一条；
/// 保留 30 天、最多 16000 条。
/// 首次运行时会从已卸载的 BatteryHub 留下的 battery_history.tsv 导入一次旧记录（只导入一次，之后完全由 Maxxing 自己采样）。
/// </summary>
public static class BatteryStore
{
    private const int RetentionSeconds = 30 * 24 * 3600;
    private const int RegularIntervalSeconds = 30 * 60;
    private const int StateChangeIntervalSeconds = 60;
    private const int MaxSamples = 16000;
    private const int MaxKeyChars = 256;

    private static readonly object Gate = new();
    private static readonly List<BatteryPoint> Samples = new();
    private static bool _loaded;
    private static long _lastSaveTick;
    private static HashSet<string> _startupKeys = new(StringComparer.OrdinalIgnoreCase);

    public static string Dir => Path.Combine(Storage.DataDir, "battery");
    public static string HistoryPath => Path.Combine(Dir, "history.tsv");
    private static string MigrateMarker => Path.Combine(Dir, "migrated-from-batteryhub.txt");
    public static string LegacyDir => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "WirelessBattery");
    public static bool ImportedLegacy { get; private set; }

    /// <summary>启动时（第一次加载历史时）已有读数的设备 key。供驱动判断“这台设备以前确实有电量”。</summary>
    public static HashSet<string> StartupKeys
    {
        get { EnsureLoaded(); lock (Gate) return new HashSet<string>(_startupKeys, StringComparer.OrdinalIgnoreCase); }
    }

    public static int TotalCount { get { EnsureLoaded(); lock (Gate) return Samples.Count; } }

    public static void EnsureLoaded()
    {
        lock (Gate)
        {
            if (_loaded) return;
            _loaded = true;
            try
            {
                Directory.CreateDirectory(Dir);
                if (!File.Exists(MigrateMarker))
                {
                    bool ownExists = File.Exists(HistoryPath);
                    bool imported = false;
                    if (!ownExists && !Storage.IsDevEdition) imported = TryImportLegacy();
                    if (imported) SaveLocked();
                    try { File.WriteAllText(MigrateMarker, (imported ? "imported " : "no legacy data ") + DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss")); } catch { }
                }
                try { ImportedLegacy = File.Exists(MigrateMarker) && File.ReadAllText(MigrateMarker).StartsWith("imported", StringComparison.Ordinal); } catch { ImportedLegacy = false; }
                LoadHistory();
                _startupKeys = new HashSet<string>(Samples.Select(s => s.Key), StringComparer.OrdinalIgnoreCase);
            }
            catch { }
        }
    }

    private static bool TryImportLegacy()
    {
        string legacyHistory = Path.Combine(LegacyDir, "battery_history.tsv");
        string legacyCharges = Path.Combine(LegacyDir, "charging_history.tsv");
        bool any = false;
        if (File.Exists(legacyHistory))
        {
            foreach (string line in ReadLinesShared(legacyHistory))
            {
                if (DecodeRow(line, out var p)) { Samples.Add(p); any = true; }
            }
            Samples.Sort((a, b) => a.Timestamp.CompareTo(b.Timestamp));
            if (Samples.Count > MaxSamples) Samples.RemoveRange(0, Samples.Count - MaxSamples);
        }
        if (File.Exists(legacyCharges))
        {
            try
            {
                string dst = BatteryCharges.ChargesPath;
                if (!File.Exists(dst))
                {
                    Directory.CreateDirectory(Path.GetDirectoryName(dst)!);
                    File.Copy(legacyCharges, dst, true);
                    any = true;
                }
            }
            catch { }
        }
        return any;
    }

    private static IEnumerable<string> ReadLinesShared(string path)
    {
        var lines = new List<string>();
        try
        {
            using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using var sr = new StreamReader(fs, Encoding.UTF8);
            while (sr.ReadLine() is string l) lines.Add(l);
        }
        catch { }
        return lines;
    }

    private static void LoadHistory()
    {
        Samples.Clear();
        if (!File.Exists(HistoryPath)) return;
        long now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        foreach (string line in ReadLinesShared(HistoryPath))
            if (DecodeRow(line, out var p)) Samples.Add(p);
        Prune(now);
        if (Samples.Count > MaxSamples) Samples.RemoveRange(0, Samples.Count - MaxSamples);
    }

    private static bool Valid(BatteryPoint s) =>
        !string.IsNullOrEmpty(s.Key) && s.Key.Length <= MaxKeyChars && s.Key.IndexOf('\0') < 0 &&
        s.Timestamp >= 946684800L && s.Timestamp <= 4102444800L && s.Percent >= 0 && s.Percent <= 100;

    private static void Prune(long now)
    {
        Samples.RemoveAll(s => !Valid(s) || s.Timestamp < now - RetentionSeconds || s.Timestamp > now + 3600);
        if (Samples.Count > MaxSamples) Samples.RemoveRange(0, Samples.Count - MaxSamples);
    }

    /// <summary>按采样策略决定是否记一条；返回是否写入。</summary>
    public static bool Record(string key, int percent, bool charging, long nowUnix)
    {
        EnsureLoaded();
        var s = new BatteryPoint(key, nowUnix, percent, charging);
        if (!Valid(s)) return false;
        lock (Gate)
        {
            for (int i = Samples.Count - 1; i >= 0; i--)
            {
                if (!string.Equals(Samples[i].Key, key, StringComparison.OrdinalIgnoreCase)) continue;
                long elapsed = s.Timestamp - Samples[i].Timestamp;
                if (elapsed < StateChangeIntervalSeconds) return false;
                if (elapsed < RegularIntervalSeconds && s.Charging == Samples[i].Charging) return false;
                break;
            }
            Samples.Add(s);
            Prune(s.Timestamp);
            SaveLocked();
            return true;
        }
    }

    public static List<BatteryPoint> For(string key, long sinceUnix, long nowUnix)
    {
        EnsureLoaded();
        lock (Gate)
        {
            var list = Samples.Where(s => string.Equals(s.Key, key, StringComparison.OrdinalIgnoreCase) && s.Timestamp >= sinceUnix && s.Timestamp <= nowUnix).ToList();
            list.Sort((a, b) => a.Timestamp.CompareTo(b.Timestamp));
            return list;
        }
    }

    public static List<BatteryPoint> AllFor(string key)
    {
        EnsureLoaded();
        lock (Gate)
        {
            var list = Samples.Where(s => string.Equals(s.Key, key, StringComparison.OrdinalIgnoreCase)).ToList();
            list.Sort((a, b) => a.Timestamp.CompareTo(b.Timestamp));
            return list;
        }
    }

    public static BatteryPoint? Last(string key)
    {
        EnsureLoaded();
        lock (Gate)
        {
            for (int i = Samples.Count - 1; i >= 0; i--)
                if (string.Equals(Samples[i].Key, key, StringComparison.OrdinalIgnoreCase)) return Samples[i];
            return null;
        }
    }

    public static bool ClearDevice(string key)
    {
        EnsureLoaded();
        lock (Gate)
        {
            int removed = Samples.RemoveAll(s => string.Equals(s.Key, key, StringComparison.OrdinalIgnoreCase));
            if (removed > 0) SaveLocked();
            return true;
        }
    }

    public static bool ClearAll()
    {
        EnsureLoaded();
        lock (Gate)
        {
            Samples.Clear();
            SaveLocked();
            return true;
        }
    }

    private static void SaveLocked()
    {
        try
        {
            Directory.CreateDirectory(Dir);
            var sb = new StringBuilder(Samples.Count * 64);
            foreach (var s in Samples)
            {
                string row = EncodeRow(s);
                if (row.Length > 0) { sb.Append(row); sb.Append('\n'); }
            }
            string tmp = HistoryPath + ".tmp";
            File.WriteAllText(tmp, sb.ToString(), new UTF8Encoding(false));
            File.Move(tmp, HistoryPath, true);
            _lastSaveTick = Environment.TickCount64;
        }
        catch { }
    }

    // ---------- 编解码（与 history_model.h 相同的 TSV 格式） ----------

    public static string HexKey(string key)
    {
        var sb = new StringBuilder(key.Length * 8);
        const string digits = "0123456789ABCDEF";
        foreach (char ch in key)
        {
            uint c = ch;
            for (int shift = 28; shift >= 0; shift -= 4) sb.Append(digits[(int)((c >> shift) & 15)]);
        }
        return sb.ToString();
    }

    public static string UnhexKey(string encoded)
    {
        if (string.IsNullOrEmpty(encoded) || encoded.Length % 8 != 0 || encoded.Length > MaxKeyChars * 8) return "";
        var sb = new StringBuilder(encoded.Length / 8);
        for (int i = 0; i < encoded.Length; i += 8)
        {
            uint n = 0;
            for (int j = i; j < i + 8; j++)
            {
                char c = encoded[j];
                int v = c >= '0' && c <= '9' ? c - '0' : c >= 'A' && c <= 'F' ? c - 'A' + 10 : c >= 'a' && c <= 'f' ? c - 'a' + 10 : -1;
                if (v < 0) return "";
                n = (n << 4) | (uint)v;
            }
            if (n == 0 || n > 0xFFFF) return "";
            sb.Append((char)n);
        }
        return sb.ToString();
    }

    private static bool ParseUInt(string text, out long value)
    {
        value = 0;
        if (text.Length == 0 || text.Length > 14) return false;
        foreach (char c in text)
        {
            if (c < '0' || c > '9') return false;
            value = value * 10 + (c - '0');
        }
        return true;
    }

    public static string EncodeRow(BatteryPoint s)
    {
        if (!Valid(s)) return "";
        return s.Timestamp.ToString(CultureInfo.InvariantCulture) + "\t" + HexKey(s.Key) + "\t" + s.Percent.ToString(CultureInfo.InvariantCulture) + "\t" + (s.Charging ? "1" : "0");
    }

    public static bool DecodeRow(string row, out BatteryPoint point)
    {
        point = default;
        row = row.TrimEnd('\r');
        var cols = row.Split('\t');
        if (cols.Length < 4) return false;
        if (!ParseUInt(cols[0], out long ts)) return false;
        string key = UnhexKey(cols[1]);
        if (key.Length == 0) return false;
        if (!ParseUInt(cols[2], out long pct) || pct > 100) return false;
        if (!ParseUInt(cols[3].Trim(), out long charge) || charge > 1) return false;
        var p = new BatteryPoint(key, ts, (int)pct, charge != 0);
        if (!Valid(p)) return false;
        point = p;
        return true;
    }
}