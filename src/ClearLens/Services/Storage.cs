using System.IO;
using System.Text.Json;

namespace ClearLens.Services;

public sealed class AppSettings
{
    public bool DeepCheck { get; set; } = true;
    /// <summary>毛玻璃浓度 0–100：越大越不透明、越清晰；越小越通透。</summary>
    public int GlassLevel { get; set; } = 62;
    /// <summary>是否在任务栏显示迈新自绘的外设电量胶囊。</summary>
    public bool PeripheralCapsuleEnabled { get; set; } = true;
    /// <summary>是否在任务栏显示迈新的 AI 额度胶囊。</summary>
    public bool AiQuotaCapsuleEnabled { get; set; } = true;
    /// <summary>任务栏胶囊是否使用透明底色（默认透明；关闭后恢复原来的深色胶囊底）。</summary>
    public bool CapsuleTransparentBackground { get; set; } = true;
    /// <summary>外设低电量提醒阈值（%）。</summary>
    public int LowBatteryThreshold { get; set; } = 20;
    /// <summary>单设备低电提醒覆盖：key 为设备 Key；值 -1 = 关闭，5..40 = 自定义阈值；不在表里 = 跟随全局。</summary>
    public Dictionary<string, int> BatteryAlertOverrides { get; set; } = new();
    /// <summary>分辨率变化后自动还原到最近一次桌面布局。</summary>
    public bool DesktopAutoRestore { get; set; } = true;
    /// <summary>退出程序时自动把当前桌面布局保存到当前分辨率。</summary>
    public bool DesktopSaveOnExit { get; set; }
    /// <summary>程序启动后自动按当前分辨率恢复桌面布局。</summary>
    public bool DesktopAutoRestoreOnStart { get; set; }
    /// <summary>启动后直接最小化到托盘。</summary>
    public bool DesktopStartInTray { get; set; }
    /// <summary>随 Windows 启动（写入当前用户 Run 项）。</summary>
    public bool DesktopRunAtStartup { get; set; }
    /// <summary>恢复前若检测到「自动排列图标」，先尝试自动关闭。</summary>
    public bool DesktopAutoFixAutoArrange { get; set; } = true;
    /// <summary>同时保存并恢复桌面图标间距与图标大小。</summary>
    public bool DesktopSaveMetrics { get; set; } = true;
    /// <summary>是否记录本机各软件的前台使用时长。</summary>
    public bool UsageTrackingEnabled { get; set; } = true;
    /// <summary>键鼠空闲多少秒后暂停计时。</summary>
    public int UsageIdleSeconds { get; set; } = 120;
    /// <summary>是否启用占用哨兵：后台盯着守护路径，发现被占用就弹提示。</summary>
    public bool OccupancyGuardEnabled { get; set; }
    /// <summary>守护的文件或文件夹路径。</summary>
    public List<string> OccupancyGuardPaths { get; set; } = new();
    /// <summary>上次关闭/隐藏时的窗口位置与大小（多屏变化时会自动校正回可见区域）。</summary>
    public double? WindowLeft { get; set; }
    public double? WindowTop { get; set; }
    public double? WindowWidth { get; set; }
    public double? WindowHeight { get; set; }
    public bool WindowMaximized { get; set; }
    /// <summary>最近一次导出 CSV 选择的目录（下次另存为默认打开这里）。</summary>
    public string LastExportDir { get; set; } = "";
    /// <summary>关闭按钮（含 Alt+F4）的行为：tray = 最小化到托盘，exit = 直接退出程序。</summary>
    public string CloseAction { get; set; } = "tray";
    /// <summary>是否暂停后台每 30 秒一次的外设电量轮询。</summary>
    public bool BatteryMonitorPaused { get; set; }
    /// <summary>上次停留在哪个导航页（启动时恢复）。</summary>
    public string LastPage { get; set; } = "";
}

public sealed class HistoryEntry
{
    public DateTime Time { get; set; }
    public string Name { get; set; } = "";
    public string Id { get; set; } = "";
    public string FromVersion { get; set; } = "";
    public string ToVersion { get; set; } = "";
    public bool Success { get; set; }
    public string Message { get; set; } = "";
    public double DurationSeconds { get; set; }
    /// <summary>更新方式，例如 "winget"。</summary>
    public string Engine { get; set; } = "";

