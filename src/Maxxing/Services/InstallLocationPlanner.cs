using System.IO;
using System.Text.RegularExpressions;

namespace Maxxing.Services;

/// <summary>
/// 「一键安装」指定安装位置时的纯逻辑层（无副作用、便于 --selftest 单元测试）：
/// 生成带 --location 的 winget 参数、解析安装器类型判断目录兼容性、安装后核对实际落盘位置。
/// </summary>
public static class InstallLocationPlanner
{
    public sealed record ActualLocation(string Directory, string DriveRoot, bool InChosenDirectory, bool OnChosenDrive);

    private static readonly HashSet<string> LocationFriendlyTypes = new(StringComparer.OrdinalIgnoreCase)
    {
        "inno", "inno setup", "nullsoft", "nsis", "portable", "zip", "msi", "wix",
    };

    public static string BuildInstallArguments(string wingetId, string dir, bool interactive)
    {
        string id = (wingetId ?? "").Replace("\"", "");
        string path = (dir ?? "").Replace("\"", "");
        var sb = new System.Text.StringBuilder();
        sb.Append($"install --id \"{id}\" -e --source winget --location \"{path}\"");
        sb.Append(interactive ? " -i" : " --disable-interactivity");
        sb.Append(" --accept-package-agreements --accept-source-agreements");
        return sb.ToString();
    }

    /// <summary>从 winget show 输出解析「安装程序类型」（兼容中英文标签）。</summary>
    public static string ParseInstallerType(string? wingetShowText)
    {
        if (string.IsNullOrWhiteSpace(wingetShowText)) return "";
        foreach (var raw in wingetShowText.Split('\n'))
        {
            var line = raw.TrimEnd('\r').Trim();
            var m = Regex.Match(line, @"^(?:安装程序类型|安装器类型|Installer\s*Type)\s*[:：]\s*(.+)$", RegexOptions.IgnoreCase);
            if (m.Success) return m.Groups[1].Value.Trim().ToLowerInvariant();
        }
        return "";
    }

    /// <summary>判断该安装器类型是否建议「后台静默改目录」（通用 exe / 商店包建议改走向导）。</summary>
    public static bool SuggestsSilentLocation(string installerType)
        => LocationFriendlyTypes.Contains(installerType ?? "");

    public static string FriendlyTypeName(string installerType) => (installerType ?? "") switch
    {
        "inno" or "inno setup" => "Inno Setup",
        "nullsoft" or "nsis" => "NSIS",
        "portable" => "便携版（绿色解压）",
        "zip" => "压缩包便携版",
        "msi" => "MSI",
        "wix" => "WiX / MSI",
        "burn" => "Bundle 组合安装包",
        "exe" => "通用 EXE 安装包",
        "msix" or "appx" or "msstore" => "MSIX / 应用商店包",
        _ => string.IsNullOrWhiteSpace(installerType) ? "未识别安装器" : installerType,
    };

    public static string CompatibilityTip(string installerType) => (installerType ?? "") switch
    {
        "inno" or "inno setup" => "Inno Setup 原生支持指定目录，会通过 --location 直接装到你选的位置。",
        "nullsoft" or "nsis" => "NSIS 安装器通常支持指定目录；少数「一键安装」外壳会忽略目录参数，装完我会帮你核对实际位置。",
        "portable" => "便携版软件直接释放/解压到你选的目录，落点 100% 可控。",
        "zip" => "压缩包便携版会解压到你选的目录，落点 100% 可控。",
        "msi" => "MSI 安装包大多数支持 --location；少数锁定了默认目录的包会忽略参数，装完会帮你核对实际位置。",
        "wix" => "WiX / MSI 安装包大多数支持 --location；少数会忽略参数，装完会帮你核对实际位置。",
        "burn" => "这是外层组合安装包（Bundle），可能把主程序装进固定目录。想自己挑目录建议选下面的「打开安装向导」。",
        "msix" or "appx" or "msstore" => "MSIX / 应用商店包由 Windows 统一管理存储位置，不支持指定目录。建议选择「打开安装向导」或在系统设置中修改默认应用安装盘。",
        "exe" => "这是通用 EXE 安装包，静默模式下目录参数可能被忽略。更稳妥的做法是选「打开安装向导」，在官方安装界面里亲手确认路径。",
        _ => "尚未确认该包是否支持静默改目录。若你选择「打开安装向导」，可以在弹出的安装界面里直接看到并修改安装路径。",
    };

