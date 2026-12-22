using System.Text.RegularExpressions;

namespace Maxxing.Services;

public sealed class ManifestInfo
{
    public string Version { get; set; } = "";
    public string Publisher { get; set; } = "";
    public string ReleaseDate { get; set; } = "";
    public string InstallerUrl { get; set; } = "";
    public string Sha256 { get; set; } = "";
    public DateTime FetchedAt { get; set; }
}

/// <summary>解析 winget show 的输出（同时兼容英文与中文标签）。</summary>
public static class WingetShowParser
{
    public static ManifestInfo? Parse(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;
        var info = new ManifestInfo();
        foreach (var raw in text.Split('\n'))
        {
            var t = raw.TrimEnd('\r').Trim();
            if (t.Length == 0) continue;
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