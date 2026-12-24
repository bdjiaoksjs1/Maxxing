using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.Win32;

namespace Maxxing.Services;

/// <summary>一条“本机已安装软件”记录，来源可以是卸载注册表、MSI、Store 应用、快捷方式或运行进程。</summary>
public sealed class SoftwareEntry
{
    private string _name = "";
    private string _normName = "";
    public string Name
    {
        get => _name;
        set
        {
            _name = value ?? "";
            _normName = RegistryService.NormalizeName(_name);
        }
    }
    public string Version { get; set; } = "";
    public string Publisher { get; set; } = "";
    public string ExePath { get; set; } = "";
    public string InstallDir { get; set; } = "";
    public string RawIcon { get; set; } = "";
    public string UninstallString { get; set; } = "";
    public string ProductCode { get; set; } = "";
    public string Source { get; set; } = "";

    public string NormName => _normName;
}

/// <summary>
/// 仿 Geek Uninstaller 的“全来源”已安装软件清单：不依赖 winget，也不假设软件装在 C:\Program Files。
/// 汇总四个卸载注册表根（HKLM/HKCU × 64/32 位视图）、Windows Installer 产品、Store/MSIX 包、
/// App Paths、开始菜单/桌面/启动快捷方式、运行中的进程，以及按目标 exe 名做有界扫描的绿色版目录。
/// </summary>
public sealed class InstalledSoftwareInventory
{
    public List<SoftwareEntry> Entries { get; } = new();
    public Dictionary<string, long> TimingsMs { get; } = new();
    public Dictionary<string, List<string>> PortableFiles { get; } = new(StringComparer.OrdinalIgnoreCase);
    public int RegistryCount { get; set; }
    public int MsiCount { get; set; }
    public int AppxCount { get; set; }
    public int ShortcutCount { get; set; }
    public int ProcessCount { get; set; }

    public string SourceSummary
    {
        get
        {
            int portable = PortableFiles.Values.Sum(v => v.Count);
            var parts = new List<string>();
            if (RegistryCount > 0) parts.Add($"卸载注册表 {RegistryCount} 项");
            if (MsiCount > 0) parts.Add($"MSI {MsiCount} 个");
            if (AppxCount > 0) parts.Add($"Store/MSIX 包 {AppxCount} 个");
            if (ShortcutCount > 0) parts.Add($"快捷方式 {ShortcutCount} 个");
            if (ProcessCount > 0) parts.Add($"运行进程 {ProcessCount} 个");
            parts.Add($"绿色目录命中 {portable} 个");
            return string.Join(" · ", parts);
        }
    }

