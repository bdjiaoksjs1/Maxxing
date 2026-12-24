using System.Collections.Concurrent;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Microsoft.Win32;

namespace Maxxing.Services;

/// <summary>
/// 从 exe / ico / 快捷方式 / 安装目录里提取软件的真实原始图标（SHDefExtractIconW，64px），
/// 提取失败时返回系统通用应用图标，界面不再用首字母或文字占位。
/// </summary>
public static class IconService
{
    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern int SHDefExtractIconW(string pszIconFile, int iIndex, uint uFlags, out IntPtr phiconLarge, out IntPtr phiconSmall, uint nIconSize);

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr SHGetFileInfo(string pszPath, uint dwFileAttributes, ref SHFILEINFO psfi, uint cbFileInfo, uint uFlags);

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern int SHGetStockIconInfo(int siid, uint uFlags, ref SHSTOCKICONINFO psii);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool DestroyIcon(IntPtr hIcon);

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct SHFILEINFO
    {
        public IntPtr hIcon;
        public int iIcon;
        public uint dwAttributes;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)] public string szDisplayName;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 80)] public string szTypeName;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct SHSTOCKICONINFO
    {
        public uint cbSize;
        public IntPtr hIcon;
        public int iSysImageIndex;
        public int iIcon;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)] public string szPath;
    }

    private const uint SHGFI_ICON = 0x100;
    private const uint SHGFI_LARGEICON = 0x0;
    private const uint SHGFI_USEFILEATTRIBUTES = 0x10;
    private const uint FILE_ATTRIBUTE_NORMAL = 0x80;
    private const int SIID_APPLICATION = 2;
    private const uint SHGSI_ICON = 0x100;

    private static readonly ConcurrentDictionary<string, ImageSource?> Cache = new(StringComparer.OrdinalIgnoreCase);
    private static readonly ConcurrentDictionary<string, ImageSource> AppCache = new(StringComparer.OrdinalIgnoreCase);
    // 通用兜底图标的生成时间（短 TTL 30 秒）：避免找不到图标的软件在 UI 滚动/刷新时反复重扫磁盘、App Paths 与全部运行进程；
    // 同时保证新安装软件最多 30 秒后即可自动刷新出真实图标，不会被永久卡在通用图标上。
    private static readonly ConcurrentDictionary<string, DateTime> AppFallbackAt = new(StringComparer.OrdinalIgnoreCase);
    private static readonly object TrimGate = new();

    private static void TrimCachesIfNeeded()
    {
        lock (TrimGate)
        {
            // 容量有界淘汰，防止大量不同路径/候选组合的 BitmapSource 长期驻留内存导致工作集只涨不降
            if (Cache.Count > 2048)
            {
                foreach (var k in Cache.Keys.Take(1024)) Cache.TryRemove(k, out _);
            }
            if (AppCache.Count > 1024)
            {
                foreach (var k in AppCache.Keys.Take(512))
                {
                    AppCache.TryRemove(k, out _);
                    AppFallbackAt.TryRemove(k, out _);
                }
            }
            if (AppFallbackAt.Count > 2048)
            {
                foreach (var k in AppFallbackAt.Keys.Take(1024)) AppFallbackAt.TryRemove(k, out _);
            }
        }
    }

    /// <summary>供自检断言读取缓存规模（验证缓存去重与容量上限，不暴露内部字典）。</summary>
    public static (int RawCount, int AppCount) GetCacheCountsForTest() => (Cache.Count, AppCache.Count);
    private static volatile ImageSource? _generic;
    private static readonly object GenericGate = new();

    /// <summary>
    /// 规范化图标位置字符串：去掉引号、展开环境变量，并解析注册表里常见的 ",0" / ",-101" 图标索引。
    /// </summary>
    public static (string Path, int Index) ParseLocation(string? raw)
    {
        var text = (raw ?? "").Trim();
        if (text.Length == 0) return ("", 0);
        int index = 0;
        if (text[0] == '"')
        {
            int close = text.IndexOf('"', 1);
            if (close > 1)
            {
                var tail = text[(close + 1)..].Trim();
                if (tail.StartsWith(',') && int.TryParse(tail[1..].Trim(), out var quotedIndex)) index = quotedIndex;
                text = text[1..close];
            }
            else
            {
                text = text.Trim('"');
            }
        }
        else
        {
            int comma = text.LastIndexOf(',');
            if (comma > 2 && int.TryParse(text[(comma + 1)..].Trim(), out var parsed))
            {
                text = text[..comma].Trim();
                index = parsed;
            }
        }
        try { text = Environment.ExpandEnvironmentVariables(text.Trim().Trim('"')); } catch { }
        if (text.Length >= 2 && text[0] == '"' && text[^1] == '"') text = text[1..^1];
        if (text.StartsWith("@{", StringComparison.Ordinal) ||
            text.StartsWith("ms-resource:", StringComparison.OrdinalIgnoreCase) ||
            text.StartsWith("shell:", StringComparison.OrdinalIgnoreCase))
            return ("", 0);
        return (text, index);
    }

    /// <summary>读取指定 exe / ico / 快捷方式 / 图片的图标；读取不到返回 null（不兜底）。</summary>
    public static ImageSource? GetIcon(string? rawPath)
    {
        string raw = (rawPath ?? "").Trim();
        if (raw.Length == 0) return null;
        if (Cache.TryGetValue(raw, out var hit)) return hit;
        ImageSource? result = ExtractFromCandidate(raw, Array.Empty<string>());
        Cache[raw] = result;
        return result;
    }

    /// <summary>
    /// 给界面用的图标入口：依次尝试传入的候选位置（exe、ico、安装目录、名称等），
    /// 始终返回一张图（实在找不到时返回系统通用应用图标），界面不会再退化成文字或字母。
    /// </summary>
    public static ImageSource GetAppIcon(params string?[] candidates)
    {
        var list = (candidates ?? Array.Empty<string?>())
            .Select(c => (c ?? "").Trim())
            .Where(c => c.Length > 0)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();
        if (list.Length == 0) return GetGenericAppIcon();
        string key = string.Join("|", list);
        if (AppCache.TryGetValue(key, out var cached))
        {
            if (!AppFallbackAt.ContainsKey(key)) return cached; // 真实图标长期复用
            if (AppFallbackAt.TryGetValue(key, out var at) && (DateTime.UtcNow - at).TotalSeconds < 30)
                return cached; // 兜底图标 30 秒短 TTL：避免 UI 每次重绘反复扫磁盘/注册表/进程
        }

        TrimCachesIfNeeded();
        foreach (var c in list)
        {
            // 优先查共享缓存：同一图标在 GetIcon 与 GetAppIcon 之间只解码一份 BitmapSource、共享同一实例
            if (Cache.TryGetValue(c, out var fromShared) && fromShared != null)
            {
                AppFallbackAt.TryRemove(key, out _);
                AppCache[key] = fromShared;
                return fromShared;
            }

            var hit = ExtractFromCandidate(c, list);
            if (hit != null)
            {
                // 若之前无 hints 的 GetIcon 已缓存 null，用更精确的命中覆盖，让两处共享同一份位图实例
                Cache[c] = hit;
                AppFallbackAt.TryRemove(key, out _);
                AppCache[key] = hit;
                return hit;
            }
        }
        // 找不到图标也写入缓存（带 30 秒过期时间戳），杜绝无图标项在列表刷新/滚动时反复磁盘与全进程枚举
        var generic = GetGenericAppIcon();
        AppCache[key] = generic;
        AppFallbackAt[key] = DateTime.UtcNow;
        return generic;
    }

    /// <summary>系统通用应用图标（只用于路径确实失效或没有图标资源的条目，不显示首字母）。</summary>
    public static ImageSource GetGenericAppIcon()
    {
        var hit = _generic;
        if (hit != null) return hit;
        lock (GenericGate)
        {
            if (_generic != null) return _generic;
            ImageSource? src = null;
            try
            {
                var info = new SHSTOCKICONINFO { cbSize = (uint)Marshal.SizeOf<SHSTOCKICONINFO>() };
                int hr = SHGetStockIconInfo(SIID_APPLICATION, SHGSI_ICON, ref info);
                if (hr == 0 && info.hIcon != IntPtr.Zero)
                {
                    try { src = FromHIcon(info.hIcon); }
                    finally { DestroyIcon(info.hIcon); }
                }
            }
            catch { }
            if (src == null)
            {
                try { src = ExtractWithFileAttributes(@"generic.exe"); } catch { }
            }
            _generic = src ?? CreateNeutralFallback();
            return _generic;
        }
    }

    private static ImageSource? ExtractFromCandidate(string raw, string[] hints)
    {
        var (path, index) = ParseLocation(raw);
        if (path.Length == 0) return null;

        if (File.Exists(path))
        {
            if (path.EndsWith(".lnk", StringComparison.OrdinalIgnoreCase))
            {
                string? target = null;
                try { target = InstallLocator.ResolveShortcut(path); } catch { }
                if (!string.IsNullOrEmpty(target) && File.Exists(target))
                {
                    var viaTarget = ExtractFromFile(target, index);
                    if (viaTarget != null) return viaTarget;
                }
                return ExtractShellIcon(path);
            }
            return ExtractFromFile(path, index);
        }

        if (Directory.Exists(path))
        {
            var exe = FindBestExe(path, hints);
            if (exe != null) return ExtractFromFile(exe, 0);
            return null;
        }

        // 只给了 exe 文件名（例如 "Code.exe"）时，查 App Paths 和当前运行中的进程。
        if (!path.Contains('\\') && !path.Contains('/'))
        {
            var appPath = LookupAppPath(path);
            if (!string.IsNullOrEmpty(appPath) && File.Exists(appPath))
            {
                var viaAppPath = ExtractFromFile(appPath, 0);
                if (viaAppPath != null) return viaAppPath;
            }
            var procPath = LookupProcessPath(path);
            if (!string.IsNullOrEmpty(procPath) && File.Exists(procPath))
            {
                var viaProc = ExtractFromFile(procPath, 0);
                if (viaProc != null) return viaProc;
            }
        }
        return null;
    }

    private static ImageSource? ExtractFromFile(string path, int index)
    {
        var ext = Path.GetExtension(path);
        if (ext.Equals(".png", StringComparison.OrdinalIgnoreCase) ||
            ext.Equals(".jpg", StringComparison.OrdinalIgnoreCase) ||
            ext.Equals(".jpeg", StringComparison.OrdinalIgnoreCase) ||
            ext.Equals(".bmp", StringComparison.OrdinalIgnoreCase))
        {
            try
            {
                var bmp = new BitmapImage();
                bmp.BeginInit();
                bmp.CacheOption = BitmapCacheOption.OnLoad;
                bmp.UriSource = new Uri(path, UriKind.Absolute);
                bmp.EndInit();
                bmp.Freeze();
                return bmp;
            }
            catch { }
        }

        // 首选 SHDefExtractIconW：按 64px 提取 exe / ico 内嵌的最大图标，比 SHGetFileInfo 的 32px 清晰。
        try
        {
            uint size = (uint)(64 | (32 << 16));
            int hr = SHDefExtractIconW(path, index, 0, out var large, out var small, size);
            try
            {
                if (hr == 0 && large != IntPtr.Zero) return FromHIcon(large);
            }
            finally
            {
                if (large != IntPtr.Zero) DestroyIcon(large);
                if (small != IntPtr.Zero) DestroyIcon(small);
            }
        }
        catch { }

        return ExtractShellIcon(path);
    }

    private static ImageSource? ExtractShellIcon(string path)
    {
        try
        {
            var info = new SHFILEINFO();
            var r = SHGetFileInfo(path, 0, ref info, (uint)Marshal.SizeOf<SHFILEINFO>(), SHGFI_ICON | SHGFI_LARGEICON);
            if (r != IntPtr.Zero && info.hIcon != IntPtr.Zero)
            {
                try { return FromHIcon(info.hIcon); }
                finally { DestroyIcon(info.hIcon); }
            }
        }
        catch { }
        return null;
    }

    private static ImageSource? ExtractWithFileAttributes(string fakeFile)
    {
        try
        {
            var info = new SHFILEINFO();
            var r = SHGetFileInfo(fakeFile, FILE_ATTRIBUTE_NORMAL, ref info, (uint)Marshal.SizeOf<SHFILEINFO>(),
                SHGFI_ICON | SHGFI_LARGEICON | SHGFI_USEFILEATTRIBUTES);
            if (r != IntPtr.Zero && info.hIcon != IntPtr.Zero)
            {
                try { return FromHIcon(info.hIcon); }
                finally { DestroyIcon(info.hIcon); }
            }
        }
        catch { }
        return null;
    }

    private static ImageSource? FromHIcon(IntPtr hIcon)
    {
        var src = Imaging.CreateBitmapSourceFromHIcon(hIcon, Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions());
        src.Freeze();
        return src;
    }

    private static string? FindBestExe(string dir, string[] hints)
    {
        try
        {
            var exes = Directory.EnumerateFiles(dir, "*.exe", new EnumerationOptions
            {
                IgnoreInaccessible = true,
                RecurseSubdirectories = false,
                AttributesToSkip = FileAttributes.ReparsePoint,
            }).Where(f =>
            {
                var n = Path.GetFileName(f);
                return !n.StartsWith("unins", StringComparison.OrdinalIgnoreCase) &&
                       !n.StartsWith("setup", StringComparison.OrdinalIgnoreCase) &&
                       !n.StartsWith("update", StringComparison.OrdinalIgnoreCase);
            }).ToList();
            if (exes.Count == 0) return null;

            string dirStem = NormalizeKey(Path.GetFileName(dir.TrimEnd('\\', '/')));
            var hintKeys = hints
                .Where(h => !string.IsNullOrWhiteSpace(h) && !h.Contains('\\') && !h.Contains('/') && !h.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
                .Select(NormalizeKey)
                .Where(k => k.Length >= 2)
                .ToList();

            int Score(string exe)
            {
                string stem = NormalizeKey(Path.GetFileNameWithoutExtension(exe));
                int score = 0;
                if (stem.Length >= 2 && dirStem.Contains(stem)) score += 6;
                if (stem.Equals(dirStem, StringComparison.OrdinalIgnoreCase)) score += 8;
                foreach (var h in hintKeys)
                {
                    if (stem.Equals(h, StringComparison.OrdinalIgnoreCase)) score += 10;
                    else if (stem.Contains(h, StringComparison.OrdinalIgnoreCase) || h.Contains(stem, StringComparison.OrdinalIgnoreCase)) score += 4;
                }
                return score;
            }

            return exes.OrderByDescending(Score).ThenBy(f => f.Length).First();
        }
        catch
        {
            return null;
        }
    }

    private static string NormalizeKey(string? text)
    {
        if (string.IsNullOrEmpty(text)) return "";
        var chars = text.Where(char.IsLetterOrDigit).ToArray();
        return new string(chars).ToLowerInvariant();
    }

    private static string? LookupAppPath(string exeName)
    {
        if (!exeName.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) exeName += ".exe";
        string[] subKeys =
        {
            @"SOFTWARE\Microsoft\Windows\CurrentVersion\App Paths\" + exeName,
            @"SOFTWARE\WOW6432Node\Microsoft\Windows\CurrentVersion\App Paths\" + exeName,
        };
        foreach (var hive in new[] { Registry.CurrentUser, Registry.LocalMachine })
        {
            foreach (var sub in subKeys)
            {
                try
                {
                    using var key = hive.OpenSubKey(sub);
                    if (key?.GetValue(null) is string value && value.Length > 0)
                    {
                        var (path, _) = ParseLocation(value);
                        if (path.Length > 0) return path;
                    }
                }
                catch { }
            }
        }
        return null;
    }

    private static string? LookupProcessPath(string rawName)
    {
        try
        {
            string name = rawName.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ? rawName[..^4] : rawName;
            if (name.Length == 0) return null;
            foreach (var p in Process.GetProcessesByName(name))
            {
                using (p)
                {
                    try
                    {
                        var path = OccupancyService.GetProcessPath(p.Id, resolveFinal: false);
                        if (!string.IsNullOrEmpty(path) && File.Exists(path)) return path;
                    }
                    catch { }
                }
            }
        }
        catch { }
        return null;
    }

    private static ImageSource CreateNeutralFallback()
    {
        const int size = 64;
        var dv = new DrawingVisual();
        using (var dc = dv.RenderOpen())
        {
            var bg = new SolidColorBrush(Color.FromRgb(0xE8, 0xEE, 0xFA));
            var ink = new SolidColorBrush(Color.FromRgb(0x7F, 0x8C, 0xA6));
            dc.DrawRoundedRectangle(bg, null, new Rect(4, 4, size - 8, size - 8), 14, 14);
            dc.DrawRoundedRectangle(ink, null, new Rect(17, 17, 12, 12), 3, 3);
            dc.DrawRoundedRectangle(ink, null, new Rect(35, 17, 12, 12), 3, 3);
            dc.DrawRoundedRectangle(ink, null, new Rect(17, 35, 12, 12), 3, 3);
            dc.DrawRoundedRectangle(ink, null, new Rect(35, 35, 12, 12), 3, 3);
        }
        var rtb = new RenderTargetBitmap(size, size, 96, 96, PixelFormats.Pbgra32);
        rtb.Render(dv);
        rtb.Freeze();
        return rtb;
    }
}