    public string TimeText => Time.ToString("MM-dd HH:mm:ss");
    public string Transition => $"{FromVersion} → {ToVersion}";
    public bool WasCanceled => !Success && Message.Contains("取消", StringComparison.Ordinal);
    public string ResultText => Success ? "成功" : WasCanceled ? "已取消" : "失败";
    public string ResultSummary => $"{ResultText} · {TimeText}";
    public string ResultClock => $"{ResultText} · {Time:HH:mm:ss}";
    public string DurationText => DurationSeconds < 60 ? $"{DurationSeconds:0.0} 秒" : $"{DurationSeconds / 60:0.#} 分钟";
    public string MethodText => string.IsNullOrEmpty(Id) ? $"更新方式：{(Engine.Length > 0 ? Engine : "winget")}" : $"更新方式：{(Engine.Length > 0 ? Engine : "winget")}（{Id}）";
    public bool CanRetry => !Success && !WasCanceled && Id.Length > 0;
    public string DateGroup => Time.Date == DateTime.Today ? $"今天 · {Time:MM-dd}" : Time.Date == DateTime.Today.AddDays(-1) ? $"昨天 · {Time:MM-dd}" : Time.ToString("yyyy-MM-dd");
}

public sealed class ScanSnapshotEntry
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    public string From { get; set; } = "";
    public string To { get; set; } = "";
}

/// <summary>最近一次扫描的摘要快照，用于下次扫描时对比“哪些软件新进入/退出了可更新列表”，并写入诊断包。</summary>
public sealed class ScanSnapshot
{
    public DateTime Time { get; set; }
    public string WingetVersion { get; set; } = "";
    public int InstalledCount { get; set; }
    public int WingetMatchedCount { get; set; }
    public int VerifiedCount { get; set; }
    public int UncertainCount { get; set; }
    public int InterceptedCount { get; set; }
    public int PortableCount { get; set; }
    public bool DeepCheck { get; set; }
    public List<ScanSnapshotEntry> Verified { get; set; } = new();
    public List<ScanSnapshotEntry> Uncertain { get; set; } = new();
    public List<string> Notices { get; set; } = new();
}

/// <summary>用户选择“忽略此项 / 不再提示”的更新条目。</summary>
public sealed class IgnoredUpdate
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    public DateTime Time { get; set; }
}

/// <summary>用户选择“排除目录 / 判断不对”的绿色版目录，不再列在绿色版列表。</summary>
public sealed class ExcludedPortable
{
    public string DirPath { get; set; } = "";
    public string Name { get; set; } = "";
    public DateTime Time { get; set; }
}

public static class Storage
{
#if DEV_EDITION
    public const bool IsDevEdition = true;
    public const string EditionName = "开发版";
    /// <summary>开发版使用独立数据目录，首次运行是全新空白状态，不会读取或迁移正常版与本机旧数据。</summary>
    public static string DataDir { get; } = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "MaxxingDev");
#else
    public const bool IsDevEdition = false;
    public const string EditionName = "正常版";
    public static string DataDir { get; } = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Maxxing");
