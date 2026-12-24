using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using Microsoft.Win32;

namespace Maxxing.Services;

public class RegEntry
{
    public string Hive { get; set; } = "";        // HKLM / HKCU
    public string KeyPath { get; set; } = "";     // 完整物理路径（含显式 WOW6432Node），可直接以 Registry64 视图精确打开
    public string DisplayName { get; set; } = "";
    public string DisplayVersion { get; set; } = "";
    public string Publisher { get; set; } = "";
    public string InstallLocation { get; set; } = "";
    public string UninstallString { get; set; } = "";
    public string DisplayIcon { get; set; } = "";
    public string SubName { get; set; } = "";     // 卸载子键名（如 KeyShot、{GUID}）
    public string KeyName => SubName;
    public string NormName { get; set; } = "";

    public string QuietUninstallString { get; set; } = "";
    public string EffectiveUninstallString => !string.IsNullOrWhiteSpace(UninstallString) ? UninstallString : QuietUninstallString;
    public string WindowsInstaller { get; set; } = "";
    public string WinGetInstallerType { get; set; } = "";
    public string WinGetPackageIdentifier { get; set; } = "";
    public string ProductCode { get; set; } = "";       // MSI 产品 GUID（大括号大写）
    public bool IsMsi { get; set; }
    public bool IsMsiAlive { get; set; } = true;        // IsMsi 时：ProductCode 必须存在于本机 MsiEnumProducts 产品库
    public string MsiVersion { get; set; } = "";
    public string MsiInstallLocation { get; set; } = "";
    public string MsiIcon { get; set; } = "";
    public string UninstallerExe { get; set; } = "";
    public bool UninstallerExists { get; set; }

    public bool IsWingetPortable { get; set; }
    /// <summary>有效安装登记（非僵尸）：MSI 以产品库为准；非 MSI 卸载器 exe 必须真实存在（对齐 BCUninstaller CheckIsValid）。</summary>
    public bool HasValidInstallRegistration { get; set; }
    /// <summary>传统正式安装版（有效 ARP/MSI 且非 winget portable 托管）。</summary>
    public bool IsTraditionalInstalled => HasValidInstallRegistration && !IsWingetPortable;

    /// <summary>该 ARP 的安装/程序相关目录提示（仅包含真实存在的非系统盘根目录）。</summary>
    public List<string> LocationHints { get; set; } = new();
}

public static class RegistryService
{
    private static readonly Regex GuidKeyRegex = new(@"^\{[0-9A-Fa-f]{8}-[0-9A-Fa-f]{4}-[0-9A-Fa-f]{4}-[0-9A-Fa-f]{4}-[0-9A-Fa-f]{12}\}$", RegexOptions.Compiled);
    private static readonly Regex ExeInCommandRegex = new(@"^""([^""]+)""|^(.*?\.exe)\b", RegexOptions.Compiled | RegexOptions.IgnoreCase);

