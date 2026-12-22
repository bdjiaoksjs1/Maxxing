using System.Numerics;
using System.Text;
using System.Text.RegularExpressions;

namespace Maxxing.Services;

/// <summary>
/// 面向真实世界版本号的比较器：按“字母段 / 数字段”切分，逐段比较。
/// 数字段按数值比大小；数字段大于字母段（正式版 &gt; 预发布后缀）；无法解析时明确返回 false，绝不瞎猜。
/// </summary>
public static class VersionMath
{
    public static bool LooksLikeVersion(string? s)
    {
        if (string.IsNullOrWhiteSpace(s)) return false;
        var t = s.Trim();
        if (t.Equals("Unknown", StringComparison.OrdinalIgnoreCase)) return false;
        foreach (var ch in t) if (char.IsDigit(ch)) return true;
        return false;
    }

    private static List<string> Tokenize(string? raw)
    {
        var tokens = new List<string>();
        if (string.IsNullOrWhiteSpace(raw)) return tokens;
        var s = raw.Trim();
        if (s.Length > 1 && (s[0] == 'v' || s[0] == 'V') && char.IsDigit(s[1])) s = s[1..];
        var sb = new StringBuilder();
        bool? lastDigit = null;
        void Flush() { if (sb.Length > 0) { tokens.Add(sb.ToString()); sb.Clear(); } }
        foreach (var ch in s)
        {
            if (char.IsLetterOrDigit(ch))
            {
                bool d = char.IsDigit(ch);
                if (lastDigit.HasValue && lastDigit.Value != d) Flush();
                sb.Append(d ? ch : char.ToLowerInvariant(ch));
                lastDigit = d;
            }
            else { Flush(); lastDigit = null; }
        }
        Flush();
        return tokens;
    }

    private static int CompareNumeric(string a, string b)
    {
        a = a.TrimStart('0'); b = b.TrimStart('0');
        if (a.Length == 0) a = "0";
        if (b.Length == 0) b = "0";
        if (a.Length != b.Length) return a.Length < b.Length ? -1 : 1;
        int r = string.CompareOrdinal(a, b);
        return r < 0 ? -1 : r > 0 ? 1 : 0;
    }

    private static int CompareToken(string x, string y)
    {
        bool dx = x.Length > 0 && x.All(char.IsDigit);
        bool dy = y.Length > 0 && y.All(char.IsDigit);
        if (dx && dy) return CompareNumeric(x, y);
        if (dx != dy) return dx ? 1 : -1; // 数字（正式版）> 字母（beta/release 之类后缀缺省按 0 处理时视为正式版更大）
        int r = string.CompareOrdinal(x, y);
        return r < 0 ? -1 : r > 0 ? 1 : 0;
    }

    /// <summary>比较两个版本号。返回 false 表示无法可靠比较。</summary>
    public static bool TryCompare(string? a, string? b, out int cmp)
    {
        cmp = 0;
        var ta = Tokenize(a);
        var tb = Tokenize(b);
        if (ta.Count == 0 || tb.Count == 0) return false;
        bool aDigit = ta.Any(t => char.IsDigit(t[0]));
        bool bDigit = tb.Any(t => char.IsDigit(t[0]));
        if (!aDigit || !bDigit) return false;

        int n = Math.Max(ta.Count, tb.Count);
        for (int i = 0; i < n; i++)
        {
            string x = i < ta.Count ? ta[i] : "0";
            string y = i < tb.Count ? tb[i] : "0";
            int r = CompareToken(x, y);
            if (r != 0) { cmp = r; return true; }
        }
        cmp = 0;
        return true;
    }

    /// <summary>
    /// 是否是典型的“占位版本号”组合：例如 MSIX 包登记 1.0.0.0，而清单版本是 26334.x。
    /// </summary>
    public static bool IsPlaceholderPair(string? installed, string? available)
    {
        var ti = Tokenize(installed).Where(t => char.IsDigit(t[0])).Select(t => BigInteger.TryParse(t, out var v) ? v : BigInteger.Zero).ToList();
        var ta = Tokenize(available).Where(t => char.IsDigit(t[0])).Select(t => BigInteger.TryParse(t, out var v) ? v : BigInteger.Zero).ToList();
        if (ti.Count >= 3 && ta.Count >= 1 && ti.All(v => v <= 1) && ta[0] >= 100) return true;
        return false;
    }

    /// <summary>提取版本号中的数字段（按出现顺序）。</summary>
    public static List<string> NumericParts(string? s) => Tokenize(s).Where(t => t.Length > 0 && char.IsDigit(t[0])).ToList();

    /// <summary>
    /// 把来自文件版本资源、版本文件、目录名的原始文本清洗成可比较的版本号：
    /// "9.9.36.53644-aff854e8" 保留后缀；"6, 43, 18, 2" → "6.43.18.2"；
    /// "0.137.0+gee72a20" → "0.137.0"；"1.0.0.0 (winblue…)" → "1.0.0.0"；去掉前缀 v。
    /// 无法识别为版本号时返回空串（绝不乱猜）。
    /// </summary>
    public static string SanitizeVersion(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return "";
        var s = raw.Trim().Trim('\uFEFF').Trim('"').Trim();
        if (s.Length == 0) return "";
        if (s.Contains(',')) s = Regex.Replace(s, @"\s*,\s*", ".");
        int sp = s.IndexOf(' ');
        if (sp > 0) s = s[..sp];
        int plus = s.IndexOf('+');
        if (plus > 0) s = s[..plus];
        s = s.Trim();
        if (s.Length > 1 && (s[0] == 'v' || s[0] == 'V') && char.IsDigit(s[1])) s = s[1..];
        s = s.Trim();
        return LooksLikeVersion(s) ? s : "";
    }

    /// <summary>
    /// 解析“版本目录名”（如 v1.1.1.12、5.13.2、8.9.0.13361）；不是版本目录则返回空串。
    /// 对 "9.9.38-55173" 这种“版本 + 构建号”命名的目录，合并为 9.9.38.55173（当主体不足 4 段时）。
    /// </summary>
    public static string ParseVersionFolderName(string? folderName)
    {
        if (string.IsNullOrWhiteSpace(folderName)) return "";
        var s = folderName.Trim();
        if (s.Length > 1 && (s[0] == 'v' || s[0] == 'V') && char.IsDigit(s[1])) s = s[1..];
        var m = Regex.Match(s, @"^(\d+(?:\.\d+){1,3})(?:[-_](\d+))?(?:$|[-_\.])");
        if (!m.Success) return "";
        var core = m.Groups[1].Value;
        var build = m.Groups[2].Success ? m.Groups[2].Value : "";
        if (build.Length > 0 && core.Split('.').Length < 4) return core + "." + build;
        return core;
    }

    /// <summary>主版本号 + 次版本号是否相同（识别 8.0 与 8.0.0.1 这类同一版本的不同写法）。</summary>
    public static bool SameMajorMinor(string? a, string? b)
    {
        var pa = NumericParts(a);
        var pb = NumericParts(b);
        if (pa.Count < 2 || pb.Count < 2) return false;
        return CompareNumeric(pa[0], pb[0]) == 0 && CompareNumeric(pa[1], pb[1]) == 0;
    }
}