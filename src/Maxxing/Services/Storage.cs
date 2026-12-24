using System.IO;
using System.Text.Json;

namespace Maxxing.Services;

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
    /// <summary>首次点击关闭按钮是否已完成「最小化到托盘 / 直接退出」选择；未选择时首次点 × 会弹窗询问。</summary>
    public bool CloseActionPrompted { get; set; }
    /// <summary>是否暂停后台每 30 秒一次的外设电量轮询。</summary>
    public bool BatteryMonitorPaused { get; set; }
    /// <summary>上次停留在哪个导航页（启动时恢复）。</summary>
    public string LastPage { get; set; } = "";
    /// <summary>上次「一键安装」用户选择的安装目录，下次打开选盘弹窗时默认沿用对应盘符。</summary>
    public string LastInstallDir { get; set; } = "";
    /// <summary>待办页上次停留的视图（smart:* 或 list:*）。</summary>
    public string TodoLastView { get; set; } = "";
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
    /// <summary>更新引擎标识（如 winget）；不在界面单独展示。</summary>
    public string Engine { get; set; } = "";
    /// <summary>记录更新时的主程序路径，用于更新记录页直接显示该软件的真实图标。</summary>
    public string IconPath { get; set; } = "";
    /// <summary>运行时解析出的真实图标，不写入 history.json。</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public System.Windows.Media.ImageSource? Icon { get; set; }

    public string TimeText => Time.ToString("MM-dd HH:mm:ss");
    public string Transition => $"{FromVersion} → {ToVersion}";
    public bool WasCanceled => !Success && Message.Contains("取消", StringComparison.Ordinal);
    public string ResultText => Success ? "成功" : WasCanceled ? "已取消" : "失败";
    public string BadgeText => Success ? "✓" : WasCanceled ? "!" : "✕";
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
#else
    public const bool IsDevEdition = false;
    public const string EditionName = "正常版";
#endif

    private static readonly (string DataDir, bool Isolated) ResolvedData = ResolveDataDir(
        IsDevEdition,
        Environment.GetCommandLineArgs().Skip(1).ToArray(),
        Environment.GetEnvironmentVariable("MAXXING_DATA_DIR"),
        Path.GetTempPath(),
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData));

    /// <summary>
    /// 开发版使用独立数据目录（MaxxingDev），正常版使用 Maxxing。
    /// 任何测试参数（*-ui-test / *-test / --selftest / --unittest 等）都会自动隔离到独立临时数据目录（末尾仍叫 MaxxingDev / Maxxing），
    /// 绝不读写真实的 %LOCALAPPDATA%\MaxxingDev 或 %LOCALAPPDATA%\Maxxing；也可用 --data-dir &lt;目录&gt; 或环境变量 MAXXING_DATA_DIR 显式指定。
    /// </summary>
    public static string DataDir => ResolvedData.DataDir;

    /// <summary>当前是否运行在隔离数据目录中（测试自动隔离，或通过 --data-dir / MAXXING_DATA_DIR 指定）。</summary>
    public static bool IsIsolatedDataDir => ResolvedData.Isolated;

    /// <summary>当前进程是否处于自动化测试模式（用于跳过真实托盘注册、强制关窗退出）。</summary>
    public static bool IsTestMode => IsTestModeForArgs(Environment.GetCommandLineArgs().Skip(1));

    /// <summary>判断单个命令行参数是否是测试模式开关（明确排除 --restarted / --background / --exit / --data-dir 等正常参数）。</summary>
    public static bool IsTestFlag(string? arg)
    {
        if (string.IsNullOrWhiteSpace(arg)) return false;
        if (arg.Equals("--selftest", StringComparison.OrdinalIgnoreCase)) return true;
        if (arg.Equals("--unittest", StringComparison.OrdinalIgnoreCase)) return true;
        if (arg.Equals("--layout-roundtrip", StringComparison.OrdinalIgnoreCase)) return true;
        if (arg.Equals("--test-mode", StringComparison.OrdinalIgnoreCase)) return true;
        if (arg.Contains("-ui-test", StringComparison.OrdinalIgnoreCase)) return true;
        if (arg.EndsWith("-test", StringComparison.OrdinalIgnoreCase)) return true;
        return false;
    }

    public static bool IsTestModeForArgs(IEnumerable<string> args) => args.Any(IsTestFlag);

    public static (string DataDir, bool Isolated) ResolveDataDir(
        bool isDev, IEnumerable<string> args, string? envOverrideDir, string tempBaseDir, string localAppDataDir)
    {
        string leaf = isDev ? "MaxxingDev" : "Maxxing";
        string? explicitDir = null;
        var list = args.ToList();
        for (int i = 0; i < list.Count; i++)
        {
            if (list[i].Equals("--data-dir", StringComparison.OrdinalIgnoreCase) && i + 1 < list.Count && !string.IsNullOrWhiteSpace(list[i + 1]))
            {
                explicitDir = list[i + 1].Trim().Trim('"');
                break;
            }
            if (list[i].StartsWith("--data-dir=", StringComparison.OrdinalIgnoreCase))
            {
                explicitDir = list[i].Substring("--data-dir=".Length).Trim().Trim('"');
                break;
            }
        }

        if (!string.IsNullOrWhiteSpace(explicitDir) || !string.IsNullOrWhiteSpace(envOverrideDir))
        {
            string chosen = (!string.IsNullOrWhiteSpace(explicitDir) ? explicitDir : envOverrideDir)!.Trim().Trim('"');
            try
            {
                string full = Path.GetFullPath(chosen);
                Directory.CreateDirectory(full);
                return (full, true);
            }
            catch
            {
                // 显式目录不可用时回落到测试隔离目录或默认目录，避免启动即崩溃
            }
        }

        if (IsTestModeForArgs(list))
        {
            string root = string.IsNullOrWhiteSpace(tempBaseDir) ? Path.GetTempPath() : tempBaseDir;
            string testDir = Path.Combine(root, "MaxxingTestRuns", "run-" + Guid.NewGuid().ToString("N")[..12], leaf);
            try { Directory.CreateDirectory(testDir); } catch { }
            return (testDir, true);
        }

        string defaultDir = Path.Combine(localAppDataDir, leaf);
        return (defaultDir, false);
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
    private static string LeftoversPath => Path.Combine(DataDir, "leftovers.json");

    public static List<LeftoverEntry> LoadLeftovers()
    {
        try
        {
            if (File.Exists(LeftoversPath)) return JsonSerializer.Deserialize<List<LeftoverEntry>>(File.ReadAllText(LeftoversPath)) ?? new List<LeftoverEntry>();
        }
        catch { }
        return new List<LeftoverEntry>();
    }

    public static void SaveLeftovers(List<LeftoverEntry> list)
    {
        try { AtomicFile.WriteAllText(LeftoversPath, JsonSerializer.Serialize(list, Opt)); } catch { }
    }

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