    public static List<RegEntry> EnumerateInstalled()
    {
        // 统一用 RegistryView.Registry64 打开 4 个“物理上互不相同”的卸载键：
        // .NET 的 RegistryKey.Name 在 Registry32 视图下不会带 WOW6432Node，容易误判重复并导致 ArpRepairService 以 Registry64 写错键；
        // 显式写物理路径则 KeyPath 一定对应真实物理键。
        var locations = new (RegistryHive Hive, string HiveLabel, string Path)[]
        {
            (RegistryHive.LocalMachine, "HKLM", @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall"),
            (RegistryHive.LocalMachine, "HKLM", @"SOFTWARE\WOW6432Node\Microsoft\Windows\CurrentVersion\Uninstall"),
            (RegistryHive.CurrentUser, "HKCU", @"Software\Microsoft\Windows\CurrentVersion\Uninstall"),
            (RegistryHive.CurrentUser, "HKCU", @"Software\WOW6432Node\Microsoft\Windows\CurrentVersion\Uninstall"),
        };

        var msiCodes = MsiProductIndex.EnumerateCodes();
        var list = new List<RegEntry>();
        var seenPhysical = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var (hive, label, relPath) in locations)
        {
            try
            {
                using var baseKey = RegistryKey.OpenBaseKey(hive, RegistryView.Registry64);
                using var uninstallKey = baseKey.OpenSubKey(relPath);
                if (uninstallKey == null) continue;

                foreach (var subName in uninstallKey.GetSubKeyNames())
                {
                    string physicalId = $"{label}|{relPath}|{subName}".ToLowerInvariant();
                    if (!seenPhysical.Add(physicalId)) continue;

                    try
                    {
                        using var k = uninstallKey.OpenSubKey(subName);
                        if (k == null) continue;

                        int sysComp = ToInt(k.GetValue("SystemComponent"));
                        if (sysComp == 1) continue;
                        string parentKeyName = (k.GetValue("ParentKeyName") as string) ?? "";
                        if (!string.IsNullOrWhiteSpace(parentKeyName)) continue; // 补丁的子更新项
                        string releaseType = (k.GetValue("ReleaseType") as string) ?? "";
                        if (releaseType.Contains("Update", StringComparison.OrdinalIgnoreCase) || releaseType.Contains("Hotfix", StringComparison.OrdinalIgnoreCase)) continue;
                        if (Regex.IsMatch(subName, @"^KB\d+$", RegexOptions.IgnoreCase)) continue;

                        string dn = (k.GetValue("DisplayName") as string ?? "").Trim();
                        string uninst = (k.GetValue("UninstallString") as string ?? "").Trim();
                        string quietUninst = (k.GetValue("QuietUninstallString") as string ?? "").Trim();
                        string installLoc = (k.GetValue("InstallLocation") as string ?? "").Trim();
                        string pub = (k.GetValue("Publisher") as string ?? "").Trim();
                        string icon = (k.GetValue("DisplayIcon") as string ?? "").Trim();

                        // 借鉴 BCUninstaller：DisplayName 为空不直接丢（有卸载串/发布者/安装位置的仍保留），但也不能全是垃圾空键
                        if (string.IsNullOrEmpty(dn))
                        {
                            if (string.IsNullOrEmpty(uninst) && string.IsNullOrEmpty(quietUninst)) continue;
                            if (installLoc.Length > 3)
                            {
                                try { dn = Path.GetFileName(installLoc.TrimEnd('\\')); } catch { }
                            }
                            if (string.IsNullOrEmpty(dn) && !GuidKeyRegex.IsMatch(subName)) dn = subName;
                            if (string.IsNullOrEmpty(dn)) continue;
                        }

                        string effUninst = !string.IsNullOrEmpty(uninst) ? uninst : quietUninst;
                        string winInst = k.GetValue("WindowsInstaller")?.ToString() ?? "";
                        string wgType = (k.GetValue("WinGetInstallerType") as string ?? "").Trim();
                        string wgId = (k.GetValue("WinGetPackageIdentifier") as string ?? "").Trim();

                        bool isMsi = IsMsiRegistration(winInst, effUninst, quietUninst, subName, msiCodes);

                        string productCode = isMsi && GuidKeyRegex.IsMatch(subName) ? subName.ToUpperInvariant() : (isMsi ? MsiProductIndex.ExtractGuid(effUninst) : "");
                        if (isMsi && productCode.Length == 0) productCode = MsiProductIndex.ExtractGuid(quietUninst);
                        bool isMsiAlive = !isMsi || (productCode.Length > 0 && msiCodes.Contains(productCode));

                        string msiVer = "", msiLoc = "", msiIcon = "", msiPub = "";
                        if (isMsi && isMsiAlive && productCode.Length > 0)
                        {
                            var mi = MsiProductIndex.Find(productCode);
                            if (mi != null)
                            {
                                msiVer = mi.Version;
                                msiLoc = CleanRawDir(mi.Location);
                                msiIcon = CleanIconPath(mi.Icon);
                                msiPub = mi.Publisher;
                                if (string.IsNullOrEmpty(icon) && msiIcon.Length > 0) icon = msiIcon;
                            }
                        }

                        string dispVer = (k.GetValue("DisplayVersion") as string ?? "").Trim();
                        if (string.IsNullOrEmpty(dispVer) && isMsi && isMsiAlive && msiVer.Length > 0) dispVer = msiVer;
                        if (string.IsNullOrEmpty(installLoc) && msiLoc.Length > 0) installLoc = msiLoc;
                        if (string.IsNullOrEmpty(pub) && msiPub.Length > 0) pub = msiPub;

                        // 提取卸载器可执行文件（排除 msiexec / rundll32 / cmd / powershell 等系统宿主）
                        string uninstallerExe = ExtractUninstallerExe(effUninst);
                        bool uninstallerExists = uninstallerExe.Length > 0 && SafeFileExists(uninstallerExe);

                        bool isWgPortable = wgType.Equals("portable", StringComparison.OrdinalIgnoreCase)
                            || effUninst.Contains("winget uninstall", StringComparison.OrdinalIgnoreCase);

                        bool validReg;
                        if (isMsi) validReg = isMsiAlive;
                        else if (uninstallerExe.Length > 0) validReg = uninstallerExists;
                        else if (effUninst.Length > 0) validReg = SafeDirExists(installLoc) || SafeFileExists(CleanIconPath(icon)) || IsSystemRunnerCommand(effUninst);
                        else validReg = SafeDirExists(installLoc);

                        var hints = BuildLocationHints(installLoc, effUninst, icon, msiLoc, msiIcon);

                        list.Add(new RegEntry
                        {
                            Hive = label,
                            KeyPath = $"{label}\\{relPath}\\{subName}",
                            DisplayName = dn,
                            DisplayVersion = dispVer,
                            Publisher = pub,
                            InstallLocation = installLoc,
                            UninstallString = uninst,
                            QuietUninstallString = quietUninst,
                            DisplayIcon = icon,
                            SubName = subName,
                            NormName = NormalizeName(dn),
                            WindowsInstaller = winInst,
                            WinGetInstallerType = wgType,
                            WinGetPackageIdentifier = wgId,
                            ProductCode = productCode,
                            IsMsi = isMsi,
                            IsMsiAlive = isMsiAlive,
                            MsiVersion = msiVer,
                            MsiInstallLocation = msiLoc,
                            MsiIcon = msiIcon,
                            UninstallerExe = uninstallerExe,
                            UninstallerExists = uninstallerExists,
                            IsWingetPortable = isWgPortable,
                            HasValidInstallRegistration = validReg,
                            LocationHints = hints,
                        });
                    }
                    catch { }
                }
            }
            catch { }
        }
        return list;
    }