    public static InstalledSoftwareInventory Scan(IEnumerable<string>? expectedExeNames = null)
    {
        var inv = new InstalledSoftwareInventory();
        var msiCodes = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var names = expectedExeNames?
            .Where(n => !string.IsNullOrWhiteSpace(n))
            .Select(n => n.Trim())
            .Where(n => n.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();


        // 底层性能优化：先把「快捷方式」独立跑完（只读几十个 lnk，避免与 4 路目录流扫描并发争抢 NTFS/过滤驱动句柄），
        // 随后并发执行其余三组：卸载注册表+MSI、App Paths+运行进程+Store/MSIX、4 路细粒度绿色目录扫描。严格按原顺序合并。
        (InstalledSoftwareInventory Sub, string Name) Timed(InstalledSoftwareInventory sub, string name, Action<InstalledSoftwareInventory> work)
        {
            var sw = Stopwatch.StartNew();
            work(sub);
            sub.TimingsMs[name] = sw.ElapsedMilliseconds;
            return (sub, name);
        }

        MsiProductIndex.EnumerateCodes(); // 预热 MSI 产品码集合缓存


        var tReg = Task.Run(() =>
        {
            var sub = new InstalledSoftwareInventory();
            var codes = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            Timed(sub, "卸载注册表", s2 => ScanUninstallRegistry(s2, codes));
            Timed(sub, "Windows Installer", s2 => ScanMsiProducts(s2, codes));
            return sub;
        });
        var tSys = Task.Run(() =>
        {
            var sub = new InstalledSoftwareInventory();
            Timed(sub, "App Paths", s2 => ScanAppPaths(s2));
            Timed(sub, "运行进程", s2 => ScanProcesses(s2));
            Timed(sub, "Store/MSIX", s2 => ScanAppx(s2));
            return sub;
        });
        var tPort = Task.Run(() =>
        {
            var sub = new InstalledSoftwareInventory();
            if (names is { Count: > 0 })
            {
                var sw = Stopwatch.StartNew();
                foreach (var kv in ScanPortableExecutables(names))
                    sub.PortableFiles[kv.Key] = kv.Value;
                sub.TimingsMs["绿色目录扫描"] = sw.ElapsedMilliseconds;
            }
            return sub;
        });

        var tLnk = Task.Run(() => Timed(new InstalledSoftwareInventory(), "快捷方式", s2 => ScanShortcuts(s2, names)).Sub);
        Task.WaitAll(tReg, tSys, tLnk, tPort);

        string[] stageOrder = { "卸载注册表", "Windows Installer", "App Paths", "快捷方式", "运行进程", "Store/MSIX", "绿色目录扫描" };
        foreach (var sub in new[] { tReg.Result, tSys.Result, tLnk.Result, tPort.Result })
            foreach (var kv in sub.TimingsMs) inv.TimingsMs[kv.Key] = kv.Value;
        var orderedTimings = stageOrder.Where(inv.TimingsMs.ContainsKey).ToDictionary(k => k, k => inv.TimingsMs[k]);
        inv.TimingsMs.Clear();
        foreach (var kv in orderedTimings) inv.TimingsMs[kv.Key] = kv.Value;

        inv.RegistryCount = tReg.Result.RegistryCount;
        inv.MsiCount = tReg.Result.MsiCount;
        inv.ShortcutCount = tLnk.Result.ShortcutCount;
        inv.ProcessCount = tSys.Result.ProcessCount;
        inv.AppxCount = tSys.Result.AppxCount;
        foreach (var kv in tPort.Result.PortableFiles) inv.PortableFiles[kv.Key] = kv.Value;

        // 严格按原串行阶段顺序合并 Entries：卸载注册表 → MSI → App Paths → 快捷方式 → 运行进程 → Store/MSIX
        inv.Entries.AddRange(tReg.Result.Entries);
        inv.Entries.AddRange(tSys.Result.Entries.Where(e => e.Source == "App Paths"));
        inv.Entries.AddRange(tLnk.Result.Entries);
        inv.Entries.AddRange(tSys.Result.Entries.Where(e => e.Source == "运行进程"));
        inv.Entries.AddRange(tSys.Result.Entries.Where(e => e.Source == "Store 应用"));        return inv;
    }

    // ---------- 1) 卸载注册表：HKLM/HKCU × 64/32 位视图 ----------

    private static void ScanUninstallRegistry(InstalledSoftwareInventory inv, HashSet<string> msiCodes)
    {
        var msiCodesForCheck = MsiProductIndex.EnumerateCodes();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        void Scan(RegistryHive hive, RegistryView view, string sub)
        {
            try
            {
                using var baseKey = RegistryKey.OpenBaseKey(hive, view);
                using var root = baseKey.OpenSubKey(sub);
                if (root == null) return;
                foreach (var subName in root.GetSubKeyNames())
                {
                    try
                    {
                        using var k = root.OpenSubKey(subName);
                        if (k == null) continue;
                        if (k.GetValue("DisplayName") is not string rawName || string.IsNullOrWhiteSpace(rawName)) continue;
                        if (k.GetValue("SystemComponent") is int sc && sc == 1) continue;
                        if (k.GetValue("ParentKeyName") is string pk && !string.IsNullOrWhiteSpace(pk)) continue;
                        var rt = k.GetValue("ReleaseType") as string ?? "";
                        if (rt.Contains("Update", StringComparison.OrdinalIgnoreCase) || rt.Contains("Hotfix", StringComparison.OrdinalIgnoreCase)) continue;

                        string dedupKey = $"{hive}|{sub}|{subName}";
                        if (!seen.Add(dedupKey)) continue;

                        string name = rawName.Trim();
                        string version = (k.GetValue("DisplayVersion") as string ?? "").Trim();
                        if (version.Length == 0 && k.GetValue("VersionMajor") is int major)
                            version = major + "." + (k.GetValue("VersionMinor") is int minor ? minor : 0);
                        string pub = (k.GetValue("Publisher") as string ?? "").Trim();
                        string icon = (k.GetValue("DisplayIcon") as string ?? "").Trim();
                        string installRaw = (k.GetValue("InstallLocation") as string ?? "").Trim();
                        string uninstall = (k.GetValue("UninstallString") as string ?? "").Trim();
                        string quietUninstall = (k.GetValue("QuietUninstallString") as string ?? "").Trim();

                        // 与主扫描同口径：HKCU 下 Uninstall 不做 WOW64 重定向，32/64 视图是同一物理键，必须按物理路径 sub 去重；
                        // 非 MSI 卸载项（Burn Bundle / 自定义卸载器）不填 ProductCode，复用 MsiProductIndex 共享缓存避免重复调 msi.dll。
                        bool isMsi = RegistryService.IsMsiRegistration(
                            k.GetValue("WindowsInstaller")?.ToString() ?? "",
                            uninstall, quietUninstall, subName, msiCodesForCheck);
                        string code = "";
                        if (isMsi)
                        {
                            code = MsiProductIndex.ExtractGuid(subName);
                            if (code.Length == 0) code = MsiProductIndex.ExtractGuid(uninstall);
                            if (code.Length == 0) code = MsiProductIndex.ExtractGuid(quietUninstall);
                        }
                        if (isMsi && code.Length > 0)
                        {
                            msiCodes.Add(code);
                            // 注册表字段齐全时不再重复查 MSI API；缺字段时用 MSI 产品信息补齐（带缓存）。
                            if (version.Length == 0 || pub.Length == 0 || installRaw.Length == 0 || icon.Length == 0)
                            {
                                var info = MsiProductIndex.Find(code);
                                if (info != null)
                                {
                                    if (version.Length == 0) version = info.Version;
                                    if (pub.Length == 0) pub = info.Publisher;
                                    if (installRaw.Length == 0) installRaw = info.Location;
                                    if (icon.Length == 0) icon = info.Icon;
                                }
                            }
                        }

                        var entry = new SoftwareEntry
                        {
                            Name = name,
                            Version = version,
                            Publisher = pub,
                            RawIcon = icon,
                            UninstallString = uninstall.Length > 0 ? uninstall : quietUninstall,
                            ProductCode = isMsi ? code : "",
                            Source = "卸载注册表",
                        };
                        entry.InstallDir = DeriveInstallDir(installRaw, icon, entry.UninstallString);
                        var directIconExe = CleanIconExePath(icon);
                        if (directIconExe.Length > 0) entry.ExePath = directIconExe;
                        else if (entry.InstallDir.Length > 0)
                        {
                            // 记录目录中与显示名同名的顶层 exe，作为 MSI 没有 DisplayIcon 时的补充线索。
                            entry.ExePath = FindExeByNameHint(entry.InstallDir, name);
                        }
                        inv.Entries.Add(entry);
                        inv.RegistryCount++;
                    }
                    catch { }
                }
            }
            catch { }
        }

        // 统一使用 Registry64 视图显式打开物理路径：避免 Registry32 重定向导致 HKCU 26 项软件全部重复进入 Entries
        Scan(RegistryHive.LocalMachine, RegistryView.Registry64, @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall");
        Scan(RegistryHive.LocalMachine, RegistryView.Registry64, @"SOFTWARE\WOW6432Node\Microsoft\Windows\CurrentVersion\Uninstall");
        Scan(RegistryHive.CurrentUser, RegistryView.Registry64, @"Software\Microsoft\Windows\CurrentVersion\Uninstall");
        Scan(RegistryHive.CurrentUser, RegistryView.Registry64, @"Software\WOW6432Node\Microsoft\Windows\CurrentVersion\Uninstall");
    }

    // ---------- 2) Windows Installer 产品 ----------

    private static void ScanMsiProducts(InstalledSoftwareInventory inv, HashSet<string> existingCodes)
    {
       
        foreach (var info in MsiProductIndex.EnumerateAll())
        {
            string code = info.Code;
            inv.MsiCount++;
            if (existingCodes.Contains(code)) continue;
            if (string.IsNullOrWhiteSpace(info.Name)) continue;
            var entry = new SoftwareEntry
            {
                Name = info.Name,
                Version = info.Version,
                Publisher = info.Publisher,
                RawIcon = info.Icon,
                ProductCode = info.Code,
                Source = "MSI",
                InstallDir = DeriveInstallDir(info.Location, info.Icon, ""),
            };
            var iconExe = CleanIconExePath(info.Icon);
            if (iconExe.Length > 0) entry.ExePath = iconExe;
            else if (entry.InstallDir.Length > 0) entry.ExePath = FindExeByNameHint(entry.InstallDir, info.Name);
            inv.Entries.Add(entry);
        }
    }


    // ---------- 3) App Paths ----------

    private static void ScanAppPaths(InstalledSoftwareInventory inv)
    {
        var seenPhysical = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var (hive, view, path) in new (RegistryHive Hive, RegistryView View, string Path)[]
                 {
                     (RegistryHive.LocalMachine, RegistryView.Registry64, @"SOFTWARE\Microsoft\Windows\CurrentVersion\App Paths"),
                     (RegistryHive.LocalMachine, RegistryView.Registry64, @"SOFTWARE\WOW6432Node\Microsoft\Windows\CurrentVersion\App Paths"),
                     (RegistryHive.CurrentUser, RegistryView.Registry64, @"Software\Microsoft\Windows\CurrentVersion\App Paths"),
                     (RegistryHive.CurrentUser, RegistryView.Registry64, @"Software\WOW6432Node\Microsoft\Windows\CurrentVersion\App Paths"),
                 })
        {
            try
            {
                using var bk = RegistryKey.OpenBaseKey(hive, view);
                using var ap = bk.OpenSubKey(path);
                if (ap == null) continue;
                foreach (var sub in ap.GetSubKeyNames())
                {
                    try
                    {
                        if (!seenPhysical.Add($"{hive}|{path}|{sub}")) continue;
                        using var k = ap.OpenSubKey(sub);
                        if (k?.GetValue(null) is not string raw) continue;
                        string exe = CleanPath(raw);
                        if (!File.Exists(exe)) continue;
                        inv.Entries.Add(new SoftwareEntry
                        {
                            Name = Path.GetFileNameWithoutExtension(sub),
                            ExePath = exe,
                            InstallDir = SafeDir(exe),
                            Source = "App Paths",
                        });
                    }
                    catch { }
                }
            }
            catch { }
        }
    }

    // ---------- 4) 开始菜单 / 桌面 / 启动快捷方式 ----------

    private static void ScanShortcuts(InstalledSoftwareInventory inv, List<string>? expectedExeNames)
    {
        bool trace = Environment.GetEnvironmentVariable("MAXXING_PERF_TRACE") == "1";
        long tEnum = 0, tMatch = 0, tResolve = 0, tVerify = 0;
        var swSeg = System.Diagnostics.Stopwatch.StartNew();
        var stems = expectedExeNames is { Count: > 0 }
            ? expectedExeNames.Select(n => RegistryService.NormalizeName(Path.GetFileNameWithoutExtension(n)))
                .Where(s => s.Length >= 3).Distinct().ToList()
            : null;
        bool AnyStemMatch(string shortcutNorm)
        {
            if (stems == null) return true;
            if (shortcutNorm.Length < 3) return false;
            foreach (var stem in stems)
            {
                if (shortcutNorm == stem || shortcutNorm.Contains(stem, StringComparison.Ordinal) || stem.Contains(shortcutNorm, StringComparison.Ordinal))
                    return true;
            }
            return false;
        }

        var roots = new (string Dir, string Source)[]
        {
            (Environment.GetFolderPath(Environment.SpecialFolder.CommonPrograms), "开始菜单"),
            (Environment.GetFolderPath(Environment.SpecialFolder.Programs), "开始菜单"),
            (Environment.GetFolderPath(Environment.SpecialFolder.CommonDesktopDirectory), "桌面"),
            (Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory), "桌面"),
            (Environment.GetFolderPath(Environment.SpecialFolder.CommonStartup), "启动项"),
            (Environment.GetFolderPath(Environment.SpecialFolder.Startup), "启动项"),
        };
        var seenTargets = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var candidates = new List<(string Lnk, string Source, string Name)>();
        int totalLnk = 0;
        foreach (var (root, source) in roots)
        {
            if (string.IsNullOrEmpty(root) || !Directory.Exists(root)) continue;
            List<string> files;
            try
            {
                swSeg.Restart();
                files = Directory.EnumerateFiles(root, "*.lnk", new EnumerationOptions
                {
                    RecurseSubdirectories = true,
                    IgnoreInaccessible = true,
                    MaxRecursionDepth = 6,
                    MatchType = MatchType.Simple,
                    AttributesToSkip = FileAttributes.ReparsePoint
                }).ToList();
                tEnum += swSeg.ElapsedMilliseconds;
            }
            catch { continue; }
            totalLnk += files.Count;
            foreach (var lnk in files)
            {
                try
                {
                    swSeg.Restart();
                    bool ok = AnyStemMatch(RegistryService.NormalizeName(Path.GetFileNameWithoutExtension(lnk)));
                    tMatch += swSeg.ElapsedMilliseconds;
                    if (!ok) continue;
                    candidates.Add((lnk, source, Path.GetFileNameWithoutExtension(lnk)));
                }
                catch { }
            }
        }

        swSeg.Restart();
        var resolved = new string?[candidates.Count];
        if (candidates.Count > 0)
        {
            System.Threading.Tasks.Parallel.For(
                0,
                candidates.Count,
                new System.Threading.Tasks.ParallelOptions { MaxDegreeOfParallelism = 4 },
                i =>
                {
                    try { resolved[i] = InstallLocator.ResolveShortcut(candidates[i].Lnk); }
                    catch { resolved[i] = null; }
                });
        }
        tResolve += swSeg.ElapsedMilliseconds;

        swSeg.Restart();
        foreach (var (c, target) in candidates.Zip(resolved))
        {
            try
            {
                if (string.IsNullOrEmpty(target) || !target.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) continue;
                if (!File.Exists(target)) continue;
                if (IsSystemExe(target)) continue;
                if (Path.GetFileName(target).StartsWith("unins", StringComparison.OrdinalIgnoreCase)) continue;
                if (!seenTargets.Add(target)) continue;
                inv.Entries.Add(new SoftwareEntry
                {
                    Name = c.Name,
                    ExePath = target,
                    InstallDir = SafeDir(target),
                    Source = c.Source,
                });
                inv.ShortcutCount++;
            }
            catch { }
        }
        tVerify += swSeg.ElapsedMilliseconds;
        if (trace) Console.WriteLine($"[LnkTrace] stems={(stems?.Count ?? 0)} totalLnk={totalLnk} candidates={candidates.Count} hits={inv.ShortcutCount} enumMs={tEnum} matchMs={tMatch} resolveMs={tResolve} verifyMs={tVerify}");
    }
    // ---------- 5) 运行中的进程 ----------

