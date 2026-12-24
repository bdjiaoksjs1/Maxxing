using System.Text.RegularExpressions;

namespace Maxxing.Services;

public sealed class ManifestInfo
{
    public string Version { get; set; } = "";
    public string Publisher { get; set; } = "";
    public string ReleaseDate { get; set; } = "";
    public string InstallerUrl { get; set; } = "";
    public string Sha256 { get; set; } = "";
    public string Description { get; set; } = "";
    public string InstallerType { get; set; } = "";
    public DateTime FetchedAt { get; set; }
}

/// <summary>解析 winget show 的输出（同时兼容英文与中文标签）。</summary>
public static class WingetShowParser
{
    /// <summary>
    /// winget-pkgs 维护者会在清单 Description 中明确声明“将某旧版本列为新版更新属于误报（false positive）”。
    /// 典型如 EpicGames.EpicGamesLauncher 描述：“lists this legacy version as being an update for the new Preview launcher. Such a listing is a false positive.”
    /// </summary>
    public static bool IsFalsePositiveNote(string? description)
    {
        if (string.IsNullOrWhiteSpace(description)) return false;
        string d = description.ToLowerInvariant();
        return d.Contains("false positive")
            && (d.Contains("as being an update") || d.Contains("listed") || d.Contains("lists this") || d.Contains("update for"));
    }

    public static ManifestInfo? Parse(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;
        var info = new ManifestInfo();
        bool inDesc = false;
        var descLines = new List<string>();
        foreach (var rawLine in text.Split('\n'))
        {
            var raw = rawLine.TrimEnd('\r');
            var t = raw.Trim();
            if (inDesc)
            {
                // winget show 的描述正文每行有缩进；遇到下一个顶格字段标签（如 主页: / Publisher:）即结束描述块
                if (t.Length == 0) continue;
                bool indented = raw.Length > 0 && (raw[0] == ' ' || raw[0] == '\t');
                if (!indented && Regex.IsMatch(t, @"^[^\s:：]{1,24}\s*[:：]")) { inDesc = false; }
                else { descLines.Add(t); continue; }
            }
            var dm = Regex.Match(t, @"^(?:Description|描述)\s*[:：]\s*(.*)$");
            if (dm.Success)
            {
                inDesc = true;
                string first = dm.Groups[1].Value.Trim();
                if (first.Length > 0) descLines.Add(first);
                continue;
            }
            if (t.Length == 0) continue;
            if (info.Description.Length == 0 && descLines.Count > 0) info.Description = string.Join(" ", descLines).Trim();
            if (info.Version.Length == 0)
            {
                var m = Regex.Match(t, @"^(?:Version|版本)\s*[:：]\s*(\S.*)$");
                if (m.Success) { info.Version = m.Groups[1].Value.Trim(); continue; }
            }
            if (info.Publisher.Length == 0)
            {
                var m = Regex.Match(t, @"^(?:Publisher|发布者|发布服务器)\s*[:：]\s*(\S.*)$");
                if (m.Success) { info.Publisher = m.Groups[1].Value.Trim(); continue; }
            }
            if (info.ReleaseDate.Length == 0)
            {
                var m = Regex.Match(t, @"^(?:Release Date|发布日期)\s*[:：]\s*(\d{4}-\d{2}-\d{2})");
                if (m.Success) { info.ReleaseDate = m.Groups[1].Value; continue; }
            }
            if (info.InstallerUrl.Length == 0)
            {
                var m = Regex.Match(t, @"^(?:Installer Url|安装程序 URL)\s*[:：]\s*(https?://\S+)");
                if (m.Success) { info.InstallerUrl = m.Groups[1].Value; continue; }
            }
            if (info.Sha256.Length == 0)
            {
                var m = Regex.Match(t, @"^(?:Installer SHA256|安装程序 SHA256)\s*[:：]\s*([0-9A-Fa-f]{64})");
                if (m.Success) { info.Sha256 = m.Groups[1].Value; continue; }
            }
        }
        if (info.Version.Length == 0) return null;
        info.FetchedAt = DateTime.Now;
        return info;
    }
}