using System;
using System.IO;

namespace Maxxing.Services;

public sealed record DevResetResult(bool Ok, string Message, string? MovedTo = null);

/// <summary>开发版测试辅助：清空开发版数据目录，回到首次安装状态。只允许操作 MaxxingDev。</summary>
public static class DevResetService
{
    public static bool IsSafeDevDir(string? dir)
    {
        if (string.IsNullOrWhiteSpace(dir)) return false;
        try
        {
            var full = Path.GetFullPath(dir).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            return string.Equals(Path.GetFileName(full), "MaxxingDev", StringComparison.OrdinalIgnoreCase);
        }
        catch { return false; }
    }

    public static string PendingMarkerPath(string dataDir)
    {
        var full = Path.GetFullPath(dataDir).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        var parent = Path.GetDirectoryName(full) ?? "";
        return Path.Combine(parent, Path.GetFileName(full) + ".reset-pending");
    }

    public static DevResetResult ResetAll()
    {
        if (!Storage.IsDevEdition) return new(false, "仅开发版支持一键恢复到原貌。");
        return ResetDirectory(Storage.DataDir);
    }

    public static DevResetResult ResetDirectory(string dataDir)
    {
        if (!IsSafeDevDir(dataDir)) return new(false, "拒绝清空非开发版数据目录。");
        try
        {
            if (Directory.Exists(dataDir))
            {
                try { Directory.Delete(dataDir, true); }
                catch { /* 有文件被占用时走重命名或下次启动清理兜底 */ }
            }
            if (!Directory.Exists(dataDir)) return new(true, "已清空开发版本机数据。");

            // 个别文件仍被系统占用时，不阻塞重置：把旧目录整体挪走，下次启动再清理。
            var full = Path.GetFullPath(dataDir).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            var parent = Path.GetDirectoryName(full);
            if (string.IsNullOrEmpty(parent)) return new(false, "无法确定数据目录的上级目录。");
            var moved = Path.Combine(parent, "MaxxingDev.reset-" + DateTime.Now.ToString("yyyyMMdd-HHmmss") + "-" + Guid.NewGuid().ToString("N")[..4]);
            try
            {
                Directory.Move(dataDir, moved);
                return new(true, "已清空开发版本机数据（旧数据目录已移走）。", moved);
            }
            catch { }

            // 目录本身也不能改名时：写一个重启标记，新进程启动后、读取任何数据前再清空。
            try
            {
                File.WriteAllText(PendingMarkerPath(dataDir), DateTime.Now.ToString("O"));
                return new(true, "已安排在下次启动时完成重置。");
            }
            catch (Exception ex)
            {
                return new(false, ex.Message);
            }
        }
        catch (Exception ex)
        {
            return new(false, ex.Message);
        }
    }

    /// <summary>启动时执行上次未完成的清空（旧进程退出后文件锁已释放）。</summary>
    public static void CompletePendingReset(string? dataDir = null)
    {
        var dir = dataDir ?? Storage.DataDir;
        if (!IsSafeDevDir(dir)) return;
        var marker = PendingMarkerPath(dir);
        if (!File.Exists(marker)) return;
        try
        {
            // 旧进程可能还在退出途中，短暂重试几次，释放文件锁后再删。
            for (int i = 0; i < 20; i++)
            {
                if (Directory.Exists(dir))
                {
                    try { Directory.Delete(dir, true); } catch { }
                }
                if (!Directory.Exists(dir))
                {
                    File.Delete(marker);
                    return;
                }
                System.Threading.Thread.Sleep(100);
            }
        }
        catch { }
    }

    public static void CleanupOldResets()
    {
        if (!Storage.IsDevEdition) return;
        try
        {
            var parent = Path.GetDirectoryName(Path.GetFullPath(Storage.DataDir).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
            if (string.IsNullOrEmpty(parent) || !Directory.Exists(parent)) return;
            foreach (var d in Directory.GetDirectories(parent, "MaxxingDev.reset-*"))
            {
                try { Directory.Delete(d, true); } catch { }
            }
        }
        catch { }
    }
}