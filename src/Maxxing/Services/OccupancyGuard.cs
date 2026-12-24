using System.IO;
using Maxxing.Models;

namespace Maxxing.Services;

public sealed class GuardHit
{
    public string Path { get; set; } = "";
    public OccupancyDiagnosis Diagnosis { get; set; } = new();
    public List<OccupierItem> Items { get; set; } = new();
}

/// <summary>
/// 占用哨兵：按守护清单轮询 Restart Manager 与目录进程，命中后交给界面弹卡片。
/// 同一个路径 10 分钟内只提醒一次，避免刷屏。
/// </summary>
public static class OccupancyGuard
{
    // 跨线程（UI 点击忽略/后台定时扫描）共享，使用 ConcurrentDictionary 消除普通 Dictionary 无锁并发读写导致的桶损坏/死循环风险
    private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, DateTime> Cooldown = new(StringComparer.OrdinalIgnoreCase);

    public static async Task<GuardHit?> ScanAsync(IReadOnlyList<string> paths, CancellationToken ct = default)
    {
        foreach (var raw in paths)
        {
            if (ct.IsCancellationRequested) return null;
            string path = raw;
            if (string.IsNullOrWhiteSpace(path)) continue;
            bool isFile = File.Exists(path);
            bool isDir = Directory.Exists(path);
            if (!isFile && !isDir) continue;
            if (Cooldown.TryGetValue(path, out var last) && (DateTime.Now - last) < TimeSpan.FromMinutes(10)) continue;

            OccupancyDiagnosis diag;
            try { diag = await OccupancyService.DiagnoseAsync(path, ct); }
            catch { continue; }

            var items = diag.Occupiers
                .Where(o => o.Kind == OccupierKind.Process)
                .Where(o => o.Risk != OccupancyRisk.Protected)
                .ToList();
            if (items.Count == 0) continue;

            Cooldown[path] = DateTime.Now;
            return new GuardHit { Path = path, Diagnosis = diag, Items = items };
        }
        return null;
    }

    public static void Forget(string path) => Cooldown.TryRemove(path, out _);
    public static void ForgetAll() => Cooldown.Clear();
}