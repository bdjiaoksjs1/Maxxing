using System.Diagnostics;
using System.IO;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Maxxing.Services;

/// <summary>一条“版本证据”：哪个来源、给出什么版本、证据在哪。</summary>
public sealed class VersionFact
{
    public string Version { get; set; } = "";
    public string Kind { get; set; } = "registry"; // hotpatch | manifest | versiondir | mainexe | registry
    public string Label { get; set; } = "";
    public string Detail { get; set; } = "";
    public int Rank { get; set; }
}

public sealed class InstallProbeResult
{
    public string InstallDir { get; set; } = "";
    public string LocatedBy { get; set; } = "";
    public string MainExePath { get; set; } = "";
    public string MainExeName { get; set; } = "";
    public string MainExeVersion { get; set; } = "";
    public DateTime? MainExeWriteTime { get; set; }
    public List<VersionFact> Facts { get; set; } = new();
    public VersionFact? Effective { get; set; }
    /// <summary>安装目录里其它 exe 的版本（"相对路径 = 版本"），用于给最终版本做同源佐证。</summary>
    public List<string> OtherExeFacts { get; set; } = new();
}

/// <summary>
/// 版本溯源：把“这台电脑上这款软件实际是什么版本”从应用自身留下的证据里查清楚，而不是只信注册表。
/// 可信度从高到低：
///   ① 应用热更新状态（如 %APPDATA%\bilibili\resource\.version 与补丁包 app.asar）—— 自更新软件的真实运行版本；
///   ② 应用自带版本清单（manifest.json、app.asar / resources\app\package.json 内 package.json）；
///   ③ 版本目录（versions\5.13.2、v1.1.1.12、8.9.0.13361 等）；
///   ④ 主程序 exe 的文件版本；
///   ⑤ 注册表 DisplayVersion（系统登记，自更新软件里经常滞后）。
/// 应用自身证据（①②③）存在时，取其中最高版本；都没有才退回 exe / 注册表。
/// </summary>
public static class AppVersionProbe
{
    private static readonly Regex VersionFieldRegex = new("\"version\"\\s*:\\s*\"([^\"]{1,40})\"", RegexOptions.Compiled);

    private static readonly string[] ExcludedStemParts =
    {
        "unins", "uninstall", "setup", "update", "updater", "crash", "report", "helper", "proxy",
        "repair", "service", "daemon", "elevate", "watchdog", "bootstrap", "install", "redist"
    };

    public static InstallProbeResult Probe(RegEntry? reg, string displayName, string id)
    {
        var res = new InstallProbeResult();
        var loc = InstallLocator.Locate(reg, displayName, id);
        res.InstallDir = loc.Dir;
        res.LocatedBy = loc.How;

        if (loc.Dir.Length > 0)
        {
            var dir = loc.Dir;
            CollectHotPatch(res, dir, loc);
            CollectManifests(res, dir);
            CollectVersionDirs(res, dir);
            CollectExes(res, dir, loc, displayName, id, reg);
        }

        CollectDotNetRuntimeDirs(res, id, displayName);

        if (reg != null)
        {
            var rv = VersionMath.SanitizeVersion(reg.DisplayVersion);
            if (rv.Length > 0)
                res.Facts.Add(new VersionFact { Version = rv, Kind = "registry", Label = "系统登记（注册表 DisplayVersion）", Detail = reg.KeyPath, Rank = 30 });
        }

        PickEffective(res);
        return res;
    }

