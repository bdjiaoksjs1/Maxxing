using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace ClearLens.Models;

public sealed class DesktopIcon
{
    public string Name { get; set; } = "";
    public int X { get; set; }
    public int Y { get; set; }
}

public sealed class DesktopLayout
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string Name { get; set; } = "";
    public DateTime SavedAt { get; set; } = DateTime.Now;
    public int ScreenWidth { get; set; }
    public int ScreenHeight { get; set; }
    /// <summary>快捷槽位 1–5；0 表示普通保存的布局。</summary>
    public int Slot { get; set; }
    /// <summary>保存时的图标间距与图标大小（0 表示未记录）。</summary>
    public int SpacingX { get; set; }
    public int SpacingY { get; set; }
    public int IconSize { get; set; }
    public List<DesktopIcon> Icons { get; set; } = new();

    [JsonIgnore] public string TimeText => SavedAt.ToString("yyyy-MM-dd HH:mm");
    [JsonIgnore] public string ResolutionText => ScreenWidth > 0 ? $"{ScreenWidth} × {ScreenHeight}" : "未知分辨率";
    [JsonIgnore] public string Summary => $"{Icons.Count} 个图标 · {ResolutionText}";

    [JsonIgnore]
    public bool HasResolution => ScreenWidth > 0 && ScreenHeight > 0;

    public bool MatchesResolution(int width, int height) => ScreenWidth == width && ScreenHeight == height;
}

/// <summary>
/// 桌面布局选择规则（按分辨率分档保存的思路）：
/// 自动恢复只在当前分辨率有对应布局/基线时才动手，绝不把 2560×1440 的坐标硬套到 1920×1080 上；
/// 手动恢复优先当前分辨率最新一份，没有时才用最近保存的其它分辨率布局并给出提示。
/// </summary>
public static class DesktopLayoutRules
{
    public static DesktopLayout? FindBaselineForResolution(IEnumerable<DesktopLayout> baselines, int width, int height)
    {
        if (width <= 0 || height <= 0) return null;
        return baselines
            .Where(b => b != null && b.Icons.Count > 0 && b.MatchesResolution(width, height))
            .OrderByDescending(b => b.SavedAt)
            .FirstOrDefault();
    }

    /// <summary>自动恢复目标：当前分辨率最新保存的布局 → 当前分辨率自动基线 → null（不改动桌面）。</summary>
    public static DesktopLayout? PickForAutoRestore(IEnumerable<DesktopLayout> saved, IEnumerable<DesktopLayout> baselines, int width, int height)
    {
        if (width <= 0 || height <= 0) return null;
        var exact = saved
            .Where(l => l != null && l.Icons.Count > 0 && l.MatchesResolution(width, height))
            .OrderByDescending(l => l.SavedAt)
            .FirstOrDefault();
        return exact ?? FindBaselineForResolution(baselines, width, height);
    }

    /// <summary>手动恢复目标：当前分辨率最新保存的布局 → 任意分辨率最新保存的布局 → 当前分辨率基线 → 最近基线。</summary>
    public static DesktopLayout? PickForManualRestore(IEnumerable<DesktopLayout> saved, IEnumerable<DesktopLayout> baselines, int width, int height)
    {
        var list = saved.Where(l => l != null && l.Icons.Count > 0).ToList();
        var exact = width > 0 && height > 0
            ? list.Where(l => l.MatchesResolution(width, height)).OrderByDescending(l => l.SavedAt).FirstOrDefault()
            : null;
        if (exact != null) return exact;
        var newest = list.OrderByDescending(l => l.SavedAt).FirstOrDefault();
        if (newest != null) return newest;
        return FindBaselineForResolution(baselines, width, height)
               ?? baselines.Where(b => b != null && b.Icons.Count > 0).OrderByDescending(b => b.SavedAt).FirstOrDefault();
    }

    /// <summary>按快捷槽位挑选布局：优先当前分辨率，其次该槽位最近一次保存。</summary>
    public static DesktopLayout? PickForSlot(IEnumerable<DesktopLayout> saved, int slot, int width, int height)
    {
        var list = saved.Where(l => l != null && l.Icons.Count > 0 && l.Slot == slot).ToList();
        if (list.Count == 0) return null;
        return list.Where(l => l.MatchesResolution(width, height)).OrderByDescending(l => l.SavedAt).FirstOrDefault()
               ?? list.OrderByDescending(l => l.SavedAt).FirstOrDefault();
    }
}

