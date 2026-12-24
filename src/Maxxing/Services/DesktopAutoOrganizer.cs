using System.IO;
using Maxxing.Models;

namespace Maxxing.Services;

/// <summary>桌面单项的类型提示（来自桌面目录真实探测或测试注入，避免只凭名称猜文件夹/文档）。</summary>
public sealed record DesktopItemInfo(bool IsFolder, string Extension);

public sealed class DesktopOrganizeGroup
{
    public string Category { get; set; } = "";
    public int Count { get; set; }
    public int StartColumn { get; set; }
}

public sealed class DesktopOrganizePlan
{
    public bool Success { get; set; }
    public string Message { get; set; } = "";
    public DesktopLayout Layout { get; set; } = new();
    public List<DesktopOrganizeGroup> Groups { get; set; } = new();
    public int PinnedCount { get; set; }

    public string PreviewSummary =>
        Groups.Count == 0 ? Message : string.Join("   ·   ", Groups.Select(g => $"{g.Category} {g.Count}"));
}

/// <summary>
/// 桌面图标自动整理引擎（纯函数算法，不直接读写桌面）。
/// 思路参考 DeskManager / Fluid Fences 的「按类别聚簇、按列从上到下紧凑分组」：
/// 1. 不移动、不重命名、不删除任何磁盘文件，只计算原生桌面图标的坐标；
/// 2. 「此电脑 / 回收站」等系统图标原位保留，其它类别按固定顺序从新列开始纵向排入网格；
/// 3. 目标坐标严格对齐桌面现有网格间距与相位（SpacingX/SpacingY），兼容系统「与网格对齐」；
/// 4. 全部目标位置使用占用集合去重，保证任意两个移动图标绝不重叠、不越界、不压任务栏。
/// </summary>
public static class DesktopAutoOrganizer
{
    public const string CatSystem = "系统图标";
    public const string CatFolder = "文件夹";
    public const string CatApps = "软件应用";
    public const string CatOffice = "办公文档";
    public const string CatMedia = "图片与音视频";
    public const string CatGame = "游戏与娱乐";
    public const string CatArchive = "压缩与安装包";
    public const string CatOther = "其他";

    private static readonly string[] CategoryOrder =
    {
        CatFolder, CatApps, CatOffice, CatMedia, CatGame, CatArchive, CatOther,
    };

