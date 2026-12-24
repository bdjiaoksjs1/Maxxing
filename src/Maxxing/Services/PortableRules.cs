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

    private static readonly Regex StrictUninstaller = new(
        @"^(?:unins\d{0,3}|uninstall|uninstaller|uninst)\.exe$" +
        @"|^(?:uninstall|uninst)[\s_\-]+(?!monitor\b|helper\b).+\.exe$" +
        @"|^卸载.+?\.exe$",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    public static bool HasUninstallerName(string? fileName)
    {
        if (string.IsNullOrWhiteSpace(fileName)) return false;
        return StrictUninstaller.IsMatch(Path.GetFileName(fileName));
    }

    /// <summary>严格单向子树包含：candidate 等于 rootDir 或位于 rootDir 内部（盘根不作整盘子树覆盖，防止 D:\ 误吞全 D 盘）。</summary>
    public static bool IsInsideDir(string? candidate, string? rootDir)
    {
        if (string.IsNullOrWhiteSpace(candidate) || string.IsNullOrWhiteSpace(rootDir)) return false;
        try
        {
            string c = NormalizeFullPath(candidate);
            string r = NormalizeFullPath(rootDir);
            if (c.Length <= 3 || r.Length <= 3) return false;
            return c.Equals(r, StringComparison.OrdinalIgnoreCase)
                || c.StartsWith(r + "\\", StringComparison.OrdinalIgnoreCase);
        }
        catch { return false; }
    }

    /// <summary>文件是否直接位于某盘根安装目录下（用于 CC Switch 装在 D:\ 根目录、cc-switch.exe 直属 D:\ 的精确归属）。</summary>
    public static bool IsDirectlyUnderDriveRoot(string? filePath, string? driveRootDir)
    {
        if (string.IsNullOrWhiteSpace(filePath) || string.IsNullOrWhiteSpace(driveRootDir)) return false;
        try
        {
            string r = NormalizeFullPath(driveRootDir).TrimEnd('\\');
            if (r.Length != 2 || !char.IsLetter(r[0]) || r[1] != ':') return false;
            string? parent = Path.GetDirectoryName(NormalizeFullPath(filePath))?.TrimEnd('\\');
            return !string.IsNullOrEmpty(parent) && parent.Equals(r, StringComparison.OrdinalIgnoreCase);
        }
        catch { return false; }
    }

    private static string NormalizeFullPath(string raw)
    {
        string s = raw.Trim().Trim('"');
        try { s = Environment.ExpandEnvironmentVariables(s); } catch { }
        return Path.GetFullPath(s).TrimEnd('\\');
    }

    private static readonly Regex InstallerVersionName = new(
        @"(?:^|[_\-. ])(?:win64|win32|x64|x86_64|x86|windows)[_\-. ].*?\d+\.\d+" +
        @"|(?:setup|installer)[_\-. ]*\d+\.\d+",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    /// <summary>
    /// 判断一个文件是否像“下载后未清理的官方安装包”（如 keyshot_win64_2023.1_12.0.0.184.exe，体积大于 80MB）。
    /// 普通主程序（Bandizip.exe / Figma.exe / keyshot.exe）不命中，避免误杀。
    /// </summary>
    public static bool LooksLikeInstallerPackage(string? fileName, string? productName, string? fileDesc, long sizeBytes)
    {
        if (string.IsNullOrWhiteSpace(fileName) || sizeBytes < 80L * 1024 * 1024) return false;
        string fn = Path.GetFileName(fileName);
        if (InstallerVersionName.IsMatch(fn)) return true;
        string meta = ((productName ?? "") + " " + (fileDesc ?? "")).ToLowerInvariant();
        if ((meta.Contains("installer") || meta.Contains("安装程序")) && Regex.IsMatch(fn, @"\d+\.\d+"))
            return true;
        return false;
    }

    /// <summary>标准 PortableApps.com 包结构（App\AppInfo\AppInfo.ini，或 App 子目录 + 根目录 *Portable.exe 启动器）。</summary>
    public static bool HasPortableAppsStructure(string? dir)
    {
        if (string.IsNullOrWhiteSpace(dir)) return false;
        try
        {
            if (File.Exists(Path.Combine(dir, "App", "AppInfo", "AppInfo.ini"))) return true;
            if (Directory.Exists(Path.Combine(dir, "App")))
            {
                foreach (var f in Directory.EnumerateFiles(dir, "*Portable.exe", SearchOption.TopDirectoryOnly))
                    if (!Path.GetFileName(f).StartsWith("Uninstall", StringComparison.OrdinalIgnoreCase)) return true;
            }
        }
        catch { }
        return false;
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

    /// <summary>目录是否位于某条卸载注册表安装目录内（严格单向：子目录受覆盖，父目录不被子目录反向误伤）。</summary>
    public static bool DirCoveredBy(string dir, IEnumerable<string> arpDirs)
    {
        if (string.IsNullOrWhiteSpace(dir) || arpDirs == null) return false;
        foreach (var a0 in arpDirs)
        {
            if (IsInsideDir(dir, a0)) return true;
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
    // 形如 .workbuddy / .config / .cache 等点开头的隐藏目录段属于软件私有配置/运行时目录，
    // 其中的 exe（如浏览器扩展原生消息宿主）不是用户独立管理的绿色软件。
    public static bool IsHiddenRuntimeDirPath(string? dirPath)
    {
        if (string.IsNullOrWhiteSpace(dirPath)) return false;
        string s = dirPath.Trim();
        int colonSlash = s.IndexOf(":\\", StringComparison.Ordinal);
        string sub = colonSlash >= 0 ? s.Substring(colonSlash + 2) : s;
        int start = 0;
        while (start < sub.Length)
        {
            int sep = sub.IndexOfAny(new[] { '\\', '/' }, start);
            int len = (sep < 0 ? sub.Length : sep) - start;
            if (len >= 2 && sub[start] == '.' && sub[start + 1] != '.' && sub[start + 1] != '\\' && sub[start + 1] != '/')
                return true;
            if (sep < 0) break;
            start = sep + 1;
        }
        return false;
    }

    public static bool IsNativeHostExeName(string? fileName)
    {
        if (string.IsNullOrWhiteSpace(fileName)) return false;
        string name = Path.GetFileName(fileName).ToLowerInvariant();
        return name == "native-host.exe" || name.EndsWith("-native-host.exe", StringComparison.Ordinal);
    }
    public static bool IsLauncherName(string? fileName)
    {
        if (string.IsNullOrWhiteSpace(fileName)) return false;
        return Regex.IsMatch(Path.GetFileName(fileName), @"(portable|launcher|launch|start|run|引导|启动)", RegexOptions.IgnoreCase);
    }

    private static readonly Regex GenericStubStem = new(
        @"^(launcher|launch|start|run|portable|app|application)$", RegexOptions.IgnoreCase | RegexOptions.Compiled);

    /// <summary>
    /// 区分“便携式启动器空壳 stub”（如 SimpleMindPortable.exe、几十 KB 的 AppLauncher.exe）
    /// 与官方主客户端本体（如 EpicGamesLauncher.exe 体积超过百 MB、Steam/游戏平台 Launcher 主程序本身名字就带 Launcher）。
    /// 纯通用壳名（launcher/start/run 等）始终是壳；其它带品牌前缀的 launcher 名字仅在体积小于 8MB 时视作壳 stub。
    /// </summary>
    public static bool IsLauncherStub(string? fileName, long sizeBytes)
    {
        if (!IsLauncherName(fileName)) return false;
        string stem = Path.GetFileNameWithoutExtension(fileName!);
        if (GenericStubStem.IsMatch(stem)) return true;
        return sizeBytes < 8L * 1024 * 1024;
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