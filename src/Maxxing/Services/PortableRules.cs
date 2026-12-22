using System.IO;
using System.Text.RegularExpressions;

namespace Maxxing.Services;

/// <summary>绿色版判定的纯函数规则（可单元测试，不碰磁盘）。</summary>
public static class PortableRules
{
    private static readonly string[] SystemRoots =
    {
        @"\windows", @"\program files", @"\program files (x86)", @"\programdata", @"\users",
        @"\$recycle.bin", @"\system volume information", @"\recovery", @"\perflogs", @"\windowsapps",
        @"\appdata\", @"\node_modules\", @"\.git\", @"\temp\", @"\tmp\",
    };

    /// <summary>目录是否属于系统 / 标准安装位置（这些位置里的程序不算绿色版）。</summary>
    public static bool IsSystemLikeDir(string? dir)
    {
        if (string.IsNullOrWhiteSpace(dir)) return true;
        var d = dir.Trim().TrimEnd('\\').ToLowerInvariant();
        if (d.Length <= 3) return true; // 盘符根目录
        if (!Regex.IsMatch(d, @"^[a-z]:\\")) return true;
        // 许可证服务器 / 授权服务目录不算绿色版软件
        if (Regex.IsMatch(d, @"\\[^\\]*licen[cs]e[^\\]*(\\|$)")) return true;
        foreach (var root in SystemRoots)
        {
            if (root.EndsWith("\\"))
            {
                if (d.Contains(root)) return true;
            }
            else
            {
                if (d == root.Substring(1) || d.EndsWith(root) || d.Contains(root + "\\")) return true;
            }
        }
        return false;
    }

