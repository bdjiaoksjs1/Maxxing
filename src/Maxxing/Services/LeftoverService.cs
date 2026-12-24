using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using Maxxing.Models;

namespace Maxxing.Services;

/// <summary>一次“更新后旧版本残留”的记录：升级成功、并且新版装到了和升级前不同的目录。</summary>
public sealed class LeftoverEntry
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    public string OldDir { get; set; } = "";
    public string NewDir { get; set; } = "";
    public string OldVersion { get; set; } = "";
    public string NewVersion { get; set; } = "";
    public string IconPath { get; set; } = "";
    public long SizeBytes { get; set; }
    public int FileCount { get; set; }
    public bool SizeComplete { get; set; } = true;
    public DateTime DetectedAt { get; set; }
}

/// <summary>
/// 更新后旧版本残留：winget 升级只负责调安装器，旧版本会不会被安装器清掉，由各软件自己决定。
/// 升级前后各定位一次安装目录，如果“新版装到别处 + 旧目录还在硬盘上”，就把旧目录记成残留并量一下占用。
/// 清理只移到回收站（可还原），动手前先查它有没有被运行中的进程、快捷方式或卸载登记引用。
/// </summary>
public static class LeftoverService
{
    /// <summary>规范化目录路径：去引号、转绝对路径、去末尾反斜杠。</summary>
    public static string Norm(string? dir)
    {
        if (string.IsNullOrWhiteSpace(dir)) return "";
        var s = dir.Trim().Trim('"').Trim();
        if (s.Length == 0) return "";
        try { s = Path.GetFullPath(s); } catch { }
        return s.TrimEnd('\\');
    }

