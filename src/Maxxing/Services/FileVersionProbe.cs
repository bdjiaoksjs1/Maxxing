using System.Diagnostics;
using System.IO;
using System.Text.RegularExpressions;

namespace Maxxing.Services;

public sealed record FileProbeResult(string ExePath, string ExeName, string FileVersion, bool Trustworthy);

/// <summary>到安装目录里找主程序 exe，读取它自己的文件版本号，用来识别“注册表版本滞后”的假象。</summary>
public static class FileVersionProbe
{
    private static readonly string[] ExcludedStems = { "uninstall", "setup", "update", "updater", "crash", "report", "helper", "proxy", "repair", "install", "service" };

    public static string CleanPath(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return "";
        var s = raw.Trim().Trim('"');
        int comma = s.IndexOf(',');
        if (comma > 0) s = s[..comma];
        s = s.Trim().Trim('"').Trim();
        try { s = Environment.ExpandEnvironmentVariables(s); } catch { }
        return s;
    }

    public static string CleanExeFromCommand(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return "";
        var s = raw.Trim();
        if (s.StartsWith('"'))
        {
            int end = s.IndexOf('"', 1);
            if (end > 1) return Environment.ExpandEnvironmentVariables(s[1..end]);
        }
        s = Regex.Replace(s, @"\s+[A-Za-z/].*$", "");
        try { return Environment.ExpandEnvironmentVariables(s.Trim()); } catch { return s.Trim(); }
    }

    public static FileProbeResult? Probe(RegEntry reg)
    {
        var dirs = new List<string>();
        void AddDir(string? d)
        {
            if (string.IsNullOrWhiteSpace(d)) return;
            var x = CleanPath(d).TrimEnd('\\');
            if (x.Length == 0) return;
            try { if (Directory.Exists(x) && !dirs.Contains(x, StringComparer.OrdinalIgnoreCase)) dirs.Add(x); } catch { }
        }
        AddDir(reg.InstallLocation);
        var un = CleanExeFromCommand(reg.UninstallString);
        if (un.Length > 0) { try { AddDir(Path.GetDirectoryName(un)); } catch { } }
        var icon = CleanPath(reg.DisplayIcon);
        if (icon.Length > 0) { try { AddDir(Path.GetDirectoryName(icon)); } catch { } }

        var target = reg.NormName.Length > 0 ? reg.NormName : RegistryService.NormalizeName(reg.DisplayName);
        string? bestExe = null;
        int bestScore = 0;

        foreach (var dir in dirs)
        {
            string[] exes;
            try { exes = Directory.GetFiles(dir, "*.exe", SearchOption.TopDirectoryOnly); } catch { continue; }
            foreach (var exe in exes)
            {
                string stem = RegistryService.NormalizeName(Path.GetFileNameWithoutExtension(exe));
                if (stem.Length == 0) continue;
                int score = 0;
                if (target.Length > 0 && stem == target) score = 100;
                else if (target.Length >= 3 && stem.Length >= 2 && (target.Contains(stem, StringComparison.Ordinal) || stem.Contains(target, StringComparison.Ordinal))) score = 75;
                if (ExcludedStems.Any(n => stem.Contains(n, StringComparison.Ordinal))) score -= 90;
                if (score > bestScore) { bestScore = score; bestExe = exe; }
            }
            if (bestScore >= 100) break;
        }
        if (bestScore < 75 && icon.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
        {
            try { if (File.Exists(icon)) { bestExe = icon; bestScore = 76; } } catch { }
        }
        if (bestExe == null || bestScore < 75) return null;

        var fv = ReadVersion(bestExe);
        if (string.IsNullOrWhiteSpace(fv)) return null;
        return new FileProbeResult(bestExe, Path.GetFileName(bestExe), fv.Trim(), true);
    }

    public static string ReadVersion(string exePath)
    {
        try
        {
            var vi = FileVersionInfo.GetVersionInfo(exePath);
            var v = vi.FileVersion;
            if (string.IsNullOrWhiteSpace(v)) v = vi.ProductVersion;
            if (string.IsNullOrWhiteSpace(v)) return "";
            v = v.Trim();
            int sp = v.IndexOf(' ');
            if (sp > 0) v = v[..sp];
            return v;
        }
        catch { return ""; }
    }
}