using System.Diagnostics;
using System.IO;
using System.Text.RegularExpressions;
using ClearLens.Models;

namespace ClearLens.Services;

/// <summary>
/// 识别本机“绿色版 / 便携版”软件，判定条件（全部满足才算）：
/// 1) 在独立目录里直接可运行，不在 Windows / Program Files / ProgramData / AppData 等标准安装位置；
/// 2) 不在任何一条卸载注册表记录（ARP）指向的位置上 —— 比较前先把目录链接（junction / 符号链接）展开成真实路径，
///    例如 C:\...\ExampleApp\Apps → X:\Apps；
/// 3) 目录里（含向下 1 层和祖先目录）没有卸载程序；
/// 4) 不是安装 / 更新过程留下的暂存目录（App.new-{GUID}、App.old、App.tmp 之类）；
/// 5) 同名软件已经在本机正常安装（登记的目录还在磁盘上）时，只有完整的一套程序副本才算绿色版；
///    单独一个 exe、没有任何配套文件的，是安装包或者安装残缺的残留，不算。
/// 这些软件不参与更新，会被排除在更新清单之外。
/// </summary>
public static class PortableDetector
{
    private sealed class Discovered
    {
        public string Dir = "";
        public string? PreferredExe;
        public string TopDir = "";
        public HashSet<string> Sources = new(StringComparer.OrdinalIgnoreCase);
    }

