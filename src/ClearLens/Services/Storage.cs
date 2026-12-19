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
    /// <summary>外设低电量提醒阈值（%）。</summary>
    public int LowBatteryThreshold { get; set; } = 20;
    /// <summary>分辨率变化后自动还原到最近一次桌面布局。</summary>
    public bool DesktopAutoRestore { get; set; } = true;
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

    public string TimeText => Time.ToString("MM-dd HH:mm:ss");
    public string Transition => $"{FromVersion} → {ToVersion}";
    public string ResultText => Success ? "成功" : "失败";
    public string DurationText => DurationSeconds < 60 ? $"{DurationSeconds:0.0} 秒" : $"{DurationSeconds / 60:0.#} 分钟";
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
}