    private static readonly HashSet<string> SystemNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "此电脑", "计算机", "我的电脑", "回收站", "网络", "控制面板", "用户的文件",
        "This PC", "My Computer", "Computer", "Recycle Bin", "Network", "Control Panel", "User's Files",
    };

    private static readonly HashSet<string> OfficeExts = new(StringComparer.OrdinalIgnoreCase)
    {
        ".doc", ".docx", ".xls", ".xlsx", ".ppt", ".pptx", ".pdf", ".txt", ".md", ".rtf", ".csv",
        ".wps", ".et", ".dps", ".ofd", ".xmind", ".emmx",
    };

    private static readonly HashSet<string> MediaExts = new(StringComparer.OrdinalIgnoreCase)
    {
        ".jpg", ".jpeg", ".png", ".gif", ".bmp", ".webp", ".svg", ".psd", ".ai", ".raw", ".tif", ".tiff", ".heic",
        ".mp3", ".wav", ".flac", ".aac", ".m4a", ".ogg", ".mp4", ".mkv", ".avi", ".mov", ".wmv", ".flv", ".webm",
    };

    private static readonly HashSet<string> ArchiveExts = new(StringComparer.OrdinalIgnoreCase)
    {
        ".zip", ".rar", ".7z", ".tar", ".gz", ".bz2", ".xz", ".iso", ".dmg", ".msi", ".msix", ".appx", ".cab",
    };

    private static readonly string[] GameKeywords =
    {
        "steam", "epic", "game", "games", "wegame", "origin", "ea app", "ubisoft", "uplay", "battle.net", "战网",
        "暴雪", "米哈游", "原神", "崩坏", "绝区零", "星铁", "英雄联盟", "lol", "valorant", "无畏契约", "cs2", "csgo",
        "dota", "apex", "pubg", "吃鸡", "永劫无间", "黑神话", "悟空", "守望先锋", "炉石", "魔兽", "我的世界",
        "minecraft", "genshin", "honkai", "zzz", "赛博朋克", "巫师", "gta", "荒野大镖客", "只狼", "艾尔登法环",
        "模拟器", "手游", "和平精英", "王者荣耀", "穿越火线", "cfhd", "valorant", "r6", "彩虹六号",
    };

    /// <summary>真实运行时扫描用户桌面与公共桌面目录，为图标名称提供文件类型提示（只读，亚毫秒级）。</summary>
    public static Dictionary<string, DesktopItemInfo> BuildDesktopHints()
    {
        var map = new Dictionary<string, DesktopItemInfo>(StringComparer.OrdinalIgnoreCase);
        var dirs = new[]
        {
            Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory),
            Environment.GetFolderPath(Environment.SpecialFolder.CommonDesktopDirectory),
        };
        foreach (var dir in dirs)
        {
            if (string.IsNullOrWhiteSpace(dir)) continue;
            try
            {
                if (!Directory.Exists(dir)) continue;
                foreach (var path in Directory.EnumerateFileSystemEntries(dir))
                {
                    string baseName = Path.GetFileNameWithoutExtension(path);
                    string ext = Path.GetExtension(path);
                    bool isDir = Directory.Exists(path);
                    // .lnk/.url 快捷方式本身记录 baseName（不带后缀），普通文件额外登记完整文件名兜底
                    var info = new DesktopItemInfo(isDir, isDir ? "" : (ext.Equals(".lnk", StringComparison.OrdinalIgnoreCase)
                        || ext.Equals(".url", StringComparison.OrdinalIgnoreCase) ? ".lnk" : ext));
                    if (!string.IsNullOrEmpty(baseName) && !map.ContainsKey(baseName)) map[baseName] = info;
                    string fileName = Path.GetFileName(path);
                    if (isDir || (!ext.Equals(".lnk", StringComparison.OrdinalIgnoreCase) && !ext.Equals(".url", StringComparison.OrdinalIgnoreCase)))
                    {
                        if (!map.ContainsKey(fileName)) map[fileName] = info;
                    }
                }
            }
            catch { /* 某个桌面目录无权限时跳过即可 */ }
        }
        return map;
    }

    public static string Classify(string? name, DesktopItemInfo? hint = null)
    {
        string n = (name ?? "").Trim();
        if (n.Length == 0) return CatOther;
        if (SystemNames.Contains(n)) return CatSystem;

        if (hint != null)
        {
            if (hint.IsFolder) return CatFolder;
            string ext = hint.Extension ?? "";
            if (OfficeExts.Contains(ext)) return CatOffice;
            if (MediaExts.Contains(ext)) return CatMedia;
            if (ArchiveExts.Contains(ext)) return CatArchive;
            if (ext.Length > 0 && !ext.Equals(".lnk", StringComparison.OrdinalIgnoreCase)
                && !ext.Equals(".url", StringComparison.OrdinalIgnoreCase)
                && !ext.Equals(".exe", StringComparison.OrdinalIgnoreCase))
                return CatOther;
        }

        string lower = n.ToLowerInvariant();
        foreach (var kw in GameKeywords)
        {
            if (lower.Contains(kw)) return CatGame;
        }

        // 名称自带明确文档/媒体/压缩包扩展名时兜底
        string dotExt = Path.GetExtension(n);
        if (dotExt.Length > 0)
        {
            if (OfficeExts.Contains(dotExt)) return CatOffice;
            if (MediaExts.Contains(dotExt)) return CatMedia;
            if (ArchiveExts.Contains(dotExt)) return CatArchive;
        }

        // 常见文件类型特征词但无扩展名（多为快捷方式指向的文档/压缩包）
        if (n.EndsWith("压缩包", StringComparison.Ordinal) || n.EndsWith(".zip", StringComparison.OrdinalIgnoreCase))
            return CatArchive;

        return CatApps;
    }

    public static DesktopOrganizePlan CreatePlan(
        IReadOnlyList<DesktopIcon> currentIcons,
        int screenWidth,
        int screenHeight,
        int virtualLeft = 0,
        int virtualTop = 0,
        int virtualWidth = 0,
        int virtualHeight = 0,
        int spacingX = 0,
        int spacingY = 0,
        IReadOnlyDictionary<string, DesktopItemInfo>? hints = null)
    {
        var plan = new DesktopOrganizePlan();
        if (currentIcons == null || currentIcons.Count == 0)
        {
            plan.Message = "桌面上没有需要整理的图标。";
            return plan;
        }
        if (screenWidth <= 0) screenWidth = 1920;
        if (screenHeight <= 0) screenHeight = 1080;
        if (virtualWidth <= 0) virtualWidth = screenWidth;
        if (virtualHeight <= 0) virtualHeight = screenHeight;
        spacingX = spacingX >= 40 ? spacingX : 75;
        spacingY = spacingY >= 40 ? spacingY : 75;

        // 工作区限定在主屏内（ListView 客户区原点即主屏左上角），底部预留任务栏高度
        int workLeft = Math.Max(0, virtualLeft);
        int workTop = Math.Max(0, virtualTop);
        int workRight = Math.Min(workLeft + virtualWidth, workLeft + screenWidth);
        int workBottom = workTop + Math.Min(virtualHeight, screenHeight - 52);

        // 从现有图标位置推算桌面网格相位（余数众数），确保目标点正好落在系统网格上
        int phaseX = FindGridPhase(currentIcons.Select(i => i.X).Where(x => x >= workLeft).ToList(), spacingX, 0);
        int phaseY = FindGridPhase(currentIcons.Select(i => i.Y).Where(y => y >= workTop).ToList(), spacingY, 0);

        var validCols = new List<int>();
        for (int x = phaseX; x + spacingX <= workRight - 2; x += spacingX)
            if (x >= workLeft) validCols.Add(x);
        var validRows = new List<int>();
        for (int y = phaseY; y + spacingY + 14 <= workBottom; y += spacingY)
            if (y >= workTop) validRows.Add(y);
        // 极端多图标时放宽底部约束再试一次
        if (validCols.Count * validRows.Count < currentIcons.Count)
        {
            validRows.Clear();
            for (int y = phaseY; y + spacingY <= workTop + screenHeight - 8; y += spacingY)
                if (y >= workTop) validRows.Add(y);
        }

        if (validCols.Count < 2 || validRows.Count < 1 || validCols.Count * validRows.Count < currentIcons.Count)
        {
            plan.Message = "当前屏幕可用网格不足以无重叠地容纳全部桌面图标，未做任何改动。";
            return plan;
        }

        var occupied = new HashSet<(int Col, int Row)>();
        var resultItems = new List<DesktopIcon>(currentIcons.Count);
        var classified = new List<(DesktopIcon Icon, string Category)>(currentIcons.Count);

        foreach (var icon in currentIcons)
        {
            string cat = Classify(icon.Name, hints != null && hints.TryGetValue(icon.Name, out var h) ? h : null);
            if (cat == CatSystem)
            {
                // 系统图标保持原坐标不动，并将其所在网格格子标记为已占用
                int cIdx = NearestIndex(validCols, icon.X);
                int rIdx = NearestIndex(validRows, icon.Y);
                occupied.Add((cIdx, rIdx));
                plan.PinnedCount++;
                resultItems.Add(new DesktopIcon { Name = icon.Name, X = icon.X, Y = icon.Y });
            }
            else
            {
                classified.Add((icon, cat));
            }
        }

        // 非系统图标按类别从新列开始纵向排列，保证同类相邻同列、异类分栏清晰
        var comparer = StringComparer.CurrentCultureIgnoreCase;
        int colCursor = validCols.Count > 3 ? 1 : 0;
        int maxCols = validCols.Count;

        foreach (string cat in CategoryOrder)
        {
            var items = classified.Where(x => x.Category == cat)
                .Select(x => x.Icon)
                .OrderBy(i => i.Name, comparer)
                .ThenBy(i => i.Y)
                .ThenBy(i => i.X)
                .ToList();
            if (items.Count == 0) continue;

            int startCol = colCursor;
            int placedInGroup = 0;
            int currentCol = colCursor;
            int currentRowIdx = 0;
            int guard = 0;

            foreach (var icon in items)
            {
                bool found = false;
                int steps = 0;
                int totalCells = maxCols * validRows.Count;
                int cursorLinear = (currentCol * validRows.Count) + currentRowIdx;
                while (steps <= totalCells)
                {
                    steps++;
                    guard++;
                    int c = (cursorLinear / validRows.Count) % maxCols;
                    int r = cursorLinear % validRows.Count;
                    cursorLinear = (cursorLinear + 1) % totalCells;
                    if (occupied.Contains((c, r))) continue;

                    occupied.Add((c, r));
                    currentCol = c;
                    currentRowIdx = r + 1;
                    if (currentRowIdx >= validRows.Count)
                    {
                        currentRowIdx = 0;
                        currentCol = (currentCol + 1) % maxCols;
                    }
                    resultItems.Add(new DesktopIcon { Name = icon.Name, X = validCols[c], Y = validRows[r] });
                    placedInGroup++;
                    found = true;
                    break;
                }
                if (!found) break;
            }

            plan.Groups.Add(new DesktopOrganizeGroup
            {
                Category = cat,
                Count = placedInGroup,
                StartColumn = startCol + 1,
            });

            // 下一类别从新的列开始；若列已排满则回绕寻找仍有空位的列
            colCursor = currentRowIdx == 0 ? currentCol : currentCol + 1;
            if (colCursor >= maxCols) colCursor = FindNextColumnWithSpace(occupied, validRows.Count, maxCols, colCursor);
            if (colCursor >= maxCols) colCursor = 0;
        }

        // 恢复原始图标顺序写入 Layout.Icons，减少资源管理器按名称队列匹配时的无谓跳动
        var byName = new Dictionary<string, Queue<DesktopIcon>>(StringComparer.OrdinalIgnoreCase);
        foreach (var item in resultItems)
        {
            if (!byName.TryGetValue(item.Name, out var q)) byName[item.Name] = q = new Queue<DesktopIcon>();
            q.Enqueue(item);
        }
        var ordered = new List<DesktopIcon>(currentIcons.Count);
        foreach (var orig in currentIcons)
            ordered.Add(byName[orig.Name].Dequeue());

        plan.Layout = new DesktopLayout
        {
            Id = "auto-organize-" + Guid.NewGuid().ToString("N"),
            Name = "自动整理（按类别分组）",
            SavedAt = DateTime.Now,
            ScreenWidth = screenWidth,
            ScreenHeight = screenHeight,
            SpacingX = spacingX,
            SpacingY = spacingY,
            IconSize = 0, // 不改动用户图标大小注册表，只写坐标
            Icons = ordered,
        };
        plan.Success = ordered.Count == currentIcons.Count;
        plan.Message = plan.Success
            ? $"已按 {plan.Groups.Count} 个类别规划 {ordered.Count} 个图标（{plan.PinnedCount} 个系统图标原位保留）"
            : "规划结果不完整，已放弃。";
        return plan;
    }

    private static int FindNextColumnWithSpace(HashSet<(int Col, int Row)> occupied, int rows, int maxCols, int start)
    {
        for (int offset = 0; offset < maxCols; offset++)
        {
            int c = (start + offset) % maxCols;
            for (int r = 0; r < rows; r++) if (!occupied.Contains((c, r))) return c;
        }
        return maxCols;
    }

    private static int FindGridPhase(List<int> values, int spacing, int fallback)
    {
        if (values.Count == 0) return fallback;
        var counts = new Dictionary<int, int>();
        foreach (int v in values)
        {
            int rem = ((v % spacing) + spacing) % spacing;
            counts[rem] = counts.TryGetValue(rem, out int c) ? c + 1 : 1;
        }
        return counts.OrderByDescending(kv => kv.Value).ThenBy(kv => kv.Key).First().Key;
    }

    private static int NearestIndex(List<int> sorted, int value)
    {
        if (sorted.Count == 1) return 0;
        int best = 0;
        int bestDist = Math.Abs(sorted[0] - value);
        for (int i = 1; i < sorted.Count; i++)
        {
            int d = Math.Abs(sorted[i] - value);
            if (d < bestDist) { bestDist = d; best = i; }
        }
        return best;
    }
}