    private static void ScanProcesses(InstalledSoftwareInventory inv)
    {
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        Process[] all;
        try { all = Process.GetProcesses(); } catch { return; }
        foreach (var p in all)
        {
            try
            {
                string? f = OccupancyService.GetProcessPath(p.Id, resolveFinal: false);
                if (string.IsNullOrEmpty(f) || !f.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) continue;
                if (IsSystemExe(f) || !seen.Add(f)) continue;
                inv.Entries.Add(new SoftwareEntry
                {
                    Name = Path.GetFileNameWithoutExtension(f),
                    ExePath = f,
                    InstallDir = SafeDir(f),
                    Source = "运行进程",
                });
                inv.ProcessCount++;
            }
            catch { }
            finally { try { p.Dispose(); } catch { } }
        }
    }

    // ---------- 6) Microsoft Store / MSIX 应用 ----------

    private static void ScanAppx(InstalledSoftwareInventory inv)
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(
                @"Software\Classes\Local Settings\Software\Microsoft\Windows\CurrentVersion\AppModel\Repository\Packages");
            if (key == null) return;
            foreach (var sub in key.GetSubKeyNames())
            {
                try
                {
                    using var k = key.OpenSubKey(sub);
                    if (k == null) continue;
                    string name = (k.GetValue("DisplayName") as string ?? "").Trim();
                    if (name.Length == 0 || name.StartsWith("@{", StringComparison.Ordinal) || name.Contains("ms-resource:", StringComparison.OrdinalIgnoreCase))
                    {
                        // 资源型显示名无法直接阅读时退回包族名；跳过纯系统资源包。
                        string prefix = sub.Split('_')[0];
                        if (prefix.Length == 0) continue;
                        name = prefix;
                    }
                    string rootFolder = (k.GetValue("PackageRootFolder") as string ?? "").Trim();
                    string version = "";
                    var seg = sub.Split('_');
                    if (seg.Length >= 2 && Version.TryParse(seg[1].Split('-')[0], out var v))
                        version = v.ToString();
                    inv.Entries.Add(new SoftwareEntry
                    {
                        Name = name,
                        Version = version,
                        InstallDir = rootFolder,
                        Source = "Store 应用",
                    });
                    inv.AppxCount++;
                }
                catch { }
            }
        }
        catch { }
    }

    // ---------- 7) 有界绿色版 exe 名扫描 ----------

    private static readonly string[] SkipAtDriveRoot =
    {
        "windows", "programdata", "users", "program files", "program files (x86)", "$recycle.bin", "system volume information",
        "recovery", "perflogs", "msocache", "config.msi", "onedrivetemp", "windows.old",
        "boot", "efi", "intel", "amd", "nvidia", "drivers",
    };

    private static readonly string[] SkipAnyDepth =
    {
        "node_modules", ".git", "windowsapps", "$recycle.bin", "system volume information", "config.msi", "temp", "tmp",
    };

    /// <summary>
    /// 只找清单里指定的 exe 文件名，不枚举无关程序：固定盘根目录向下最多两层目录，
    /// 加上桌面/文档/下载/Programs/scoop 等便携软件常驻目录。结果按“非临时、路径短”排序。
    /// </summary>
    public static Dictionary<string, List<string>> ScanPortableExecutables(IReadOnlyCollection<string> exeNames)
    {
        var wanted = new HashSet<string>(exeNames, StringComparer.OrdinalIgnoreCase);
        var rootJobs = new List<(string Dir, bool FromDriveRoot)>();
        var visitedRoots = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        try
        {
            foreach (var drv in DriveInfo.GetDrives())
            {
                if (drv.DriveType != DriveType.Fixed || !drv.IsReady) continue;
                string root = drv.RootDirectory.FullName;
                if (visitedRoots.Add(root)) rootJobs.Add((root, true));
            }
        }
        catch { }

        string profile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        string local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        var extraRoots = new[]
        {
            Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory),
            Environment.GetFolderPath(Environment.SpecialFolder.CommonDesktopDirectory),
            Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments),
            Path.Combine(profile, "Downloads"),
            Path.Combine(profile, "Desktop"),
            Path.Combine(profile, "Documents"),
            Path.Combine(local, "Programs"),
            Path.Combine(profile, "scoop", "apps"),
            Path.Combine(profile, "Tools"),
        };
        foreach (var root in extraRoots)
        {
            try
            {
                if (string.IsNullOrEmpty(root) || !Directory.Exists(root)) continue;
                string full = Path.GetFullPath(root).TrimEnd('\\');
                if (visitedRoots.Add(full)) rootJobs.Add((full, false));
            }
            catch { }
        }

        // 按顶层子目录切分成数百个负载均匀的小任务做 4 路并行（旧版按盘根分配任务，D 盘 1 个线程独占跑完全部目录时其它线程全闲置）；
        // 同时使用托管 EnumerateFiles("*.exe") 借助 NTFS 内核索引过滤，不把无关文件名拷回用户态。
        var rootOpts = new EnumerationOptions { IgnoreInaccessible = true, RecurseSubdirectories = false, AttributesToSkip = FileAttributes.ReparsePoint };
        var subTasks = new List<(string Dir, int Depth)>();
        var rootDirectFiles = new System.Collections.Concurrent.ConcurrentQueue<string>();
        foreach (var (rDir, fromDriveRoot) in rootJobs)
        {
            try
            {
                foreach (var file in Directory.EnumerateFiles(rDir, "*.exe", rootOpts))
                {
                    string fn = Path.GetFileName(file);
                    if (wanted.Contains(fn)) rootDirectFiles.Enqueue(file);
                }
            }
            catch { }
            try
            {
                foreach (var sub in Directory.EnumerateDirectories(rDir, "*", rootOpts))
                {
                    string leaf = Path.GetFileName(sub);
                    if (string.IsNullOrEmpty(leaf)) continue;
                    string low = leaf.ToLowerInvariant();
                    if (fromDriveRoot && SkipAtDriveRoot.Contains(low)) continue;
                    if (SkipAnyDepth.Contains(low)) continue;
                    subTasks.Add((sub, 1));
                }
            }
            catch { }
        }

        var bags = new System.Collections.Concurrent.ConcurrentQueue<List<string>>();
        System.Threading.Tasks.Parallel.ForEach(
            subTasks,
            new System.Threading.Tasks.ParallelOptions { MaxDegreeOfParallelism = 4 },
            job =>
            {
                var bag = new List<string>();
                WalkManagedPortable(job.Dir, job.Depth, false, wanted, bag);
                bags.Enqueue(bag);
            });

        // 根目录直下的命中文件并入汇总（与原 Walk(dir,0) 行为一致）
        if (!rootDirectFiles.IsEmpty) bags.Enqueue(rootDirectFiles.ToList());

        var merged = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
        foreach (var bag in bags)
        {
            foreach (var p in bag)
            {
                string file = Path.GetFileName(p);
                if (!merged.TryGetValue(file, out var list)) merged[file] = list = new List<string>();
                if (!list.Contains(p, StringComparer.OrdinalIgnoreCase)) list.Add(p);
            }
        }
        foreach (var key in merged.Keys.ToList())
        {
            merged[key] = merged[key]
                .Where(p => !p.Contains(@"\AppData\Local\Temp\", StringComparison.OrdinalIgnoreCase))
                .OrderBy(p => p.Length)
                .ThenBy(p => p, StringComparer.OrdinalIgnoreCase)
                .ToList();
        }
        return merged;
    }

    private static void WalkManagedPortable(string dir, int depth, bool fromDriveRoot, HashSet<string> wanted, List<string> bag)
    {
        if (depth > 2) return;
        var opts = new EnumerationOptions
        {
            IgnoreInaccessible = true,
            RecurseSubdirectories = false,
            AttributesToSkip = FileAttributes.ReparsePoint
        };
        try
        {
            foreach (var file in Directory.EnumerateFiles(dir, "*.exe", opts))
            {
                string name = Path.GetFileName(file);
                if (wanted.Contains(name)) bag.Add(file);
            }
        }
        catch { }
        if (depth == 2) return;
        try
        {
            foreach (var sub in Directory.EnumerateDirectories(dir, "*", opts))
            {
                string leaf = Path.GetFileName(sub);
                if (string.IsNullOrEmpty(leaf)) continue;
                string low = leaf.ToLowerInvariant();
                if (fromDriveRoot && depth == 0 && SkipAtDriveRoot.Contains(low)) continue;
                if (SkipAnyDepth.Contains(low)) continue;
                WalkManagedPortable(sub, depth + 1, false, wanted, bag);
            }
        }
        catch { }
    }
    // ---------- 工具 ----------

    public static string CleanPath(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return "";
        string s = raw.Trim();
        if (s.StartsWith('@')) return "";
        try { s = Environment.ExpandEnvironmentVariables(s); } catch { }
        s = s.Trim();
        if (s.StartsWith('"'))
        {
            int q = s.IndexOf('"', 1);
            if (q > 1) s = s[1..q];
        }
        else
        {
            // DisplayIcon 常见的 "path\app.exe,0" 形式；只处理最后一段逗号+数字的图标索引。
            int comma = s.LastIndexOf(',');
            if (comma > 2 && int.TryParse(s[(comma + 1)..].Trim(), out _)) s = s[..comma];
            s = s.Trim().Trim('"');
        }
        // 仍然带图标索引的情况（如 "x.exe",0 已由上一分支去掉引号，这里兜底）
        int c2 = s.LastIndexOf(',');
        if (c2 > 2 && int.TryParse(s[(c2 + 1)..].Trim(), out _)) s = s[..c2].Trim().Trim('"');
        return s.Trim();
    }

    private static string CleanIconExePath(string? raw)
    {
        string p = CleanPath(raw);
        if (p.Length == 0) return "";
        try
        {
            if (!p.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) return "";
            return File.Exists(p) ? p : "";
        }
        catch { return ""; }
    }

    public static string DeriveInstallDir(string? installLocation, string? icon, string? uninstallString)
    {
        string loc = CleanPath(installLocation);
        if (loc.Length > 0)
        {
            try { if (Directory.Exists(loc)) return loc.TrimEnd('\\'); } catch { }
        }
        string iconExe = CleanIconExePath(icon);
        if (iconExe.Length > 0)
        {
            string? d = SafeDir(iconExe);
            if (!string.IsNullOrEmpty(d)) return d;
        }
        string un = InstallLocator.ExtractExePath(uninstallString);
        if (un.Length > 0)
        {
            string? d = SafeDir(un);
            if (!string.IsNullOrEmpty(d) && Directory.Exists(d) && !IsSystemExe(un)) return d;
        }
        return "";
    }

    private static string FindExeByNameHint(string dir, string displayName)
    {
        try
        {
            if (!Directory.Exists(dir)) return "";
            string target = RegistryService.NormalizeName(displayName);
            if (target.Length < 2) return "";
            foreach (var exe in Directory.EnumerateFiles(dir, "*.exe", SearchOption.TopDirectoryOnly))
            {
                string stem = RegistryService.NormalizeName(Path.GetFileNameWithoutExtension(exe));
                if (stem.Length >= 2 && (stem == target || (target.Length >= 3 && stem.StartsWith(target, StringComparison.Ordinal))))
                    return exe;
            }
        }
        catch { }
        return "";
    }

    public static string FindExeInDir(string dir, IEnumerable<string> exeNames)
    {
        if (string.IsNullOrWhiteSpace(dir)) return "";
        try
        {
            if (!Directory.Exists(dir)) return "";
            foreach (var n in exeNames)
            {
                string p = Path.Combine(dir, n);
                if (File.Exists(p)) return p;
            }
            var wanted = new HashSet<string>(exeNames, StringComparer.OrdinalIgnoreCase);
            foreach (var exe in Directory.EnumerateFiles(dir, "*.exe", SearchOption.TopDirectoryOnly))
                if (wanted.Contains(Path.GetFileName(exe))) return exe;
        }
        catch { }
        return "";
    }

    private static string SafeDir(string? path)
    {
        if (string.IsNullOrWhiteSpace(path)) return "";
        try { return Path.GetDirectoryName(path)?.TrimEnd('\\') ?? ""; } catch { return ""; }
    }

    private static bool IsSystemExe(string path)
    {
        try
        {
            string full = Path.GetFullPath(path);
            string win = Environment.GetFolderPath(Environment.SpecialFolder.Windows).TrimEnd('\\');
            return win.Length > 0 && full.StartsWith(win + "\\", StringComparison.OrdinalIgnoreCase);
        }
        catch { return true; }
    }
}