    private static int ToInt(object? v)
    {
        if (v == null) return 0;
        if (v is int i) return i;
        if (int.TryParse(v.ToString(), out int p)) return p;
        return 0;
    }

    /// <summary>
    /// 严格判定一条 ARP 卸载登记是否属于 MSI 安装：
    /// 1) 若 UninstallString 指向具体厂商自有卸载器 exe（如 VC_redist.x86.exe、aspnetcore-runtime-x.x-win-x64.exe、EpicGamesLauncherSetup.exe），
    ///    即使子键名是 GUID 也绝不是 MSI（Burn Bundle / 自定义引导包），不能拿去 MsiEnumProducts 查不到就当成僵尸。
    /// 2) 否则（卸载串为 msiexec 或未指向具体 exe）满足 WindowsInstaller=1、卸载串含 msiexec、或 GUID 子键真实存在于 MSI 产品库之一即为 MSI。
    /// </summary>
    public static bool IsMsiRegistration(string? windowsInstaller, string? uninstallString, string? quietUninstallString, string? subName, ISet<string> msiProductCodes)
    {
        string effUninst = !string.IsNullOrWhiteSpace(uninstallString) ? uninstallString! : (quietUninstallString ?? "");
        if (ExtractUninstallerExe(effUninst).Length > 0) return false;
        if (windowsInstaller == "1") return true;
        if (effUninst.Contains("msiexec", StringComparison.OrdinalIgnoreCase)) return true;
        if (!string.IsNullOrWhiteSpace(subName) && GuidKeyRegex.IsMatch(subName) && msiProductCodes.Contains(subName.ToUpperInvariant())) return true;
        return false;
    }

