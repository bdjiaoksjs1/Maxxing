using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;

namespace Maxxing.Services;

public sealed class UsageEntry
{
    public string Name { get; set; } = "";
    public string Path { get; set; } = "";
    public double Seconds { get; set; }
}

public sealed class DayUsage
{
    public Dictionary<string, UsageEntry> Apps { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    /// <summary>当天每小时累计秒数，用于“每小时活跃”热力条。</summary>
    public double[] Hours { get; set; } = new double[24];
}

public sealed class UsageAggregate
{
    public string Exe { get; set; } = "";
    public string Name { get; set; } = "";
    public string Path { get; set; } = "";
    public double Seconds { get; set; }
    public string Category { get; set; } = "其他";
    public string TimeText => UsageTimeService.FormatDuration(Seconds);
}

/// <summary>
/// 前台窗口计时：只有窗口在前台才累加，键鼠空闲超过阈值就暂停，避免把挂着不管的时间算进去。
/// 数据按天存在 usage-time.json，一天一条，关闭软件后仍然保留。
/// </summary>
public static class UsageTimeService
{
    private static readonly object Gate = new();
    private static Dictionary<string, DayUsage> _days = new(StringComparer.Ordinal);
    private static bool _loaded;
    private static bool _dirty;
    private static int _revision;
    private static readonly object SaveIoGate = new();
    private static int _backgroundSaving;
    private static DateTime _lastSave = DateTime.MinValue;
    private static DateTime _lastTick = DateTime.MinValue;
    private static string _lastDate = "";

    public static bool Enabled { get; set; } = true;
    public static int IdleSeconds { get; set; } = 120;

    public static string FilePath => System.IO.Path.Combine(Storage.DataDir, "usage-time.json");
    public static string CurrentApp { get; private set; } = "";
    public static bool IsIdle { get; private set; }

