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

        void Step(string name, Action action)
        {
            var sw = Stopwatch.StartNew();
            action();
            sw.Stop();
            inv.TimingsMs[name] = sw.ElapsedMilliseconds;
        }

        Step("卸载注册表", () => ScanUninstallRegistry(inv, msiCodes));
        Step("Windows Installer", () => ScanMsiProducts(inv, msiCodes));
        Step("App Paths", () => ScanAppPaths(inv));
        Step("快捷方式", () => ScanShortcuts(inv, names));
        Step("运行进程", () => ScanProcesses(inv));
        Step("Store/MSIX", () => ScanAppx(inv));

        if (names is { Count: > 0 })
        {
            Step("绿色目录扫描", () =>
            {
                foreach (var kv in ScanPortableExecutables(names))
                    inv.PortableFiles[kv.Key] = kv.Value;
            });
        }
        return inv;
    }

    // ---------- 1) 卸载注册表：HKLM/HKCU × 64/32 位视图 ----------

    private static void ScanUninstallRegistry(InstalledSoftwareInventory inv, HashSet<string> msiCodes)
    {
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

                        string dedupKey = $"{hive}|{view}|{subName}";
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

                        string code = "";
                        if (Regex.IsMatch(subName, @"^\{[0-9A-Fa-f\-]{36}\}$")) code = subName;
                        if (code.Length == 0 && uninstall.Length > 0)
                        {
                            var m = Regex.Match(uninstall, @"\{[0-9A-Fa-f\-]{36}\}");
                            if (m.Success) code = m.Value;
                        }
                        bool isMsi = (k.GetValue("WindowsInstaller") is int wi && wi == 1)
                                     || uninstall.Contains("msiexec", StringComparison.OrdinalIgnoreCase)
                                     || quietUninstall.Contains("msiexec", StringComparison.OrdinalIgnoreCase);
                        if (isMsi && code.Length > 0)
                        {
                            msiCodes.Add(code);
                            // 注册表字段齐全时不再重复查 MSI API；缺字段时用 MSI 产品信息补齐。
                            if (version.Length == 0 || pub.Length == 0 || installRaw.Length == 0 || icon.Length == 0)
                            {
                                var info = MsiProductQuery.Find(code);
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
                            ProductCode = code,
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

        Scan(RegistryHive.LocalMachine, RegistryView.Registry64, @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall");
        Scan(RegistryHive.LocalMachine, RegistryView.Registry32, @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall");
        Scan(RegistryHive.CurrentUser, RegistryView.Registry64, @"Software\Microsoft\Windows\CurrentVersion\Uninstall");
        Scan(RegistryHive.CurrentUser, RegistryView.Registry32, @"Software\Microsoft\Windows\CurrentVersion\Uninstall");
    }

    // ---------- 2) Windows Installer 产品 ----------

    private static void ScanMsiProducts(InstalledSoftwareInventory inv, HashSet<string> existingCodes)
    {
        foreach (var code in MsiProductQuery.EnumerateCodes())
        {
            inv.MsiCount++;
            if (existingCodes.Contains(code)) continue;
            var info = MsiProductQuery.Find(code);
            if (info == null || string.IsNullOrWhiteSpace(info.Name)) continue;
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

    private static class MsiProductQuery
    {
        public sealed record Info(string Code, string Name, string Version, string Publisher, string Location, string Icon);

        [DllImport("msi.dll", CharSet = CharSet.Unicode)]
        private static extern uint MsiEnumProductsW(uint iProductIndex, StringBuilder lpProductBuf);

        [DllImport("msi.dll", CharSet = CharSet.Unicode)]
        private static extern uint MsiGetProductInfoW(string product, string attribute, StringBuilder valueBuf, ref uint cchValueBuf);

        public static List<string> EnumerateCodes()
        {
            var list = new List<string>();
            try
            {
                var codeBuf = new StringBuilder(39);
                for (uint i = 0; i < 4000; i++)
                {
                    codeBuf.Clear();
                    uint r = MsiEnumProductsW(i, codeBuf);
                    if (r == 259) break; // ERROR_NO_MORE_ITEMS
                    if (r != 0) break;
                    string code = codeBuf.ToString();
                    if (code.Length > 0) list.Add(code);
                }
            }
            catch { }
            return list;
        }

        public static Info? Find(string code)
        {
            try
            {
                return new Info(
                    code,
                    Get(code, "ProductName"),
                    Get(code, "VersionString"),
                    Get(code, "Publisher"),
                    Get(code, "InstallLocation"),
                    Get(code, "ProductIcon"));
            }
            catch { return null; }
        }

        private static string Get(string code, string attr)
        {
            try
            {
                var sb = new StringBuilder(2048);
                uint len = (uint)sb.Capacity;
                uint r = MsiGetProductInfoW(code, attr, sb, ref len);
                return r == 0 ? sb.ToString().Trim() : "";
            }
            catch { return ""; }
        }
    }

    // ---------- 3) App Paths ----------

    private static void ScanAppPaths(InstalledSoftwareInventory inv)
    {
        foreach (var (hive, view) in new[]
                 {
                     (RegistryHive.LocalMachine, RegistryView.Registry64),
                     (RegistryHive.LocalMachine, RegistryView.Registry32),
                     (RegistryHive.CurrentUser, RegistryView.Registry64),
                     (RegistryHive.CurrentUser, RegistryView.Registry32),
                 })
        {
            try
            {
                using var bk = RegistryKey.OpenBaseKey(hive, view);
                using var ap = bk.OpenSubKey(@"SOFTWARE\Microsoft\Windows\CurrentVersion\App Paths");
                if (ap == null) continue;
                foreach (var sub in ap.GetSubKeyNames())
                {
                    try
                    {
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
        foreach (var (root, source) in roots)
        {
            if (string.IsNullOrEmpty(root) || !Directory.Exists(root)) continue;
            IEnumerable<string> files;
            try
            {
                files = Directory.EnumerateFiles(root, "*.lnk", new EnumerationOptions
                {
                    RecurseSubdirectories = true, IgnoreInaccessible = true, MaxRecursionDepth = 6,
                });
            }
            catch { continue; }
            foreach (var lnk in files)
            {
                try
                {
                    // 只解析文件名和目标 exe 名/别名对得上的快捷方式；几百个 .lnk 逐个走 COM 太慢。
                    if (!AnyStemMatch(RegistryService.NormalizeName(Path.GetFileNameWithoutExtension(lnk)))) continue;
                    string? target = InstallLocator.ResolveShortcut(lnk);
                    if (string.IsNullOrEmpty(target) || !File.Exists(target)) continue;
                    if (!target.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) continue;
                    if (IsSystemExe(target)) continue;
                    if (Path.GetFileName(target).StartsWith("unins", StringComparison.OrdinalIgnoreCase)) continue;
                    if (!seenTargets.Add(target)) continue;
                    inv.Entries.Add(new SoftwareEntry
                    {
                        Name = Path.GetFileNameWithoutExtension(lnk),
                        ExePath = target,
                        InstallDir = SafeDir(target),
                        Source = source,
                    });
                    inv.ShortcutCount++;
                }
                catch { }
            }
        }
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
                string? f = p.MainModule?.FileName;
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
        "windows", "programdata", "users", "$recycle.bin", "system volume information",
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
        var found = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);

        void Record(string path)
        {
            string file = Path.GetFileName(path);
            if (!wanted.Contains(file)) return;
            if (!found.TryGetValue(file, out var list)) found[file] = list = new List<string>();
            if (!list.Contains(path, StringComparer.OrdinalIgnoreCase)) list.Add(path);
        }

        void Walk(string dir, int depth, bool fromDriveRoot)
        {
            if (depth > 2) return;
            try
            {
                foreach (var f in Directory.EnumerateFiles(dir))
                {
                    try { Record(f); } catch { }
                }
                if (depth == 2) return;
                foreach (var d in Directory.EnumerateDirectories(dir))
                {
                    try
                    {
                        var attr = File.GetAttributes(d);
                        if (attr.HasFlag(FileAttributes.ReparsePoint)) continue;
                        string leaf = Path.GetFileName(d).ToLowerInvariant();
                        if (fromDriveRoot && depth == 0 && SkipAtDriveRoot.Contains(leaf)) continue;
                        if (SkipAnyDepth.Contains(leaf)) continue;
                        Walk(d, depth + 1, false);
                    }
                    catch { }
                }
            }
            catch { }
        }

        var visitedRoots = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        try
        {
            foreach (var drv in DriveInfo.GetDrives())
            {
                if (drv.DriveType != DriveType.Fixed || !drv.IsReady) continue;
                string root = drv.RootDirectory.FullName;
                if (visitedRoots.Add(root)) Walk(root, 0, true);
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
            Path.Combine(profile, "Downloads"),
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
                if (visitedRoots.Add(full)) Walk(full, 0, false);
            }
            catch { }
        }

        foreach (var key in found.Keys.ToList())
        {
            found[key] = found[key]
                .Where(p => !p.Contains(@"\AppData\Local\Temp\", StringComparison.OrdinalIgnoreCase))
                .OrderBy(p => p.Length)
                .ThenBy(p => p, StringComparer.OrdinalIgnoreCase)
                .ToList();
        }
        return found;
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