    private static readonly Regex BadExe = new(
        @"(^install|^uninst|unins|uninstall|卸载|安装|修复|repair|setup|installer|set-?up|install[-_ ]|[-_ ]install|update|upgrader?|upgrade|升级|更新|crash|report|helper|proxy|daemon|watchdog|elevate|bootstrap|redist|vcredist|telemetry|^vc_|dotnet|dxsetup|directx|^lmgrd|^ugslmd|^lmutil|^sh\.exe$|^7z|^rar|^zip|^python|^node\.exe$|^git-|^ffmpeg|^ffprobe|^qtwebengineprocess|^chrome_proxy|^notification_helper|^elevation_service|^old_|download|下载|备份|backup|服务|service|svchost|detector|syncupgrade|注册机|补丁|破解|替换文件|patch|crack|keygen|trainer)",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    /// <summary>可执行文件名是否像安装器 / 卸载器 / 后台辅助组件，而非主程序。</summary>
    public static bool IsBadExeName(string? fileName)
    {
        if (string.IsNullOrWhiteSpace(fileName)) return true;
        var name = Path.GetFileName(fileName).Trim();
        if (BadExe.IsMatch(name)) return true;
        var stem = Path.GetFileNameWithoutExtension(name);
        // 文件名里带 “1.2.3” 这类版本号的通常是安装包（如 xxx-windows-2.3.45.exe）
        if (Regex.IsMatch(stem, @"\d+\.\d+")) return true;
        return false;
    }

    private static readonly Regex BadProduct = new(
        @"(installer|uninstall|updater|update|setup|licen[cs]ing|licen[cs]e|daemon|redistributable|runtime|driver|microsoft®? windows|windows®? operating system|crash|helper|telemetry|service|服务|syncupgrade|注册机|补丁|破解|patch|crack|keygen)",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    public static bool IsBadProductName(string? name)
    {
        if (string.IsNullOrWhiteSpace(name)) return false;
        return BadProduct.IsMatch(name);
    }

    public static bool HasUninstallerName(string? fileName)
    {
        if (string.IsNullOrWhiteSpace(fileName)) return false;
        var n = Path.GetFileName(fileName);
        return Regex.IsMatch(n, @"(unins|uninstall|卸载|uninst)", RegexOptions.IgnoreCase);
    }

    /// <summary>归一化名称（去掉版本数字、括号、空格、标点），用于和卸载注册表 / winget 名称比对。</summary>
    public static string NormName(string? s)
    {
        var n = RegistryService.NormalizeName(s);
        // “WizTree v4.34” 这类写法：数字先被剥掉后残留的孤立 “v” 也去掉
        if (n.EndsWith("v", StringComparison.Ordinal) && !string.IsNullOrEmpty(s) && Regex.IsMatch(s, @"(^|[\s\-_])v\s*\d", RegexOptions.IgnoreCase))
            n = n[..^1];
        return n;
    }

    /// <summary>
    /// 保守的名称匹配：归一化后完全相等才算命中。
    /// RegistryService.NormalizeName 会把版本号、括号、空格、标点都剥掉，因此
    /// “Antigravity 2.41.3” → antigravity（命中 Antigravity），而 “Figma Agent” → figmaagent（不命中 Figma）。
    /// </summary>
    public static bool NameMatches(string? registeredName, IEnumerable<string> candidateTokens)
    {
        var reg = NormName(registeredName);
        if (reg.Length < 2) return false;
        foreach (var raw in candidateTokens)
        {
            var t = NormName(raw);
            if (t.Length < 2) continue;
            if (reg == t) return true;
        }
        return false;
    }

    /// <summary>目录是否被某条卸载注册表记录指向（等于、位于其下、或是其上级）。</summary>
    public static bool DirCoveredBy(string dir, IEnumerable<string> arpDirs)
    {
        if (string.IsNullOrWhiteSpace(dir)) return false;
        var d = dir.Trim().TrimEnd('\\').ToLowerInvariant();
        foreach (var a0 in arpDirs)
        {
            var a = a0.Trim().TrimEnd('\\').ToLowerInvariant();
            if (a.Length <= 3) continue;
            if (d == a || d.StartsWith(a + "\\") || a.StartsWith(d + "\\")) return true;
        }
        return false;
    }

    public static string FormatSize(long bytes)
    {
        if (bytes <= 0) return "";
        double mb = bytes / 1048576.0;
        if (mb >= 1024) return $"{mb / 1024:0.00} GB";
        if (mb >= 1) return $"{mb:0.0} MB";
        return $"{bytes / 1024.0:0} KB";
    }

    public static bool HasPortableMarker(string? dirName, bool singleExeDir, bool hasLocalConfig)
    {
        if (singleExeDir || hasLocalConfig) return true;
        if (string.IsNullOrWhiteSpace(dirName)) return false;
        return Regex.IsMatch(dirName, @"(portable|green|绿色|便携)", RegexOptions.IgnoreCase);
    }

    /// <summary>启动器 / 引导 exe 的名字特征（如 SimpleMindPortable.exe），本身很小但能指向后面的主程序。</summary>
    public static bool IsLauncherName(string? fileName)
    {
        if (string.IsNullOrWhiteSpace(fileName)) return false;
        return Regex.IsMatch(Path.GetFileName(fileName), @"(portable|launcher|launch|start|run|引导|启动)", RegexOptions.IgnoreCase);
    }

    /// <summary>比较两个版本号：4.5.0 / 4.5.0.0 / v4.5.0.0 视为相同；非数字版本退回字符串相等。</summary>
    public static bool VersionEquals(string? a, string? b)
    {
        string na = (a ?? "").Trim().TrimStart('v', 'V').Trim();
        string nb = (b ?? "").Trim().TrimStart('v', 'V').Trim();
        if (na.Length == 0 || nb.Length == 0) return false;
        static string Cut(string s)
        {
            var m = Regex.Match(s, @"^\d+(\.\d+){0,3}");
            return m.Success ? m.Value : "";
        }
        string ca = Cut(na), cb = Cut(nb);
        if (ca.Length > 0 && cb.Length > 0
            && Version.TryParse(ca, out var va) && Version.TryParse(cb, out var vb))
        {
            return new Version(va.Major, va.Minor, Math.Max(0, va.Build), Math.Max(0, va.Revision))
                .Equals(new Version(vb.Major, vb.Minor, Math.Max(0, vb.Build), Math.Max(0, vb.Revision)));
        }
        return string.Equals(na, nb, StringComparison.OrdinalIgnoreCase);
    }

    private static readonly Regex StandardInstall = new(
        @"^[a-z]:\\(program files( \(x86\))?|programdata|windows|windowsapps)(\\|$)" +
        @"|\\(appdata\\local\\programs|appdata\\local\\apps|appdata\\roaming|appdata\\locallow)(\\|$)",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    /// <summary>是否装在标准安装位置。这些位置里的程序即使没登记卸载项，也按安装版处理，不当成绿色版。</summary>
    public static bool IsStandardInstallDir(string? dir)
    {
        if (string.IsNullOrWhiteSpace(dir)) return true;
        var d = dir.Trim().TrimEnd('\\').ToLowerInvariant();
        if (d.Length <= 3) return true;
        return StandardInstall.IsMatch(d);
    }

    private static readonly Regex VersionDirName = new(@"^v?\d+(\.\d+){1,4}$", RegexOptions.IgnoreCase | RegexOptions.Compiled);

    /// <summary>目录本身或上级目录是不是纯版本号（8.9.0.13361、v2.3 这类），这是软件自己按版本落地的典型特征。</summary>
    public static bool DirLooksVersioned(string? dir)
    {
        if (string.IsNullOrWhiteSpace(dir)) return false;
        try
        {
            var full = dir.TrimEnd('\\');
            var name = Path.GetFileName(full);
            if (VersionDirName.IsMatch(name)) return true;
            var parent = Directory.GetParent(full)?.Name ?? "";
            return VersionDirName.IsMatch(parent);
        }
        catch { return false; }
    }

    private static readonly Regex StagingDirName = new(
        @"(\.new([-_. ]|$)|\.old([-_. ]|$)|\.bak([-_. ]|$)|\.tmp([-_. ]|$)|\.temp([-_. ]|$)|\.update([-_. ]|$)|\.upgrade([-_. ]|$)|[-_. ]new-\{?[0-9a-f]{8}-)",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    /// <summary>
    /// 目录名是不是安装 / 更新过程留下的暂存目录。
    /// 例：electron-builder 更新时把新文件解到 “DeepSeek Harness.new-{GUID}”，装完再替换正式目录，旧的一份可能留在磁盘上。
    /// 这类目录不是绿色版。
    /// </summary>
    public static bool IsStagingDirName(string? dirName)
    {
        if (string.IsNullOrWhiteSpace(dirName)) return false;
        return StagingDirName.IsMatch(Path.GetFileName(dirName.Trim().TrimEnd('\\')));
    }

    /// <summary>
    /// 把路径里的目录链接（junction / 符号链接）逐级展开成真实路径。
    /// 例：C:\Users\me\AppData\Local\ExampleApp\Apps 是指向 X:\Apps 的 junction。
    /// 展开失败或路径不存在时原样返回。
    /// </summary>
    public static string ResolveRealPath(string? path)
    {
        if (string.IsNullOrWhiteSpace(path)) return path ?? "";
        try
        {
            var full = Path.GetFullPath(path.Trim());
            var root = Path.GetPathRoot(full) ?? "";
            if (root.Length == 0 || !root.EndsWith("\\", StringComparison.Ordinal)) return full; // UNC 之类不处理
            var parts = full.Substring(root.Length).Split('\\', StringSplitOptions.RemoveEmptyEntries);
            var cur = root.TrimEnd('\\');
            int hops = 0;
            foreach (var part in parts)
            {
                var next = cur + "\\" + part;
                try
                {
                    FileSystemInfo? info = Directory.Exists(next) ? new DirectoryInfo(next) : (File.Exists(next) ? new FileInfo(next) : null);
                    if (info != null && (info.Attributes & FileAttributes.ReparsePoint) != 0 && hops < 8)
                    {
                        var target = info.ResolveLinkTarget(returnFinalTarget: true);
                        if (target != null && !string.IsNullOrEmpty(target.FullName)) { next = target.FullName.TrimEnd('\\'); hops++; }
                    }
                }
                catch { }
                cur = next;
            }
            return cur;
        }
        catch { return path; }
    }
}