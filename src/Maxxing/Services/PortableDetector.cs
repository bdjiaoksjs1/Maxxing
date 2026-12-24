using System.Diagnostics;
using System.IO;
using System.Text.RegularExpressions;
using Maxxing.Models;
using Microsoft.Win32;

namespace Maxxing.Services;

/// <summary>
/// 识别本机“绿色版 / 便携版”软件。
/// 思路参考成熟卸载器的“未登记程序”发现方式：先收集所有能指向程序的线索（快捷方式、运行中进程、
/// App Paths、开机启动项、系统使用记录、桌面散落 exe），再按有界深度扫描固定磁盘上的程序目录；
/// 识别出程序容器（PortableApps / LiberKey / Tools / Apps 等）时继续向下找独立程序，不把整个容器当成一个软件。
/// 最后用卸载注册表路径、MSI 名称+版本、安装器/更新器特征排除真正的安装版。
/// </summary>
public static class PortableDetector
{
    private sealed class Discovered
    {
        public string Key = "";
        public string Dir = "";
        public string? PreferredExe;
        public string TopDir = "";
        public HashSet<string> Sources = new(StringComparer.OrdinalIgnoreCase);
        public bool LooseExe;
        public bool AllowUserProfile;
    }

    private static readonly Regex SkipTopDir = new(
        @"^(windows|program files.*|programdata|users|\$recycle\.bin|system volume information|recovery|perflogs|windowsapps|config\.msi|onedrivetemp|wudownloadcache|deliveryoptimization|squirreltemp|temp|tmp|lo_tmp|cache|.*cache.*|.*download.*|.*下载.*|.*backup.*|.*备份.*|.*聊天记录.*|tencent files|wechat files|xwechat_files|.*files|.*data|wps.*|.*temp.*|swcache|edrawsoft|.*licen[cs]e.*|onedrive|baidusyncdisk|icloud.*|.*日志.*|.*待删除.*|.*安装包.*|.*setup.*|.*installer.*)$",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    private static readonly Regex JunkSubDir = new(
        @"^(\.|~|\$)|^(locales?|languages?|lang|translations?|resources?|plug-?ins?|extensions?|node_modules|__pycache__|\.git|\.vs|logs?|caches?|crashpad|crashreports?|reports?|redist|redistributable|vcredist|runtime|runtimes|dotnet|directx|dxsetup|help|docs?|samples?|sdk|include|libs?|themes?|skins?|icons?|images?|imgs?|assets?|fonts?|sounds?|audio|videos?|templates?|cool\s*extras|presets?|scripting|required|dictionar(y|ies)|backup|backups|old|temp|tmp|updates?|installers?|setup|uninstall.*|替换文件|注册机|补丁|破解|crack|patch|keygen|trainer)$|(backup|备份|driver_backups?|oem\d+\.inf|安装包|安装程序|替换文件|注册机|补丁|破解|syncupgrade)",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    private static readonly HashSet<string> ContainerNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "apps", "applications", "programs", "games", "portable", "portableapps", "portable programs",
        "portableprograms", "portablegames", "liberkey", "tools", "software", "绿色版", "绿色软件", "软件",
        "软件文件夹", "工具", "程序",
    };

    private static readonly Regex BinaryDirName = new(
        @"^((bin|binaries|program|client|application|win|win7|win8|win10|win11)([-_. ]?(arm64|aarch64|32|64|x32|x64|x86|x86[-_]64|ia32|ia64|ia[-_]32|ia[-_]64))?|(arm64|aarch64|32|64|x32|x64|x86|x86[-_]64|ia32|ia64|ia[-_]32|ia[-_]64))$",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    private static readonly Regex InstallerMetadata = new(
        @"(^|[\s\(\[\-_/])(setup|set-up|installer|install|uninstall|uninst|updater|autoupdate|update|升级|安装|卸载|安装程序|安装包|绿色版安装)([\s\)\]\-_/]|$)|redistributable|\bruntime\b|\bweb install\b",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    private sealed class ScanContext
    {
        public List<string> ArpDirs = new();           // 有效传统安装的目录（非盘根）
        public List<string> MsiInstallDirs = new();    // 本机 MSI 产品 InstallLocation（非盘根）
        public List<RegEntry> ValidRegEntries = new(); // 有效安装登记（非僵尸）
        public HashSet<string> InstalledIdentityKeys = new(StringComparer.OrdinalIgnoreCase);
        public AdobeInstallIndex? Adobe;
        public HashSet<string> ArpNames = new(StringComparer.OrdinalIgnoreCase);
        public Dictionary<string, List<string>> ArpNameDirs = new(StringComparer.OrdinalIgnoreCase);
        public Dictionary<string, List<(string Version, bool Msi)>> ArpNameVersions = new(StringComparer.OrdinalIgnoreCase);
        public HashSet<string> WingetNames = new(StringComparer.OrdinalIgnoreCase);
        public HashSet<string> KnownUserRoots = new(StringComparer.OrdinalIgnoreCase);
        public List<string> ProtectedRoots = new();
        public string UserNameLower = "";
        public int VisitedDirs;
        public const int MaxVisitedDirs = 80000;
        public const int MaxDepth = 4;
    }

    public static List<PortableItem> Detect(IReadOnlyList<WingetRow>? wingetRows, IReadOnlyList<RegEntry> regEntries, Action<string>? progress, CancellationToken ct = default)
    {
        var ctx = BuildContext(regEntries, wingetRows);
        var found = new Dictionary<string, Discovered>(StringComparer.OrdinalIgnoreCase);

        void AddDir(string? dir, string? exe, string source, string topDir = "", bool allowUserProfile = false)
        {
            if (string.IsNullOrWhiteSpace(dir) || !Directory.Exists(dir)) return;
            if (!allowUserProfile && IsBlockedDataPath(ctx, dir, allowUserProfile)) return;
            if (!allowUserProfile && PortableRules.IsSystemLikeDir(dir)) return;
            dir = PortableRules.ResolveRealPath(dir);
            if (!allowUserProfile && IsBlockedDataPath(ctx, dir, allowUserProfile)) return;
            if (!allowUserProfile && PortableRules.IsSystemLikeDir(dir)) return;
            // 快捷方式或使用记录可能直接指向 exe 所在的 bin / x64 / Win64 子目录，向上归到程序根目录。
            for (int up = 0; up < 3; up++)
            {
                var bn = Path.GetFileName(dir.TrimEnd('\\'));
                if (!BinaryDirName.IsMatch(bn) && !bn.Equals("binaries", StringComparison.OrdinalIgnoreCase)) break;
                var parentDir = Directory.GetParent(dir)?.FullName;
                if (string.IsNullOrEmpty(parentDir) || parentDir.TrimEnd('\\').Length <= 3) break;
                dir = parentDir;
            }
            if (PortableRules.IsStagingDirName(Path.GetFileName(dir.TrimEnd('\\')))
                || PortableRules.IsStagingDirName(Path.GetFileName(Path.GetDirectoryName(dir.TrimEnd('\\')) ?? ""))) return;
            string? preferred = null;
            if (!string.IsNullOrEmpty(exe) && File.Exists(exe))
            {
                preferred = PortableRules.ResolveRealPath(exe);
                if (IsBadCandidateExe(preferred)) preferred = null;
            }
            var key = dir.TrimEnd('\\').ToLowerInvariant();
            if (!found.TryGetValue(key, out var d))
            {
                d = new Discovered { Key = key, Dir = dir.TrimEnd('\\'), TopDir = topDir, AllowUserProfile = allowUserProfile };
                found[key] = d;
            }
            if (topDir.Length > 0 && d.TopDir.Length == 0) d.TopDir = topDir;
            if (allowUserProfile) d.AllowUserProfile = true;
            if (!string.IsNullOrEmpty(preferred) && d.PreferredExe == null) d.PreferredExe = preferred;
            d.Sources.Add(source);
        }

        void AddLooseExe(string exePath, string source)
        {
            if (!File.Exists(exePath)) return;
            try
            {
                var attr = File.GetAttributes(exePath);
                if ((attr & (FileAttributes.Hidden | FileAttributes.System | FileAttributes.ReparsePoint)) != 0) return;
            }
            catch { return; }
            if (IsBadCandidateExe(exePath)) return;
            exePath = PortableRules.ResolveRealPath(exePath);
            var dir = Path.GetDirectoryName(exePath) ?? "";
            if (dir.Length == 0) return;
            var dirTrim = dir.TrimEnd('\\');
            if (dirTrim.Length > 3 && (IsBlockedDataPath(ctx, dir, false) || PortableRules.IsSystemLikeDir(dir))) return;
            var key = "loose|" + exePath.ToLowerInvariant();
            if (!found.TryGetValue(key, out var d))
            {
                d = new Discovered { Key = key, Dir = dir, PreferredExe = exePath, TopDir = dir, LooseExe = true };
                found[key] = d;
            }
            d.Sources.Add(source);
        }

        // ---------- 1) 快捷方式：开始菜单、桌面、启动项、任务栏固定项 ----------
        progress?.Invoke("正在读取快捷方式与启动项…");
        var shortcutRoots = new List<string?>
        {
            Environment.GetFolderPath(Environment.SpecialFolder.CommonPrograms),
            Environment.GetFolderPath(Environment.SpecialFolder.Programs),
            Environment.GetFolderPath(Environment.SpecialFolder.CommonDesktopDirectory),
            Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory),
            Environment.GetFolderPath(Environment.SpecialFolder.CommonStartup),
            Environment.GetFolderPath(Environment.SpecialFolder.Startup),
        };
        try
        {
            var appData = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
            if (appData.Length > 0)
                shortcutRoots.Add(Path.Combine(appData, @"Microsoft\Internet Explorer\Quick Launch\User Pinned\TaskBar"));
        }
        catch { }
        foreach (var root in shortcutRoots.Where(r => !string.IsNullOrWhiteSpace(r)).Distinct(StringComparer.OrdinalIgnoreCase))
        {
            if (!Directory.Exists(root)) continue;
            IEnumerable<string> files;
            try { files = Directory.EnumerateFiles(root!, "*.lnk", new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true, MaxRecursionDepth = 4 }); }
            catch { continue; }
            foreach (var f in files)
            {
                ct.ThrowIfCancellationRequested();
                try
                {
                    var target = InstallLocator.ResolveShortcut(f);
                    if (string.IsNullOrEmpty(target) || !target.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) || !File.Exists(target)) continue;
                    if (IsBadCandidateExe(target)) continue;
                    var dir = Path.GetDirectoryName(target);
                    if (string.IsNullOrEmpty(dir)) continue;
                    if (IsLooseFolder(dir, target)) AddLooseExe(target, "桌面快捷方式");
                    else AddDir(dir, target, "开始菜单 / 桌面 / 启动项快捷方式");
                }
                catch { }
            }
        }

        // ---------- 2) 正在运行的进程 ----------
        progress?.Invoke("正在检查运行中的程序…");
        try
        {
            foreach (var p in Process.GetProcesses())
            {
                ct.ThrowIfCancellationRequested();
                try
                {
                    var f = OccupancyService.GetProcessPath(p.Id);
                    if (!string.IsNullOrEmpty(f) && f.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) && File.Exists(f))
                    {
                        if (IsBadCandidateExe(f)) continue;
                        var dir = Path.GetDirectoryName(f);
                        if (!string.IsNullOrEmpty(dir))
                        {
                            if (IsLooseFolder(dir, f)) AddLooseExe(f, "正在运行的进程");
                            else AddDir(dir, f, "正在运行的进程");
                        }
                    }
                }
                catch { }
                finally { try { p.Dispose(); } catch { } }
            }
        }
        catch { }

