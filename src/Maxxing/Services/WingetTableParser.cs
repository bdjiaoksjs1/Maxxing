using System.Text;
using System.Text.RegularExpressions;

namespace Maxxing.Services;

public sealed class WingetRow
{
    public string Name { get; set; } = "";
    public string Id { get; set; } = "";
    public string Version { get; set; } = "";
    public string Available { get; set; } = "";
    public string Source { get; set; } = "";
}

/// <summary>
/// 解析 winget list / winget upgrade 的文本表格。
/// 表格按“显示宽度”（中文算 2 列）对齐，这里用表头位置做列切片；
/// 遇到名称超长溢出列宽的畸形行，改用“从右往左数固定列”的兜底解析。
/// </summary>
public static class WingetTableParser
{
    public static List<WingetRow> Parse(string? output)
    {
        var rows = new List<WingetRow>();
        if (string.IsNullOrWhiteSpace(output)) return rows;
        var lines = output.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n');

        int headerIdx = -1;
        int[] starts = Array.Empty<int>();
        for (int i = 0; i < lines.Length; i++)
        {
            var l = lines[i];
            if (l.Length < 20 || l.Contains("---")) continue;
            if (l.Contains("Name") && l.Contains("Version") && l.Contains("Available") && l.Contains("Source") && l.Contains("Id"))
            {
                starts = FindStarts(l, new[] { "Name", "Id", "Version", "Available", "Source" });
                if (starts.Length == 5) { headerIdx = i; break; }
            }
            if (l.Contains("名称") && l.Contains("版本") && l.Contains("可用") && l.Contains("源"))
            {
                starts = FindStarts(l, new[] { "名称", l.Contains("ID") ? "ID" : "Id", "版本", "可用", "源" });
                if (starts.Length == 5) { headerIdx = i; break; }
            }
        }
        if (headerIdx < 0) return rows;

        for (int i = headerIdx + 1; i < lines.Length; i++)
        {
            var line = lines[i];
            if (string.IsNullOrWhiteSpace(line)) continue;
            var trimmed = line.Trim();
            if (trimmed.Length >= 3 && trimmed.All(c => c == '-' || c == ' ')) continue;
            if (trimmed.StartsWith("已找到") || trimmed.StartsWith("Found ") || trimmed.StartsWith("已成功") || trimmed.StartsWith("Successfully") || trimmed.StartsWith("没有找到") || trimmed.StartsWith("No installed package")) continue;

            var cols = SliceByColumns(line, starts, 5);
            WingetRow? row = null;
            if (cols != null && IsValidId(cols[1]) && IsCleanCell(cols[2]) && IsCleanCell(cols[3]) && (cols[4].Length == 0 || IsCleanCell(cols[4])))
            {
                row = new WingetRow { Name = cols[0], Id = cols[1], Version = cols[2], Available = cols[3], Source = cols[4].ToLowerInvariant() };
                if (row.Source.Length > 0 && row.Source != "winget" && row.Source != "msstore")
                {
                    var alt = ParseByTokens(line);
                    if (alt != null) row = alt;
                }
            }
            else
            {
                row = ParseByTokens(line);
            }
            if (row != null && IsValidId(row.Id)) rows.Add(row);
        }
        return rows;
    }

    private static bool IsValidId(string? id) => !string.IsNullOrWhiteSpace(id) && !id.Any(char.IsWhiteSpace);
    private static bool IsCleanCell(string? s) => s != null && !s.Any(char.IsWhiteSpace);

    private static int[] FindStarts(string header, string[] tokens)
    {
        var res = new int[tokens.Length];
        int searchFrom = 0;
        for (int k = 0; k < tokens.Length; k++)
        {
            int idx = FindToken(header, tokens[k], searchFrom);
            if (idx < 0) return Array.Empty<int>();
            res[k] = DisplayWidth(header.AsSpan(0, idx));
            searchFrom = idx + tokens[k].Length;
        }
        for (int k = 1; k < res.Length; k++) if (res[k] <= res[k - 1]) return Array.Empty<int>();
        return res;
    }