    /// <summary>两个目录相同、或互相包含（一个是另一个的上级）。</summary>
    public static bool IsSameOrNested(string? a, string? b)
    {
        var x = Norm(a); var y = Norm(b);
        if (x.Length == 0 || y.Length == 0) return false;
        return x.Equals(y, StringComparison.OrdinalIgnoreCase)
            || x.StartsWith(y + "\\", StringComparison.OrdinalIgnoreCase)
            || y.StartsWith(x + "\\", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// 从升级前的候选目录里挑出“旧版本残留”：必须和新版的任一目录都不是同一个/不互相包含。
    /// 新版目录一个都定位不到时直接返回空——不确定新版装在哪，就不乱判。
    /// </summary>
    public static string PickLeftoverDir(IEnumerable<string>? oldDirs, IEnumerable<string>? newDirs)
    {
        var news = (newDirs ?? Array.Empty<string>()).Select(Norm).Where(d => d.Length >= 3).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        if (news.Count == 0) return "";
        foreach (var o in (oldDirs ?? Array.Empty<string>()).Select(Norm).Where(d => d.Length >= 3).Distinct(StringComparer.OrdinalIgnoreCase))
        {
            if (news.Any(n => IsSameOrNested(o, n))) continue;
            return o;
        }
        return "";
    }

    /// <summary>升级前记下这款软件可能所在的旧目录：扫描得到的安装目录、主程序目录，以及卸载登记里写的位置。</summary>
    public static List<string> CaptureOldDirs(UpdateItem item)
    {
        var dirs = new List<string>();
        void Add(string? d)
        {
            var x = Norm(d);
            if (x.Length < 3) return;
            try { if (!Directory.Exists(x)) return; } catch { return; }
            if (InstallLocator.IsSystemLikeDir(x)) return;
            if (!dirs.Contains(x, StringComparer.OrdinalIgnoreCase)) dirs.Add(x);
        }

        if (item == null) return dirs;
        Add(item.InstallDir);
        if (!string.IsNullOrWhiteSpace(item.FilePath))
        {
            try { Add(Path.GetDirectoryName(item.FilePath)); } catch { }
        }
        try
        {
            var reg = RegistryService.Match(item.Name, item.Id, item.InstalledVersion, RegistryService.EnumerateInstalled());
            if (reg != null) AddRegistryDirs(reg, Add);
        }
        catch { }
        return dirs;
    }

    /// <summary>升级成功后调用：重新定位新版安装目录，若和旧目录不是同一处、旧目录还在，就生成一条残留记录。</summary>
    public static LeftoverEntry? DetectAfterUpgrade(UpdateItem item, IReadOnlyList<string>? oldDirs)
    {
        if (item == null || oldDirs == null || oldDirs.Count == 0) return null;

        var newDirs = new List<string>();
        void AddNew(string? d)
        {
            var x = Norm(d);
            if (x.Length < 3) return;
            if (!newDirs.Contains(x, StringComparer.OrdinalIgnoreCase)) newDirs.Add(x);
        }

        string newVersion = item.AvailableVersion;
        try
        {
            var regs = RegistryService.EnumerateInstalled();
            var matchVer = string.IsNullOrWhiteSpace(item.AvailableVersion) ? item.InstalledVersion : item.AvailableVersion;
            var reg = RegistryService.Match(item.Name, item.Id, matchVer, regs);
            var probe = AppVersionProbe.Probe(reg, item.Name, item.Id);
            AddNew(probe.InstallDir);
            if (!string.IsNullOrWhiteSpace(probe.MainExePath))
            {
                try { AddNew(Path.GetDirectoryName(probe.MainExePath)); } catch { }
            }
            if (reg != null)
            {
                AddRegistryDirs(reg, AddNew);
                if (!string.IsNullOrWhiteSpace(reg.DisplayVersion)) newVersion = reg.DisplayVersion;
            }
        }
        catch { }
        if (newDirs.Count == 0) return null;

        var oldDir = PickLeftoverDir(oldDirs, newDirs);
        if (oldDir.Length < 3 || !Directory.Exists(oldDir)) return null;
        if (InstallLocator.IsSystemLikeDir(oldDir)) return null;

        var (bytes, files, complete) = MeasureDir(oldDir);
        if (files == 0) return null;

        return new LeftoverEntry
        {
            Id = item.Id,
            Name = item.Name,
            OldDir = oldDir,
            NewDir = newDirs[0],
            OldVersion = item.InstalledVersion ?? "",
            NewVersion = newVersion ?? "",
            IconPath = !string.IsNullOrWhiteSpace(item.FilePath) ? item.FilePath : (item.IconPath ?? ""),
            SizeBytes = bytes,
            FileCount = files,
            SizeComplete = complete,
            DetectedAt = DateTime.Now,
        };
    }

    /// <summary>统计目录占用；超时或没权限时返回已统计到的部分并标 incomplete。</summary>
    public static (long bytes, int files, bool complete) MeasureDir(string dir, int timeBudgetMs = 8000)
    {
        long bytes = 0;
        int files = 0;
        bool complete = true;
        try
        {
            var d = Norm(dir);
            if (d.Length < 3 || !Directory.Exists(d)) return (0, 0, false);
            var opts = new EnumerationOptions
            {
                RecurseSubdirectories = true,
                IgnoreInaccessible = true,
                AttributesToSkip = FileAttributes.ReparsePoint,
                ReturnSpecialDirectories = false,
            };
            var sw = Stopwatch.StartNew();
            foreach (var f in Directory.EnumerateFiles(d, "*", opts))
            {
                if (sw.ElapsedMilliseconds > timeBudgetMs) { complete = false; break; }
                try
                {
                    bytes += new FileInfo(f).Length;
                    files++;
                }
                catch { }
            }
        }
        catch { complete = false; }
        return (bytes, files, complete);
    }

    /// <summary>旧目录是否还被引用：运行中的进程、卸载登记、桌面/开始菜单快捷方式。返回第一个命中的原因。</summary>
    public static (bool inUse, string reason) CheckInUse(string dir)
    {
        var d = Norm(dir);
        if (d.Length < 3) return (false, "");

        // 1) 运行中的进程
        try
        {
            foreach (var p in Process.GetProcesses())
            {
                try
                {
                    var f = OccupancyService.GetProcessPath(p.Id, resolveFinal: false);
                    if (!string.IsNullOrEmpty(f) && IsUnder(f, d))
                        return (true, $"「{p.ProcessName}」正在从旧目录里运行");
                }
                catch { }
                finally { try { p.Dispose(); } catch { } }
            }
        }
        catch { }

        // 2) 卸载登记
        try
        {
            foreach (var e in RegistryService.EnumerateInstalled())
            {
                var paths = new List<string>
                {
                    FileVersionProbe.CleanPath(e.InstallLocation),
                    InstallLocator.ExtractExePath(e.UninstallString),
                    InstallLocator.ExtractExePath(e.DisplayIcon),
                };
                foreach (var raw in paths)
                {
                    if (string.IsNullOrWhiteSpace(raw)) continue;
                    if (IsUnder(raw, d))
                        return (true, $"卸载登记「{e.DisplayName}」还指向这里");
                }
            }
        }
        catch { }

        // 3) 快捷方式（桌面 + 开始菜单）
        try
        {
            var roots = new[]
            {
                Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory),
                Environment.GetFolderPath(Environment.SpecialFolder.CommonDesktopDirectory),
                Environment.GetFolderPath(Environment.SpecialFolder.Programs),
                Environment.GetFolderPath(Environment.SpecialFolder.CommonPrograms),
            };
            foreach (var root in roots)
            {
                if (string.IsNullOrWhiteSpace(root) || !Directory.Exists(root)) continue;
                IEnumerable<string> lnks;
                try
                {
                    lnks = Directory.EnumerateFiles(root, "*.lnk", new EnumerationOptions
                    {
                        RecurseSubdirectories = true,
                        IgnoreInaccessible = true,
                        MaxRecursionDepth = 3,
                    });
                }
                catch { continue; }
                foreach (var lnk in lnks)
                {
                    string? target;
                    try { target = InstallLocator.ResolveShortcut(lnk); } catch { continue; }
                    if (!string.IsNullOrEmpty(target) && IsUnder(target, d))
                        return (true, $"快捷方式「{Path.GetFileNameWithoutExtension(lnk)}」还指向这里");
                }
            }
        }
        catch { }

        return (false, "");
    }

    private static bool IsUnder(string? path, string normalizedDir)
    {
        var p = Norm(path);
        if (p.Length == 0) return false;
        return p.Equals(normalizedDir, StringComparison.OrdinalIgnoreCase)
            || p.StartsWith(normalizedDir + "\\", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>把整个目录移到回收站（可还原）。失败时返回 false 并给出原因。</summary>
    public static bool MoveDirectoryToRecycleBin(string dir, out string error)
    {
        error = "";
        var d = Norm(dir);
        if (d.Length < 3 || !Directory.Exists(d)) { error = "目录已经不存在了"; return false; }
        if (InstallLocator.IsSystemLikeDir(d)) { error = "这是系统级目录，不允许清理"; return false; }

        // 兜底：还被进程 / 卸载登记 / 快捷方式引用着的目录一律不动
        var (inUse, reason) = CheckInUse(d);
        if (inUse) { error = $"还在被使用：{reason}"; return false; }

        bool ok = false;
        string err = "";
        // SHFileOperation 要求 STA，这里单独起一个 STA 线程执行，不关心调用方所在线程。
        var t = new Thread(() =>
        {
            try
            {
                var op = new SHFILEOPSTRUCT
                {
                    wFunc = FO_DELETE,
                    pFrom = d + "\0",
                    pTo = null,
                    fFlags = (ushort)(FOF_ALLOWUNDO | FOF_NOCONFIRMATION | FOF_SILENT | FOF_NOERRORUI),
                };
                int hr = SHFileOperation(ref op);
                if (hr == 0 && !op.fAnyOperationsAborted && !Directory.Exists(d)) ok = true;
                else err = op.fAnyOperationsAborted ? "操作被取消" : $"系统返回错误码 0x{hr:X}";
            }
            catch (Exception ex) { err = ex.Message; }
        });
        t.SetApartmentState(ApartmentState.STA);
        t.IsBackground = true;
        t.Start();
        t.Join();

        if (!ok)
        {
            if (string.IsNullOrEmpty(err)) err = "目录仍然存在，可能有文件被占用";
            error = err;
        }
        return ok;
    }

    public static string FormatSize(long bytes)
    {
        if (bytes >= 1L << 30) return (bytes / 1024d / 1024d / 1024d).ToString("0.##") + " GB";
        if (bytes >= 1L << 20) return (bytes / 1024d / 1024d).ToString("0.#") + " MB";
        if (bytes >= 1024) return (bytes / 1024d).ToString("0.#") + " KB";
        return bytes + " B";
    }

    private static void AddRegistryDirs(RegEntry reg, Action<string?> add)
    {
        try
        {
            var il = FileVersionProbe.CleanPath(reg.InstallLocation);
            if (il.Length > 0) add(il);
            var un = InstallLocator.ExtractExePath(reg.UninstallString);
            if (un.Length > 0) { try { add(Path.GetDirectoryName(un)); } catch { } }
            var ic = InstallLocator.ExtractExePath(reg.DisplayIcon);
            if (ic.Length > 0) { try { add(Path.GetDirectoryName(ic)); } catch { } }
        }
        catch { }
    }

    private const uint FO_DELETE = 0x0003;
    private const ushort FOF_SILENT = 0x0004;
    private const ushort FOF_NOCONFIRMATION = 0x0010;
    private const ushort FOF_ALLOWUNDO = 0x0040;
    private const ushort FOF_NOERRORUI = 0x0400;

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct SHFILEOPSTRUCT
    {
        public IntPtr hwnd;
        public uint wFunc;
        [MarshalAs(UnmanagedType.LPWStr)] public string pFrom;
        [MarshalAs(UnmanagedType.LPWStr)] public string? pTo;
        public ushort fFlags;
        [MarshalAs(UnmanagedType.Bool)] public bool fAnyOperationsAborted;
        public IntPtr hNameMappings;
        [MarshalAs(UnmanagedType.LPWStr)] public string? lpszProgressTitle;
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern int SHFileOperation(ref SHFILEOPSTRUCT lpFileOp);
}