        // ---------- 3) 注册表线索：App Paths、开机启动项、MuiCache 使用记录 ----------
        progress?.Invoke("正在读取系统程序线索…");
        ReadAppPaths(ctx, AddDir, ct);
        ReadStartupEntries(ctx, AddDir, AddLooseExe, ct);
        ReadMuiCache(ctx, AddDir, AddLooseExe, ct);
        ReadScoopRoots(ctx, AddDir, ct);

        // ---------- 4) 固定磁盘有界目录扫描 ----------
        progress?.Invoke("正在扫描独立程序目录…");
        foreach (var drv in DriveInfo.GetDrives())
        {
            if (drv.DriveType != DriveType.Fixed || !drv.IsReady) continue;
            var root = drv.RootDirectory.FullName;
            try
            {
                foreach (var f in EnumerateExes(root))
                    AddLooseExe(f.FullName, "磁盘根目录独立程序");
            }
            catch { }
            IEnumerable<string> topDirs;
            try { topDirs = Directory.EnumerateDirectories(root); }
            catch { continue; }
            foreach (var top in topDirs)
            {
                ct.ThrowIfCancellationRequested();
                if (ctx.VisitedDirs >= ScanContext.MaxVisitedDirs) break;
                try
                {
                    var attr = File.GetAttributes(top);
                    if ((attr & (FileAttributes.ReparsePoint | FileAttributes.Hidden | FileAttributes.System)) != 0) continue;
                    var topName = Path.GetFileName(top);
                    if (topName.StartsWith(".") || topName.StartsWith("_") || topName.StartsWith("$")) continue;
                    if (SkipTopDir.IsMatch(topName)) continue;
                    WalkDirectory(top, 1, top, ctx, found, AddDir, AddLooseExe, progress, ct);
                }
                catch { }
            }
            if (ctx.VisitedDirs >= ScanContext.MaxVisitedDirs) break;
        }

