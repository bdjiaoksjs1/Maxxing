using System.Globalization;
using System.Text.RegularExpressions;
using Maxxing.Models;

namespace Maxxing.Services;

public sealed record UpdateProgressInfo(double? Percent, double? DownloadedMb, double? TotalMb);

public static class UpdateService
{
    private static readonly Regex PercentRegex = new(@"(\d{1,3}(?:\.\d+)?)\s*%", RegexOptions.Compiled);
    private static readonly Regex SizePairRegex = new(@"(\d+(?:[.,]\d+)?)\s*(B|KB|MB|GB)\s*(?:/|of|共|，共|,共)\s*(\d+(?:[.,]\d+)?)\s*(B|KB|MB|GB)", RegexOptions.Compiled | RegexOptions.IgnoreCase);

    private static double ToMb(double value, string unit) => unit.ToUpperInvariant() switch
    {
        "GB" => value * 1024,
        "MB" => value,
        "KB" => value / 1024,
        _ => value / (1024 * 1024),
    };

    /// <summary>解析 winget 进度输出（例如 “12.3 MB / 45.6 MB” 或 “37%”）。解析不了时返回 null，界面只显示已用时间，不伪造百分比。</summary>
    public static UpdateProgressInfo? TryParseProgress(string raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return null;
        double? percent = null, downloaded = null, total = null;
        var pm = PercentRegex.Match(raw);
        if (pm.Success && double.TryParse(pm.Groups[1].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out var pv) && pv >= 0 && pv <= 100)
            percent = pv;
        var sm = SizePairRegex.Match(raw);
        if (sm.Success)
        {
            var a = double.TryParse(sm.Groups[1].Value.Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture, out var v1) ? v1 : 0;
            var b = double.TryParse(sm.Groups[3].Value.Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture, out var v2) ? v2 : 0;
            downloaded = ToMb(a, sm.Groups[2].Value);
            total = ToMb(b, sm.Groups[4].Value);
            if (total > 0 && downloaded >= 0)
            {
                double pct = Math.Clamp(downloaded.Value / total.Value * 100d, 0d, 100d);
                if (!percent.HasValue) percent = pct;
            }
        }
        if (percent == null && downloaded == null) return null;
        return new UpdateProgressInfo(percent, downloaded, total);
    }

    public static string BuildUpgradeArgs(UpdateItem item)
    {
        var src = string.IsNullOrWhiteSpace(item.Source) ? "winget" : item.Source;
        return $"upgrade --id \"{item.Id}\" --exact --source {src} --accept-package-agreements --accept-source-agreements --disable-interactivity --output-locale en-US";
    }

    public static async Task<(bool ok, string message, List<string> log)> UpgradeAsync(UpdateItem item, Action<string>? onLine = null, Action<string>? onRawLine = null, CancellationToken ct = default)
    {
        var log = new List<string>();
        var args = BuildUpgradeArgs(item);
        WingetResult res;
        try
        {
            res = await WingetRunner.RunAsync(args, 900000, line =>
            {
                if (onRawLine != null) { try { onRawLine(line); } catch { } }
                var clean = CleanLine(line);
                if (clean.Length == 0) return;
                lock (log) { if (log.Count < 500) log.Add(clean); }
                onLine?.Invoke(clean);
            }, ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            return (false, "已取消更新", log);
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