    /// <summary>校验用户输入的目标目录是否合法（必须是本机固定磁盘上的具体子目录，不能是盘根或 Windows 系统目录）。</summary>
    public static bool TryValidateTargetDir(string? raw, out string fullDir, out string error)
    {
        fullDir = "";
        error = "";
        string text = (raw ?? "").Trim().Trim('"');
        if (text.Length == 0) { error = "请先选择或填写一个安装文件夹。"; return false; }
        if (text.StartsWith(@"\\", StringComparison.Ordinal)) { error = "暂不支持网络共享路径，请选择本机磁盘（如 D 盘、E 盘）。"; return false; }
        try { text = Environment.ExpandEnvironmentVariables(text); } catch { }
        if (!Path.IsPathFullyQualified(text) || text.Length < 3 || text[1] != ':')
        {
            error = "请填写完整的盘符路径，例如 D:\\Apps\\软件名。";
            return false;
        }
        try
        {
            fullDir = Path.GetFullPath(text);
        }
        catch
        {
            error = "路径格式不正确，包含无法使用的字符。";
            return false;
        }
        string? root = Path.GetPathRoot(fullDir);
        if (string.IsNullOrEmpty(root)) { error = "无法识别该路径所在的磁盘。"; return false; }
        if (string.Equals(fullDir.TrimEnd('\\'), root.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase))
        {
            error = "不要直接装在盘根目录下，请选到具体子文件夹（例如 D:\\Apps\\软件名）。";
            return false;
        }
        string winDir = (Environment.GetFolderPath(Environment.SpecialFolder.Windows) ?? "").TrimEnd('\\');
        if (winDir.Length > 0 && fullDir.StartsWith(winDir + "\\", StringComparison.OrdinalIgnoreCase))
        {
            error = "不要把软件安装进 Windows 系统目录，请选择普通磁盘分区里的文件夹。";
            return false;
        }
        try
        {
            var drv = new DriveInfo(root);
            if (drv.DriveType != DriveType.Fixed || !drv.IsReady)
            {
                error = "该盘符不是本机已就绪的固定硬盘，请选择本机硬盘分区。";
                return false;
            }
        }
        catch
        {
            error = "无法访问该磁盘分区。";
            return false;
        }
        if (InstallLocator.IsSystemLikeDir(fullDir))
        {
            error = "不要直接装在盘根目录或 Windows 系统公共目录下，请选到具体子文件夹（例如 D:\\Apps\\软件名）。";
            return false;
        }
        foreach (char c in Path.GetInvalidPathChars())
        {
            if (fullDir.Contains(c)) { error = "路径里含有非法字符。"; return false; }
        }
        return true;
    }

    /// <summary>记录安装前 ARP（卸载注册表）快照，用于安装后精准比对新增/变动的条目，不被同名旧软件干扰。</summary>
    public static Dictionary<string, string> SnapshotArpLocations()
    {
        var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        try
        {
            foreach (var e in RegistryService.EnumerateInstalled())
                map[e.KeyPath] = LocationOfEntry(e);
        }
        catch { }
        return map;
    }

    private static string LocationOfEntry(RegEntry e)
    {
        string il = FileVersionProbe.CleanPath(e.InstallLocation).TrimEnd('\\');
        if (il.Length >= 3)
        {
            try { if (Directory.Exists(il)) return il; } catch { }
        }
        foreach (var raw in new[] { e.DisplayIcon, e.UninstallString })
        {
            string exe = raw.Contains("unins", StringComparison.OrdinalIgnoreCase) || raw.StartsWith("\"") || raw.IndexOf(".exe", StringComparison.OrdinalIgnoreCase) > 0
                ? InstallLocator.ExtractExePath(raw) : FileVersionProbe.CleanPath(raw);
            if (exe.Length == 0) continue;
            try
            {
                var dir = Path.GetDirectoryName(exe);
                if (!string.IsNullOrEmpty(dir) && Directory.Exists(dir)) return dir.TrimEnd('\\');
            }
            catch { }
        }
        return il;
    }

    /// <summary>对比安装前后快照找出本次安装的软件实际位置，并判断是否在用户指定目录（或至少同一块盘）。</summary>
    public static ActualLocation? FindNewInstallLocation(Dictionary<string, string> before, string chosenDir, string wingetId, string appName)
    {
        try
        {
            string chosenFull = Path.GetFullPath(chosenDir).TrimEnd('\\');
            string? chosenRoot = Path.GetPathRoot(chosenFull);
            var after = RegistryService.EnumerateInstalled();
            var changed = new List<(RegEntry Entry, string Loc)>();
            foreach (var e in after)
            {
                string loc = LocationOfEntry(e);
                if (loc.Length < 3) continue;
                if (!before.TryGetValue(e.KeyPath, out var oldLoc) || !string.Equals(oldLoc, loc, StringComparison.OrdinalIgnoreCase) ||
                    !before.ContainsKey(e.KeyPath))
                {
                    changed.Add((e, loc));
                }
            }
            if (changed.Count == 0) return null;

            string idLast = RegistryService.NormalizeName(InstallLocator.IdSegment(wingetId));
            string target = RegistryService.NormalizeName(appName);

            int Score((RegEntry Entry, string Loc) x)
            {
                int s = 0;
                string norm = x.Entry.NormName;
                if (target.Length >= 2 && norm == target) s += 40;
                if (idLast.Length >= 3 && norm == idLast) s += 30;
                string low = x.Loc.ToLowerInvariant();
                if (low.StartsWith(chosenFull.ToLowerInvariant() + "\\") || string.Equals(low, chosenFull, StringComparison.OrdinalIgnoreCase)) s += 60;
                if (target.Length >= 3 && low.Contains(target)) s += 10;
                return s;
            }

            var best = changed.OrderByDescending(Score).First();
            string locFull = Path.GetFullPath(best.Loc).TrimEnd('\\');
            string root = Path.GetPathRoot(locFull) ?? "";
            bool inDir = locFull.StartsWith(chosenFull + "\\", StringComparison.OrdinalIgnoreCase) ||
                         string.Equals(locFull, chosenFull, StringComparison.OrdinalIgnoreCase);
            bool sameDrive = string.Equals(root, chosenRoot, StringComparison.OrdinalIgnoreCase);
            return new ActualLocation(locFull, root, inDir, sameDrive);
        }
        catch { return null; }
    }
}
