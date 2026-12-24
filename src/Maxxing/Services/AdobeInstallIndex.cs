using System;
using System.Collections.Generic;
using System.IO;
using System.Text;

namespace Maxxing.Services;

/// <summary>
/// Adobe 官方安装器数据库（HDPIM，hdpim.db）只读索引。
/// Adobe Photoshop / Illustrator / Premiere 等官方安装版在软件目录内不放卸载 exe，
/// 是否属于官方安装以 Adobe 安装数据库 caps\hdpim.db 记录的 InstallDir 为准（卸载描述 .pimx 亦登记在此）。
/// 无需 SQLite 依赖：hdpim.db 中 InstallDir 以 UTF-8 原样明文落盘，读取原始字节做边界精确匹配即可，不写库、不建 WAL。
/// </summary>
public sealed class AdobeInstallIndex
{
    private string _latin1Text = "";
    private readonly List<string> _explicitDirs = new();

    public static AdobeInstallIndex Load()
    {
        var idx = new AdobeInstallIndex();
        var candidates = new List<string>();
        string? cf86 = Environment.GetEnvironmentVariable("CommonProgramFiles(x86)");
        string? cf = Environment.GetEnvironmentVariable("CommonProgramFiles");
        if (!string.IsNullOrWhiteSpace(cf86)) candidates.Add(Path.Combine(cf86, "Adobe", "caps", "hdpim.db"));
        if (!string.IsNullOrWhiteSpace(cf)) candidates.Add(Path.Combine(cf, "Adobe", "caps", "hdpim.db"));
        candidates.Add(@"C:\Program Files (x86)\Common Files\Adobe\caps\hdpim.db");
        candidates.Add(@"C:\Program Files\Common Files\Adobe\caps\hdpim.db");

        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var p in candidates)
        {
            if (!seen.Add(p) || !File.Exists(p)) continue;
            try
            {
                var fi = new FileInfo(p);
                if (fi.Length <= 0 || fi.Length > 64 * 1024 * 1024) continue;
                byte[] raw = File.ReadAllBytes(p);
                // UTF-8 字符串中纯 ASCII 部分与 Latin1 一一对应，直接 Latin1 解码保留字节位置；
                // 非 ASCII 中文路径按 UTF-8 字节切片查找（见 ContainsUtf8）。
                idx._latin1Text += Encoding.Latin1.GetString(raw) + "\n";
                // 同时保留 UTF-8 字节副本供非 ASCII 路径匹配
                idx._utf8Blobs.Add(raw);
            }
            catch { }
        }
        return idx;
    }

    private readonly List<byte[]> _utf8Blobs = new();

    public bool IsAvailable => _latin1Text.Length > 0 || _utf8Blobs.Count > 0;

    /// <summary>
    /// 判断目录 dir 本身或其任一非盘根祖先目录是否为 Adobe 官方安装器登记的安装目录。
    /// 匹配规则：候选完整路径（以盘符 X:\ 开头，天然对齐存储路径起点）在 hdpim.db 中出现，
    /// 且紧跟字符不是 '/'，即命中安装根或其直接下级路径（不会把前缀相同的兄弟目录如 FooBar 误判为 Foo）。
    /// </summary>
    public bool IsOfficialInstallPath(string? dir)
    {
        if (string.IsNullOrEmpty(_latin1Text) && _utf8Blobs.Count == 0) return false;
        if (string.IsNullOrWhiteSpace(dir) || dir.Length < 6) return false;

        string cur;
        try { cur = Path.GetFullPath(dir.Trim().Trim('"')).TrimEnd('\\'); }
        catch { return false; }

        int guard = 0;
        while (cur.Length >= 6 && guard++ < 24)
        {
            if (!cur.Contains(@"\Windows\", StringComparison.OrdinalIgnoreCase) && MatchesDir(cur))
                return true;

            string? parent = null;
            try { parent = Directory.GetParent(cur)?.FullName.TrimEnd('\\'); } catch { }
            if (string.IsNullOrEmpty(parent) || parent.Length < 3 || parent.Equals(cur, StringComparison.OrdinalIgnoreCase))
                break;
            cur = parent;
        }
        return false;
    }

    private bool MatchesDir(string fullDir)
    {
        if (_latin1Text.Length > 0)
        {
            int pos = 0;
            while (true)
            {
                int i = _latin1Text.IndexOf(fullDir, pos, StringComparison.OrdinalIgnoreCase);
                if (i < 0) break;
                int end = i + fullDir.Length;
                if (end >= _latin1Text.Length || (_latin1Text[end] != '/' && _latin1Text[end] != '\\'))
                    return true;
                // 若紧跟着 '\'，说明存的是其子路径（子路径都在该安装目录内），同样说明属于该 Adobe 安装
                if (end < _latin1Text.Length && _latin1Text[end] == '\\') return true;
                pos = i + 1;
            }
        }

        // 非 ASCII（如中文目录名）：按 UTF-8 字节匹配完整目录路径
        if (_utf8Blobs.Count > 0)
        {
            byte[] needle = Encoding.UTF8.GetBytes(fullDir);
            foreach (var blob in _utf8Blobs)
            {
                int idx = IndexOfBytes(blob, needle, 0);
                while (idx >= 0)
                {
                    int end = idx + needle.Length;
                    if (end >= blob.Length || blob[end] != (byte)'/')
                        return true;
                    idx = IndexOfBytes(blob, needle, idx + 1);
                }
            }
        }
        return false;
    }

    private static int IndexOfBytes(byte[] haystack, byte[] needle, int start)
    {
        if (needle.Length == 0 || start >= haystack.Length) return -1;
        int last = haystack.Length - needle.Length;
        byte first = needle[0];
        for (int i = start; i <= last; i++)
        {
            if (haystack[i] != first) continue;
            bool ok = true;
            for (int j = 1; j < needle.Length; j++)
            {
                if (haystack[i + j] != needle[j]) { ok = false; break; }
            }
            if (ok) return i;
        }
        return -1;
    }
}