#endif

    static Storage()
    {
#if !DEV_EDITION
        // 品牌升级迁移：优先从「清镜 · ClearLens」目录，其次从更早的「更新明镜 · UpdateLens」目录，
        // 一次性复制全部本机数据（设置、更新记录、清单缓存、桌面布局、自动基线、豆包手账），只复制不删除旧数据。
        // 开发版不做任何迁移，保证用户拿到的是空白状态。
        try
        {
            if (Directory.Exists(DataDir)) return;
            var localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            foreach (var legacyName in new[] { "ClearLens", "UpdateLens" })
            {
                var legacy = Path.Combine(localAppData, legacyName);
                if (!Directory.Exists(legacy)) continue;
                Directory.CreateDirectory(DataDir);
                foreach (var src in Directory.GetFiles(legacy))
                {
                    var dst = Path.Combine(DataDir, Path.GetFileName(src));
                    if (!File.Exists(dst)) File.Copy(src, dst, overwrite: false);
                }
                break;
            }
        }
        catch { }
#endif
    }
    private static readonly JsonSerializerOptions Opt = new()
    {
        WriteIndented = true,
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    private static string SettingsPath => Path.Combine(DataDir, "settings.json");
    private static string HistoryPath => Path.Combine(DataDir, "history.json");
    private static string CachePath => Path.Combine(DataDir, "manifest-cache.json");
    private static string LastScanPath => Path.Combine(DataDir, "last-scan.json");
    private static string PrevScanPath => Path.Combine(DataDir, "prev-scan.json");
    private static string IgnoredUpdatesPath => Path.Combine(DataDir, "ignored-updates.json");
    private static string ExcludedPortablesPath => Path.Combine(DataDir, "excluded-portables.json");
    private static string PickPathsPath => Path.Combine(DataDir, "pick-paths.json");

    public static AppSettings LoadSettings()
    {
        try
        {
            if (File.Exists(SettingsPath)) return JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(SettingsPath)) ?? new AppSettings();
        }
        catch { }
        return new AppSettings();
    }

    public static void SaveSettings(AppSettings s)
    {
        try { AtomicFile.WriteAllText(SettingsPath, JsonSerializer.Serialize(s, Opt)); } catch { }
    }

    public static List<HistoryEntry> LoadHistory()
    {
        try
        {
            if (File.Exists(HistoryPath)) return JsonSerializer.Deserialize<List<HistoryEntry>>(File.ReadAllText(HistoryPath)) ?? new List<HistoryEntry>();
        }
        catch { }
        return new List<HistoryEntry>();
    }

    public static void SaveHistory(List<HistoryEntry> list)
    {
        try { AtomicFile.WriteAllText(HistoryPath, JsonSerializer.Serialize(list, Opt)); } catch { }
    }

    public static void AppendHistory(HistoryEntry e)
    {
        var list = LoadHistory();
        list.Insert(0, e);
        if (list.Count > 200) list = list.Take(200).ToList();
        SaveHistory(list);
    }

    public static Dictionary<string, ManifestInfo> LoadManifestCache()
    {
        try
        {
            if (File.Exists(CachePath)) return JsonSerializer.Deserialize<Dictionary<string, ManifestInfo>>(File.ReadAllText(CachePath)) ?? new();
        }
        catch { }
        return new Dictionary<string, ManifestInfo>(StringComparer.OrdinalIgnoreCase);
    }

    public static void SaveManifestCache(Dictionary<string, ManifestInfo> cache)
    {
        try { AtomicFile.WriteAllText(CachePath, JsonSerializer.Serialize(cache, Opt)); } catch { }
    }

    public static ScanSnapshot? LoadLastScan()
    {
        try
        {
            if (File.Exists(LastScanPath)) return JsonSerializer.Deserialize<ScanSnapshot>(File.ReadAllText(LastScanPath));
        }
        catch { }
        return null;
    }

    /// <summary>保存本次快照，并把上一次的保存为 prev-scan.json（供对比与诊断）。</summary>
    public static void SaveScanSnapshot(ScanSnapshot snapshot)
    {
        try
        {
            if (File.Exists(LastScanPath))
                try { File.Copy(LastScanPath, PrevScanPath, overwrite: true); } catch { }
            AtomicFile.WriteAllText(LastScanPath, JsonSerializer.Serialize(snapshot, Opt));
        }
        catch { }
    }

    public static List<IgnoredUpdate> LoadIgnoredUpdates()
    {
        try
        {
            if (File.Exists(IgnoredUpdatesPath)) return JsonSerializer.Deserialize<List<IgnoredUpdate>>(File.ReadAllText(IgnoredUpdatesPath)) ?? new();
        }
        catch { }
        return new List<IgnoredUpdate>();
    }

    public static void SaveIgnoredUpdates(List<IgnoredUpdate> list)
    {
        try { AtomicFile.WriteAllText(IgnoredUpdatesPath, JsonSerializer.Serialize(list, Opt)); } catch { }
    }

    public static List<ExcludedPortable> LoadExcludedPortables()
    {
        try
        {
            if (File.Exists(ExcludedPortablesPath)) return JsonSerializer.Deserialize<List<ExcludedPortable>>(File.ReadAllText(ExcludedPortablesPath)) ?? new();
        }
        catch { }
        return new List<ExcludedPortable>();
    }

    public static void SaveExcludedPortables(List<ExcludedPortable> list)
    {
        try { AtomicFile.WriteAllText(ExcludedPortablesPath, JsonSerializer.Serialize(list, Opt)); } catch { }
    }

    /// <summary>软件推荐页用户手动定位的 exe 路径：软件 Id → 绝对路径。</summary>
    public static Dictionary<string, string> LoadPickPaths()
    {
        try
        {
            if (File.Exists(PickPathsPath)) return JsonSerializer.Deserialize<Dictionary<string, string>>(File.ReadAllText(PickPathsPath)) ?? new();
        }
        catch { }
        return new Dictionary<string, string>();
    }

    public static void SavePickPaths(Dictionary<string, string> map)
    {
        try { AtomicFile.WriteAllText(PickPathsPath, JsonSerializer.Serialize(map, Opt)); } catch { }
    }
}
