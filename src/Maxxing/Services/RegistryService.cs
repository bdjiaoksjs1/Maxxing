using System.Text;
using System.Text.RegularExpressions;
using Microsoft.Win32;

namespace Maxxing.Services;

public sealed class RegEntry
{
    public string KeyPath { get; set; } = "";
    public string DisplayName { get; set; } = "";
    public string DisplayVersion { get; set; } = "";
    public string InstallLocation { get; set; } = "";
    public string DisplayIcon { get; set; } = "";
    public string Publisher { get; set; } = "";
    public string UninstallString { get; set; } = "";
    public string ProductCode { get; set; } = "";
    public string NormName { get; set; } = "";
}

/// <summary>读取 Windows 卸载注册表项（即“系统登记”的安装记录），并负责和 winget 条目做保守匹配。</summary>
public static class RegistryService
{
    public static List<RegEntry> EnumerateInstalled()
    {
        var list = new List<RegEntry>();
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
                        if (k.GetValue("DisplayName") is not string dn || string.IsNullOrWhiteSpace(dn)) continue;
                        if (k.GetValue("SystemComponent") is int sc && sc == 1) continue;
                        if (k.GetValue("ParentKeyName") is string pk && !string.IsNullOrWhiteSpace(pk)) continue;
                        var rt = k.GetValue("ReleaseType") as string ?? "";
                        if (rt.Contains("Update", StringComparison.OrdinalIgnoreCase) || rt.Contains("Hotfix", StringComparison.OrdinalIgnoreCase)) continue;

                        var dver = k.GetValue("DisplayVersion") as string ?? "";
                        if (string.IsNullOrWhiteSpace(dver) && k.GetValue("VersionMajor") is int mj)
                        {
                            var mn = k.GetValue("VersionMinor") is int m2 ? m2 : 0;
                            dver = $"{mj}.{mn}";
                        }
                        var key = $"{hive}|{subName}";
                        if (!seen.Add(key)) continue;
                        list.Add(new RegEntry
                        {
                            KeyPath = $@"{hive}\{sub}\{subName}",
                            DisplayName = dn.Trim(),
                            DisplayVersion = dver.Trim(),
                            InstallLocation = (k.GetValue("InstallLocation") as string ?? "").Trim(),
                            DisplayIcon = (k.GetValue("DisplayIcon") as string ?? "").Trim(),
                            UninstallString = (k.GetValue("UninstallString") as string ?? "").Trim(),
                            Publisher = (k.GetValue("Publisher") as string ?? "").Trim(),
                            ProductCode = subName,
                            NormName = NormalizeName(dn),
                        });
                    }
                    catch { }
                }
            }
            catch { }
        }

        Scan(RegistryHive.LocalMachine, RegistryView.Registry64, @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall");
        Scan(RegistryHive.LocalMachine, RegistryView.Registry64, @"SOFTWARE\WOW6432Node\Microsoft\Windows\CurrentVersion\Uninstall");
        Scan(RegistryHive.CurrentUser, RegistryView.Registry64, @"Software\Microsoft\Windows\CurrentVersion\Uninstall");
        return list;
    }

    /// <summary>把显示名归一化：去括号内容、去“版本/version/v”字样、去数字，只留字母数字（含中文）。</summary>
    public static string NormalizeName(string? name)
    {
        if (string.IsNullOrWhiteSpace(name)) return "";
        var s = name.ToLowerInvariant();
        s = Regex.Replace(s, @"[\(（\[【<].*?[\)）\]】>]", " ");
        s = Regex.Replace(s, @"(版本|version|ver\.?)", " ");
        s = Regex.Replace(s, @"\d+(\.\d+)+", " ");
        s = Regex.Replace(s, @"(?<![a-z])v(?=\s*\d)", " ");
        s = Regex.Replace(s, @"\d+", " ");
        var sb = new StringBuilder();
        foreach (var ch in s) if (char.IsLetterOrDigit(ch)) sb.Append(ch);
        return sb.ToString();
    }

    /// <summary>保守匹配：名称归一化后完全一致，或（部分一致 + 版本一致）才认。</summary>
    public static RegEntry? Match(string name, string id, string version, IReadOnlyList<RegEntry> entries)
    {
        var target = NormalizeName(name);
        string idLast = "";
        if (!id.StartsWith("ARP\\", StringComparison.OrdinalIgnoreCase) && !id.StartsWith("MSIX\\", StringComparison.OrdinalIgnoreCase))
        {
            var seg = id.Split('.');
            if (seg.Length >= 2) idLast = NormalizeName(seg[^1]);
        }
        RegEntry? best = null;
        int bestScore = 0;
        foreach (var e in entries)
        {
            int score = 0;
            if (target.Length > 0 && e.NormName == target) score = 100;
            else if (idLast.Length >= 3 && e.NormName == idLast) score = 84;
            else if (target.Length >= 4 && e.NormName.Length >= 4 && (e.NormName.StartsWith(target, StringComparison.Ordinal) || target.StartsWith(e.NormName, StringComparison.Ordinal))) score = 72;
            if (score == 0) continue;
            if (!string.IsNullOrEmpty(e.DisplayVersion) && VersionMath.TryCompare(e.DisplayVersion, version, out int c) && c == 0) score += 30;
            else if (!string.IsNullOrEmpty(e.DisplayVersion) && string.Equals(e.DisplayVersion, version, StringComparison.OrdinalIgnoreCase)) score += 30;
            if (score > bestScore) { bestScore = score; best = e; }
        }
        return bestScore >= 90 ? best : null;
    }
}