    public static string CleanIconPath(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return "";
        string s = raw.Trim().Trim('"');
        if (s.StartsWith("\"")) s = s.Trim('"');
        s = Regex.Replace(s, @",\s*-?\d+$", "").Trim().Trim('"');
        try { s = Environment.ExpandEnvironmentVariables(s); } catch { }
        return s;
    }

    private static string CleanRawDir(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return "";
        string s = Environment.ExpandEnvironmentVariables(raw.Trim().Trim('"'));
        if (s.Length > 3) s = s.TrimEnd('\\');
        return s;
    }

    private static string ExtractUninstallerExe(string? uninst)
    {
        if (string.IsNullOrWhiteSpace(uninst)) return "";
        string s = uninst.Trim();
        var m = ExeInCommandRegex.Match(s);
        if (!m.Success) return "";
        string path = m.Groups[1].Success ? m.Groups[1].Value : m.Groups[2].Value;
        path = path.Trim();
        try { path = Environment.ExpandEnvironmentVariables(path); } catch { }
        if (path.Length == 0) return "";
        string file = "";
        try { file = Path.GetFileName(path); } catch { }
        if (file.Equals("msiexec.exe", StringComparison.OrdinalIgnoreCase)
            || file.Equals("rundll32.exe", StringComparison.OrdinalIgnoreCase)
            || file.Equals("cmd.exe", StringComparison.OrdinalIgnoreCase)
            || file.Equals("powershell.exe", StringComparison.OrdinalIgnoreCase)
            || file.Equals("pwsh.exe", StringComparison.OrdinalIgnoreCase)
            || file.Equals("wscript.exe", StringComparison.OrdinalIgnoreCase)
            || file.Equals("cscript.exe", StringComparison.OrdinalIgnoreCase)
            || file.Equals("mshta.exe", StringComparison.OrdinalIgnoreCase)
            || file.Equals("regsvr32.exe", StringComparison.OrdinalIgnoreCase))
            return "";
        try { return Path.IsPathRooted(path) ? path : ""; } catch { return ""; }
    }

    private static bool IsSystemRunnerCommand(string cmd)
    {
        string c = cmd.TrimStart().ToLowerInvariant();
        return c.StartsWith("msiexec") || c.StartsWith("rundll32") || c.StartsWith("cmd ") || c.StartsWith("cmd.exe")
            || c.StartsWith("powershell") || c.StartsWith("wscript") || c.StartsWith("cscript") || c.StartsWith("\"");
    }

    private static bool SafeFileExists(string? p)
    {
        try { return !string.IsNullOrWhiteSpace(p) && Path.IsPathRooted(p) && File.Exists(p); } catch { return false; }
    }

    private static bool SafeDirExists(string? p)
    {
        try
        {
            if (string.IsNullOrWhiteSpace(p) || !Path.IsPathRooted(p)) return false;
            string clean = CleanIconPath(p); // 兼容 ARP InstallLocation 被误填成 exe 路径的情况
            if (clean.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) return SafeDirExists(Path.GetDirectoryName(clean));
            return Directory.Exists(p);
        }
        catch { return false; }
    }

    /// <summary>
    /// 构建安装位置线索目录（严格剔除系统宿主目录 System32 / Package Cache / Windows 根，防把卸载器系统路径当安装目录）。
    /// </summary>
    private static List<string> BuildLocationHints(string installLoc, string uninst, string icon, string msiLoc, string msiIcon)
    {
        var res = new List<string>();
        void AddDir(string? dir)
        {
            if (string.IsNullOrWhiteSpace(dir)) return;
            try
            {
                string d = dir.Trim().Trim('"').TrimEnd('\\');
                if (d.Length <= 3) return; // 盘根不作为子目录覆盖依据
                if (!Path.IsPathRooted(d) || !d.Contains(':')) return;
                if (IsSystemLikeOrCacheDir(d)) return;
                if (!Directory.Exists(d)) return;
                string real = PortableRules.ResolveRealPath(d);
                foreach (var x in new[] { d, real })
                {
                    if (!string.IsNullOrEmpty(x) && !res.Contains(x, StringComparer.OrdinalIgnoreCase)) res.Add(x);
                }
            }
            catch { }
        }

        AddDir(installLoc);
        AddDir(msiLoc);
        foreach (var raw in new[] { uninst, icon, msiIcon })
        {
            if (string.IsNullOrWhiteSpace(raw)) continue;
            string p = CleanIconPath(raw);
            string exePath = p;
            if (raw == uninst)
            {
                var m = ExeInCommandRegex.Match(p);
                if (m.Success) exePath = m.Groups[1].Success ? m.Groups[1].Value : m.Groups[2].Value;
            }
            if (!SafeFileExists(exePath)) continue;
            if (!exePath.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) continue; // .dll/.ico 图标不推安装目录
            if (IsSystemLikeOrCacheDir(exePath)) continue;
            try { AddDir(Path.GetDirectoryName(exePath)); } catch { }
        }
        return res;
    }

