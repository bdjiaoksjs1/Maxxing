using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Maxxing.Models;

namespace Maxxing.Services;

/// <summary>
/// 三平台 AI 用量读取：
/// 1) WorkBuddy：直接只读打开本机 workbuddy.db，按会话汇总 session_usage.credit_json（真实平台额度）；
/// 2) DeepSeek Harness：读取本机会话缓存里的真实 token 统计与客户端本地余额缓存，成本按本地价目表估算并明确标注；
/// 3) 豆包：没有公开的个人额度接口、本地也不保存单任务消耗，因此提供手动记账，不编造自动数据。
/// </summary>
public static class AiUsageService
{
    private static readonly JsonSerializerOptions JsonOpt = new()
    {
        WriteIndented = true,
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    private static string ResolveUserDir(string? custom, string fallback)
    {
        string s = (custom ?? "").Trim().Trim('"');
        if (s.Length == 0) return fallback;
        if (s == "~" || s.StartsWith("~\\", StringComparison.Ordinal) || s.StartsWith("~/", StringComparison.Ordinal))
            s = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), s.Length > 2 ? s[2..] : "");
        try { return Path.GetFullPath(Environment.ExpandEnvironmentVariables(s)); } catch { return fallback; }
    }

    private static string WorkBuddyRootDir => ResolveUserDir(AiQuotaConfig.ExtraFor("workbuddy"),
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".workbuddy"));
    private static string DeepSeekRootDir => ResolveUserDir(AiQuotaConfig.ExtraFor("deepseek"),
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".dsh"));

    public static string WorkBuddyDbPath => Path.Combine(WorkBuddyRootDir, "workbuddy.db");
    public static string DeepSeekSessionsDir => Path.Combine(DeepSeekRootDir, "storages", "session_projcache", "sessions");
    public static string DeepSeekPriceBookPath => Path.Combine(DeepSeekRootDir, "storages", "dsh-context", "price-book.v1.json");
    public static string WorkBuddyPluginUsagePath => Path.Combine(DeepSeekRootDir, "dsh-model", "usage.json");
    public static string DeepSeekLocalStorageDir => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "@deepseek-ai", "dsh-desktop", "Local Storage", "leveldb");
    public static string ManualLedgerPath => Path.Combine(Storage.DataDir, "ai-usage-manual.json");

    public static AiUsageSnapshot Load()
    {
        var snap = new AiUsageSnapshot { ScannedAt = DateTime.Now };
        bool wbAllowed = !Storage.IsDevEdition || AiQuotaConfig.IsConfigured("workbuddy");
        bool dsAllowed = !Storage.IsDevEdition || AiQuotaConfig.IsConfigured("deepseek");
        if (wbAllowed)
        {
            try { snap.WorkBuddySessions = LoadWorkBuddySessions(out string err); snap.WorkBuddyError = err; }
            catch (Exception ex) { snap.WorkBuddyError = "读取 WorkBuddy 失败：" + ex.Message; }
            try { LoadWorkBuddyBalance(snap); } catch { }
        }
        if (dsAllowed)
        {
            try { snap.DeepSeekSessions = LoadDeepSeekSessions(snap, out string err); snap.DeepSeekError = err; }
            catch (Exception ex) { snap.DeepSeekError = "读取 DeepSeek 失败：" + ex.Message; }
            try { LoadDeepSeekBalance(snap); } catch { }
        }
        try { snap.DoubaoEntries = LoadManualEntries(); } catch (Exception ex) { snap.DoubaoError = "读取豆包记账失败：" + ex.Message; }
        return snap;
    }

    private static string CleanTitle(string? s)
    {
        if (string.IsNullOrWhiteSpace(s)) return "（未命名任务）";
        string t = Regex.Replace(s, @"\s+", " ").Trim();
        return t.Length > 64 ? t[..64] + "…" : t;
    }

    private static DateTime FromUnixTime(long v)
    {
        try
        {
            if (v <= 0) return DateTime.MinValue;
            return v > 100_000_000_000 ? DateTimeOffset.FromUnixTimeMilliseconds(v).LocalDateTime : DateTimeOffset.FromUnixTimeSeconds(v).LocalDateTime;
        }
        catch { return DateTime.MinValue; }
    }

    // ==================== WorkBuddy ====================
    private static List<UsageSession> LoadWorkBuddySessions(out string error)
    {
        error = "";
        string dbPath = WorkBuddyDbPath;
        if (!File.Exists(dbPath)) { error = "没有找到 WorkBuddy 本地数据库（~/.workbuddy/workbuddy.db）。"; return new(); }
        string? tempDir = null;
        try
        {
            string query = @"SELECT u.session_id, IFNULL(u.credit_json,''), IFNULL(u.updated_at,0),
                IFNULL(s.title,''), IFNULL(s.custom_title,''), IFNULL(s.created_at,0),
                IFNULL(s.updated_at,0), IFNULL(s.last_activity_at,0)
                FROM session_usage u LEFT JOIN sessions s ON s.id = u.session_id";
            List<(string sid, string credit, long uAt, string title, string custom, long created, long sUpd, long lastAct)> rows;
            try
            {
                rows = QueryWorkBuddy(dbPath, query);
            }
            catch
            {
                // 数据库被占用或 WAL 只读打开失败时，复制一份到临时目录再读（只读副本，不改原库）
                tempDir = Path.Combine(Path.GetTempPath(), "Maxxing", "wb_" + Guid.NewGuid().ToString("N"));
                Directory.CreateDirectory(tempDir);
                string copy = Path.Combine(tempDir, "workbuddy.db");
                CopyShared(dbPath, copy);
                foreach (var suffix in new[] { "-wal", "-shm" })
                    if (File.Exists(dbPath + suffix)) CopyShared(dbPath + suffix, copy + suffix);
                rows = QueryWorkBuddy(copy, query);
            }

            var list = new List<UsageSession>();
            foreach (var r in rows)
            {
                decimal sum = 0m;
                int turns = 0;
                try
                {
                    using var doc = JsonDocument.Parse(string.IsNullOrWhiteSpace(r.credit) ? "{}" : r.credit);
                    if (doc.RootElement.ValueKind == JsonValueKind.Object)
                    {
                        foreach (var p in doc.RootElement.EnumerateObject())
                        {
                            turns++;
                            if (p.Value.ValueKind == JsonValueKind.Number && p.Value.TryGetDecimal(out decimal dv)) sum += dv;
                            else if (p.Value.ValueKind == JsonValueKind.String && decimal.TryParse(p.Value.GetString(), NumberStyles.Float, CultureInfo.InvariantCulture, out decimal sv)) sum += sv;
                        }
                    }
                }
                catch { continue; }
                if (sum <= 0) continue;

                DateTime when = FromUnixTime(r.lastAct);
                if (when == DateTime.MinValue) when = FromUnixTime(r.sUpd);
                if (when == DateTime.MinValue) when = FromUnixTime(r.uAt);
                if (when == DateTime.MinValue) when = FromUnixTime(r.created);
                string title = !string.IsNullOrWhiteSpace(r.custom) ? r.custom : r.title;
                list.Add(new UsageSession
                {
                    Platform = UsagePlatform.WorkBuddy,
                    SessionId = r.sid,
                    Title = CleanTitle(title),
                    LastActive = when == DateTime.MinValue ? DateTime.Now : when,
                    Turns = turns,
                    Credits = sum,
                });
            }
            return list.OrderByDescending(x => x.LastActive).ToList();
        }
        finally
        {
            if (tempDir != null) { try { Directory.Delete(tempDir, true); } catch { } }
        }
    }

    private static void CopyShared(string src, string dst)
    {
        using var fs = new FileStream(src, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        using var to = new FileStream(dst, FileMode.Create, FileAccess.Write, FileShare.None);
        fs.CopyTo(to);
    }

    private static List<(string, string, long, string, string, long, long, long)> QueryWorkBuddy(string dbPath, string sql)
    {
        var rows = new List<(string, string, long, string, string, long, long, long)>();
        byte[] pathZ = Encoding.UTF8.GetBytes(dbPath + "\0");
        byte[] sqlZ = Encoding.UTF8.GetBytes(sql + "\0");
        int rc = sqlite3_open_v2(pathZ, out IntPtr db, 0x00000001, IntPtr.Zero); // SQLITE_OPEN_READONLY
        if (rc != 0) { string msg = db != IntPtr.Zero ? ErrMsg(db) : "open rc=" + rc; if (db != IntPtr.Zero) sqlite3_close(db); throw new IOException(msg); }
        try
        {
            sqlite3_busy_timeout(db, 2000);
            rc = sqlite3_prepare_v2(db, sqlZ, -1, out IntPtr stmt, IntPtr.Zero);
            if (rc != 0) throw new IOException(ErrMsg(db));
            try
            {
                while ((rc = sqlite3_step(stmt)) == 100) // SQLITE_ROW
                {
                    rows.Add((ColText(stmt, 0), ColText(stmt, 1), ColLong(stmt, 2), ColText(stmt, 3), ColText(stmt, 4), ColLong(stmt, 5), ColLong(stmt, 6), ColLong(stmt, 7)));
                }
                if (rc != 101) throw new IOException(ErrMsg(db));
            }
            finally { sqlite3_finalize(stmt); }
            return rows;
        }
        finally { sqlite3_close(db); }
    }

    private static void LoadWorkBuddyBalance(AiUsageSnapshot snap)
    {
        if (!File.Exists(WorkBuddyPluginUsagePath)) return;
        using var doc = JsonDocument.Parse(File.ReadAllText(WorkBuddyPluginUsagePath));
        if (doc.RootElement.ValueKind != JsonValueKind.Array) return;
        foreach (var item in doc.RootElement.EnumerateArray())
        {
            if (item.ValueKind != JsonValueKind.Object) continue;
            if (!item.TryGetProperty("source", out var src) || src.GetString() != "workbuddy") continue;
            if (item.TryGetProperty("credits", out var cr) && cr.ValueKind == JsonValueKind.Object)
            {
                if (cr.TryGetProperty("remaining", out var rem) && rem.TryGetDecimal(out decimal remV)) snap.WorkBuddyBalanceRemaining = remV;
                if (cr.TryGetProperty("total", out var tot) && tot.TryGetDecimal(out decimal totV)) snap.WorkBuddyBalanceTotal = totV;
            }
            if (item.TryGetProperty("fetchedAt", out var fa) && DateTimeOffset.TryParse(fa.GetString(), out var dto))
                snap.WorkBuddyBalanceUpdated = dto.ToLocalTime().ToString("MM-dd HH:mm");
            break;
        }
    }

    // ==================== DeepSeek Harness ====================
    private sealed class PriceEntry { public decimal Input, Output, CacheRead, CacheWrite; }

    private static Dictionary<string, PriceEntry> LoadDeepSeekPrices(string model)
    {
        var dict = new Dictionary<string, PriceEntry>(StringComparer.OrdinalIgnoreCase);
        try
        {
            if (!File.Exists(DeepSeekPriceBookPath)) return dict;
            using var doc = JsonDocument.Parse(File.ReadAllText(DeepSeekPriceBookPath));
            if (!doc.RootElement.TryGetProperty("source", out var src) || !src.TryGetProperty("deepseek", out var ds)) return dict;
            if (!ds.TryGetProperty("models", out var models) || models.ValueKind != JsonValueKind.Object) return dict;
            foreach (var m in models.EnumerateObject())
            {
                if (m.Value.ValueKind != JsonValueKind.Object || !m.Value.TryGetProperty("cost", out var c)) continue;
                decimal Get(string k) => c.TryGetProperty(k, out var v) && v.TryGetDecimal(out decimal d) ? d : 0m;
                dict[m.Name] = new PriceEntry { Input = Get("input"), Output = Get("output"), CacheRead = Get("cache_read"), CacheWrite = Get("input") };
            }
        }
        catch { }
        return dict;
    }

    private static bool TryRowVal(JsonElement rows, string key, out JsonElement val)
    {
        val = default;
        if (rows.ValueKind != JsonValueKind.Object || !rows.TryGetProperty(key, out var row) || row.ValueKind != JsonValueKind.Object) return false;
        if (!row.TryGetProperty("val", out val) || val.ValueKind == JsonValueKind.Null || val.ValueKind == JsonValueKind.Undefined) return false;
        return true;
    }

    private static long GetLong(JsonElement obj, string key)
    {
        if (obj.ValueKind != JsonValueKind.Object || !obj.TryGetProperty(key, out var v)) return 0;
        if (v.ValueKind == JsonValueKind.Number)
        {
            if (v.TryGetInt64(out long l)) return l;
            if (v.TryGetDouble(out double d)) return (long)d;
        }
        if (v.ValueKind == JsonValueKind.String && long.TryParse(v.GetString(), out long parsed)) return parsed;
        return 0;
    }

    private static List<UsageSession> LoadDeepSeekSessions(AiUsageSnapshot snap, out string error)
    {
        error = "";
        var list = new List<UsageSession>();
        if (!Directory.Exists(DeepSeekSessionsDir)) { error = "没有找到 DeepSeek Harness 的本地会话缓存（~/.dsh/storages/session_projcache/sessions）。"; return list; }
        var prices = LoadDeepSeekPrices("");
        foreach (var file in Directory.EnumerateFiles(DeepSeekSessionsDir, "session-*.json"))
        {
            try
            {
                using var fs = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                using var doc = JsonDocument.Parse(fs);
                var root = doc.RootElement;
                if (!root.TryGetProperty("record", out var record)) continue;
                if (!record.TryGetProperty("rows", out var rows) || rows.ValueKind != JsonValueKind.Object) continue;
                if (!TryRowVal(rows, "tokenUsage", out var tu) || !tu.TryGetProperty("totals", out var totals)) continue;

                long uncached = GetLong(totals, "uncachedInputTokens");
                long output = GetLong(totals, "outputTokens");
                long cacheRead = GetLong(totals, "cacheReadTokens");
                long cacheWrite = GetLong(totals, "cacheWriteTokens");
                if (uncached + output + cacheRead + cacheWrite <= 0) continue;

                string title = "";
                if (TryRowVal(rows, "title", out var tEl) && tEl.ValueKind == JsonValueKind.String) title = tEl.GetString() ?? "";
                DateTime when = DateTime.MinValue;
                if (TryRowVal(rows, "sessionListMetadata", out var meta) && meta.ValueKind == JsonValueKind.Object)
                    when = FromUnixTime(GetLong(meta, "lastPromptAt"));
                if (when == DateTime.MinValue && record.TryGetProperty("identity", out var ident))
                    when = FromUnixTime(GetLong(ident, "createdAt"));

                string model = "未记录";
                string provider = "";
                if (TryRowVal(rows, "modelSelection", out var ms) && ms.ValueKind == JsonValueKind.Object
                    && ms.TryGetProperty("lastUsed", out var lu) && lu.ValueKind == JsonValueKind.Object)
                {
                    if (lu.TryGetProperty("model", out var mEl) && mEl.ValueKind == JsonValueKind.String) model = mEl.GetString() ?? "未记录";
                    if (lu.TryGetProperty("provider", out var pEl) && pEl.ValueKind == JsonValueKind.String) provider = pEl.GetString() ?? "";
                }

                int turns = 0;
                if (TryRowVal(rows, "tokenUsage", out var tu2) && tu2.TryGetProperty("last", out var last) && last.ValueKind == JsonValueKind.Object)
                    turns = (int)GetLong(last, "turn");

                decimal? cost = null;
                if (prices.TryGetValue(model, out var pr))
                {
                    cost = (uncached * pr.Input + output * pr.Output + cacheRead * pr.CacheRead + cacheWrite * pr.CacheWrite) / 1_000_000m;
                    snap.DeepSeekCostEstimated = true;
                    snap.DeepSeekPriceModel = model;
                }

                list.Add(new UsageSession
                {
                    Platform = UsagePlatform.DeepSeek,
                    SessionId = Path.GetFileNameWithoutExtension(file),
                    Title = CleanTitle(title),
                    LastActive = when == DateTime.MinValue ? DateTime.Now : when,
                    Turns = turns,
                    InputTokens = uncached,
                    OutputTokens = output,
                    CacheReadTokens = cacheRead,
                    CacheWriteTokens = cacheWrite,
                    EstimatedCostUsd = cost,
                    Model = model + (provider.Length > 0 ? $" · {provider}" : ""),
                });
            }
            catch { }
        }
        return list.OrderByDescending(x => x.LastActive).ToList();
    }

    private static void LoadDeepSeekBalance(AiUsageSnapshot snap)
    {
        if (!Directory.Exists(DeepSeekLocalStorageDir)) return;
        byte[] key = Encoding.ASCII.GetBytes("dsh-context:platform-balance");
        var files = new DirectoryInfo(DeepSeekLocalStorageDir).GetFiles()
            .Where(f => f.Extension.Equals(".log", StringComparison.OrdinalIgnoreCase) || f.Extension.Equals(".ldb", StringComparison.OrdinalIgnoreCase))
            .OrderByDescending(f => f.LastWriteTimeUtc)
            .ToList();
        foreach (var f in files)
        {
            byte[] data;
            try
            {
                using var fs = new FileStream(f.FullName, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                if (fs.Length > 32 * 1024 * 1024) continue;
                data = new byte[fs.Length];
                int read = 0;
                while (read < data.Length)
                {
                    int n = fs.Read(data, read, data.Length - read);
                    if (n <= 0) break;
                    read += n;
                }
            }
            catch { continue; }

            int idx = LastIndexOf(data, key, data.Length);
            if (idx < 0) continue;
            int start = idx + key.Length;
            while (start < data.Length && data[start] != (byte)'{') start++;
            if (start >= data.Length) continue;
            int end = MatchBrace(data, start);
            if (end <= start) continue;
            try
            {
                string json = Encoding.UTF8.GetString(data, start, end - start + 1);
                using var doc = JsonDocument.Parse(json);
                var root = doc.RootElement;
                if (root.TryGetProperty("at", out var atEl) && atEl.TryGetInt64(out long at))
                    snap.DeepSeekBalanceAt = DateTimeOffset.FromUnixTimeMilliseconds(at).LocalDateTime;
                if (root.TryGetProperty("balances", out var bals) && bals.TryGetProperty("account", out var acc)
                    && acc.TryGetProperty("balances", out var arr) && arr.ValueKind == JsonValueKind.Array)
                {
                    foreach (var b in arr.EnumerateArray())
                    {
                        if (b.TryGetProperty("currency", out var cur) && cur.GetString() == "CNY"
                            && b.TryGetProperty("total", out var tot) && tot.TryGetDecimal(out decimal total))
                        {
                            snap.DeepSeekBalanceCny = total;
                            return;
                        }
                    }
                }
            }
            catch { }
        }
    }

    private static int LastIndexOf(byte[] data, byte[] pattern, int endExclusive)
    {
        for (int i = Math.Min(endExclusive - 1, data.Length - pattern.Length); i >= 0; i--)
        {
            bool ok = true;
            for (int j = 0; j < pattern.Length; j++) if (data[i + j] != pattern[j]) { ok = false; break; }
            if (ok) return i;
        }
        return -1;
    }

    private static int MatchBrace(byte[] data, int open)
    {
        int depth = 0;
        bool inString = false;
        for (int i = open; i < data.Length; i++)
        {
            byte c = data[i];
            if (inString)
            {
                if (c == (byte)'\\') { i++; continue; }
                if (c == (byte)'"') inString = false;
                continue;
            }
            if (c == (byte)'"') { inString = true; continue; }
            if (c == (byte)'{') depth++;
            else if (c == (byte)'}')
            {
                depth--;
                if (depth == 0) return i;
            }
        }
        return -1;
    }

    // ==================== 豆包手动记账 ====================
    public static List<ManualUsageEntry> LoadManualEntries()
    {
        try
        {
            if (File.Exists(ManualLedgerPath))
                return (JsonSerializer.Deserialize<List<ManualUsageEntry>>(File.ReadAllText(ManualLedgerPath)) ?? new()).OrderByDescending(e => e.Date).ThenByDescending(e => e.Id).ToList();
        }
        catch { }
        return new List<ManualUsageEntry>();
    }

    public static void SaveManualEntries(List<ManualUsageEntry> entries)
    {
        Directory.CreateDirectory(Storage.DataDir);
        AtomicFile.WriteAllText(ManualLedgerPath, JsonSerializer.Serialize(entries, JsonOpt));
    }

    public static ManualUsageEntry AddManualEntry(List<ManualUsageEntry> entries, string taskName, decimal amount, DateTime date, string note = "")
    {
        if (string.IsNullOrWhiteSpace(taskName)) throw new ArgumentException("请填写任务名称。");
        if (amount <= 0) throw new ArgumentException("消耗额度必须大于 0。");
        var e = new ManualUsageEntry
        {
            Date = date.Date,
            TaskName = CleanTitle(taskName),
            Amount = amount,
            Note = note.Trim(),
        };
        entries.Insert(0, e);
        SaveManualEntries(entries);
        return e;
    }

    public static void RemoveManualEntry(List<ManualUsageEntry> entries, string id)
    {
        entries.RemoveAll(e => e.Id == id);
        SaveManualEntries(entries);
    }

    // ==================== SQLite P/Invoke（使用 Windows 自带 winsqlite3.dll，不引入第三方依赖） ====================
    [DllImport("winsqlite3.dll", CallingConvention = CallingConvention.Cdecl)]
    private static extern int sqlite3_open_v2(byte[] filename, out IntPtr ppDb, int flags, IntPtr zVfs);

    [DllImport("winsqlite3.dll", CallingConvention = CallingConvention.Cdecl)]
    private static extern int sqlite3_close(IntPtr db);

    [DllImport("winsqlite3.dll", CallingConvention = CallingConvention.Cdecl)]
    private static extern int sqlite3_busy_timeout(IntPtr db, int ms);

    [DllImport("winsqlite3.dll", CallingConvention = CallingConvention.Cdecl)]
    private static extern int sqlite3_prepare_v2(IntPtr db, byte[] zSql, int nByte, out IntPtr ppStmt, IntPtr pzTail);

    [DllImport("winsqlite3.dll", CallingConvention = CallingConvention.Cdecl)]
    private static extern int sqlite3_step(IntPtr stmt);

    [DllImport("winsqlite3.dll", CallingConvention = CallingConvention.Cdecl)]
    private static extern IntPtr sqlite3_column_text(IntPtr stmt, int iCol);

    [DllImport("winsqlite3.dll", CallingConvention = CallingConvention.Cdecl)]
    private static extern long sqlite3_column_int64(IntPtr stmt, int iCol);

    [DllImport("winsqlite3.dll", CallingConvention = CallingConvention.Cdecl)]
    private static extern IntPtr sqlite3_errmsg(IntPtr db);

    [DllImport("winsqlite3.dll", CallingConvention = CallingConvention.Cdecl)]
    private static extern int sqlite3_finalize(IntPtr stmt);

    private static string ErrMsg(IntPtr db) => Marshal.PtrToStringUTF8(sqlite3_errmsg(db)) ?? "SQLite 错误";
    private static string ColText(IntPtr stmt, int col)
    {
        IntPtr p = sqlite3_column_text(stmt, col);
        return p == IntPtr.Zero ? "" : (Marshal.PtrToStringUTF8(p) ?? "");
    }
    private static long ColLong(IntPtr stmt, int col) => sqlite3_column_int64(stmt, col);
}