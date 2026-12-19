using System.Text.RegularExpressions;
using ClearLens.Models;

namespace ClearLens.Services;

public static class UpdateService
{
    public static string BuildUpgradeArgs(UpdateItem item)
    {
        var src = string.IsNullOrWhiteSpace(item.Source) ? "winget" : item.Source;
        return $"upgrade --id \"{item.Id}\" --exact --source {src} --accept-package-agreements --accept-source-agreements --disable-interactivity --no-progress";
    }

    public static async Task<(bool ok, string message, List<string> log)> UpgradeAsync(UpdateItem item, Action<string>? onLine = null, CancellationToken ct = default)
    {
        var log = new List<string>();
        var args = BuildUpgradeArgs(item);
        WingetResult res;
        try
        {
            res = await WingetRunner.RunAsync(args, 900000, line =>
            {
                var clean = CleanLine(line);
                if (clean.Length == 0) return;
                lock (log) { if (log.Count < 500) log.Add(clean); }
                onLine?.Invoke(clean);
            }, ct).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            return (false, "执行失败：" + ex.Message, log);
        }

        if (res.ExitCode == 0) return (true, "更新完成", log);

        var lines = res.StdOut.Split('\n').Select(CleanLine).Where(l => l.Length > 0).ToList();
        var key = lines.LastOrDefault(l =>
            l.Contains("失败") || l.Contains("错误") || l.Contains("0x") || l.Contains("无法") || l.Contains("未找到") ||
            l.Contains("failed", StringComparison.OrdinalIgnoreCase) || l.Contains("error", StringComparison.OrdinalIgnoreCase));
        key ??= lines.LastOrDefault() ?? "";
        if (key.Length > 160) key = key[..160];
        string msg = $"winget 退出码 0x{res.ExitCode:X8}" + (key.Length > 0 ? $"：{key}" : "");
        return (false, msg, log);
    }

    public static string CleanLine(string s)
    {
        if (string.IsNullOrWhiteSpace(s)) return "";
        s = Regex.Replace(s, @"\x1B\[[0-9;?]*[ -/]*[@-~]", "");
        s = s.Replace("\r", " ").Replace("\b", "").Replace("\0", "");
        var t = s.Trim();
        if (t.Length == 0) return "";
        // 过滤 winget 的进度条/旋转动画残留
        if (t.Contains('\u2588') || t.Contains('\u2592') || t.Contains('\u2591') || t.Contains('\u25A0')) return "";
        if (t.All(c => c == '-' || c == '\\' || c == '|' || c == '/' || c == ' ' || c == '\u2500' || c == '\u257C' || c == '\u257E' || c == '\u280B' || c == '\u2819' || c == '\u2839' || c == '\u2838' || c == '\u2834' || c == '\u2826' || c == '\u2827' || c == '\u2807' || c == '\u280F')) return "";
        if (t.Length <= 2 && !t.Any(char.IsLetterOrDigit)) return "";
        return t;
    }
}