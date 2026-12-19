using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text.Json;

namespace ClearLens.Services;

public sealed class BackupManifest
{
    public int Format { get; set; } = 1;
    public string App { get; set; } = "Maxxing";
    public string Version { get; set; } = "";
    public string Edition { get; set; } = "";
    public DateTime CreatedAt { get; set; }
    public bool IncludesCredentials { get; set; }
    public List<string> Files { get; set; } = new();
}

public sealed record BackupResult(bool Ok, string Message, int Files = 0, long Bytes = 0, BackupManifest? Manifest = null);

/// <summary>设置与数据备份/恢复：zip 内包含 manifest、业务 JSON 与电量历史；凭据默认不导出。</summary>
public static class BackupService
{
    private const string ManifestEntry = "maxxing-backup.json";
    private static readonly string[] CoreFiles =
    {
        "settings.json", "history.json", "desktop-layouts.json", "desktop-auto-baseline.json",
        "ai-usage-manual.json", "usage-time.json",
    };
    private const string CredentialFile = "ai-provider-config.json";
    private static readonly JsonSerializerOptions JsonOpts = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true,
    };

    private static string AppVersion
    {
        get
        {
            try { return typeof(BackupService).Assembly.GetName().Version?.ToString(3) ?? "0.0.0"; }
            catch { return "0.0.0"; }
        }
    }

    public static BackupResult Export(string zipPath, bool includeCredentials, string? dataDir = null)
    {
        dataDir ??= Storage.DataDir;
        string? tmp = null;
        try
        {
            if (string.IsNullOrWhiteSpace(zipPath)) return new(false, "备份路径为空。");
            var manifest = new BackupManifest
            {
                Version = AppVersion,
                Edition = Storage.EditionName,
                CreatedAt = DateTime.Now,
                IncludesCredentials = includeCredentials,
            };
            var files = new List<string>();
            if (Directory.Exists(dataDir))
            {
                foreach (var name in CoreFiles)
                {
                    var full = Path.Combine(dataDir, name);
                    if (File.Exists(full)) files.Add(name);
                }
                if (includeCredentials && File.Exists(Path.Combine(dataDir, CredentialFile))) files.Add(CredentialFile);
                var battery = Path.Combine(dataDir, "battery");
                if (Directory.Exists(battery))
                {
                    foreach (var f in Directory.EnumerateFiles(battery, "*", SearchOption.AllDirectories).OrderBy(x => x, StringComparer.OrdinalIgnoreCase))
                    {
                        var rel = Path.GetRelativePath(dataDir, f).Replace('\\', '/');
                        if (!rel.StartsWith("battery/", StringComparison.OrdinalIgnoreCase)) continue;
                        if (f.EndsWith(".tmp", StringComparison.OrdinalIgnoreCase)) continue;
                        files.Add(rel);
                    }
                }
            }
            manifest.Files = files;

            var dir = Path.GetDirectoryName(Path.GetFullPath(zipPath));
            if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
            tmp = zipPath + ".tmp-" + Guid.NewGuid().ToString("N");
            using (var fs = new FileStream(tmp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            using (var zip = new ZipArchive(fs, ZipArchiveMode.Create))
            {
                WriteText(zip, ManifestEntry, JsonSerializer.Serialize(manifest, JsonOpts));
                foreach (var rel in files)
                {
                    var src = Path.Combine(dataDir, rel.Replace('/', Path.DirectorySeparatorChar));
                    zip.CreateEntryFromFile(src, rel, CompressionLevel.Optimal);
                }
            }
            File.Move(tmp, zipPath, overwrite: true);
            tmp = null;
            long bytes = 0;
            try { bytes = new FileInfo(zipPath).Length; } catch { }
            return new(true, $"已导出 {files.Count} 个文件", files.Count, bytes, manifest);
        }
        catch (Exception ex)
        {
            AppLog.Error("导出备份失败", ex);
            if (tmp != null) { try { File.Delete(tmp); } catch { } }
            return new(false, ex.Message);
        }
    }

    public static BackupResult Inspect(string zipPath)
    {
        try
        {
            if (!File.Exists(zipPath)) return new(false, "找不到备份文件。");
            using var zip = ZipFile.OpenRead(zipPath);
            var entry = zip.GetEntry(ManifestEntry);
            if (entry == null) return new(false, "不是有效的 Maxxing 备份：缺少备份清单。");
            BackupManifest? manifest;
            using (var s = entry.Open()) manifest = JsonSerializer.Deserialize<BackupManifest>(s, JsonOpts);
            if (manifest == null || manifest.Format != 1 || !string.Equals(manifest.App, "Maxxing", StringComparison.Ordinal))
                return new(false, "备份格式不受支持或已损坏。");
            manifest.Files ??= new List<string>();
            foreach (var name in manifest.Files)
            {
                if (!IsSafeRelative(name)) return new(false, $"备份包含不安全的路径：{name}");
                if (!zip.Entries.Any(e => string.Equals(e.FullName.Replace('\\', '/'), name, StringComparison.Ordinal)))
                    return new(false, $"备份不完整，缺少文件：{name}");
            }
            long bytes = 0;
            try { bytes = new FileInfo(zipPath).Length; } catch { }
            return new(true, "备份有效", manifest.Files.Count, bytes, manifest);
        }
        catch (InvalidDataException)
        {
            return new(false, "文件不是有效的 ZIP 备份包。");
        }
        catch (Exception ex)
        {
            AppLog.Error("检查备份失败", ex);
            return new(false, ex.Message);
        }
    }

    public static BackupResult Restore(string zipPath, string? dataDir = null, bool backupCurrent = true)
    {
        dataDir ??= Storage.DataDir;
        var check = Inspect(zipPath);
        if (!check.Ok || check.Manifest == null) return check;
        var manifest = check.Manifest;
        try
        {
            using var zip = ZipFile.OpenRead(zipPath);
            var payloads = new Dictionary<string, byte[]>(StringComparer.OrdinalIgnoreCase);
            foreach (var name in manifest.Files)
            {
                var target = SafeCombine(dataDir, name);
                if (target == null) return new(false, $"备份路径越界：{name}");
                var entry = zip.Entries.FirstOrDefault(e => string.Equals(e.FullName.Replace('\\', '/'), name, StringComparison.Ordinal));
                if (entry == null) return new(false, $"备份不完整，缺少文件：{name}");
                using var s = entry.Open();
                using var ms = new MemoryStream();
                s.CopyTo(ms);
                var bytes = ms.ToArray();
                if (name.EndsWith(".json", StringComparison.OrdinalIgnoreCase))
                {
                    try { using var _ = JsonDocument.Parse(bytes); }
                    catch (JsonException) { return new(false, $"备份中的 {name} 不是有效 JSON，已取消恢复。"); }
                }
                payloads[name] = bytes;
            }

            // 覆盖前先给当前数据做一份安全备份，恢复失败也能退回
            if (backupCurrent && Directory.Exists(dataDir))
            {
                try
                {
                    var backups = Path.Combine(dataDir, "backups");
                    Directory.CreateDirectory(backups);
                    var safeZip = Path.Combine(backups, $"pre-restore-{DateTime.Now:yyyyMMdd-HHmmss}.zip");
                    Export(safeZip, includeCredentials: File.Exists(Path.Combine(dataDir, CredentialFile)), dataDir);
                }
                catch (Exception ex) { AppLog.Warn("恢复前自动备份失败", ex); }
            }

            int restored = 0;
            foreach (var kv in payloads)
            {
                var target = SafeCombine(dataDir, kv.Key);
                if (target == null) return new(false, $"备份路径越界：{kv.Key}");
                var parent = Path.GetDirectoryName(target);
                if (!string.IsNullOrEmpty(parent)) Directory.CreateDirectory(parent);
                var tmp = target + ".restore-" + Guid.NewGuid().ToString("N");
                File.WriteAllBytes(tmp, kv.Value);
                File.Move(tmp, target, overwrite: true);
                restored++;
            }
            return new(true, $"已恢复 {restored} 个文件", restored, 0, manifest);
        }
        catch (Exception ex)
        {
            AppLog.Error("恢复备份失败", ex);
            return new(false, ex.Message);
        }
    }

    private static void WriteText(ZipArchive zip, string name, string text)
    {
        var entry = zip.CreateEntry(name, CompressionLevel.Optimal);
        using var s = entry.Open();
        using var w = new StreamWriter(s);
        w.Write(text);
    }

    private static bool IsSafeRelative(string? name)
    {
        if (string.IsNullOrWhiteSpace(name)) return false;
        if (name.StartsWith("/") || name.StartsWith("\\") || name.Contains(':')) return false;
        var parts = name.Replace('\\', '/').Split('/');
        return parts.All(p => p.Length > 0 && p != "." && p != "..");
    }

    private static string? SafeCombine(string root, string relative)
    {
        if (!IsSafeRelative(relative)) return null;
        var baseDir = Path.GetFullPath(root).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
        var full = Path.GetFullPath(Path.Combine(baseDir, relative.Replace('/', Path.DirectorySeparatorChar)));
        return full.StartsWith(baseDir, StringComparison.OrdinalIgnoreCase) ? full : null;
    }
}

/// <summary>导出不含隐私的诊断包：版本/系统信息和本地日志，不含设置、凭据、历史。</summary>
public static class DiagnosticsService
{
    public static string CreatePackage(string zipPath, string? dataDir = null)
    {
        dataDir ??= Storage.DataDir;
        var logDir = Path.Combine(dataDir, "logs");
        var dir = Path.GetDirectoryName(Path.GetFullPath(zipPath));
        if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
        var info = new System.Text.StringBuilder();
        info.AppendLine("Maxxing 诊断信息");
        info.AppendLine("版本：" + (typeof(DiagnosticsService).Assembly.GetName().Version?.ToString(3) ?? "0.0.0"));
        info.AppendLine("版本类型：" + Storage.EditionName);
        info.AppendLine("系统：" + Environment.OSVersion.VersionString + (Environment.Is64BitOperatingSystem ? " · 64 位" : ""));
        info.AppendLine("运行时：.NET " + Environment.Version);
        info.AppendLine("生成时间：" + DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss"));
        info.AppendLine("数据目录：" + AppLog.SanitizeText(dataDir));
        info.AppendLine("日志目录：" + AppLog.SanitizeText(logDir));

        using (var fs = new FileStream(zipPath, FileMode.Create, FileAccess.Write, FileShare.None))
        using (var zip = new ZipArchive(fs, ZipArchiveMode.Create))
        {
            var entry = zip.CreateEntry("info.txt", CompressionLevel.Optimal);
            using (var s = entry.Open())
            using (var w = new StreamWriter(s)) w.Write(info.ToString());
            if (Directory.Exists(logDir))
            {
                foreach (var f in Directory.EnumerateFiles(logDir, "*", SearchOption.TopDirectoryOnly))
                {
                    var name = Path.GetFileName(f);
                    if (!name.EndsWith(".log", StringComparison.OrdinalIgnoreCase) && !name.EndsWith(".log.old", StringComparison.OrdinalIgnoreCase)) continue;
                    zip.CreateEntryFromFile(f, "logs/" + name, CompressionLevel.Optimal);
                }
            }
        }
        return zipPath;
    }
}