public static class DesktopLayoutStore
{
    private static readonly JsonSerializerOptions Opt = new()
    {
        WriteIndented = true,
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    public static string LayoutsPath => Path.Combine(Services.Storage.DataDir, "desktop-layouts.json");
    public static string AutoBaselinesPath => Path.Combine(Services.Storage.DataDir, "desktop-auto-baselines.json");
    public static string AutoBaselinePath => Path.Combine(Services.Storage.DataDir, "desktop-auto-baseline.json");
    public static string PreRestorePath => Path.Combine(Services.Storage.DataDir, "desktop-pre-restore.json");

    public static List<DesktopLayout> LoadLayouts()
    {
        try
        {
            if (File.Exists(LayoutsPath))
                return JsonSerializer.Deserialize<List<DesktopLayout>>(File.ReadAllText(LayoutsPath)) ?? new List<DesktopLayout>();
        }
        catch { }
        return new List<DesktopLayout>();
    }

    public static void SaveLayouts(List<DesktopLayout> layouts)
    {
        try
        {
            Directory.CreateDirectory(Services.Storage.DataDir);
            Services.AtomicFile.WriteAllText(LayoutsPath, JsonSerializer.Serialize(layouts, Opt));
        }
        catch { }
    }

    /// <summary>按分辨率分别保存的自动基线（每个分辨率各自保留最近一次的正常位置）。</summary>
    public static List<DesktopLayout> LoadAutoBaselines()
    {
        try
        {
            if (File.Exists(AutoBaselinesPath))
                return JsonSerializer.Deserialize<List<DesktopLayout>>(File.ReadAllText(AutoBaselinesPath)) ?? new List<DesktopLayout>();
        }
        catch { }
        // 兼容旧版单基线文件：读进来迁移为按分辨率保存的列表。
        try
        {
            if (File.Exists(AutoBaselinePath))
            {
                var legacy = JsonSerializer.Deserialize<DesktopLayout>(File.ReadAllText(AutoBaselinePath));
                if (legacy != null && legacy.Icons.Count > 0) return new List<DesktopLayout> { legacy };
            }
        }
        catch { }
        return new List<DesktopLayout>();
    }

    public static void SaveAutoBaselines(List<DesktopLayout> baselines)
    {
        try
        {
            Directory.CreateDirectory(Services.Storage.DataDir);
            Services.AtomicFile.WriteAllText(AutoBaselinesPath, JsonSerializer.Serialize(baselines, Opt));
        }
        catch { }
    }

    public static DesktopLayout? LoadAutoBaseline()
    {
        try
        {
            if (File.Exists(AutoBaselinePath))
                return JsonSerializer.Deserialize<DesktopLayout>(File.ReadAllText(AutoBaselinePath));
        }
        catch { }
        return null;
    }

    public static void SaveAutoBaseline(DesktopLayout layout)
    {
        try
        {
            Directory.CreateDirectory(Services.Storage.DataDir);
            Services.AtomicFile.WriteAllText(AutoBaselinePath, JsonSerializer.Serialize(layout, Opt));
        }
        catch { }
    }

    public static DesktopLayout? LoadPreRestoreSnapshot()
    {
        try
        {
            if (File.Exists(PreRestorePath))
            {
                var snap = JsonSerializer.Deserialize<DesktopLayout>(File.ReadAllText(PreRestorePath));
                if (snap != null && snap.Icons.Count > 0) return snap;
            }
        }
        catch { }
        return null;
    }

    public static void SavePreRestoreSnapshot(DesktopLayout snapshot)
    {
        try
        {
            Directory.CreateDirectory(Services.Storage.DataDir);
            Services.AtomicFile.WriteAllText(PreRestorePath, JsonSerializer.Serialize(snapshot, Opt));
        }
        catch { }
    }

    public static void DeletePreRestoreSnapshot()
    {
        try { if (File.Exists(PreRestorePath)) File.Delete(PreRestorePath); } catch { }
    }
}