    private static readonly JsonSerializerOptions JsonOpt = new()
    {
        WriteIndented = false,
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    public static void Load()
    {
        lock (Gate)
        {
            if (_loaded) return;
            _loaded = true;
            try
            {
                if (File.Exists(FilePath))
                {
                    var raw = JsonSerializer.Deserialize<Dictionary<string, DayUsage>>(File.ReadAllText(FilePath), JsonOpt);
                    if (raw != null)
                    {
                        foreach (var kv in raw)
                        {
                            if (kv.Value?.Hours is not { Length: 24 }) { if (kv.Value != null) kv.Value.Hours = new double[24]; }
                            if (kv.Value == null) continue;
                            kv.Value.Apps ??= new Dictionary<string, UsageEntry>(StringComparer.OrdinalIgnoreCase);
                            // 旧版把开发版（Maxxing-Dev）自身也记了进去，读取时顺手清掉这类记录，避免占着“最常使用”。
                            bool removedSelf = false;
                            foreach (var selfKey in kv.Value.Apps.Keys.Where(k => k.StartsWith("maxxing", StringComparison.OrdinalIgnoreCase)).ToList())
                            {
                                kv.Value.Apps.Remove(selfKey);
                                removedSelf = true;
                            }
                            if (removedSelf)
                            {
                                double remain = kv.Value.Apps.Values.Sum(a => a.Seconds);
                                double hoursSum = kv.Value.Hours.Sum();
                                if (hoursSum > remain && hoursSum > 0)
                                    for (int hi = 0; hi < 24; hi++) kv.Value.Hours[hi] *= remain / hoursSum;
                            }
                            _days[kv.Key] = kv.Value;
                        }
                    }
                }
            }
            catch { }
        }
    }

    public static bool SuppressSave { get; set; }

    public static void SaveIfDue(bool force = false)
    {
        string? json = null;
        int revAtSnapshot = 0;
        lock (Gate)
        {
            if (SuppressSave) return;
            if (!_dirty) return;
            if (!force && (DateTime.UtcNow - _lastSave).TotalSeconds < 20) return;
            // 只留最近 180 天，避免文件无限增长。清理动作修改了数据，记入新版本号。
            var cutoff = DateTime.Today.AddDays(-180).ToString("yyyy-MM-dd");
            bool pruned = false;
            foreach (var key in _days.Keys.Where(k => string.CompareOrdinal(k, cutoff) < 0).ToList())
            {
                _days.Remove(key);
                pruned = true;
            }
            if (pruned) _revision++;
            revAtSnapshot = _revision;
            json = JsonSerializer.Serialize(_days, JsonOpt);
        }

        // 磁盘写入放到 Gate 锁外，避免慢磁盘 IO 长时间占锁阻塞前台应用统计查询；
        // 修复旧版 Bug：原代码在写盘前先把 _dirty=false 且吞掉异常，一旦写盘失败这 20 秒使用数据将永久丢失！
        // 现在只有写盘成功且期间没有新的数据修订时才清除 _dirty；写失败保留 _dirty=true 下次自动重试。
        lock (SaveIoGate)
        {
            try
            {
                Directory.CreateDirectory(Storage.DataDir);
                AtomicFile.WriteAllText(FilePath, json, Encoding.UTF8);
                lock (Gate)
                {
                    if (_revision == revAtSnapshot) _dirty = false;
                    _lastSave = DateTime.UtcNow;
                }
            }
            catch { }
        }
    }

    /// <summary>
    /// 供 UI 线程每秒 Tick 调用：把周期性落盘放到后台线程执行（带重入去重），杜绝 UI 线程每 20 秒同步序列化+写磁盘造成的卡顿。
    /// 关闭程序时仍调用同步的 SaveIfDue(force: true) 保证数据落盘。
    /// </summary>
    public static void SaveIfDueInBackground()
    {
        if (Interlocked.CompareExchange(ref _backgroundSaving, 1, 0) != 0) return;
        ThreadPool.QueueUserWorkItem(_ =>
        {
            try { SaveIfDue(false); }
            finally { Interlocked.Exchange(ref _backgroundSaving, 0); }
        });
    }

    /// <summary>每秒调用一次。返回当前前台应用名（空闲时为空）。</summary>
    public static string Tick()
    {
        var now = DateTime.Now;
        var elapsed = _lastTick == DateTime.MinValue ? 0 : (now - _lastTick).TotalSeconds;
        _lastTick = now;
        if (elapsed <= 0 || elapsed > 15) elapsed = 1; // 睡眠唤醒、断点调试后不补记

        if (!Enabled) { CurrentApp = ""; return ""; }
        Load();

        var (exe, name, path) = ForegroundApp();
        bool idle = IdleMilliseconds() >= IdleSeconds * 1000;
        IsIdle = idle;
        if (idle || exe.Length == 0)
        {
            CurrentApp = "";
            return "";
        }
        CurrentApp = name;

        string dayKey = now.ToString("yyyy-MM-dd");
        if (dayKey != _lastDate) _lastDate = dayKey;
        lock (Gate)
        {
            if (!_days.TryGetValue(dayKey, out var day))
            {
                day = new DayUsage();
                _days[dayKey] = day;
            }
            if (!day.Apps.TryGetValue(exe, out var entry))
            {
                entry = new UsageEntry { Name = name, Path = path };
                day.Apps[exe] = entry;
            }
            entry.Seconds += elapsed;
            if (!string.IsNullOrEmpty(name)) entry.Name = name;
            if (entry.Path.Length == 0) entry.Path = path;
            day.Hours[now.Hour] += elapsed;
            _dirty = true;
            _revision++;
        }
        return name;
    }

    public static List<UsageAggregate> Aggregate(DateTime fromDate, DateTime toDate)
    {
        Load();
        var map = new Dictionary<string, UsageAggregate>(StringComparer.OrdinalIgnoreCase);
        lock (Gate)
        {
            for (var d = fromDate.Date; d <= toDate.Date; d = d.AddDays(1))
            {
                if (!_days.TryGetValue(d.ToString("yyyy-MM-dd"), out var day)) continue;
                foreach (var kv in day.Apps)
                {
                    if (!map.TryGetValue(kv.Key, out var agg))
                    {
                        agg = new UsageAggregate
                        {
                            Exe = kv.Key,
                            Name = kv.Value.Name,
                            Path = kv.Value.Path,
                            Category = UsageCategory.Of(kv.Key, kv.Value.Name),
                        };
                        map[kv.Key] = agg;
                    }
                    agg.Seconds += kv.Value.Seconds;
                }
            }
        }
        return map.Values.OrderByDescending(a => a.Seconds).ToList();
    }

    public static double TotalSeconds(DateTime fromDate, DateTime toDate)
        => Aggregate(fromDate, toDate).Sum(a => a.Seconds);

    public static double[] HourTotals(DateTime date)
    {
        Load();
        lock (Gate)
            return _days.TryGetValue(date.ToString("yyyy-MM-dd"), out var day) ? (double[])day.Hours.Clone() : new double[24];
    }

    public static List<(DateTime Date, double Seconds)> DailySeries(DateTime fromDate, DateTime toDate)
    {
        Load();
        var list = new List<(DateTime, double)>();
        lock (Gate)
        {
            for (var d = fromDate.Date; d <= toDate.Date; d = d.AddDays(1))
                list.Add((d, _days.TryGetValue(d.ToString("yyyy-MM-dd"), out var day) ? day.Apps.Values.Sum(a => a.Seconds) : 0));
        }
        return list;
    }

    /// <summary>记录了多少天，以及最早一天。</summary>
    public static (int Days, DateTime? First) Coverage()
    {
        Load();
        lock (Gate)
        {
            if (_days.Count == 0) return (0, null);
            var first = _days.Keys.OrderBy(k => k, StringComparer.Ordinal).First();
            return (_days.Count, DateTime.TryParse(first, out var d) ? d : null);
        }
    }

    public static void ClearAll()
    {
        lock (Gate)
        {
            _days.Clear();
            _dirty = true;
            SaveIfDue(force: true);
        }
    }

    public static string ExportCsv(string targetPath, DateTime? fromDate = null, DateTime? toDate = null)
    {
        Load();
        var sb = new StringBuilder();
        sb.AppendLine("日期,应用,进程,分类,时长秒,时长");
        string? fromKey = fromDate?.Date.ToString("yyyy-MM-dd");
        string? toKey = toDate?.Date.ToString("yyyy-MM-dd");
        lock (Gate)
        {
            foreach (var dayKey in _days.Keys.OrderBy(k => k, StringComparer.Ordinal))
            {
                if (fromKey != null && string.CompareOrdinal(dayKey, fromKey) < 0) continue;
                if (toKey != null && string.CompareOrdinal(dayKey, toKey) > 0) continue;
                foreach (var kv in _days[dayKey].Apps.OrderByDescending(a => a.Value.Seconds))
                {
                    sb.AppendLine(string.Join(',',
                        dayKey,
                        Csv(kv.Value.Name),
                        Csv(kv.Key),
                        UsageCategory.Of(kv.Key, kv.Value.Name),
                        kv.Value.Seconds.ToString("0"),
                        FormatDuration(kv.Value.Seconds)));
                }
            }
        }
        Directory.CreateDirectory(System.IO.Path.GetDirectoryName(targetPath)!);
        File.WriteAllText(targetPath, sb.ToString(), new UTF8Encoding(true));
        return targetPath;
    }

    private static string Csv(string s) => s.Contains(',') || s.Contains('"') ? "\"" + s.Replace("\"", "\"\"") + "\"" : s;

    public static string FormatDuration(double seconds)
    {
        if (seconds < 60) return $"{seconds:0} 秒";
        if (seconds < 3600) return $"{seconds / 60:0} 分钟";
        var h = seconds / 3600;
        return h < 10 ? $"{h:0.0} 小时" : $"{h:0} 小时";
    }

    // ==================== 前台窗口与空闲 ====================

    private static (string Exe, string Name, string Path) ForegroundApp()
    {
        try
        {
            IntPtr hwnd = GetForegroundWindow();
            if (hwnd == IntPtr.Zero) return ("", "", "");
            GetWindowThreadProcessId(hwnd, out uint pid);
            if (pid == 0) return ("", "", "");
            // 每次重新取进程名，避免进程退出后 PID 被复用导致把新进程错记到旧进程头上。
            using var p = Process.GetProcessById((int)pid);
            string exe = p.ProcessName.ToLowerInvariant();
            // 稳定版进程名 Maxxing、开发版进程名 Maxxing-Dev，都算自身，不记入使用时长。
            if (exe.StartsWith("maxxing", StringComparison.Ordinal))
                return ("", "", "");
            if (ProcMeta.TryGetValue(exe, out var m)) return (exe, m.Name, m.Path);
            string path = "";
            try { path = OccupancyService.GetProcessPath((int)pid, resolveFinal: false); } catch { }
            string title = FriendlyName(exe, path);
            ProcMeta[exe] = (title, path);
            return (exe, title, path);
        }
        catch
        {
            return ("", "", "");
        }
    }

    private static readonly Dictionary<string, (string Name, string Path)> ProcMeta = new(StringComparer.OrdinalIgnoreCase);

    private static string FriendlyName(string exe, string path)
    {
        try
        {
            if (!string.IsNullOrEmpty(path))
            {
                var info = FileVersionInfo.GetVersionInfo(path);
                var desc = info.FileDescription?.Trim();
                if (!string.IsNullOrEmpty(desc) && desc.Length <= 40) return desc;
                if (!string.IsNullOrEmpty(info.ProductName) && info.ProductName!.Length <= 40) return info.ProductName!;
            }
        }
        catch { }
        return exe.Length > 0 ? char.ToUpperInvariant(exe[0]) + exe[1..] : exe;
    }

    private static uint IdleMilliseconds()
    {
        var lii = new LASTINPUTINFO { cbSize = (uint)Marshal.SizeOf<LASTINPUTINFO>() };
        if (!GetLastInputInfo(ref lii)) return 0;
        return unchecked((uint)GetTickCount() - lii.dwTime);
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct LASTINPUTINFO { public uint cbSize; public uint dwTime; }

    [DllImport("user32.dll")] private static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr hwnd, out uint pid);
    [DllImport("user32.dll")] private static extern bool GetLastInputInfo(ref LASTINPUTINFO plii);
    [DllImport("kernel32.dll")] private static extern uint GetTickCount();
}

public static class UsageCategory
{
    private static readonly (string Category, string[] Keys)[] Rules =
    {
        ("开发", new[] { "code", "devenv", "idea", "pycharm", "webstorm", "goland", "clion", "rider", "android studio", "sublime", "notepad++", "vim", "gvim", "terminal", "windowsterminal", "powershell", "pwsh", "cmd", "git", "sourcetree", "postman", "apifox", "docker", "unity", "unreal", "visualstudio", "ssms", "navicat", "dbeaver", "xshell", "putty", "winscp", "hBuilderx", "cursor", "trae", "windsurf", "antigravity", "jupyter" }),
        ("设计", new[] { "photoshop", "illustrator", "figma", "sketch", "xd", "coreldraw", "aftereffects", "premiere", "vegas", "davinci", "blender", "3dsmax", "maya", "c4d", "cinema", "jianying", "capcut", "剪映", "canva", "procreate", "krita", "inkscape", "gimp", "affinity" }),
        ("浏览", new[] { "chrome", "msedge", "edge", "firefox", "brave", "opera", "vivaldi", "360se", "360chrome", "qqbrowser", "sogouexplorer", "iexplore", "arc", "zen" }),
        ("办公", new[] { "winword", "excel", "powerpnt", "onenote", "outlook", "wps", "et", "wpp", "acrobat", "acrord32", "foxitreader", "notion", "obsidian", "typora", "word", "excel", "powerpoint", "xmind", "mindmaster", "processon", "dingtalk", "feishu", "lark", "wework", "doubao", "chatgpt", "claude", "copilot", "workbuddy", "kimi", "tongyi", "ernie" }),
        ("通讯", new[] { "wechat", "weixin", "qq", "tim", "telegram", "discord", "slack", "teams", "zoom", "tencentmeeting", "wemeet", "skype", "whatsapp", "line" }),
        ("娱乐", new[] { "steam", "epicgameslauncher", "battle.net", "wegame", "riotclient", "leagueclient", "genshinimpact", "yuanshen", "starrail", "bilibili", "哔哩哔哩", "iqiyi", "youku", "tencentvideo", "cloudmusic", "qqmusic", "spotify", "potplayer", "vlc", "mpc-hc", "netflix", "douyin", "抖音", "kugou", "foobar" }),
        ("系统", new[] { "explorer", "taskmgr", "control", "systemsettings", "settings", "regedit", "mmc", "dwm", "searchhost", "shellexperiencehost", "startmenuexperiencehost", "applicationframehost", "lockapp", "backgroundtaskhost", "runtimebroker", "smartscreen", "securityhealthsystray", "powershell_ise" }),
    };

    public static string Of(string exe, string name)
    {
        string e = (exe ?? "").Trim().ToLowerInvariant();
        string n = (name ?? "").Trim().ToLowerInvariant();
        if (e.Length == 0 && n.Length == 0) return "其他";
        // 先做进程名/标题的完全匹配，短词（et、qq、arc、xd…）只在完全一致时命中，避免子串误伤：
        // 例如 SearchHost 不该因为含 arc 被归到“浏览”，QQ音乐不该因为含 qq 被归到“通讯”。
        foreach (var (category, keys) in Rules)
            foreach (var raw in keys)
            {
                string key = raw.ToLowerInvariant();
                if (e == key || n == key) return category;
            }
        var hay = e + " " + n;
        foreach (var (category, keys) in Rules)
            foreach (var raw in keys)
            {
                string key = raw.ToLowerInvariant();
                // 长英文词（>=4）和中文名允许包含匹配，以覆盖 msedge / qqmusic / 剪映专业版 这类名字。
                bool allowContains = key.Length >= 4 || key.Any(ch => ch >= 0x4e00);
                if (allowContains && hay.Contains(key, StringComparison.OrdinalIgnoreCase)) return category;
            }
        return "其他";
    }
}