    /// <summary>是否为 System32 / Windows Installer / WinSxS / Package Cache 等非软件安装根目录（含子树）。</summary>
    public static bool IsSystemLikeOrCacheDir(string? path)
    {
        if (string.IsNullOrWhiteSpace(path)) return true;
        string d;
        try { d = Path.GetFullPath(path.Trim().Trim('"')).TrimEnd('\\').ToLowerInvariant(); }
        catch { d = path.Trim().TrimEnd('\\').ToLowerInvariant(); }
        if (d.Length <= 3) return false; // 盘根本身由 IsSystemLikeDir 等另行判断
        string win = (Environment.GetFolderPath(Environment.SpecialFolder.Windows) ?? @"C:\Windows").TrimEnd('\\').ToLowerInvariant();
        string pd = (Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData) ?? @"C:\ProgramData").TrimEnd('\\').ToLowerInvariant();

        if (d == win || d.StartsWith(win + "\\system32") || d.StartsWith(win + "\\syswow64")
            || d.StartsWith(win + "\\installer") || d.StartsWith(win + "\\winsxs") || d.StartsWith(win + "\\servicing"))
            return true;
        string pkgCache = pd + @"\package cache";
        if (d == pkgCache || d.StartsWith(pkgCache + "\\")) return true;
        if (d.Contains(@"\package cache\", StringComparison.Ordinal)) return true;
        return false;
    }

    public static string NormalizeName(string? s)
    {
        if (string.IsNullOrWhiteSpace(s)) return "";
        var t = s.ToLowerInvariant();
        t = Regex.Replace(t, @"[\(（\[【<].*?[\)）\]】>]", " ");
        t = Regex.Replace(t, @"(版本|version|ver\.?)", " ");
        t = Regex.Replace(t, @"\d+(\.\d+)+", " ");
        t = Regex.Replace(t, @"(?<![a-z])v(?=\s*\d)", " ");
        t = Regex.Replace(t, @"\d+", " ");
        var sb = new System.Text.StringBuilder();
        foreach (var ch in t) if (char.IsLetterOrDigit(ch)) sb.Append(ch);
        return sb.ToString();
    }

    /// <summary>
    /// 产品身份规范化（与 NormalizeName 区分）：保留产品名中的关键独立数字（如 7-Zip 的 7、360），
    /// 去掉括号与形如 x.y(.z) 的版本号，用于严格「同名正式安装」身份比对（避免 Figma 与 Figma Agent 误撞）。
    /// </summary>
    public static string NormalizeIdentity(string? s)
    {
        if (string.IsNullOrWhiteSpace(s)) return "";
        string t = s.ToLowerInvariant().Trim();
        t = Regex.Replace(t, @"\([^)]*\)", " ");
        t = Regex.Replace(t, @"\bv?\d+\.\d+(?:\.\d+){0,3}\b", " "); // 去掉点分版本号
        t = Regex.Replace(t, @"\b20\d{2}\s*年", " ");
        t = Regex.Replace(t, @"\b(?:edition|版本|简体中文版|中文版)\b", " ");
        t = Regex.Replace(t, @"[^a-z0-9一-龥]+", "");
        return t;
    }

    public static string IdentityArch(string? nameOrId)
    {
        if (string.IsNullOrWhiteSpace(nameOrId)) return "";
        string s = nameOrId.ToLowerInvariant();
        bool x86 = s.Contains("x86") || s.Contains("(x86)") || s.EndsWith(".x86") || s.Contains("win32");
        bool x64 = s.Contains("x64") || s.Contains("(x64)") || s.EndsWith(".x64") || s.Contains("win64") || s.Contains("x86_64") || s.Contains("amd64");
        if (x86 && !x64) return "x86";
        if (x64 && !x86) return "x64";
        return "";
    }

    public static RegEntry? Match(string name, string id, string version, IReadOnlyList<RegEntry> entries)
    {
        // 1) ARP\Machine\X64\<key> 或 ARP\User\X64\<key>：winget 的 ARP 来源 ID 直接精确指向物理卸载子键 + 作用域
        if (!string.IsNullOrEmpty(id) && id.StartsWith("ARP\\", StringComparison.OrdinalIgnoreCase))
        {
            string[] parts = id.Split('\\');
            string keyName = parts.Length > 0 ? parts[^1] : "";
            string scope = parts.Length > 1 ? parts[1] : "";
            if (keyName.Length > 0)
            {
                var exact = entries.Where(e =>
                    e.SubName.Equals(keyName, StringComparison.OrdinalIgnoreCase)
                    && (scope.Length == 0
                        || (scope.Equals("User", StringComparison.OrdinalIgnoreCase) && e.Hive == "HKCU")
                        || (scope.Equals("Machine", StringComparison.OrdinalIgnoreCase) && e.Hive == "HKLM")))
                    .OrderByDescending(e => e.HasValidInstallRegistration ? 1 : 0)
                    .ThenByDescending(e => PortableRules.VersionEquals(e.DisplayVersion, version) ? 1 : 0)
                    .FirstOrDefault();
                if (exact != null) return exact;
            }
        }

        // 2) 非 ARP ID：名称 / ID 末段匹配 + 架构一致约束 + 有效安装优先，避免错配 x86/x64 与相近名称软件
        string target = NormalizeName(name);
        string idLast = NormalizeName(IdSegment(id));
        string targetArch = IdentityArch(id + " " + name);
        RegEntry? best = null;
        int bestScore = 0;

        foreach (var e in entries)
        {
            string entryArch = IdentityArch(e.DisplayName);
            if (targetArch.Length > 0 && entryArch.Length > 0 && targetArch != entryArch)
                continue; // x86 更新绝不配给 x64 卸载项，反之亦然

            int score = 0;
            bool exactName = target.Length >= 2 && e.NormName == target;
            bool exactId = idLast.Length >= 4 && e.NormName == idLast;

            if (exactName) score = 100;
            else if (exactId) score = 92;
            else if (target.Length >= 5)
            {
                // 互为前缀只在长度接近时给基础分，且必须叠加版本相符才能达到 90 阈值，杜绝同名系不同产品误配
                bool prefix = e.NormName.StartsWith(target, StringComparison.Ordinal) || target.StartsWith(e.NormName, StringComparison.Ordinal);
                int diff = Math.Abs(e.NormName.Length - target.Length);
                if (prefix && diff <= 10) score = 62;
            }

            if (score == 0) continue;

            if (version.Length > 0 && e.DisplayVersion.Length > 0)
            {
                bool verEq = e.DisplayVersion.Equals(version, StringComparison.OrdinalIgnoreCase)
                    || PortableRules.VersionEquals(e.DisplayVersion, version);
                if (verEq) score += 30;
                else if (!exactName && !exactId) score -= 5;
            }
            if (e.HasValidInstallRegistration) score += 6;

            if (score > bestScore)
            {
                bestScore = score;
                best = e;
            }
        }

        return bestScore >= 90 ? best : null;
    }

    private static string IdSegment(string id)
    {
        if (string.IsNullOrWhiteSpace(id)) return "";
        int slash = id.LastIndexOf('\\');
        string s = slash >= 0 ? id.Substring(slash + 1) : id;
        var parts = s.Split('.');
        if (parts.Length == 0) return s;
        // 形如 Publisher.AppName：取最后一段产品段
        return parts[^1];
    }
}