    private static int FindToken(string header, string token, int from)
    {
        bool asciiWord = token.All(c => c < 128);
        if (!asciiWord) return header.IndexOf(token, from, StringComparison.OrdinalIgnoreCase);
        for (int i = from; i <= header.Length - token.Length; i++)
        {
            if (string.Compare(header, i, token, 0, token.Length, StringComparison.OrdinalIgnoreCase) != 0) continue;
            bool leftOk = i == 0 || !char.IsLetterOrDigit(header[i - 1]);
            bool rightOk = i + token.Length >= header.Length || !char.IsLetterOrDigit(header[i + token.Length]);
            if (leftOk && rightOk) return i;
        }
        return -1;
    }

    private static string[]? SliceByColumns(string line, int[] starts, int ncols)
    {
        if (starts.Length != ncols) return null;
        var bufs = new StringBuilder[ncols];
        for (int k = 0; k < ncols; k++) bufs[k] = new StringBuilder();
        int col = 0, pos = 0;
        foreach (var ch in line)
        {
            while (col + 1 < ncols && pos >= starts[col + 1]) col++;
            bufs[col].Append(ch);
            pos += CharWidth(ch);
        }
        var cols = new string[ncols];
        for (int k = 0; k < ncols; k++) cols[k] = bufs[k].ToString().Trim();
        return cols;
    }

    private static WingetRow? ParseByTokens(string line)
    {
        var toks = line.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        if (toks.Length < 3) return null;
        int end = toks.Length;
        string src = "";
        if (toks[^1].Equals("winget", StringComparison.OrdinalIgnoreCase) || toks[^1].Equals("msstore", StringComparison.OrdinalIgnoreCase))
        { src = toks[^1].ToLowerInvariant(); end--; }

        static bool IsVersionToken(string s) => s.Length > 0 && (s.Any(char.IsDigit) || s.Equals("Unknown", StringComparison.OrdinalIgnoreCase));
        static bool IsPureVersionToken(string s) => Regex.IsMatch(s, @"^[vV]?\d+([.\-]\d+)*[A-Za-z0-9\-+]*$");

        if (src.Length > 0)
        {
            // [Name...] [Id] [Version] [Available] [Source]
            if (end >= 4 && IsVersionToken(toks[end - 1]) && IsVersionToken(toks[end - 2]) && !IsPureVersionToken(toks[end - 3]))
            {
                return new WingetRow { Name = string.Join(" ", toks[..(end - 3)]), Id = toks[end - 3], Version = toks[end - 2], Available = toks[end - 1], Source = src };
            }
            // [Name...] [Id] [Version] [Source]
            if (end >= 3 && IsVersionToken(toks[end - 1]) && !IsPureVersionToken(toks[end - 2]))
            {
                return new WingetRow { Name = string.Join(" ", toks[..(end - 2)]), Id = toks[end - 2], Version = toks[end - 1], Available = "", Source = src };
            }
        }
        else
        {
            // [Name...] [Id] [Version]
            if (end >= 3 && !IsPureVersionToken(toks[end - 2]))
            {
                return new WingetRow { Name = string.Join(" ", toks[..(end - 2)]), Id = toks[end - 2], Version = toks[end - 1], Available = "", Source = "" };
            }
        }
        return null;
    }

    internal static int DisplayWidth(ReadOnlySpan<char> s)
    {
        int w = 0;
        foreach (var ch in s) w += CharWidth(ch);
        return w;
    }

    internal static int CharWidth(char ch)
    {
        int c = ch;
        if (c < 0x1100) return 1;
        if ((c >= 0x1100 && c <= 0x115F) || (c >= 0x2E80 && c <= 0xA4CF) || (c >= 0xAC00 && c <= 0xD7A3) ||
            (c >= 0xF900 && c <= 0xFAFF) || (c >= 0xFE30 && c <= 0xFE4F) || (c >= 0xFF00 && c <= 0xFF60) ||
            (c >= 0xFFE0 && c <= 0xFFE6)) return 2;
        return 1;
    }
}