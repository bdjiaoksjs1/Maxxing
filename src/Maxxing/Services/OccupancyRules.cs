using System.IO;
using Maxxing.Models;

namespace Maxxing.Services;

/// <summary>解除占用的纯判定规则（风险分级、路径边界、错误识别），便于单元测试与保持行为一致。</summary>
public static class OccupancyRules
{
    // 绝不能结束的 Windows 核心进程（去掉 .exe、忽略大小写）。
    private static readonly HashSet<string> ProtectedProcessNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "system", "idle", "registry", "memory compression", "secure system",
        "smss", "csrss", "wininit", "winlogon", "services", "lsass", "lsaiso", "lsm",
        "dwm", "fontdrvhost", "svchost", "sihost",
        "msmpeng", "msmpsvc", "securityhealthservice", "securityhealthsystray", "windefend", "sense",
        "trustedinstaller", "tiworker", "wudfhost"
    };

    // 受保护的系统服务（服务短名）。
    private static readonly HashSet<string> ProtectedServiceNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "rpcss", "dcomlaunch", "lsm", "samss", "eventlog", "schedule", "gpsvc",
        "windefend", "securityhealthservice", "wuauserv", "brokerinfrastructure", "coremessagingregistrar"
    };

    private static readonly string[] LockFailureHints =
    {
        "正在使用", "被占用", "占用", "正在运行", "文件被锁定", "被锁定", "锁定", "拒绝访问",
        "in use", "being used", "access is denied", "another program", "used by another process",
        "0x80070020", "0x80070021", "0x80070005"
    };

    public static string NormalizeName(string? name)
    {
        if (string.IsNullOrWhiteSpace(name)) return "";
        var n = name.Trim();
        try { n = Path.GetFileName(n); } catch { }
        if (n.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) n = n[..^4];
        return n.Trim().ToLowerInvariant();
    }

    public static bool IsProtectedName(string? name)
    {
        var n = NormalizeName(name);
        return n.Length > 0 && ProtectedProcessNames.Contains(n);
    }

    public static bool IsProtectedServiceName(string? shortName)
        => !string.IsNullOrWhiteSpace(shortName) && ProtectedServiceNames.Contains(shortName.Trim());

    public static bool IsExplorer(string? name) => NormalizeName(name) == "explorer";

    /// <summary>是否是迈新自己的可执行文件（含开发版）。</summary>
    public static bool IsSelfAppName(string? name)
    {
        var n = NormalizeName(name);
        if (n.Length == 0) return false;
        return n.StartsWith("maxxing", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>目标文件是否位于目标目录之内（正确识别目录边界，不把 Foo2 当成 Foo）。</summary>
    public static bool IsUnderDirectory(string? filePath, string? directory)
    {
        if (string.IsNullOrWhiteSpace(filePath) || string.IsNullOrWhiteSpace(directory)) return false;
        string file, dir;
        try
        {
            file = Path.GetFullPath(filePath.Trim().Trim('"'));
            dir = Path.GetFullPath(directory.Trim().Trim('"')).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        }
        catch { return false; }
        if (dir.Length == 0) return false;
        // 盘符根目录 C: 特殊处理：GetFullPath 后为 C:\，TrimEnd 后变成 C:，补回分隔符再比较
        if (dir.EndsWith(":", StringComparison.Ordinal)) dir += Path.DirectorySeparatorChar;
        var prefix = dir.EndsWith(Path.DirectorySeparatorChar) ? dir : dir + Path.DirectorySeparatorChar;
        return file.StartsWith(prefix, StringComparison.OrdinalIgnoreCase);
    }

    public static string NormalizePath(string? path)
    {
        if (string.IsNullOrWhiteSpace(path)) return "";
        try { return Path.GetFullPath(path.Trim().Trim('"')).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar); }
        catch { return path.Trim(); }
    }

    /// <summary>拒绝整个磁盘、Windows / Program Files / Users 等大容器目录，避免把范围扩到整台电脑。</summary>
    public static bool IsTooBroadDirectory(string? directory)
    {
        if (string.IsNullOrWhiteSpace(directory)) return true;
        string dir;
        try { dir = NormalizePath(directory); } catch { return true; }
        if (dir.Length <= 2 && dir.EndsWith(":", StringComparison.Ordinal)) return true; // C:
        if (dir.Length <= 1) return true;

        var roots = new List<string>();
        void Add(Environment.SpecialFolder f)
        {
            var p = Environment.GetFolderPath(f);
            if (!string.IsNullOrWhiteSpace(p)) roots.Add(NormalizePath(p));
        }
        Add(Environment.SpecialFolder.Windows);
        Add(Environment.SpecialFolder.ProgramFiles);
        Add(Environment.SpecialFolder.ProgramFilesX86);
        Add(Environment.SpecialFolder.CommonApplicationData);
        Add(Environment.SpecialFolder.LocalApplicationData);
        Add(Environment.SpecialFolder.ApplicationData);
        Add(Environment.SpecialFolder.UserProfile);

        foreach (var r in roots)
        {
            if (string.IsNullOrEmpty(r)) continue;
            if (dir.Equals(r, StringComparison.OrdinalIgnoreCase)) return true;
        }
        var win = NormalizePath(Environment.GetFolderPath(Environment.SpecialFolder.Windows));
        if (!string.IsNullOrEmpty(win) && (dir.Equals(win, StringComparison.OrdinalIgnoreCase) || IsUnderDirectory(dir, win))) return true;

        // Users 根目录 / 用户主目录本身 / AppData\Local\Programs 这种放多个软件的容器
        var local = NormalizePath(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData));
        if (!string.IsNullOrEmpty(local) && dir.Equals(Path.Combine(local, "Programs"), StringComparison.OrdinalIgnoreCase)) return true;
        var usersRoot = Path.GetDirectoryName(NormalizePath(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile)));
        if (!string.IsNullOrEmpty(usersRoot) && dir.Equals(NormalizePath(usersRoot), StringComparison.OrdinalIgnoreCase)) return true;
        return false;
    }

    public static OccupancyRisk ClassifyRisk(string? name, bool inTargetDir, bool isService, string? serviceShortName = null)
    {
        if (IsSelfAppName(name)) return OccupancyRisk.Protected;
        if (IsProtectedName(name) || (isService && IsProtectedServiceName(serviceShortName))) return OccupancyRisk.Protected;
        if (!isService && IsExplorer(name)) return OccupancyRisk.Caution;
        if (isService) return inTargetDir ? OccupancyRisk.Safe : OccupancyRisk.Caution;
        return inTargetDir ? OccupancyRisk.Safe : OccupancyRisk.Caution;
    }

    public static bool DefaultSelected(OccupancyRisk risk) => risk == OccupancyRisk.Safe;

    public static string RiskReason(string? name, bool inTargetDir, bool isService, string sourceLabel = "")
    {
        if (IsProtectedName(name)) return "Windows 核心系统进程，迈新不会结束它。";
        if (IsExplorer(name)) return "Windows 资源管理器（桌面外壳）。它可能加载了右键扩展或缩略图；结束后系统会自动重启它，桌面会短暂闪一下。";
        if (isService)
        {
            return inTargetDir
                ? "该后台服务登记的可执行文件位于目标安装目录，很可能是目标软件自己注册的服务。"
                : "该 Windows 服务被报告与目标文件有关，但可执行文件不在目标安装目录内，请确认后再停止。";
        }
        if (inTargetDir) return "可执行文件位于目标安装目录，很可能是该软件的主进程或后台组件。";
        return "该进程位于目标安装目录之外，但系统报告它正在占用目标文件（可能是外壳扩展、更新辅助进程或安全软件）。";
    }

    public static bool LooksLikeLockFailure(string? message)
    {
        if (string.IsNullOrWhiteSpace(message)) return false;
        var s = message.ToLowerInvariant();
        foreach (var k in LockFailureHints) if (s.Contains(k, StringComparison.Ordinal)) return true;
        return false;
    }

    /// <summary>把服务注册表里的 ImagePath 规整成可执行文件路径（处理引号、参数、\??\、\SystemRoot\、环境变量）。</summary>
    public static string NormalizeServiceImagePath(string? imagePath)
    {
        if (string.IsNullOrWhiteSpace(imagePath)) return "";
        var s = Environment.ExpandEnvironmentVariables(imagePath.Trim());
        if (s.StartsWith(@"\??\", StringComparison.Ordinal)) s = s[4..];
        if (s.StartsWith(@"\SystemRoot\", StringComparison.OrdinalIgnoreCase))
        {
            var win = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
            s = Path.Combine(win, s[@"\SystemRoot\".Length..]);
        }
        else if (s.StartsWith(@"System32\", StringComparison.OrdinalIgnoreCase))
        {
            s = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), s);
        }
        if (s.StartsWith('"'))
        {
            int end = s.IndexOf('"', 1);
            if (end > 1) return s[1..end].Trim();
        }
        int exe = s.IndexOf(".exe", StringComparison.OrdinalIgnoreCase);
        if (exe > 0) return s[..(exe + 4)].Trim();
        int sp = s.IndexOf(' ');
        return (sp > 0 ? s[..sp] : s).Trim();
    }
}