    /// <summary>
    /// .NET 运行时（ASP.NET Core / Windows Desktop / .NET Runtime）版本溯源：
    /// 不读 Package Cache 卸载安装包的版本号，而是读取真实运行时共享框架目录 dotnet\shared\&lt;Framework&gt;\&lt;版本&gt; 下已安装的版本。
    /// </summary>
    private static void CollectDotNetRuntimeDirs(InstallProbeResult res, string id, string displayName)
    {
        string il = (id ?? "").ToLowerInvariant();
        string dl = (displayName ?? "").ToLowerInvariant();
        string? folder = null;
        if (il.Contains("aspnetcore") || dl.Contains("asp.net core")) folder = "Microsoft.AspNetCore.App";
        else if (il.Contains("desktopruntime") || dl.Contains("windows desktop runtime")) folder = "Microsoft.WindowsDesktop.App";
        else if (il.StartsWith("microsoft.dotnet.runtime.", StringComparison.OrdinalIgnoreCase) || il.EndsWith(".net.runtime", StringComparison.OrdinalIgnoreCase)
                 || dl.StartsWith(".net runtime") || dl.StartsWith("microsoft .net runtime")) folder = "Microsoft.NETCore.App";
        if (folder == null) return;

        var roots = new[]
        {
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "dotnet", "shared", folder),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86), "dotnet", "shared", folder),
        };
        foreach (var root in roots)
        {
            try
            {
                if (!Directory.Exists(root)) continue;
                foreach (var sub in Directory.GetDirectories(root))
                {
                    string name = Path.GetFileName(sub.TrimEnd('\\'));
                    if (!Version.TryParse(name, out var v)) continue;
                    string norm = $"{v.Major}.{v.Minor}.{Math.Max(0, v.Build)}";
                    res.Facts.Add(new VersionFact
                    {
                        Version = norm,
                        Kind = "versiondir",
                        Label = ".NET 运行时共享框架目录",
                        Detail = sub,
                        Rank = 85,
                    });
                }
            }
            catch { }
        }
    }

    private static bool IsZeroBuildPlaceholder(string v)
    {
        var m = Regex.Match(v ?? "", @"^\s*v?(\d+)\.(\d+)(?:\.(\d+))?(?:\.(\d+))?\s*$", RegexOptions.IgnoreCase);
        if (!m.Success) return false;
        long build = m.Groups[3].Success ? long.Parse(m.Groups[3].Value) : 0;
        long rev = m.Groups[4].Success ? long.Parse(m.Groups[4].Value) : 0;
        return build == 0 && rev == 0 && m.Groups[3].Success; // X.Y.0 / X.Y.0.0
    }

    private static bool HasNonZeroBuild(string v)
    {
        var m = Regex.Match(v ?? "", @"^\s*v?(\d+)\.(\d+)(?:\.(\d+))?(?:\.(\d+))?\s*$", RegexOptions.IgnoreCase);
        if (!m.Success) return false;
        long build = m.Groups[3].Success ? long.Parse(m.Groups[3].Value) : 0;
        long rev = m.Groups[4].Success ? long.Parse(m.Groups[4].Value) : 0;
        return build > 0 || rev > 0;
    }

    private static void PickEffective(InstallProbeResult res)
    {
        int Order(VersionFact f) => f.Kind switch { "hotpatch" => 4, "manifest" => 3, "versiondir" => 2, _ => 0 };
        VersionFact? best = null;
        foreach (var f in res.Facts)
        {
            if (f.Kind != "hotpatch" && f.Kind != "manifest" && f.Kind != "versiondir") continue;
            if (best == null) { best = f; continue; }
            if (VersionMath.TryCompare(f.Version, best.Version, out int c))
            {
                if (c > 0 || (c == 0 && Order(f) > Order(best))) best = f;
            }
        }

        if (best == null)
        {
            var exeFact = res.Facts.FirstOrDefault(f => f.Kind == "mainexe");
            var regFact = res.Facts.FirstOrDefault(f => f.Kind == "registry");
            if (exeFact != null && regFact != null)
            {
                // Orca 类 Electron 壳：exe 文件版本恒为写死的 1.4.0，而 ARP DisplayVersion 是真实补丁版本 1.4.316。
                // 若 exe 是无补丁的 X.Y.0 占位号而 ARP 有具体补丁号，或两者主/次版本线一致（winget 本身按 ARP 版本比对），以注册表为准防死循环。
                if ((IsZeroBuildPlaceholder(exeFact.Version) && HasNonZeroBuild(regFact.Version))
                    || VersionMath.SameMajorMinor(exeFact.Version, regFact.Version))
                    best = regFact;
                else
                    best = exeFact;
            }
            else best = exeFact ?? regFact;
        }
        res.Effective = best;
    }

    // ==================== ① 热更新状态 ====================

    private static void CollectHotPatch(InstallProbeResult res, string dir, LocatedInstall loc)
    {
        var tokens = new List<string>();
        void AddTok(string? s)
        {
            var t = InstallLocator.NormalizeFolder(s);
            if (t.Length >= 3 && !tokens.Contains(t)) tokens.Add(t);
        }
        try { AddTok(Path.GetFileName(dir.TrimEnd('\\'))); } catch { }
        if (!string.IsNullOrEmpty(loc.Exe)) AddTok(Path.GetFileNameWithoutExtension(loc.Exe));

        foreach (var ad in InstallLocator.AppDataDirs)
        {
            string leaf;
            try { leaf = InstallLocator.NormalizeFolder(Path.GetFileName(ad)); } catch { continue; }
            if (!tokens.Contains(leaf)) continue;

            var resDir = Path.Combine(ad, "resource");
            var verFile = Path.Combine(resDir, ".version");
            if (!File.Exists(verFile)) continue;
            var v = VersionMath.SanitizeVersion(ReadSmallText(verFile, 64));
            if (v.Length == 0) continue;

            res.Facts.Add(new VersionFact
            {
                Version = v,
                Kind = "hotpatch",
                Label = "热更新版本状态",
                Detail = verFile,
                Rank = 100,
            });

            try
            {
                foreach (var asar in Directory.GetFiles(resDir, "*.asar", SearchOption.TopDirectoryOnly))
                {
                    if (TryReadAsarPackageVersion(asar, out var av) && VersionMath.SanitizeVersion(av).Length > 0)
                    {
                        res.Facts.Add(new VersionFact
                        {
                            Version = VersionMath.SanitizeVersion(av),
                            Kind = "hotpatch",
                            Label = "热更新补丁包 app.asar",
                            Detail = asar,
                            Rank = 100,
                        });
                    }
                }
            }
            catch { }
        }
    }

    // ==================== ② 应用自带版本清单 ====================

    private static void CollectManifests(InstallProbeResult res, string dir)
    {
        var probes = new (string rel, string label, bool asar)[]
        {
            (@"manifest.json", "应用清单 manifest.json", false),
            (@"app\manifest.json", "应用清单 app\\manifest.json", false),
            (@"resources\app.asar", "应用包 app.asar", true),
            (@"app\resources\app.asar", "应用包 app.asar", true),
            (@"resources\app\package.json", "应用清单 package.json", false),
            (@"app\resources\app\package.json", "应用清单 package.json", false),
        };
        foreach (var (rel, label, asar) in probes)
        {
            string full;
            try { full = Path.Combine(dir, rel); } catch { continue; }
            if (!File.Exists(full)) continue;
            string v;
            if (asar)
            {
                if (!TryReadAsarPackageVersion(full, out v)) continue;
            }
            else
            {
                if (!TryReadJsonVersion(full, out v)) continue;
            }
            v = VersionMath.SanitizeVersion(v);
            if (v.Length == 0) continue;
            res.Facts.Add(new VersionFact { Version = v, Kind = "manifest", Label = label, Detail = full, Rank = 90 });
        }
    }

    // ==================== ③ 版本目录 ====================

    private static void CollectVersionDirs(InstallProbeResult res, string dir)
    {
        void Consider(string sub)
        {
            string folder;
            try { folder = Path.GetFileName(sub.TrimEnd('\\')); } catch { return; }
            var v = VersionMath.ParseVersionFolderName(folder);
            if (v.Length == 0) return;
            if (!HasPayload(sub)) return;
            res.Facts.Add(new VersionFact { Version = v, Kind = "versiondir", Label = $"版本目录 {folder}", Detail = sub, Rank = 80 });
        }
        try
        {
            var vr = Path.Combine(dir, "versions");
            if (Directory.Exists(vr))
                foreach (var d in Directory.GetDirectories(vr)) Consider(d);
            foreach (var d in Directory.GetDirectories(dir)) Consider(d);

            // 应用自己记录的“当前版本”（如 QQ NT：versions\config.json 的 curVersion = 9.9.38-55173，
            // 而不在 versions 里旧版缓存目录的 config 指向的是上一个版本，所以必须读它而不是猜目录）。
            var cfg = Path.Combine(vr, "config.json");
            if (File.Exists(cfg) && TryReadJsonString(cfg, "curVersion", out var cur))
            {
                var cv = VersionMath.ParseVersionFolderName(cur);
                if (cv.Length == 0) cv = VersionMath.SanitizeVersion(cur);
                if (cv.Length > 0)
                    res.Facts.Add(new VersionFact { Version = cv, Kind = "versiondir", Label = "热更新当前版本 versions\\config.json", Detail = cfg, Rank = 85 });
            }
        }
        catch { }
    }

    /// <summary>读取小型 JSON 文件的顶层字符串字段。</summary>
    private static bool TryReadJsonString(string path, string prop, out string value)
    {
        value = "";
        try
        {
            var fi = new FileInfo(path);
            if (!fi.Exists || fi.Length <= 0 || fi.Length > 1_000_000) return false;
            var text = ReadSmallText(path, 1_000_000);
            using var doc = JsonDocument.Parse(text);
            if (doc.RootElement.ValueKind != JsonValueKind.Object) return false;
            if (doc.RootElement.TryGetProperty(prop, out var el) && el.ValueKind == JsonValueKind.String)
            {
                value = (el.GetString() ?? "").Trim();
                return value.Length > 0;
            }
        }
        catch { }
        return false;
    }

    private static bool HasPayload(string d)
    {
        try
        {
            if (Directory.EnumerateFiles(d, "*.exe", SearchOption.TopDirectoryOnly).Any()) return true;
            if (Directory.EnumerateFiles(d, "*.dll", SearchOption.TopDirectoryOnly).Any()) return true;
            return Directory.Exists(Path.Combine(d, "resources"));
        }
        catch { return false; }
    }

    // ==================== ④ 主程序 exe ====================

    private static void CollectExes(InstallProbeResult res, string dir, LocatedInstall loc, string displayName, string id, RegEntry? reg)
    {
        string target = RegistryService.NormalizeName(displayName);
        string idLast = RegistryService.NormalizeName(InstallLocator.IdSegment(id));
        if (idLast.Length < 3) idLast = "";

        var exes = new List<string>();
        void AddDir(string d)
        {
            try { if (Directory.Exists(d)) exes.AddRange(Directory.GetFiles(d, "*.exe", SearchOption.TopDirectoryOnly)); } catch { }
        }
        AddDir(dir);
        AddDir(Path.Combine(dir, "app"));
        AddDir(Path.Combine(dir, "app", "launcher"));
        AddDir(Path.Combine(dir, "launcher"));
        AddDir(Path.Combine(dir, "bin"));
        AddDir(Path.Combine(dir, "program"));
        AddDir(Path.Combine(dir, "program64"));

        string iconExe = "";
        if (reg != null)
        {
            var ic = InstallLocator.ExtractExePath(reg.DisplayIcon);
            if (ic.Length > 0 && ic.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) iconExe = ic;
        }
        if (iconExe.Length > 0 && File.Exists(iconExe) && !exes.Contains(iconExe, StringComparer.OrdinalIgnoreCase)) exes.Add(iconExe);
        if (!string.IsNullOrEmpty(loc.Exe) && File.Exists(loc.Exe) && !exes.Contains(loc.Exe, StringComparer.OrdinalIgnoreCase)) exes.Insert(0, loc.Exe);

        string bestPath = "", bestVer = "";
        int bestScore = 0;
        foreach (var exe in exes.Distinct(StringComparer.OrdinalIgnoreCase))
        {
            if (RegistryService.IsSystemLikeOrCacheDir(exe) || InstallLocator.IsWindowsTree(exe)) continue;
            string name, stemNorm;
            try
            {
                name = Path.GetFileName(exe);
                stemNorm = RegistryService.NormalizeName(Path.GetFileNameWithoutExtension(exe));
            }
            catch { continue; }
            if (stemNorm.Length == 0) continue;

            bool excluded = ExcludedStemParts.Any(x => stemNorm.Contains(x, StringComparison.Ordinal));
            int score = 0;
            if (!excluded)
            {
                if (stemNorm == target) score = 100;
                else if (idLast.Length >= 3 && stemNorm == idLast) score = 96;
                else if (target.Length >= 3 && stemNorm.Length >= 3 && (stemNorm.Contains(target) || target.Contains(stemNorm))) score = 80;
                else if (idLast.Length >= 3 && stemNorm.Length >= 3 && stemNorm.Contains(idLast)) score = 72;
                else if (iconExe.Length > 0 && string.Equals(exe, iconExe, StringComparison.OrdinalIgnoreCase)) score = 62;
            }
            if (score == 0) continue;

            var ver = ReadExeVersion(exe);
            if (ver.Length == 0) continue;

            string rel = exe;
            try { rel = Path.GetRelativePath(dir, exe); } catch { }
            if (score > bestScore)
            {
                if (bestScore > 0 && bestPath.Length > 0) res.OtherExeFacts.Add($"{Path.GetFileName(bestPath)} = {bestVer}");
                bestScore = score; bestPath = exe; bestVer = ver;
            }
            else
            {
                res.OtherExeFacts.Add($"{name} = {ver}");
            }
        }

        if (bestScore >= 60)
        {
            res.MainExePath = bestPath;
            res.MainExeName = Path.GetFileName(bestPath);
            res.MainExeVersion = bestVer;
            try { res.MainExeWriteTime = File.GetLastWriteTime(bestPath); } catch { }
            res.Facts.Add(new VersionFact { Version = bestVer, Kind = "mainexe", Label = $"主程序文件 {res.MainExeName}", Detail = bestPath, Rank = 70 });
        }
    }

    public static string ReadExeVersion(string exePath)
    {
        try
        {
            var vi = FileVersionInfo.GetVersionInfo(exePath);
            if (vi == null) return "";
            var v = PortableDetector.ReadBestVersionString(vi);
            return VersionMath.SanitizeVersion(v);
        }
        catch { return ""; }
    }

    // ==================== 读取工具 ====================

    private static string ReadSmallText(string path, int max)
    {
        try
        {
            using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            var len = (int)Math.Min(Math.Min(fs.Length, max), max);
            var buf = new byte[len];
            int n = fs.Read(buf, 0, len);
            return Encoding.UTF8.GetString(buf, 0, n).Trim('\uFEFF', '\r', '\n', ' ', '\t');
        }
        catch { return ""; }
    }

    /// <summary>读取 JSON 文件顶层的 version 字段（用于 manifest.json / package.json）。</summary>
    public static bool TryReadJsonVersion(string path, out string version)
    {
        version = "";
        try
        {
            var fi = new FileInfo(path);
            if (!fi.Exists || fi.Length <= 0 || fi.Length > 4_000_000) return false;
            using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using var doc = JsonDocument.Parse(fs);
            if (doc.RootElement.ValueKind != JsonValueKind.Object) return false;
            if (doc.RootElement.TryGetProperty("version", out var v) && v.ValueKind == JsonValueKind.String)
            {
                version = (v.GetString() ?? "").Trim();
                return version.Length > 0;
            }
        }
        catch { }
        return false;
    }

    /// <summary>
    /// 读取 Electron asar 包内 package.json 的 version 字段。
    /// asar 结构：16 字节头（前 4 字节=4，后 4 字节=JSON 长度 d），随后 d 字节的头部 JSON，
    /// 其后是文件数据区；package.json 的 offset 相对于数据区起点。这里直接在数据区窗口里正则提取 "version"。
    /// </summary>
    public static bool TryReadAsarPackageVersion(string asarPath, out string version)
    {
        version = "";
        try
        {
            using var fs = new FileStream(asarPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            if (fs.Length < 32) return false;
            var head = new byte[16];
            fs.ReadExactly(head);
            uint a = BitConverter.ToUInt32(head, 0);
            uint d = BitConverter.ToUInt32(head, 12);
            if (a != 4 || d == 0 || d > 96u * 1024 * 1024 || 16 + (long)d > fs.Length) return false;
            var headerBytes = new byte[d];
            fs.ReadExactly(headerBytes);
            using var hd = JsonDocument.Parse(headerBytes);
            if (hd.RootElement.ValueKind != JsonValueKind.Object) return false;
            if (!hd.RootElement.TryGetProperty("files", out var files) || files.ValueKind != JsonValueKind.Object) return false;
            if (!files.TryGetProperty("package.json", out var pkg) || pkg.ValueKind != JsonValueKind.Object) return false;
            if (!pkg.TryGetProperty("offset", out var offEl) || !pkg.TryGetProperty("size", out var sizeEl)) return false;

            long off;
            if (offEl.ValueKind == JsonValueKind.String) { if (!long.TryParse(offEl.GetString(), out off)) return false; }
            else if (offEl.ValueKind == JsonValueKind.Number) { off = offEl.GetInt64(); }
            else return false;
            long size = sizeEl.ValueKind == JsonValueKind.Number ? sizeEl.GetInt64() : -1;
            if (off < 0 || size <= 0 || size > 5_000_000) return false;

            long dataPos = 16 + (long)d + off;
            if (dataPos <= 0 || dataPos + Math.Min(size + 8, 5_000_000) > fs.Length) return false;
            var buf = new byte[Math.Min(size + 8, 5_000_000)];
            fs.Position = dataPos;
            int n = fs.Read(buf, 0, buf.Length);
            if (n <= 0) return false;
            var text = Encoding.UTF8.GetString(buf, 0, n);
            var m = VersionFieldRegex.Match(text);
            if (!m.Success) return false;
            version = m.Groups[1].Value.Trim();
            return version.Length > 0;
        }
        catch { return false; }
    }
}