        // ---------- 5) 逐个目录判定 ----------
        progress?.Invoke("正在核对卸载记录与程序信息…");
        var items = new List<(PortableItem Item, bool Loose)>();
        var seenExe = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var d in found.Values)
        {
            ct.ThrowIfCancellationRequested();
            try
            {
                var item = Evaluate(d, ctx);
                if (item == null) continue;
                if (!seenExe.Add(item.ExePath)) continue;
                items.Add((item, d.LooseExe));
            }
            catch { }
        }
        // 如果父目录本身已经识别成一个完整软件，就不再保留它内部语言包、子模块、辅助工具等重复项。
        var kept = new List<(PortableItem Item, bool Loose)>();
        foreach (var x in items.OrderBy(x => x.Loose ? 1 : 0).ThenBy(x => x.Item.DirPath.Length))
        {
            if (!x.Loose && kept.Any(k => !k.Loose && x.Item.DirPath.StartsWith(k.Item.DirPath.TrimEnd('\\') + "\\", StringComparison.OrdinalIgnoreCase)))
                continue;
            kept.Add(x);
        }
        return kept.Select(x => x.Item)
            .GroupBy(i => PortableRules.NormName(i.Name) is { Length: > 0 } k ? k : i.DirPath.ToLowerInvariant())
            .Select(g => g.OrderByDescending(i => VersionMath.LooksLikeVersion(i.Version) ? 1 : 0)
                          .ThenByDescending(i => i.Version, Comparer<string>.Create((a, b) => VersionMath.TryCompare(a, b, out int c) ? c : string.CompareOrdinal(a, b)))
                          .ThenBy(i => i.DirPath.Length)
                          .First())
            .OrderBy(i => i.Name, StringComparer.CurrentCultureIgnoreCase)
            .ToList();
    }

    private static void AddIdentityKey(ScanContext ctx, string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return;
        string k = RegistryService.NormalizeIdentity(raw);
        if (k.Length >= 3) ctx.InstalledIdentityKeys.Add(k);
    }

    private static void AddArpDirHint(ScanContext ctx, string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return;
        string clean = raw.Trim().Trim('"');
        if (clean.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
        {
            try { clean = Path.GetDirectoryName(clean) ?? ""; } catch { }
        }
        try
        {
            string full = Path.GetFullPath(clean).TrimEnd('\\');
            if (full.Length <= 3) return; // 盘根绝不用作子树覆盖（CC Switch 的 D:\ 由盘根直属文件规则精确处理）
            if (RegistryService.IsSystemLikeOrCacheDir(full)) return;
            foreach (var one in new[] { full, PortableRules.ResolveRealPath(full) })
            {
                if (one.Length > 3 && !ctx.ArpDirs.Contains(one, StringComparer.OrdinalIgnoreCase))
                    ctx.ArpDirs.Add(one);
            }
        }
        catch { }
    }

    private static ScanContext BuildContext(IReadOnlyList<RegEntry> regEntries, IReadOnlyList<WingetRow>? wingetRows)
    {
        var ctx = new ScanContext
        {
            Adobe = AdobeInstallIndex.Load(),
        };

        foreach (var e in regEntries)
        {
            var n = PortableRules.NormName(e.DisplayName);
            if (n.Length >= 2) ctx.ArpNames.Add(n);

            // 只有“有效安装登记”（卸载器真实存在 / MSI 产品确实在本机 MSI 库 / winget portable）才产生安装目录排除效力。
            // 卸载器和安装目录都已消失的僵尸 ARP（如 KeyShot 2025）不再误伤绿色目录。
            if (!e.HasValidInstallRegistration) continue;
            ctx.ValidRegEntries.Add(e);

            AddArpDirHint(ctx, e.InstallLocation);
            foreach (var h in e.LocationHints) AddArpDirHint(ctx, h);

            // winget portable 包也归 winget 管，不作为“无安装记录绿色软件”重复展示
            if (e.IsTraditionalInstalled)
            {
                AddIdentityKey(ctx, e.DisplayName);
                if (!Regex.IsMatch(e.SubName, @"^\{[0-9A-Fa-f\-]{36}\}$")) AddIdentityKey(ctx, e.SubName); // 如 KeyShot、JianyingPro 子键代号
            }
        }

        // MSI 产品库本身也作为权威事实源：补全卸载表被清理或显示名缺失的 MSI 安装位置与身份
        foreach (var mi in MsiProductIndex.EnumerateAll())
        {
            AddArpDirHint(ctx, mi.Location);
            if (!string.IsNullOrWhiteSpace(mi.Location))
            {
                foreach (var msiDir in new[] { mi.Location, PortableRules.ResolveRealPath(mi.Location) })
                {
                    try
                    {
                        string full = Path.GetFullPath(msiDir).TrimEnd('\\');
                        if (full.Length > 3 && Directory.Exists(full) && !ctx.MsiInstallDirs.Contains(full, StringComparer.OrdinalIgnoreCase))
                            ctx.MsiInstallDirs.Add(full);
                    }
                    catch { }
                }
            }
            AddIdentityKey(ctx, mi.Name);
        }
        if (wingetRows != null)
        {
            foreach (var r in wingetRows)
            {
                var n = PortableRules.NormName(r.Name);
                if (n.Length >= 2) ctx.WingetNames.Add(n);
                if (!r.Id.StartsWith("ARP\\", StringComparison.OrdinalIgnoreCase) && !r.Id.StartsWith("MSIX\\", StringComparison.OrdinalIgnoreCase))
                {
                    var seg = r.Id.Split('.').LastOrDefault();
                    var sn = PortableRules.NormName(seg);
                    if (sn.Length >= 3) ctx.WingetNames.Add(sn);
                }
            }
        }
        ctx.UserNameLower = (Environment.UserName ?? "").Trim().ToLowerInvariant();
        foreach (var folder in new[]
                 {
                     Environment.SpecialFolder.UserProfile,
                     Environment.SpecialFolder.LocalApplicationData,
                     Environment.SpecialFolder.ApplicationData,
                     Environment.SpecialFolder.CommonApplicationData,
                 })
        {
            try
            {
                var p = Environment.GetFolderPath(folder);
                if (string.IsNullOrWhiteSpace(p)) continue;
                foreach (var one in new[] { p, PortableRules.ResolveRealPath(p) }
                             .Where(x => !string.IsNullOrWhiteSpace(x)).Distinct(StringComparer.OrdinalIgnoreCase))
                {
                    var norm = Path.GetFullPath(one).TrimEnd('\\').ToLowerInvariant();
                    if (norm.Length > 3) ctx.ProtectedRoots.Add(norm);
                }
            }
            catch { }
        }
        return ctx;
    }

    private static bool IsBlockedDataPath(ScanContext ctx, string dir, bool allowUserProfile = false)
    {
        if (allowUserProfile) return false;
        if (string.IsNullOrWhiteSpace(dir)) return true;
        try
        {
            var full = PortableRules.ResolveRealPath(dir).TrimEnd('\\').ToLowerInvariant();
            if (full.Length <= 3) return true;
            foreach (var root in ctx.ProtectedRoots)
                if (full == root || full.StartsWith(root + "\\", StringComparison.OrdinalIgnoreCase)) return true;
            var pathRoot = Path.GetPathRoot(full);
            if (string.IsNullOrEmpty(pathRoot)) return true;
            var rel = full.Substring(pathRoot.Length);
            var first = rel.Split(new[] { '\\' }, StringSplitOptions.RemoveEmptyEntries).FirstOrDefault() ?? "";
            if (first.Length == 0) return true;
            if (ctx.UserNameLower.Length >= 2 && first == ctx.UserNameLower) return true;
            if (SkipTopDir.IsMatch(first)) return true;
        }
        catch { return true; }
        return false;
    }

    private static bool IsLooseFolder(string dir, string exePath)
    {
        try
        {
            var name = Path.GetFileName(dir.TrimEnd('\\'));
            if (!(name.Equals("Desktop", StringComparison.OrdinalIgnoreCase)
                  || name.Equals("桌面", StringComparison.OrdinalIgnoreCase)
                  || name.Equals("Downloads", StringComparison.OrdinalIgnoreCase)
                  || name.Equals("下载", StringComparison.OrdinalIgnoreCase))) return false;
            var knownDesktop = Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);
            if (!string.IsNullOrEmpty(knownDesktop) && Path.GetFullPath(knownDesktop).TrimEnd('\\').Equals(Path.GetFullPath(dir).TrimEnd('\\'), StringComparison.OrdinalIgnoreCase))
                return true;
            var parent = Directory.GetParent(dir)?.FullName;
            if (parent != null && string.Equals(parent.TrimEnd('\\'), Path.GetPathRoot(dir)?.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase))
                return Path.GetDirectoryName(exePath)?.TrimEnd('\\').Equals(dir.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase) == true;
            return false;
        }
        catch { return false; }
    }

    private static void WalkDirectory(string dir, int level, string topDir, ScanContext ctx,
        Dictionary<string, Discovered> found, Action<string?, string?, string, string, bool> addDir,
        Action<string, string> addLoose, Action<string>? progress, CancellationToken ct)
    {
        if (level > ScanContext.MaxDepth) return;
        if (ctx.VisitedDirs++ >= ScanContext.MaxVisitedDirs) return;
        if (IsBlockedDataPath(ctx, dir)) return;
        if (PortableRules.IsSystemLikeDir(dir)) return;
        var name = Path.GetFileName(dir.TrimEnd('\\'));
        if (level > 1 && (name.StartsWith(".") || name.StartsWith("$") || JunkSubDir.IsMatch(name))) return;
        // 顶层目录本身带卸载器、或已被卸载注册表指向时，整个子树都属于安装版，直接跳过以节省扫描预算。
        if (level == 1 && !ContainerNames.Contains(name)
            && (HasUninstaller(dir, depth1: true) || PortableRules.DirCoveredBy(dir, ctx.ArpDirs))) return;

        List<FileInfo> directExes;
        try { directExes = EnumerateExes(dir); }
        catch { directExes = new List<FileInfo>(); }
        
        // 桌面 / 下载目录根：散落在这里的每个 exe 都按独立程序处理，避免把整个桌面当成一个软件。
        if (IsLooseFolder(dir, directExes.FirstOrDefault()?.FullName ?? Path.Combine(dir, "x.exe")))
        {
            foreach (var f in directExes)
                addLoose(f.FullName, "桌面 / 下载目录独立程序");
            if (level < ScanContext.MaxDepth)
            {
                IEnumerable<string> subs;
                try { subs = Directory.EnumerateDirectories(dir); } catch { subs = Array.Empty<string>(); }
                foreach (var sub in subs)
                {
                    ct.ThrowIfCancellationRequested();
                    if (ctx.VisitedDirs >= ScanContext.MaxVisitedDirs) return;
                    try
                    {
                        var a = File.GetAttributes(sub);
                        if ((a & (FileAttributes.ReparsePoint | FileAttributes.Hidden | FileAttributes.System)) != 0) continue;
                        if (JunkSubDir.IsMatch(Path.GetFileName(sub))) continue;
                        if (!LooksLikeAppOrContainer(sub)) continue;
                        WalkDirectory(sub, level + 1, topDir, ctx, found, addDir, addLoose, progress, ct);
                    }
                    catch { }
                }
            }
            return;
        }

        bool isContainerName = ContainerNames.Contains(name);
        var potential = directExes.Where(f => !IsBadCandidateExe(f.FullName)).ToList();
        // Illustrator / JetBrains 等产品把主程序放在 Support Files\Contents\Windows、bin 等固定子目录里；
        // 仅对这些已知结构做定向探测，避免为了深层 exe 把每个资源目录都往下翻。
        if (potential.Count == 0 && level <= 3 && !isContainerName)
        {
            var deepMain = ProbeDeepMainExes(dir);
            if (deepMain.Count > 0)
            {
                var pick = deepMain.OrderByDescending(f => f.Length).First();
                addDir(dir, pick.FullName, "便携目录扫描", topDir, false);
                return;
            }
        }
        bool hasPreferred = potential.Count > 0;
        // 只有 bin / x64 / win64 等二进制子目录里有主程序时，也把当前目录当作候选程序目录。
        if (!hasPreferred && level < ScanContext.MaxDepth)
        {
            try
            {
                foreach (var sub in Directory.EnumerateDirectories(dir))
                {
                    var subName = Path.GetFileName(sub);
                    if (!BinaryDirName.IsMatch(subName)) continue;
                    try
                    {
                        if ((File.GetAttributes(sub) & FileAttributes.ReparsePoint) != 0) continue;
                        if (EnumerateExes(sub).Any(f => !IsBadCandidateExe(f.FullName))) { hasPreferred = true; break; }
                    }
                    catch { }
                }
            }
            catch { }
        }

        // 容器目录（Tools / Apps / PortableApps / 绿色软件…）本身不当作一个软件，继续向下拆。
        bool container = isContainerName && DirectoryHasSubdirs(dir);
        if (hasPreferred && !container)
        {
            addDir(dir, null, "便携目录扫描", topDir, false);
            return; // 已识别为程序目录，不再钻进它的语言包 / 插件 / 运行时子目录
        }

        if (level >= ScanContext.MaxDepth) return;
        if (!container && HasInstalledChildApp(dir)) return;
        IEnumerable<string> childDirs;
        try { childDirs = Directory.EnumerateDirectories(dir); }
        catch { return; }
        foreach (var sub in childDirs)
        {
            ct.ThrowIfCancellationRequested();
            if (ctx.VisitedDirs >= ScanContext.MaxVisitedDirs) return;
            try
            {
                var a = File.GetAttributes(sub);
                if ((a & (FileAttributes.ReparsePoint | FileAttributes.Hidden | FileAttributes.System)) != 0) continue;
                var subName = Path.GetFileName(sub);
                if (subName.StartsWith(".") || subName.StartsWith("$") || subName.StartsWith("_")) continue;
                if (JunkSubDir.IsMatch(subName)) continue;
                if (BinaryDirName.IsMatch(subName)) continue; // bin / x64 / win64 属于父目录，不单独算软件
                WalkDirectory(sub, level + 1, topDir, ctx, found, addDir, addLoose, progress, ct);
            }
            catch { }
        }
    }

    private static bool LooksLikeAppOrContainer(string dir)
    {
        var name = Path.GetFileName(dir.TrimEnd('\\'));
        if (ContainerNames.Contains(name)) return true;
        try
        {
            if (EnumerateExes(dir).Any(f => !IsBadCandidateExe(f.FullName))) return true;
            foreach (var sub in Directory.EnumerateDirectories(dir))
            {
                var subName = Path.GetFileName(sub);
                if (JunkSubDir.IsMatch(subName) || BinaryDirName.IsMatch(subName)) continue;
                if (EnumerateExes(sub).Any(f => !IsBadCandidateExe(f.FullName))) return true;
            }
        }
        catch { }
        return false;
    }

    private static bool HasInstalledChildApp(string dir)
    {
        try
        {
            foreach (var sub in Directory.EnumerateDirectories(dir))
            {
                var subName = Path.GetFileName(sub);
                if (JunkSubDir.IsMatch(subName)) continue;
                foreach (var f in EnumerateExes(sub))
                {
                    if (PortableRules.HasUninstallerName(Path.GetFileName(f.FullName))) return true;
                }
            }
        }
        catch { }
        return false;
    }

    private static bool DirectoryHasSubdirs(string dir)
    {
        try { return Directory.EnumerateDirectories(dir).Any(); } catch { return false; }
    }

    // 只探测公认的产品级主程序位置（Adobe Support Files\Contents\Windows、JetBrains bin 等），不递归整个目录树。
    private static List<FileInfo> ProbeDeepMainExes(string dir)
    {
        var result = new List<FileInfo>();
        var rels = new[]
        {
            @"Support Files\Contents\Windows",
            @"Support Files\Contents\Windows\win64",
            @"Contents\Windows",
            @"bin",
            @"bin\x64",
            @"bin\win64",
            @"bin\64bit",
            @"bin\Release",
        };
        try
        {
            foreach (var rel in rels)
            {
                var sub = Path.Combine(dir, rel);
                if (!Directory.Exists(sub)) continue;
                foreach (var f in EnumerateExes(sub))
                {
                    if (f.Length < 30 * 1024 || IsBadCandidateExe(f.FullName)) continue;
                    if (!result.Any(x => x.FullName.Equals(f.FullName, StringComparison.OrdinalIgnoreCase))) result.Add(f);
                }
            }
        }
        catch { }
        return result;
    }

    private static List<FileInfo> EnumerateExes(string dir)
    {
        var list = new List<FileInfo>();
        try
        {
            foreach (var f in Directory.EnumerateFiles(dir, "*.exe", new EnumerationOptions
                     {
                         RecurseSubdirectories = false,
                         IgnoreInaccessible = true,
                         AttributesToSkip = FileAttributes.Hidden | FileAttributes.System | FileAttributes.ReparsePoint,
                     }))
            {
                try { list.Add(new FileInfo(f)); } catch { }
            }
        }
        catch { }
        return list;
    }

    private static bool IsBadCandidateExe(string? path)
    {
        if (string.IsNullOrWhiteSpace(path)) return true;
        var name = Path.GetFileName(path);
        if (name.StartsWith("._")) return true;
        if (PortableRules.IsNativeHostExeName(name)) return true;
        if (PortableRules.IsHiddenRuntimeDirPath(Path.GetDirectoryName(path))) return true;
        if (!PortableRules.IsBadExeName(name)) return false;
        // Geek Uninstaller、HiBit Uninstaller 这类“卸载工具本身”也是用户会随身带的绿色软件；
        // 只对 exe 名里明确是卸载器的文件开例外，真正的 unins000.exe / uninstall.exe 仍会被排除。
        if (Regex.IsMatch(name, @"^(unins\d*|uninstall(er)?|卸载).*\.exe$", RegexOptions.IgnoreCase)) return true;
        try
        {
            var vi = FileVersionInfo.GetVersionInfo(path);
            var text = $"{vi.ProductName} {vi.FileDescription}";
            if (Regex.IsMatch(text, @"(uninstaller|uninstall tool|卸载工具)", RegexOptions.IgnoreCase))
            {
                var len = new FileInfo(path).Length;
                if (len >= 500 * 1024) return false;
            }
        }
        catch { }
        return true;
    }

    private static bool IsUninstallerToolProduct(string product, string desc, string fileName)
    {
        var text = $"{product} {desc}";
        if (!Regex.IsMatch(text, @"(uninstaller|uninstall tool|卸载工具|geek[ -]?uninstaller|hibit[ -]?uninstaller|iobit[ -]?uninstaller)", RegexOptions.IgnoreCase))
            return false;
        return !Regex.IsMatch(Path.GetFileName(fileName), @"^(unins\d*|uninstall(er)?|卸载).*\.exe$", RegexOptions.IgnoreCase);
    }

    private static void ReadAppPaths(ScanContext ctx, Action<string?, string?, string, string, bool> addDir, CancellationToken ct)
    {
        var roots = new[]
        {
            (Registry.CurrentUser, @"Software\Microsoft\Windows\CurrentVersion\App Paths"),
            (Registry.LocalMachine, @"SOFTWARE\Microsoft\Windows\CurrentVersion\App Paths"),
            (Registry.LocalMachine, @"SOFTWARE\WOW6432Node\Microsoft\Windows\CurrentVersion\App Paths"),
        };
        foreach (var (hive, path) in roots)
        {
            try
            {
                using var key = hive.OpenSubKey(path);
                if (key == null) continue;
                foreach (var subName in key.GetSubKeyNames())
                {
                    ct.ThrowIfCancellationRequested();
                    try
                    {
                        using var sub = key.OpenSubKey(subName);
                        if (sub == null) continue;
                        foreach (var valName in new[] { "", "Path" })
                        {
                            var raw = sub.GetValue(valName) as string;
                            var exe = ExtractExeFromCommand(raw);
                            if (exe.Length == 0) continue;
                            if (valName == "Path" && Directory.Exists(exe))
                                exe = FindRepresentativeExe(exe);
                            var dir = Directory.Exists(exe) ? exe : Path.GetDirectoryName(exe);
                            if (!string.IsNullOrEmpty(dir))
                                addDir(dir, File.Exists(exe) ? exe : null, "系统 App Paths", "", false);
                        }
                    }
                    catch { }
                }
            }
            catch { }
        }
    }

    private static void ReadStartupEntries(ScanContext ctx, Action<string?, string?, string, string, bool> addDir, Action<string, string> addLoose, CancellationToken ct)
    {
        var roots = new[]
        {
            (Registry.CurrentUser, @"Software\Microsoft\Windows\CurrentVersion\Run"),
            (Registry.LocalMachine, @"SOFTWARE\Microsoft\Windows\CurrentVersion\Run"),
            (Registry.LocalMachine, @"SOFTWARE\WOW6432Node\Microsoft\Windows\CurrentVersion\Run"),
        };
        foreach (var (hive, path) in roots)
        {
            try
            {
                using var key = hive.OpenSubKey(path);
                if (key == null) continue;
                foreach (var valName in key.GetValueNames())
                {
                    ct.ThrowIfCancellationRequested();
                    try
                    {
                        var raw = key.GetValue(valName) as string;
                        var exe = ExtractExeFromCommand(raw);
                        if (exe.Length == 0 || !File.Exists(exe) || IsBadCandidateExe(exe)) continue;
                        var dir = Path.GetDirectoryName(exe);
                        if (string.IsNullOrEmpty(dir)) continue;
                        if (IsLooseFolder(dir, exe)) addLoose(exe, "开机启动项");
                        else addDir(dir, exe, "开机启动项", "", false);
                    }
                    catch { }
                }
            }
            catch { }
        }
    }

    private static void ReadMuiCache(ScanContext ctx, Action<string?, string?, string, string, bool> addDir, Action<string, string> addLoose, CancellationToken ct)
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(@"Software\Classes\Local Settings\Software\Microsoft\Windows\Shell\MuiCache");
            if (key == null) return;
            var names = key.GetValueNames();
            foreach (var rawName in names)
            {
                ct.ThrowIfCancellationRequested();
                try
                {
                    var exe = ExtractExeFromCommand(rawName);
                    if (exe.Length == 0 || !File.Exists(exe) || IsBadCandidateExe(exe)) continue;
                    // 只收独立目录里的程序，系统目录和标准安装位置交给安装版判定。
                    if (PortableRules.IsSystemLikeDir(Path.GetDirectoryName(exe) ?? "")) continue;
                    var dir = Path.GetDirectoryName(exe);
                    if (string.IsNullOrEmpty(dir)) continue;
                    if (IsLooseFolder(dir, exe)) addLoose(exe, "系统使用记录");
                    else addDir(dir, exe, "系统使用记录", "", false);
                }
                catch { }
            }
        }
        catch { }
    }

    private static void ReadScoopRoots(ScanContext ctx, Action<string?, string?, string, string, bool> addDir, CancellationToken ct)
    {
        var roots = new List<string>();
        try
        {
            var user = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            var envScoop = Environment.GetEnvironmentVariable("SCOOP");
            roots.Add(!string.IsNullOrWhiteSpace(envScoop) ? envScoop! : Path.Combine(user, "scoop"));
            var global = Environment.GetEnvironmentVariable("SCOOP_GLOBAL");
            if (!string.IsNullOrWhiteSpace(global)) roots.Add(global!);
            else roots.Add(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "scoop"));
        }
        catch { }
        foreach (var root in roots.Distinct(StringComparer.OrdinalIgnoreCase))
        {
            var apps = Path.Combine(root, "apps");
            if (!Directory.Exists(apps)) continue;
            try
            {
                foreach (var appDir in Directory.EnumerateDirectories(apps))
                {
                    ct.ThrowIfCancellationRequested();
                    try
                    {
                        var current = Path.Combine(appDir, "current");
                        var targetDir = Directory.Exists(current) ? current : appDir;
                        var target = PortableRules.ResolveRealPath(targetDir);
                        addDir(target, null, "Scoop 便携包", apps, true);
                    }
                    catch { }
                }
            }
            catch { }
        }
    }

    private static string FindRepresentativeExe(string dir)
    {
        try
        {
            foreach (var f in Directory.EnumerateFiles(dir, "*.exe", SearchOption.TopDirectoryOnly))
                if (!IsBadCandidateExe(f)) return f;
        }
        catch { }
        return dir;
    }

    private static string ExtractExeFromCommand(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return "";
        var s = raw.Trim();
        if (s.StartsWith("\""))
        {
            var end = s.IndexOf('"', 1);
            if (end > 0) s = s.Substring(1, end - 1);
        }
        else
        {
            var m = Regex.Match(s, @"^(.+?\.exe)(?=$|[\s,])", RegexOptions.IgnoreCase);
            if (m.Success) s = m.Groups[1].Value;
            else
            {
                var i = s.IndexOf(".exe", StringComparison.OrdinalIgnoreCase);
                if (i > 0) s = s.Substring(0, i + 4);
                else if (Directory.Exists(s)) return s;
                else return "";
            }
        }
        try { s = Environment.ExpandEnvironmentVariables(s.Trim()); } catch { }
        s = s.Trim().TrimEnd('\\');
        if (s.Length == 0) return "";
        if (s.StartsWith(@"\\") || Regex.IsMatch(s, @"^[a-zA-Z]:\\")) return s;
        return "";
    }

    private static PortableItem? Evaluate(Discovered d, ScanContext ctx)
    {
        var dir = d.Dir;
        if (d.LooseExe)
        {
            var f = new FileInfo(d.PreferredExe ?? "");
            if (!f.Exists) return null;
            return EvaluateLoose(d, f, ctx);
        }

        if (!d.AllowUserProfile && PortableRules.IsSystemLikeDir(dir)) return null;
        if (IsBlockedDataPath(ctx, dir, d.AllowUserProfile)) return null;
        if (d.AllowUserProfile && IsCoreSystemDir(dir)) return null;

        // ① Adobe 官方安装数据库（HDPIM）核验：Photoshop / Illustrator 等官方安装版目录内本就不放卸载 exe，
        //    它们在 hdpim.db 里明确登记了 InstallDir，绝不能因“目录无卸载器”误判为绿色版。
        if (ctx.Adobe != null && ctx.Adobe.IsOfficialInstallPath(dir)) return null;

        // ② 有效卸载注册表 / MSI 安装目录归属（单向子树包含，僵尸 ARP 与盘根不作覆盖）
        if (PortableRules.DirCoveredBy(dir, ctx.ArpDirs) || PortableRules.DirCoveredBy(dir, ctx.MsiInstallDirs)) return null;

        // ③ 本地真实卸载器证据（对齐 BCUninstaller UninstallerSearcher）：目录自带卸载程序即为安装版或安装残留
        if (HasUninstaller(dir, depth1: true)) return null;

        // 安装 / 更新留下的暂存目录不是绿色版
        try
        {
            if (PortableRules.IsStagingDirName(Path.GetFileName(dir.TrimEnd('\\')))
                || PortableRules.IsStagingDirName(Path.GetFileName(Path.GetDirectoryName(dir.TrimEnd('\\')) ?? ""))) return null;
        }
        catch { }

        // 祖先目录归属：被有效 ARP/MSI 安装目录覆盖、或直系父级软件目录自带卸载器（排除通用容器目录如 Tools/Downloads/Desktop）。
        try
        {
            var parent = Directory.GetParent(dir);
            while (parent != null && parent.Parent != null)
            {
                var p = parent.FullName;
                if (PortableRules.DirCoveredBy(p, ctx.ArpDirs) || PortableRules.DirCoveredBy(p, ctx.MsiInstallDirs)) return null;
                string pn = parent.Name;
                bool genericContainer = ContainerNames.Contains(pn) || pn.Equals("Desktop", StringComparison.OrdinalIgnoreCase)
                    || pn.Equals("Downloads", StringComparison.OrdinalIgnoreCase) || pn.Equals("桌面", StringComparison.OrdinalIgnoreCase);
                if (!genericContainer && HasUninstaller(p, depth1: false)) return null;
                parent = parent.Parent;
            }
        }
        catch { }
        if (d.TopDir.Length > 0 && !string.Equals(d.TopDir, dir, StringComparison.OrdinalIgnoreCase)
            && PortableRules.DirCoveredBy(d.TopDir, ctx.ArpDirs)) return null;

        var allExes = EnumerateExes(dir);
        bool hadDirectExes = allExes.Count > 0;
        if (allExes.Count == 0 && d.PreferredExe != null && File.Exists(d.PreferredExe))
            allExes.Add(new FileInfo(d.PreferredExe));
        if (allExes.Count == 0)
        {
            // 顶层没有 exe，尝试从 bin / x64 等二进制子目录里找。
            try
            {
                foreach (var sub in Directory.EnumerateDirectories(dir))
                {
                    if (!BinaryDirName.IsMatch(Path.GetFileName(sub))) continue;
                    allExes.AddRange(EnumerateExes(sub));
                    if (allExes.Count > 0) break;
                }
            }
            catch { }
        }
        if (allExes.Count == 0) return null;
        if (allExes.Count > 60) return null; // 像是系统组件 / 运行时集合，不当作单个绿色软件

        // 候选 exe：顶层 + 当顶层没有像样主程序（例如只有便携启动器）时向下找两层；二进制子目录总是纳入。
        var candidates = new List<(FileInfo File, bool Nested)>();
        foreach (var f in allExes) candidates.Add((f, false));
        try
        {
            bool topHasMain = allExes.Any(f => f.Length >= 200 * 1024 && !IsBadCandidateExe(f.FullName) && !PortableRules.IsLauncherStub(f.Name, f.Length));
            if (d.PreferredExe != null && File.Exists(d.PreferredExe) && !candidates.Any(c => c.File.FullName.Equals(d.PreferredExe, StringComparison.OrdinalIgnoreCase)))
                candidates.Add((new FileInfo(d.PreferredExe), false));
            if (!topHasMain)
            {
                var opt = new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true, MaxRecursionDepth = 2, AttributesToSkip = FileAttributes.ReparsePoint | FileAttributes.Hidden | FileAttributes.System };
                int added = 0;
                foreach (var path in Directory.EnumerateFiles(dir, "*.exe", opt))
                {
                    if (added++ > 120) break;
                    if (string.Equals(Path.GetDirectoryName(path), dir, StringComparison.OrdinalIgnoreCase)) continue;
                    string rel = Path.GetRelativePath(dir, path);
                    if (Regex.IsMatch(rel, @"(^|\\)(redist|runtime|plugins|locales|resources|node_modules|crashpad|update|backup|tools|help|docs)(\\|$)", RegexOptions.IgnoreCase)) continue;
                    try { candidates.Add((new FileInfo(path), true)); } catch { }
                }
            }
            foreach (var sub in Directory.EnumerateDirectories(dir))
            {
                if (!BinaryDirName.IsMatch(Path.GetFileName(sub))) continue;
                foreach (var f in EnumerateExes(sub))
                {
                    if (!candidates.Any(c => c.File.FullName.Equals(f.FullName, StringComparison.OrdinalIgnoreCase)))
                        candidates.Add((f, true));
                }
            }
        }
        catch { }

        int dllCount = 0, topDirsCount = 0, topFilesCount = 0;
        bool hasLocalConfig = false;
        try
        {
            topFilesCount = Directory.GetFiles(dir, "*", SearchOption.TopDirectoryOnly).Length;
            topDirsCount = Directory.GetDirectories(dir, "*", SearchOption.TopDirectoryOnly).Length;
            foreach (var f in Directory.EnumerateFiles(dir, "*", new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true, MaxRecursionDepth = 1, AttributesToSkip = FileAttributes.ReparsePoint }))
            {
                var ext = Path.GetExtension(f).ToLowerInvariant();
                if (ext == ".dll") dllCount++;
                else if (ext is ".ini" or ".cfg" or ".conf" or ".db" or ".sqlite" or ".portable" or ".json") hasLocalConfig = true;
                if (dllCount >= 2 && (hasLocalConfig || topDirsCount > 0)) break;
            }
            if (!hasLocalConfig)
            {
                foreach (var sub in new[] { "data", "userdata", "portable", "config", "settings" })
                    if (Directory.Exists(Path.Combine(dir, sub))) { hasLocalConfig = true; break; }
            }
        }
        catch { }

        var best = ChooseMainExe(candidates, d, dir, topDirsCount, topFilesCount, dllCount, hasLocalConfig, out bool bestNested, out string? rejectReason);
        if (best == null) return null;

        var bvi = FileVersionInfo.GetVersionInfo(best.FullName);
        var productName = (bvi.ProductName ?? "").Trim();
        var fileDesc = (bvi.FileDescription ?? "").Trim();
        var company = (bvi.CompanyName ?? "").Trim();
        string version = ReadBestVersionString(bvi);
        if (!VersionMath.LooksLikeVersion(version))
            version = VersionMath.ParseVersionFolderName(Path.GetFileName(dir.TrimEnd('\\')));
        if (!VersionMath.LooksLikeVersion(version))
            version = VersionMath.ParseVersionFolderName(Path.GetFileNameWithoutExtension(best.Name));

        string name = ChooseDisplayName(productName, fileDesc, best.Name, dir);
        if (name.Length < 2) return null;

        long size = ComputeDirSizeBounded(dir, 3500, 250);

        var ev = new List<string>();

        // ④ 安装包存放/下载残留目录识别（如 E:\Keyshot 2023 同时放着 1.49GB 官方安装包 keyshot_win64_...exe 和安装教程）
        bool isPortableApps = PortableRules.HasPortableAppsStructure(dir);
        if (!isPortableApps && DirectoryContainsInstallerPackage(dir)) return null;

        // ⑤ 同名软件在本机已有有效正式安装 / MSI 产品时，按“没有安装记录的便携软件”口径不重复列入绿色版，
        //    避免同一软件同时出现在「绿色版」与「可更新」两页（如 D 盘剪映 6.0 绿色包与 C 盘剪映 8.9 正式版撞名）。
        //    身份键严格相等（保留 7 等独立数字、去版本号），Figma 不会与 Figma Agent 误撞，无正式安装的 FigmaPortable 正常保留。
        if (HasSameNameInstalledProduct(ctx, name, productName, fileDesc,
                Path.GetFileNameWithoutExtension(best.Name),
                d.PreferredExe != null ? Path.GetFileNameWithoutExtension(d.PreferredExe) : ""))
            return null;

        ev.Add("Windows 卸载注册表与 MSI 产品库均没有指向这个目录的有效安装记录，且同名软件无正式安装。");
        ev.Add("程序目录里没有卸载程序，且不在 Program Files、Windows、AppData 等标准安装位置。");
        ev.Add($"主程序 {best.Name} · 产品名 {(productName.Length > 0 ? productName : "—")} · 文件版本 {(version.Length > 0 ? version : "未知")}" + (company.Length > 0 ? $" · 发布者 {company}" : ""));
        if (bestNested) ev.Add($"主程序位于子目录 {Path.GetRelativePath(dir, best.FullName)}，顶层是启动器或二进制子目录。");
        ev.Add(dllCount > 0 || hasLocalConfig || topDirsCount > 0
            ? "便携特征：目录内没有安装器，程序所需的 dll / 子目录和配置都跟随程序目录。"
            : "便携特征：目录内没有安装器，配置/数据保存在程序自己的目录或旁边。");
        if (PortableRules.DirLooksVersioned(dir))
            ev.Add($"目录名是版本号（{Path.GetFileName(dir.TrimEnd('\\'))}），说明软件按版本建目录并自行替换文件，不经过系统安装流程。");
        if (d.AllowUserProfile) ev.Add("位于 Scoop 等便携包管理器的独立程序目录。");
        ev.Add($"发现方式：{string.Join("、", d.Sources)}");

        var sizeText = size >= 0 ? PortableRules.FormatSize(size) : "";
        return new PortableItem
        {
            Name = name,
            Version = version,
            Publisher = company,
            ProductName = productName,
            ExePath = best.FullName,
            ExeName = best.Name,
            DirPath = dir,
            DirSizeText = sizeText,
            SourceLabel = string.Join("、", d.Sources),
            FactsSummary = (sizeText.Length > 0 ? $"{sizeText} · " : "") + $"已跳过 winget 自动更新 · {string.Join("、", d.Sources)}",
            Evidence = ev,
            Icon = IconService.GetAppIcon(best.FullName, name),
        };
    }

    private static PortableItem? EvaluateLoose(Discovered d, FileInfo f, ScanContext ctx)
    {
        var dir = Path.GetDirectoryName(f.FullName) ?? "";
        if (dir.TrimEnd('\\').Length > 3 && (IsBlockedDataPath(ctx, dir) || PortableRules.IsSystemLikeDir(dir))) return null;

        // 散文件也必须核验有效 ARP / MSI 归属：例如 CC Switch 装在 D:\ 盘根（cc-switch.exe 是 D:\ 直属文件，
        // ARP WindowsInstaller=1、MSI 产品库也有），不能因为它不在子目录里或目录名是盘根就当绿色单文件。
        foreach (var e in ctx.ValidRegEntries)
        {
            if (PortableRules.IsInsideDir(f.FullName, e.InstallLocation)
                || PortableRules.IsInsideDir(f.FullName, e.MsiInstallLocation)
                || PortableRules.IsDirectlyUnderDriveRoot(f.FullName, e.InstallLocation)
                || PortableRules.IsDirectlyUnderDriveRoot(f.FullName, e.MsiInstallLocation))
                return null;

            if (e.IsTraditionalInstalled && !string.IsNullOrWhiteSpace(e.InstallLocation))
            {
                string? locDir = e.InstallLocation.TrimEnd('\\');
                if (locDir.Equals(dir, StringComparison.OrdinalIgnoreCase)) return null;
            }
        }

        if (ctx.Adobe != null && ctx.Adobe.IsOfficialInstallPath(dir)) return null;
        // 所在目录顶层有卸载器（哪怕卸载器名字和本文件不同），说明是安装目录里抽出的文件，不算独立绿色工具
        if (HasUninstaller(dir, depth1: false)) return null;

        var vi = FileVersionInfo.GetVersionInfo(f.FullName);
        var product = (vi.ProductName ?? "").Trim();
        var desc = (vi.FileDescription ?? "").Trim();
        var company = (vi.CompanyName ?? "").Trim();
        bool tool = IsUninstallerToolProduct(product, desc, f.Name);
        if (IsInstallerMetadata(product + " " + desc + " " + f.Name) && !tool) return null;
        if (product.Length > 0 && PortableRules.IsBadProductName(product) && !tool) return null;
        if (product.Length == 0 && desc.Length > 0 && PortableRules.IsBadProductName(desc) && !tool) return null;
        if (f.Length < 200 * 1024) return null;

        // 单文件身份与有效 MSI / 传统 ARP 的 DisplayName 比对：直接命中即正式安装
        string stem = Path.GetFileNameWithoutExtension(f.Name);
        if (ctx.InstalledIdentityKeys.Count > 0)
        {
            foreach (var s in new[] { product, desc, stem })
            {
                string k = RegistryService.NormalizeIdentity(s);
                if (k.Length >= 4 && ctx.InstalledIdentityKeys.Contains(k)) return null;
            }
        }

        string version = ReadBestVersionString(vi);
        if (!VersionMath.LooksLikeVersion(version)) version = VersionMath.ParseVersionFolderName(stem);
        string name = ChooseDisplayName(product, desc, f.Name, dir);
        if (name.Length < 2) return null;

        var sizeText = PortableRules.FormatSize(f.Length);
        var ev = new List<string>
        {
            "散落在桌面/磁盘根目录里的单个可执行文件，没有安装目录结构。",
            $"主程序 {f.Name} · 产品名 {(product.Length > 0 ? product : "—")} · 文件版本 {(version.Length > 0 ? version : "未知")}" + (company.Length > 0 ? $" · 发布者 {company}" : ""),
            "已核对卸载注册表与 MSI 产品库（含盘根安装位置）：没有指向这个文件的安装记录，同名软件也未正式安装。",
            $"发现方式：{string.Join("、", d.Sources)}",
        };
        return new PortableItem
        {
            Name = name,
            Version = version,
            Publisher = company,
            ProductName = product,
            ExePath = f.FullName,
            ExeName = f.Name,
            DirPath = dir, // 存所在目录：界面“打开文件夹”与排除目录逻辑都以文件夹为单位
            DirSizeText = sizeText,
            SourceLabel = string.Join("、", d.Sources),
            FactsSummary = (sizeText.Length > 0 ? $"{sizeText} · " : "") + $"已跳过 winget 自动更新 · {string.Join("、", d.Sources)}",
            Evidence = ev,
            Icon = IconService.GetAppIcon(f.FullName, name),
        };
    }

    /// <summary>读取 exe 版本：FileVersion 字符串常因语言资源块缺失为空，回退到固定二进制版本结构 VS_FIXEDFILEINFO。</summary>
    public static string ReadBestVersionString(FileVersionInfo vi)
    {
        string v = VersionMath.SanitizeVersion(vi.FileVersion);
        if (VersionMath.LooksLikeVersion(v)) return v;
        v = VersionMath.SanitizeVersion(vi.ProductVersion);
        if (VersionMath.LooksLikeVersion(v)) return v;

        // 固定二进制字段兜底（KeyShot 12.0.0.184 等 FileVersion 字符串为空的典型场景）
        try
        {
            if (vi.FileMajorPart > 0 || vi.FileMinorPart > 0 || vi.FileBuildPart > 0 || vi.FilePrivatePart > 0)
            {
                string fixedV = vi.FilePrivatePart > 0
                    ? $"{vi.FileMajorPart}.{vi.FileMinorPart}.{vi.FileBuildPart}.{vi.FilePrivatePart}"
                    : $"{vi.FileMajorPart}.{vi.FileMinorPart}.{vi.FileBuildPart}";
                if (VersionMath.LooksLikeVersion(fixedV)) return fixedV;
            }
            if (vi.ProductMajorPart > 0 || vi.ProductMinorPart > 0)
            {
                string fixedP = vi.ProductBuildPart > 0
                    ? $"{vi.ProductMajorPart}.{vi.ProductMinorPart}.{vi.ProductBuildPart}"
                    : $"{vi.ProductMajorPart}.{vi.ProductMinorPart}";
                if (VersionMath.LooksLikeVersion(fixedP)) return fixedP;
            }
        }
        catch { }

        v = VersionMath.ParseVersionFolderName(Path.GetFileNameWithoutExtension(vi.FileName));
        return VersionMath.LooksLikeVersion(v) ? v : "";
    }

    private static bool HasSameNameInstalledProduct(ScanContext ctx, params string?[] candidateNames)
    {
        foreach (var raw in candidateNames)
        {
            string k = RegistryService.NormalizeIdentity(raw);
            if (k.Length >= 3 && ctx.InstalledIdentityKeys.Contains(k)) return true;
        }
        return false;
    }

    private static bool DirectoryContainsInstallerPackage(string dir)
    {
        try
        {
            int checkedCount = 0;
            foreach (var f in Directory.EnumerateFiles(dir, "*.exe", SearchOption.TopDirectoryOnly))
            {
                if (++checkedCount > 40) break;
                var fi = new FileInfo(f);
                if (fi.Length < 80L * 1024 * 1024) continue;
                string pn = "", desc = "";
                try
                {
                    var vi = FileVersionInfo.GetVersionInfo(fi.FullName);
                    pn = vi?.ProductName ?? "";
                    desc = vi?.FileDescription ?? "";
                }
                catch { }
                if (PortableRules.LooksLikeInstallerPackage(fi.Name, pn, desc, fi.Length)) return true;
            }
        }
        catch { }
        return false;
    }

    private static FileInfo? ChooseMainExe(List<(FileInfo File, bool Nested)> candidates, Discovered d, string dir,
        int topDirsCount, int topFilesCount, int dllCount, bool hasLocalConfig, out bool bestNested, out string? rejectReason)
    {
        bestNested = false;
        rejectReason = null;
        FileInfo? best = null;
        int bestScore = int.MinValue;
        var folderNorm = PortableRules.NormName(Path.GetFileName(dir));
        var dirHasSupport = dllCount >= 2 || (topDirsCount >= 1 && (hasLocalConfig || dllCount >= 1)) || (hasLocalConfig && topFilesCount > 5);
        bool otherMainExists = candidates.Any(c => c.File.Length >= 200 * 1024 && !IsBadCandidateExe(c.File.FullName)
            && !PortableRules.IsLauncherStub(c.File.Name, c.File.Length)
            && !IsInstallerMetadata(GetProductText(c.File)));
        foreach (var (f, nested) in candidates)
        {
            if (f.Length < 30 * 1024) continue;
            if (IsBadCandidateExe(f.FullName)) continue;
            FileVersionInfo vi;
            try { vi = FileVersionInfo.GetVersionInfo(f.FullName); } catch { continue; }
            var product = (vi.ProductName ?? "").Trim();
            var desc = (vi.FileDescription ?? "").Trim();
            var co = (vi.CompanyName ?? "").Trim();

            bool launcherSize = false;
            bool looksLauncher = PortableRules.IsLauncherStub(f.Name, f.Length)
                || (f.Length < 200 * 1024 && (PortableRules.IsLauncherName(desc) || PortableRules.IsLauncherName(product)));
            if (f.Length < 200 * 1024)
            {
                if (nested || f.Length < 30 * 1024) continue;
                if (!looksLauncher) continue;
                launcherSize = true;
            }
            bool tool = IsUninstallerToolProduct(product, desc, f.Name);
            if (IsInstallerMetadata($"{product} {desc}") && !tool) continue;
            if (product.Length > 0 && PortableRules.IsBadProductName(product) && !tool) continue;
            if (product.Length == 0 && desc.Length > 0 && PortableRules.IsBadProductName(desc) && !tool) continue;
            if (product.Length > 0 && Regex.IsMatch(product, @"^(application|program|app|setup|installer|launcher)$", RegexOptions.IgnoreCase)) continue;

            var stemNorm = PortableRules.NormName(f.Name);
            var prodNorm = PortableRules.NormName(product);
            var descNorm = PortableRules.NormName(desc);
            bool nameMatchesFolder = folderNorm.Length >= 3 && (folderNorm.Contains(stemNorm) || stemNorm.Contains(folderNorm)
                || (prodNorm.Length >= 3 && (folderNorm.Contains(prodNorm) || prodNorm.Contains(folderNorm)))
                || (descNorm.Length >= 3 && folderNorm.Contains(descNorm)));
            bool hasMeta = product.Length > 0 || desc.Length > 0 || co.Length > 0;
            bool isPreferred = d.PreferredExe != null && string.Equals(d.PreferredExe, f.FullName, StringComparison.OrdinalIgnoreCase);

            // 没有版本信息资源的 exe（很多小工具、单文件绿色程序）不能一刀切丢掉：
            // 必须有可信依据（快捷方式/进程指向、文件名与目录名对得上、或目录里有配套 dll/子目录）。
            if (!hasMeta && !isPreferred && !nameMatchesFolder && !dirHasSupport) continue;
            if (!hasMeta && !isPreferred && !nameMatchesFolder && f.Length < 500 * 1024) continue;

            int score = 0;
            if (isPreferred) score += 120;
            if (product.Length > 0) score += 8;
            if (desc.Length > 0) score += 2;
            if (co.Length > 0) score += 1;
            if (f.Length > 500 * 1024 && f.Length < 900L * 1024 * 1024) score += 2;
            if (f.Length > 10L * 1024 * 1024) score += 1;
            if (nameMatchesFolder) score += 7;
            if (VersionMath.LooksLikeVersion(VersionMath.SanitizeVersion(vi.FileVersion))) score += 1;
            if (looksLauncher && !isPreferred) score -= 8;
            if (looksLauncher && !isPreferred && otherMainExists) score -= 20;
            if (nested) score -= 4;
            if (launcherSize) score -= 15;
            if (product.Length == 0 && desc.Length == 0) score -= 3;
            if (score > bestScore) { bestScore = score; best = f; bestNested = nested; }
        }
        if (best == null) rejectReason = "no-main-exe";
        return best;
    }

    private static string ChooseDisplayName(string productName, string fileDesc, string exeName, string dir)
    {
        string Pick(string raw)
        {
            var s = Regex.Replace(raw.Trim(), @"\s+", " ");
            return s;
        }
        string name = "";
        bool tool = IsUninstallerToolProduct(productName, fileDesc, exeName);
        bool ProductOk(string s) => s.Length > 0 && (!PortableRules.IsBadProductName(s) || tool);
        if (ProductOk(productName)) name = Pick(productName);
        else if (ProductOk(fileDesc)) name = Pick(fileDesc);
        else name = Pick(Path.GetFileNameWithoutExtension(exeName));

        if (fileDesc.Length > 0 && fileDesc != productName && !PortableRules.IsBadProductName(fileDesc))
        {
            var folder = Path.GetFileName(dir);
            var fn = PortableRules.NormName(folder);
            var fd = PortableRules.NormName(fileDesc);
            var pn = PortableRules.NormName(productName);
            if (fd.Length >= 3 && fn.Contains(fd) && (pn.Length == 0 || !fn.Contains(pn))) name = Pick(fileDesc);
        }
        // 有些程序的产品名是内部代号（如 SimpleMindWin2），目录名更像用户认得的名字。
        if (name.Length > 0 && productName.Length > 0 && PortableRules.NormName(name) == PortableRules.NormName(productName))
        {
            var folder = Path.GetFileName(dir.TrimEnd('\\'));
            var stem = Path.GetFileNameWithoutExtension(exeName);
            var fn = PortableRules.NormName(folder);
            var stemNorm = PortableRules.NormName(stem);
            if (PortableRules.NormName(name).Length < 3 && stemNorm.Length >= 3) name = stem;
        }
        name = Regex.Replace(name, @"\s+", " ").Trim();
        return name;
    }

    private static bool IsInstallerMetadata(string text)
    {
        if (string.IsNullOrWhiteSpace(text)) return false;
        return InstallerMetadata.IsMatch(text) || Regex.IsMatch(text, @"\b(setup|installer|uninstall(er)?|updater)\b", RegexOptions.IgnoreCase);
    }

    private static string GetProductText(FileInfo f)
    {
        try
        {
            var vi = FileVersionInfo.GetVersionInfo(f.FullName);
            return $"{vi.ProductName} {vi.FileDescription}";
        }
        catch { return ""; }
    }

    private static long ComputeDirSizeBounded(string dir, int maxFiles, int maxMilliseconds)
    {
        long size = 0;
        int count = 0;
        var sw = Stopwatch.StartNew();
        try
        {
            foreach (var path in Directory.EnumerateFiles(dir, "*", new EnumerationOptions
                     {
                         RecurseSubdirectories = true,
                         IgnoreInaccessible = true,
                         AttributesToSkip = FileAttributes.ReparsePoint | FileAttributes.System,
                     }))
            {
                if (++count > maxFiles || sw.ElapsedMilliseconds > maxMilliseconds) return -1;
                try { size += new FileInfo(path).Length; } catch { }
            }
        }
        catch { }
        return size;
    }

    private static bool IsCoreSystemDir(string dir)
    {
        var d = (dir ?? "").Trim().TrimEnd('\\').ToLowerInvariant();
        return d.Length <= 3 || d.Contains(@"\windows\") || d.Contains(@"\program files") || d.Contains(@"\programdata\")
            || d.StartsWith("c:\\windows") || d.StartsWith("c:\\program files") || d.StartsWith("c:\\programdata");
    }

    private static bool HasUninstaller(string dir, bool depth1)
    {
        try
        {
            var opt = new EnumerationOptions { RecurseSubdirectories = depth1, IgnoreInaccessible = true, MaxRecursionDepth = depth1 ? 1 : 0, AttributesToSkip = FileAttributes.ReparsePoint };
            foreach (var f in Directory.EnumerateFiles(dir, "*.exe", opt))
                if (PortableRules.HasUninstallerName(Path.GetFileName(f))) return true;
        }
        catch { }
        return false;
    }

    private static string ExtractDir(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return "";
        var p = raw.Trim();
        if (p.StartsWith("\""))
        {
            var end = p.IndexOf('"', 1);
            if (end > 0) p = p.Substring(1, end - 1);
        }
        else
        {
            var i = p.IndexOf(".exe", StringComparison.OrdinalIgnoreCase);
            if (i > 0) p = p.Substring(0, i + 4);
            else if (p.StartsWith("MsiExec", StringComparison.OrdinalIgnoreCase)) return "";
        }
        try { p = Environment.ExpandEnvironmentVariables(p); } catch { }
        p = Regex.Replace(p, @",\s*\d+$", "");
        var exe = p.IndexOf(".exe", StringComparison.OrdinalIgnoreCase);
        if (exe > 0) p = p.Substring(0, exe + 4);
        if (Regex.IsMatch(p, @"\.(exe|dll|ico|msi)$", RegexOptions.IgnoreCase))
        {
            try { p = Path.GetDirectoryName(p) ?? ""; } catch { return ""; }
        }
        p = p.Trim().TrimEnd('\\');
        if (p.Length <= 3) return "";
        if (p.Length > 0 && !Regex.IsMatch(p, @"^[a-zA-Z]:\\")) return "";
        return p;
    }
}