using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading.Tasks;

namespace Maxxing.Services;

/// <summary>
/// 通过 Windows Installer 原生只读 API（msi.dll）枚举本机真实存在的 MSI 产品。
/// 严禁使用 WMI Win32_Product（微软官方确认每次查询都会触发 MSI 自修复、极慢且有系统副作用）。
/// </summary>
public static class MsiProductIndex
{
    public sealed record Info(string Code, string Name, string Version, string Publisher, string Location, string Icon);

    private static readonly object Gate = new();
    private static HashSet<string>? _codesCache;
    private static DateTime _codesCacheAt = DateTime.MinValue;
    private static readonly Dictionary<string, Info?> InfoCache = new(StringComparer.OrdinalIgnoreCase);

    [DllImport("msi.dll", CharSet = CharSet.Unicode)]
    private static extern uint MsiEnumProductsW(uint iProductIndex, StringBuilder lpProductBuf);

    [DllImport("msi.dll", CharSet = CharSet.Unicode)]
    private static extern uint MsiGetProductInfoW(string product, string attribute, StringBuilder valueBuf, ref uint cchValueBuf);

    /// <summary>枚举本机 MSI 产品 GUID 集合（带大括号 {GUID}）。90 秒内复用缓存；forceRefresh 强制重读。</summary>
    public static HashSet<string> EnumerateCodes(bool forceRefresh = false)
    {
        lock (Gate)
        {
            if (!forceRefresh && _codesCache != null && (DateTime.UtcNow - _codesCacheAt).TotalSeconds < 90)
                return new HashSet<string>(_codesCache, StringComparer.OrdinalIgnoreCase);
        }

        var list = new List<string>();
        try
        {
            var codeBuf = new StringBuilder(64);
            for (uint i = 0; i < 8000; i++)
            {
                codeBuf.Clear();
                uint r = MsiEnumProductsW(i, codeBuf);
                if (r != 0) break; // 259 ERROR_NO_MORE_ITEMS 或其它错误都结束
                string code = codeBuf.ToString();
                if (code.Length > 0) list.Add(code);
            }
        }
        catch { }

        var set = new HashSet<string>(list, StringComparer.OrdinalIgnoreCase);
        lock (Gate)
        {
            _codesCache = set;
            _codesCacheAt = DateTime.UtcNow;
        }
        return new HashSet<string>(set, StringComparer.OrdinalIgnoreCase);
    }

    public static Info? Find(string? code, bool bypassCache = false)
    {
        if (string.IsNullOrWhiteSpace(code)) return null;
        code = code.Trim();
        lock (Gate)
        {
            if (!bypassCache && InfoCache.TryGetValue(code, out var cached)) return cached;
        }

        Info? info = null;
        try
        {
            info = new Info(
                code,
                Get(code, "ProductName"),
                Get(code, "VersionString"),
                Get(code, "Publisher"),
                Get(code, "InstallLocation"),
                Get(code, "ProductIcon"));
            if (string.IsNullOrWhiteSpace(info.Name) && string.IsNullOrWhiteSpace(info.Location) && string.IsNullOrWhiteSpace(info.Version))
                info = null;
        }
        catch { info = null; }

        lock (Gate) InfoCache[code] = info;
        return info;
    }

    public static List<Info> EnumerateAll()
    {
        var codes = EnumerateCodes();
        return codes.Select(c => Find(c)).Where(x => x != null).Select(x => x!).ToList();
    }

    private static string Get(string code, string attr)
    {
        try
        {
            var sb = new StringBuilder(2048);
            uint len = (uint)sb.Capacity;
            uint r = MsiGetProductInfoW(code, attr, sb, ref len);
            if (r == 234) // ERROR_MORE_DATA
            {
                sb = new StringBuilder(Math.Min((int)len + 32, 32768));
                len = (uint)sb.Capacity;
                r = MsiGetProductInfoW(code, attr, sb, ref len);
            }
            return r == 0 ? sb.ToString().Trim() : "";
        }
        catch { return ""; }
    }

    /// <summary>提取字符串中第一个形如 {XXXXXXXX-XXXX-...} 的产品 GUID。</summary>
    public static string ExtractGuid(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return "";
        var m = System.Text.RegularExpressions.Regex.Match(raw, @"\{[0-9A-Fa-f]{8}-[0-9A-Fa-f]{4}-[0-9A-Fa-f]{4}-[0-9A-Fa-f]{4}-[0-9A-Fa-f]{12}\}");
        return m.Success ? m.Value.ToUpperInvariant() : "";
    }
}
