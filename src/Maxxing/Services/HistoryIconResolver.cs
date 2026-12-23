using System.Collections.Concurrent;
using System.IO;
using System.Windows.Media;

namespace Maxxing.Services;

/// <summary>
/// 为「更新记录」里的每一笔历史记录找出对应软件的真实图标：
/// 优先用写入记录的主程序路径 → 本机卸载注册表的 DisplayIcon / 安装目录 / 主程序探针
/// → 开始菜单快捷方式与 App Paths 定位。带跨页面内存缓存，列表反复切换不会重复扫盘。
/// </summary>
public static class HistoryIconResolver
{
    private static readonly ConcurrentDictionary<string, ImageSource?> Cache = new(StringComparer.OrdinalIgnoreCase);
    private static readonly object RegGate = new();
    private static List<RegEntry>? _regCache;
    private static DateTime _regCacheAt;

    private static List<RegEntry> RegistryEntries()
    {
        lock (RegGate)
        {
            if (_regCache != null && (DateTime.Now - _regCacheAt).TotalSeconds < 45) return _regCache;
            try { _regCache = RegistryService.EnumerateInstalled(); }
            catch { _regCache ??= new List<RegEntry>(); }
            _regCacheAt = DateTime.Now;
            return _regCache;
        }
    }

    public static RegEntry? FindRegistryEntry(HistoryEntry e)
    {
        var entries = RegistryEntries();
        var matched = RegistryService.Match(e.Name, e.Id, e.ToVersion, entries);
        if (matched != null) return matched;

        string target = RegistryService.NormalizeName(e.Name);
        string idLast = InstallLocator.IdSegment(e.Id);
        string idLastNorm = RegistryService.NormalizeName(idLast);
        // 放宽版本号差异：按软件名归一化精确相等，或 winget ID 末段相等，保守匹配同一款软件。
        return entries.FirstOrDefault(x =>
            (target.Length >= 2 && string.Equals(x.NormName, target, StringComparison.OrdinalIgnoreCase)) ||
            (idLastNorm.Length >= 3 && string.Equals(x.NormName, idLastNorm, StringComparison.OrdinalIgnoreCase)));
    }

    /// <summary>同步快速解析（不深入扫描 asar / 版本目录，几毫秒内返回；找不到返回 null）。</summary>
    public static ImageSource? ResolveFast(HistoryEntry e)
    {
        string key = $"F|{e.Name}|{e.Id}|{e.IconPath}";
        if (Cache.TryGetValue(key, out var cached)) return cached;
        var icon = ResolveCore(e, deepProbe: false);
        if (icon != null) Cache[key] = icon;
        return icon;
    }

    /// <summary>深度解析（在主界面快速通道没找到时后台补跑，允许调用 AppVersionProbe 深入定位主程序 exe）。</summary>
    public static ImageSource? ResolveDeep(HistoryEntry e)
    {
        var fast = ResolveFast(e);
        if (fast != null) return fast;
        string key = $"D|{e.Name}|{e.Id}|{e.IconPath}";
        if (Cache.TryGetValue(key, out var cached)) return cached ?? IconService.GetGenericAppIcon();
        var icon = ResolveCore(e, deepProbe: true) ?? IconService.GetGenericAppIcon();
        Cache[key] = icon;
        return icon;
    }

    /// <summary>最终兜底（确保界面不显示空白框）。</summary>
    public static ImageSource GetOrDefault(HistoryEntry e) => e.Icon ?? ResolveDeep(e) ?? IconService.GetGenericAppIcon();

    private static ImageSource? ResolveCore(HistoryEntry e, bool deepProbe)
    {
        try
        {
            if (!string.IsNullOrWhiteSpace(e.IconPath))
            {
                var direct = IconService.GetIcon(e.IconPath);
                if (direct != null) return direct;
            }

            var reg = FindRegistryEntry(e);
            var regCandidates = new List<string?>();
            string? probeMainExe = null;
            if (reg != null)
            {
                regCandidates.Add(reg.DisplayIcon);
                regCandidates.Add(reg.InstallLocation);
                string unExe = InstallLocator.ExtractExePath(reg.UninstallString);
                if (unExe.Length > 0 && !Path.GetFileNameWithoutExtension(unExe).StartsWith("unins", StringComparison.OrdinalIgnoreCase))
                    regCandidates.Add(unExe);
                if (deepProbe)
                {
                    try { probeMainExe = AppVersionProbe.Probe(reg, e.Name, e.Id).MainExePath; } catch { }
                    if (!string.IsNullOrWhiteSpace(probeMainExe)) regCandidates.Insert(0, probeMainExe);
                }
            }

            foreach (var c in regCandidates)
            {
                if (string.IsNullOrWhiteSpace(c)) continue;
                var ic = IconService.GetIcon(c);
                if (ic != null) return ic;
            }

            var loc = InstallLocator.Locate(reg, e.Name, e.Id);
            foreach (var c in new[] { loc.Exe, loc.Dir })
            {
                if (string.IsNullOrWhiteSpace(c)) continue;
                var ic = IconService.GetIcon(c);
                if (ic != null) return ic;
            }
            // 仅当 App Paths 能命中真实 exe 时采用（通用兜底图标留给 deepProbe 之后，不在这里提前截断）
            foreach (var name in new[] { Path.GetFileNameWithoutExtension(e.Name), idStem(e.Id) })
            {
                string stem = (name ?? "").Trim();
                if (stem.Length < 2) continue;
                if (stem.IndexOf("unins", StringComparison.OrdinalIgnoreCase) >= 0) continue;
                var appIcon = IconService.GetAppIcon(stem + ".exe");
                if (appIcon != null && !ReferenceEquals(appIcon, IconService.GetGenericAppIcon())) return appIcon;
            }
        }
        catch { }
        return null;
    }

    private static string idStem(string id)
    {
        if (string.IsNullOrWhiteSpace(id) || id.Contains('\\')) return "";
        var parts = id.Split('.');
        return parts.Length >= 2 ? parts[^1] : id;
    }
}