    private static readonly Regex SkipTopDir = new(
        @"^(windows|program files.*|programdata|users|\$recycle\.bin|system volume information|recovery|perflogs|windowsapps|desktop|downloads|documents|pictures|videos|music|backup|.*下载.*|.*download.*|.*待删除.*|.*安装包.*|.*setup.*|.*installer.*|ll|kdubasoftdownloads|.*tmp.*|.*temp.*|edrawsoft|.*licen[cs]e.*)$",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    public static List<PortableItem> Detect(IReadOnlyList<WingetRow>? wingetRows, IReadOnlyList<RegEntry> regEntries, Action<string>? progress, CancellationToken ct = default)
    {
        var arpDirs = new List<string>();
        var arpNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        // 同一条卸载记录里，名字与它登记的目录的对应关系，用来判断“同名”是否真的指向这个目录。
        var arpNameDirs = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
        // 名称 → 卸载记录里登记的版本 + 是否 MSI。MSI 安装经常不写 InstallLocation，
        // 只靠目录无法识别，需要退回“产品名 + 版本号完全一致”的判断。
        var arpNameVersions = new Dictionary<string, List<(string Version, bool Msi)>>(StringComparer.OrdinalIgnoreCase);
        foreach (var e in regEntries)
        {
            var n = PortableRules.NormName(e.DisplayName);
            if (n.Length >= 2) arpNames.Add(n);
            if (n.Length >= 2 && !string.IsNullOrWhiteSpace(e.DisplayVersion))
            {
                bool isMsi = e.UninstallString.Contains("MsiExec", StringComparison.OrdinalIgnoreCase)
                    || Regex.IsMatch(e.ProductCode ?? "", @"^\{[0-9A-Fa-f\-]{36}\}$");
                if (!arpNameVersions.TryGetValue(n, out var vlist)) arpNameVersions[n] = vlist = new List<(string, bool)>();
                if (!vlist.Any(v => v.Msi == isMsi && PortableRules.VersionEquals(v.Version, e.DisplayVersion)))
                    vlist.Add((e.DisplayVersion.Trim(), isMsi));
            }
            foreach (var raw in new[] { e.InstallLocation, e.UninstallString, e.DisplayIcon })
            {
                var p = ExtractDir(raw);
                if (p.Length <= 3) continue;
                // 登记的路径本身，加上把目录链接展开后的真实路径（X:\Apps 这类）
                var real = PortableRules.ResolveRealPath(p);
                foreach (var one in new[] { p, real }.Distinct(StringComparer.OrdinalIgnoreCase))
                {
                    arpDirs.Add(one);
                    if (n.Length >= 2)
                    {
                        if (!arpNameDirs.TryGetValue(n, out var list)) arpNameDirs[n] = list = new List<string>();
                        if (!list.Contains(one, StringComparer.OrdinalIgnoreCase)) list.Add(one);
                    }
                }
            }
        }

        var wingetNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (wingetRows != null)
        {
            foreach (var r in wingetRows)
            {
                var n = PortableRules.NormName(r.Name);
                if (n.Length >= 2) wingetNames.Add(n);
                if (!r.Id.StartsWith("ARP\\", StringComparison.OrdinalIgnoreCase) && !r.Id.StartsWith("MSIX\\", StringComparison.OrdinalIgnoreCase))
                {
                    var seg = r.Id.Split('.').LastOrDefault();
                    var sn = PortableRules.NormName(seg);
                    if (sn.Length >= 3) wingetNames.Add(sn);
                }
            }
        }

        var found = new Dictionary<string, Discovered>(StringComparer.OrdinalIgnoreCase);
        void Add(string? dir, string? exe, string source, string topDir = "")
        {
            if (string.IsNullOrWhiteSpace(dir) || !Directory.Exists(dir)) return;
            if (PortableRules.IsSystemLikeDir(dir)) return;
            // 快捷方式 / 进程路径可能经过目录链接，统一换成真实路径再比较
            dir = PortableRules.ResolveRealPath(dir);
            if (PortableRules.IsSystemLikeDir(dir)) return;
            if (!string.IsNullOrEmpty(exe) && File.Exists(exe)) exe = PortableRules.ResolveRealPath(exe);
            var key = dir.TrimEnd('\\');
            if (!found.TryGetValue(key, out var d))
            {
                d = new Discovered { Dir = key, TopDir = topDir };
                found[key] = d;
            }
            if (!string.IsNullOrEmpty(topDir) && d.TopDir.Length == 0) d.TopDir = topDir;
            d.Sources.Add(source);
            if (!string.IsNullOrEmpty(exe) && File.Exists(exe) && d.PreferredExe == null && !PortableRules.IsBadExeName(exe))
                d.PreferredExe = exe;
        }

        // 1) 开始菜单 / 桌面快捷方式
        progress?.Invoke("正在读取快捷方式…");
        foreach (var root in new[]
                 {
                     Environment.GetFolderPath(Environment.SpecialFolder.CommonPrograms),
                     Environment.GetFolderPath(Environment.SpecialFolder.Programs),
                     Environment.GetFolderPath(Environment.SpecialFolder.CommonDesktopDirectory),
                     Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory),
                 })
        {
            if (string.IsNullOrEmpty(root) || !Directory.Exists(root)) continue;
            ct.ThrowIfCancellationRequested();
            IEnumerable<string> files;
            try { files = Directory.EnumerateFiles(root, "*.lnk", new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true, MaxRecursionDepth = 3 }); }
            catch { continue; }
            foreach (var f in files)
            {
                ct.ThrowIfCancellationRequested();
                try
                {
                    var target = InstallLocator.ResolveShortcut(f);
                    if (string.IsNullOrEmpty(target) || !target.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) || !File.Exists(target)) continue;
                    var dir = Path.GetDirectoryName(target);
                    if (!string.IsNullOrEmpty(dir)) Add(dir, target, "开始菜单 / 桌面快捷方式");
                }
                catch { }
            }
        }

        // 2) 正在运行的进程
        progress?.Invoke("正在检查运行中的程序…");
        try
        {
            foreach (var p in Process.GetProcesses())
            {
                ct.ThrowIfCancellationRequested();
                try
                {
                    var f = p.MainModule?.FileName;
                    if (!string.IsNullOrEmpty(f) && f.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) && File.Exists(f))
                    {
                        var dir = Path.GetDirectoryName(f);
                        if (!string.IsNullOrEmpty(dir)) Add(dir, f, "正在运行的进程");
                    }
                }
                catch { }
                finally { try { p.Dispose(); } catch { } }
            }
        }
        catch { }

        // 3) 扫描各固定磁盘的顶层目录（独立程序目录 / 便携工具目录）
        progress?.Invoke("正在扫描独立程序目录…");
        foreach (var drv in DriveInfo.GetDrives())
        {
            if (drv.DriveType != DriveType.Fixed || !drv.IsReady) continue;
            var root = drv.RootDirectory.FullName;
            IEnumerable<string> topDirs;
            try { topDirs = Directory.EnumerateDirectories(root); }
            catch { continue; }
            foreach (var top in topDirs)
            {
                ct.ThrowIfCancellationRequested();
                try
                {
                    var attr = File.GetAttributes(top);
                    if ((attr & FileAttributes.ReparsePoint) != 0) continue;
                    var topName = Path.GetFileName(top);
                    if (SkipTopDir.IsMatch(topName)) continue;
                    if (HasDirectExe(top))
                    {
                        Add(top, null, "便携目录扫描", top);
                        continue;
                    }
                    foreach (var sub in Directory.EnumerateDirectories(top))
                    {
                        ct.ThrowIfCancellationRequested();
                        try
                        {
                            if ((File.GetAttributes(sub) & FileAttributes.ReparsePoint) != 0) continue;
                            if (HasDirectExe(sub)) Add(sub, null, "便携目录扫描", top);
                        }
                        catch { }
                    }
                }
                catch { }
            }
        }

        // 4) 逐个目录判定
        progress?.Invoke("正在核对卸载记录与程序信息…");
        var items = new List<PortableItem>();
        var seenExe = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var d in found.Values)
        {
            ct.ThrowIfCancellationRequested();
            try
            {
                var item = Evaluate(d, arpDirs, arpNames, arpNameDirs, arpNameVersions, wingetNames);
                if (item == null) continue;
                if (!seenExe.Add(item.ExePath)) continue;
                items.Add(item);
            }
            catch { }
        }
        return items
            .GroupBy(i => PortableRules.NormName(i.Name) is { Length: > 0 } k ? k : i.DirPath.ToLowerInvariant())
            .Select(g => g.OrderByDescending(i => VersionMath.LooksLikeVersion(i.Version) ? 1 : 0)
                          .ThenByDescending(i => i.Version, Comparer<string>.Create((a, b) => VersionMath.TryCompare(a, b, out int c) ? c : string.CompareOrdinal(a, b)))
                          .First())
            .OrderBy(i => i.Name, StringComparer.CurrentCultureIgnoreCase)
            .ToList();
    }

    private static bool HasDirectExe(string dir)
    {
        try
        {
            foreach (var f in Directory.EnumerateFiles(dir, "*.exe", SearchOption.TopDirectoryOnly)) return true;
        }
        catch { }
        return false;
    }

    private static PortableItem? Evaluate(Discovered d, List<string> arpDirs, HashSet<string> arpNames,
        Dictionary<string, List<string>> arpNameDirs, Dictionary<string, List<(string Version, bool Msi)>> arpNameVersions,
        HashSet<string> wingetNames)
    {
        var dir = d.Dir;
        if (PortableRules.IsSystemLikeDir(dir)) return null;
        if (PortableRules.DirCoveredBy(dir, arpDirs)) return null;

        // 安装 / 更新留下的暂存目录（DeepSeek Harness.new-{GUID}、App.old、App.tmp …）不是绿色版
        try
        {
            if (PortableRules.IsStagingDirName(Path.GetFileName(dir.TrimEnd('\\')))
                || PortableRules.IsStagingDirName(Path.GetFileName(Path.GetDirectoryName(dir.TrimEnd('\\')) ?? ""))) return null;
        }
        catch { }

        // 向上检查祖先目录（到盘符根目录为止）：如果它其实是某个已安装软件的子目录（例如运行中的 tray.exe 位于 D:\App\8.8.1\tray），
        // 祖先目录里有卸载程序或被卸载注册表指向，就不是独立的绿色版。
        try
        {
            var parent = Directory.GetParent(dir);
            while (parent != null && parent.Parent != null)
            {
                var p = parent.FullName;
                if (PortableRules.DirCoveredBy(p, arpDirs) || HasUninstaller(p, depth1: false)) return null;
                parent = parent.Parent;
            }
        }
        catch { }

        // 目录里所有 exe（含卸载器检测）
        var allExes = new List<FileInfo>();
        try
        {
            foreach (var f in Directory.EnumerateFiles(dir, "*.exe", SearchOption.TopDirectoryOnly))
            {
                try { allExes.Add(new FileInfo(f)); } catch { }
            }
        }
        catch { }
        if (allExes.Count == 0) return null;

        // 卸载程序：本目录（向下 1 层）或所属顶层目录里存在 unins*/uninstall*/卸载*
        if (HasUninstaller(dir, depth1: true)) return null;
        if (!string.IsNullOrEmpty(d.TopDir) && !string.Equals(d.TopDir, dir, StringComparison.OrdinalIgnoreCase) && HasUninstaller(d.TopDir, depth1: false)) return null;

        var candidates = new List<(FileInfo File, bool Nested)>();
        foreach (var f in allExes) candidates.Add((f, false));
        bool topHasMain = allExes.Any(f => f.Length >= 200 * 1024 && !PortableRules.IsBadExeName(f.Name));
        if (!topHasMain)
        {
            // 便携版常见布局：顶层只有一个几十 KB 的启动器（如 SimpleMindPortable.exe），
            // 真正的主程序在 App\ / bin\ 等子目录里。顶层没有像样的主程序时，再向下找两层。
            try
            {
                var opt = new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true, MaxRecursionDepth = 2, AttributesToSkip = FileAttributes.ReparsePoint };
                foreach (var path in Directory.EnumerateFiles(dir, "*.exe", opt))
                {
                    if (string.Equals(Path.GetDirectoryName(path), dir, StringComparison.OrdinalIgnoreCase)) continue;
                    string rel = Path.GetRelativePath(dir, path);
                    if (Regex.IsMatch(rel, @"(^|\\)(redist|runtime|plugins|locales|resources|node_modules|crashpad|update|backup|tools)(\\|$)", RegexOptions.IgnoreCase)) continue;
                    try { candidates.Add((new FileInfo(path), true)); } catch { }
                }
            }
            catch { }
        }

        FileInfo? best = null;
        bool bestNested = false;
        int bestScore = int.MinValue;
        foreach (var (f, nested) in candidates)
        {
            FileVersionInfo vi;
            try { vi = FileVersionInfo.GetVersionInfo(f.FullName); } catch { continue; }
            var product = (vi.ProductName ?? "").Trim();
            var desc = (vi.FileDescription ?? "").Trim();
            var co = (vi.CompanyName ?? "").Trim();
            bool launcherSize = false;
            if (f.Length < 200 * 1024)
            {
                if (nested || f.Length < 30 * 1024) continue;
                bool looksLauncher = PortableRules.IsLauncherName(f.Name) || PortableRules.IsLauncherName(desc) || PortableRules.IsLauncherName(product);
                if (!looksLauncher) continue;
                launcherSize = true;
            }
            if (PortableRules.IsBadExeName(f.Name)) continue;
            if ((product.Length == 0 && desc.Length == 0)) continue;
            if (PortableRules.IsBadProductName(product) || (product.Length == 0 && PortableRules.IsBadProductName(desc))) continue;

            int score = 0;
            if (!launcherSize && d.PreferredExe != null && string.Equals(d.PreferredExe, f.FullName, StringComparison.OrdinalIgnoreCase)) score += 100;
            if (product.Length > 0) score += 8;
            if (desc.Length > 0) score += 2;
            if (co.Length > 0) score += 1;
            if (f.Length > 500 * 1024 && f.Length < 900L * 1024 * 1024) score += 2;
            var stemNorm = PortableRules.NormName(f.Name);
            var folderNorm = PortableRules.NormName(Path.GetFileName(dir));
            var prodNorm = PortableRules.NormName(product);
            if (folderNorm.Length >= 3 && (folderNorm.Contains(stemNorm) || stemNorm.Contains(folderNorm) || (prodNorm.Length >= 3 && folderNorm.Contains(prodNorm)))) score += 3;
            if (VersionMath.LooksLikeVersion(VersionMath.SanitizeVersion(vi.FileVersion))) score += 1;
            if (nested) score -= 4;
            if (launcherSize) score -= 15;
            if (score > bestScore) { bestScore = score; best = f; bestNested = nested; }
        }
        if (best == null) return null;

        FileVersionInfo bvi;
        try { bvi = FileVersionInfo.GetVersionInfo(best.FullName); } catch { return null; }
        var productName = (bvi.ProductName ?? "").Trim();
        var fileDesc = (bvi.FileDescription ?? "").Trim();
        var company = (bvi.CompanyName ?? "").Trim();
        string version = VersionMath.SanitizeVersion(bvi.FileVersion);
        if (!VersionMath.LooksLikeVersion(version)) version = VersionMath.SanitizeVersion(bvi.ProductVersion);
        if (!VersionMath.LooksLikeVersion(version)) version = "";

        var tokens = new List<string> { productName, fileDesc, Path.GetFileNameWithoutExtension(best.Name), Path.GetFileName(dir), Path.GetFileName(Path.GetDirectoryName(dir) ?? "") };
        tokens = tokens.Where(t => !string.IsNullOrWhiteSpace(t)).ToList();

        // 名字对得上不算“已安装”，只认路径证据。
        // 反例：剪映的卸载记录把 DisplayIcon 指向 AppData\Local\JianyingPro\Apps\uninst.exe（引导器），
        // 真正的程序在别处的版本号目录里；只按名字一刀切会把它当成安装版，然后错误地列进「可更新」。
        int topFiles = 0, topDirs = 0;
        try
        {
            topFiles = Directory.GetFiles(dir, "*", SearchOption.TopDirectoryOnly).Length;
            topDirs = Directory.GetDirectories(dir, "*", SearchOption.TopDirectoryOnly).Length;
        }
        catch { }
        bool nameRegistered = false;
        string registeredAt = "";
        foreach (var t in tokens)
        {
            var n = PortableRules.NormName(t);
            if (n.Length < 2) continue;
            // MSI 安装经常不写 InstallLocation（比如 QuickLook），但卸载记录里有产品名和版本号：
            // 同名 + 同版本 = 这台机器上已经装过的 Windows Installer 产品，不是绿色版。
            if (version.Length > 0 && arpNameVersions.TryGetValue(n, out var vers)
                && vers.Any(v => v.Msi && PortableRules.VersionEquals(v.Version, version)))
                return null;
            if (arpNameDirs.TryGetValue(n, out var dirs) && dirs.Count > 0)
            {
                if (dirs.Any(p => PortableRules.DirCoveredBy(dir, new[] { p }))) return null; // 登记的就是这个目录 → 安装版
                // 同名软件已经在本机正常安装（登记的目录还在磁盘上），这里又来了一份同名副本：
                // 只有完整的一套程序（带子目录或配套文件，比如整包解压的旧版绿色版）才算独立副本；
                // 只有一个孤零零的 exe、没有任何配套文件的，是安装包或安装残缺的残留，不当绿色版。
                var installedDir = dirs.FirstOrDefault(p => Directory.Exists(p));
                if (installedDir != null && topDirs == 0 && topFiles <= 2) return null;
                nameRegistered = true;
                if (registeredAt.Length == 0) registeredAt = dirs[0];
            }
            if (wingetNames.Contains(n)) nameRegistered = true;
        }
        // 名字登记过、又装在标准安装位置，仍然按安装版处理。
        if (nameRegistered && PortableRules.IsStandardInstallDir(dir)) return null;

        string name = productName.Length > 0 && !PortableRules.IsBadProductName(productName) ? productName
            : fileDesc.Length > 0 && !PortableRules.IsBadProductName(fileDesc) ? fileDesc
            : Path.GetFileNameWithoutExtension(best.Name);
        // ProductName 是内部代号（SimpleMindWin2）、而 FileDescription 与目录名更吻合（SimpleMind Pro）时，用更好读的名字。
        if (fileDesc.Length > 0 && fileDesc != productName && !PortableRules.IsBadProductName(fileDesc))
        {
            string fn = PortableRules.NormName(Path.GetFileName(dir));
            string fdNorm = PortableRules.NormName(fileDesc);
            string pnNorm = PortableRules.NormName(productName);
            if (fdNorm.Length >= 3 && fn.Contains(fdNorm) && !fn.Contains(pnNorm)) name = fileDesc;
        }

        // 目录体积
        long size = 0;
        try
        {
            foreach (var f in Directory.EnumerateFiles(dir, "*", new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true, AttributesToSkip = FileAttributes.ReparsePoint }))
            {
                try { size += new FileInfo(f).Length; } catch { }
            }
        }
        catch { }

        int exeCount = allExes.Count(e => !PortableRules.IsBadExeName(e.Name));
        bool singleExe = exeCount <= 1;
        bool hasLocalConfig = false;
        try
        {
            foreach (var f in Directory.EnumerateFiles(dir, "*", SearchOption.TopDirectoryOnly))
            {
                var ext = Path.GetExtension(f).ToLowerInvariant();
                if (ext is ".ini" or ".cfg" or ".conf" or ".db" or ".sqlite" or ".portable") { hasLocalConfig = true; break; }
            }
            if (!hasLocalConfig)
            {
                foreach (var sub in new[] { "data", "userdata", "portable", "config", "settings" })
                    if (Directory.Exists(Path.Combine(dir, sub))) { hasLocalConfig = true; break; }
            }
        }
        catch { }
        bool portableMarker = PortableRules.HasPortableMarker(Path.GetFileName(dir), singleExe, hasLocalConfig);

        var ev = new List<string>
        {
            "Windows 卸载注册表里没有指向这个目录的记录。",
            "程序目录里没有卸载程序（unins*.exe / uninstall*.exe / 卸载*.exe）。",
            $"位置：{dir}（不在 Program Files、Windows、AppData 等标准安装位置）。",
            $"主程序 {best.Name} · 产品名 {(productName.Length > 0 ? productName : "—")} · 文件版本 {(version.Length > 0 ? version : "未知")}" + (company.Length > 0 ? $" · 发布者 {company}" : ""),
        };
        if (bestNested)
            ev.Add($"主程序位于子目录 {Path.GetRelativePath(dir, best.FullName)}，顶层是便携启动器。");
        if (nameRegistered)
            ev.Add(registeredAt.Length > 0
                ? $"系统里另有一份同名软件的安装记录，登记位置是 {registeredAt}，不是这个目录；这个目录自带完整的一套程序文件，按绿色版副本处理。"
                : "winget 清单里出现过同名条目，但没有任何安装路径指向这个目录 —— 按独立副本处理。");
        if (PortableRules.DirLooksVersioned(dir))
            ev.Add($"目录名是版本号（{Path.GetFileName(dir.TrimEnd('\\'))}），说明软件按版本建目录并自行替换文件，不经过系统安装流程。");
        if (portableMarker)
        {
            var feats = new List<string>();
            if (singleExe) feats.Add("顶层只有一个主程序，没有安装器之类的辅助 exe");
            if (hasLocalConfig) feats.Add("配置或数据保存在程序自己的目录里");
            if (Regex.IsMatch(Path.GetFileName(dir), "(portable|green|绿色|便携)", RegexOptions.IgnoreCase)) feats.Add("目录名带 Portable / 绿色 / 便携 标识");
            if (feats.Count > 0) ev.Add("便携特征：" + string.Join("；", feats) + "。");
        }
        ev.Add($"发现方式：{string.Join("、", d.Sources)}");

        var sizeText = PortableRules.FormatSize(size);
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

    private static bool HasUninstaller(string dir, bool depth1)
    {
        try
        {
            var opt = new EnumerationOptions { RecurseSubdirectories = depth1, IgnoreInaccessible = true, MaxRecursionDepth = depth1 ? 1 : 0, AttributesToSkip = FileAttributes.ReparsePoint };
            foreach (var f in Directory.EnumerateFiles(dir, "*.exe", opt))
                if (PortableRules.HasUninstallerName(f)) return true;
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
        if (p.Length <= 3) return ""; // 盘符根目录不能作为“安装目录”依据
        if (p.Length > 0 && !Regex.IsMatch(p, @"^[a-zA-Z]:\\")) return "";
        return p;
    }
}
