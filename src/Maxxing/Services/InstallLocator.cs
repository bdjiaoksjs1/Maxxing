using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using Microsoft.Win32;

namespace Maxxing.Services;

public sealed class LocatedInstall
{
    public string Dir { get; set; } = "";
    public string Exe { get; set; } = "";
    public string How { get; set; } = "";
    public List<string> Notes { get; set; } = new();
}

/// <summary>
/// 尽力定位软件“真正在哪儿”：
/// 注册表给出的有效安装路径（InstallLocation / 非系统卸载程序目录 / DisplayIcon 指向的 exe 目录）
/// → 运行中的同名进程（精确匹配） → 开始菜单同名快捷方式 → App Paths 注册表 → 强标识磁盘目录。
/// 严禁把 System32、Windows Installer、ProgramData\Package Cache 里的卸载器/安装缓存当成软件安装目录。
/// </summary>
public static class InstallLocator
{
    private sealed class ShortcutInfo { public string Name = ""; public string Target = ""; }
    private sealed class ProcInfo { public string Path = ""; public string Stem = ""; }

    private sealed class Snapshot
    {
        public DateTime CreatedUtc;
        public List<ProcInfo> Procs = new();
        public List<ShortcutInfo> Shortcuts = new();
        public List<string> TopDirs = new();
        public List<string> Roaming = new();
    }

    // 按时间窗口（15 秒）共享快照：单次扫描几十次 Locate 只加载一次进程与快捷方式；
    // 用户稍后点击“重新扫描”时自动重新加载，不会像永久 Lazy 那样一直用第一次扫描的旧进程列表。
    private static readonly object SnapshotGate = new();
    private static Snapshot? _snapshot;

    private static Snapshot CurrentSnapshot
    {
        get
        {
            lock (SnapshotGate)
            {
                if (_snapshot != null && (DateTime.UtcNow - _snapshot.CreatedUtc).TotalSeconds < 15)
                    return _snapshot;
                var s = new Snapshot { CreatedUtc = DateTime.UtcNow };
                s.Procs = LoadProcesses();
                s.Shortcuts = LoadShortcuts();
                s.TopDirs = LoadTopDirs();
                s.Roaming = LoadRoaming();
                s.CreatedUtc = DateTime.UtcNow;
                _snapshot = s;
                return s;
            }
        }
    }

    public static IReadOnlyList<string> AppDataDirs => CurrentSnapshot.Roaming;

    public static string NormalizeFolder(string? s)
    {
        if (string.IsNullOrWhiteSpace(s)) return "";
        var sb = new System.Text.StringBuilder();
        foreach (var ch in s.Trim().ToLowerInvariant())
            if (char.IsLetterOrDigit(ch)) sb.Append(ch);
        return sb.ToString();
    }

    public static string IdSegment(string id)
    {
        if (string.IsNullOrWhiteSpace(id)) return "";
        if (id.StartsWith("ARP\\", StringComparison.OrdinalIgnoreCase) || id.StartsWith("MSIX\\", StringComparison.OrdinalIgnoreCase)) return "";
        var seg = id.Split('.');
        return seg.Length >= 2 ? seg[^1] : "";
    }

    private static List<ProcInfo> LoadProcesses()
    {
        var list = new List<ProcInfo>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        Process[] all;
        try { all = Process.GetProcesses(); } catch { return list; }
        foreach (var p in all)
        {
            try
            {
                // 原生 QueryFullProcessImageName（OpenProcess(PROCESS_QUERY_LIMITED_INFORMATION)）替代 MainModule：
                // 不对无权限的系统/服务进程反复抛 Win32Exception，批量枚举速度提升数倍，句柄必释放。
                var f = OccupancyService.GetProcessPath(p.Id);
                if (!string.IsNullOrEmpty(f) && f.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) && seen.Add(f))
                    list.Add(new ProcInfo { Path = f, Stem = RegistryService.NormalizeName(Path.GetFileNameWithoutExtension(f)) });
            }
            catch { }
            finally { try { p.Dispose(); } catch { } }
        }
        return list;
    }

    private static List<ShortcutInfo> LoadShortcuts()
    {
        var list = new List<ShortcutInfo>();
        var roots = new[]
        {
            Environment.GetFolderPath(Environment.SpecialFolder.CommonPrograms),
            Environment.GetFolderPath(Environment.SpecialFolder.Programs),
        };
        foreach (var root in roots)
        {
            if (string.IsNullOrEmpty(root) || !Directory.Exists(root)) continue;
            IEnumerable<string> files;
            try
            {
                files = Directory.EnumerateFiles(root, "*.lnk", new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true, MaxRecursionDepth = 3 });
            }
            catch { continue; }
            foreach (var f in files)
            {
                try
                {
                    var name = RegistryService.NormalizeName(Path.GetFileNameWithoutExtension(f));
                    if (name.Length < 2) continue;
                    var t = ResolveShortcut(f);
                    if (!string.IsNullOrEmpty(t) && File.Exists(t))
                        list.Add(new ShortcutInfo { Name = name, Target = t });
                }
                catch { }
            }
        }
        return list;
    }

    // 线程级复用 WScript.Shell COM 实例：每个线程最多创建一个 Shell 对象，重复解析上千个快捷方式只调用 CreateShortcut，
    // 避免每次 Activator.CreateInstance + FinalReleaseComObject(shell) 造成的海量 COM 开关销与句柄抖动。
    [ThreadStatic]
    private static object? _tShell;

    // 30 秒短时共享缓存：快捷方式解析涉及 COM IDispatch 反射调用（毫秒级/个），在扫描、图标查找、残留检测之间共享结果，
    // 避免同一批 .lnk 在几秒内被重复解析数次；含失败结果缓存，容量有上限，超期自动重读以跟随用户新增/移动快捷方式。
    private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, (string? Target, DateTime AtUtc)> ShortcutCache =
        new(StringComparer.OrdinalIgnoreCase);
    private static readonly object ShortcutCacheGate = new();

    private static object? GetShell()
    {
        if (_tShell != null) return _tShell;
        try
        {
            var t = Type.GetTypeFromProgID("WScript.Shell");
            if (t == null) return null;
            _tShell = Activator.CreateInstance(t);
            return _tShell;
        }
        catch { return null; }
    }

    /// <summary>通过 WScript.Shell（COM）解析 .lnk 快捷方式的目标路径；失败返回 null。</summary>
    public static string? ResolveShortcut(string lnkPath)
    {
        if (string.IsNullOrWhiteSpace(lnkPath)) return null;
        if (ShortcutCache.TryGetValue(lnkPath, out var cached) && (DateTime.UtcNow - cached.AtUtc).TotalSeconds < 30)
            return cached.Target;

        string? result = ResolveShortcutUncached(lnkPath);
        lock (ShortcutCacheGate)
        {
            if (ShortcutCache.Count > 4096) ShortcutCache.Clear();
            ShortcutCache[lnkPath] = (result, DateTime.UtcNow);
        }
        return result;
    }

    private static string? ResolveShortcutUncached(string lnkPath)
    {
        // 优先走原生 IShellLinkW vtable 接口（Both 套间模型，后台线程无跨 STA 套间 COM 封送，无 IDispatch 反射）；
        // 实测与 WScript.Shell 解析结果一致，失败或返回空时再回退原 WScript.Shell 兼容路径。
        string? native = TryResolveShortcutNative(lnkPath);
        if (!string.IsNullOrEmpty(native)) return native;
        object? shell = null;
        object? sc = null;
        try
        {
            shell = GetShell();
            if (shell == null) return null;
            var t = shell.GetType();
            sc = t.InvokeMember("CreateShortcut", BindingFlags.InvokeMethod, null, shell, new object[] { lnkPath });
            if (sc == null) return null;
            var tp = sc.GetType().InvokeMember("TargetPath", BindingFlags.GetProperty, null, sc, null) as string;
            return string.IsNullOrWhiteSpace(tp) ? null : tp.Trim();
        }
        catch
        {
            // 若 Shell 实例异常（如远程会话切换导致 RPC 断开），丢弃当前线程缓存的实例下次重建
            try { if (_tShell != null) Marshal.FinalReleaseComObject(_tShell); } catch { }
            _tShell = null;
            return null;
        }
        finally
        {
            if (sc != null) { try { Marshal.FinalReleaseComObject(sc); } catch { } }
        }
    }

    private static List<string> LoadTopDirs()
    {
        var list = new List<string>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        void Add(string d)
        {
            if (string.IsNullOrEmpty(d)) return;
            var x = d.TrimEnd('\\');
            if (x.Length > 0 && seen.Add(x)) list.Add(x);
        }
        try
        {
            foreach (var drv in DriveInfo.GetDrives())
            {
                if (drv.DriveType != DriveType.Fixed || !drv.IsReady) continue;
                var root = drv.RootDirectory.FullName;
                try { foreach (var d in Directory.GetDirectories(root)) Add(d); } catch { }
                foreach (var sub in new[] { "Program Files", "Program Files (x86)", "ProgramData" })
                {
                    try
                    {
                        var p = Path.Combine(root, sub);
                        if (Directory.Exists(p)) foreach (var d in Directory.GetDirectories(p)) Add(d);
                    }
                    catch { }
                }
            }
            try
            {
                var lp = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs");
                if (Directory.Exists(lp)) foreach (var d in Directory.GetDirectories(lp)) Add(d);
            }
            catch { }
        }
        catch { }
        return list;
    }

    private static List<string> LoadRoaming()
    {
        var list = new List<string>();
        try
        {
            var ad = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
            if (Directory.Exists(ad)) foreach (var d in Directory.GetDirectories(ad)) list.Add(d);
        }
        catch { }
        return list;
    }

    /// <summary>Windows 目录本身或其子目录（System32 等系统文件绝不作为第三方软件安装根）。</summary>
    public static bool IsWindowsTree(string? path)
    {
        if (string.IsNullOrWhiteSpace(path)) return false;
        try
        {
            string win = (Environment.GetFolderPath(Environment.SpecialFolder.Windows) ?? @"C:\Windows").TrimEnd('\\');
            string p = Path.GetFullPath(path.Trim().Trim('"')).TrimEnd('\\');
            return p.Equals(win, StringComparison.OrdinalIgnoreCase) || p.StartsWith(win + "\\", StringComparison.OrdinalIgnoreCase);
        }
        catch { return false; }
    }

    /// <summary>盘符根目录、Windows / Package Cache / 系统公共目录等“不可能是一款软件的安装目录”的位置。</summary>
    public static bool IsSystemLikeDir(string dir)
    {
        try
        {
            if (string.IsNullOrWhiteSpace(dir)) return true;
            var full = Path.GetFullPath(dir).TrimEnd('\\');
            if (full.Length == 0) return true;
            var root = Path.GetPathRoot(full)?.TrimEnd('\\') ?? "";
            if (string.Equals(full, root, StringComparison.OrdinalIgnoreCase)) return true;
            if (RegistryService.IsSystemLikeOrCacheDir(full)) return true;
            var sys = Environment.GetFolderPath(Environment.SpecialFolder.Windows).TrimEnd('\\');
            var pf = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles).TrimEnd('\\');
            var pf86 = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86).TrimEnd('\\');
            var pd = Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData).TrimEnd('\\');
            var lad = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData).TrimEnd('\\');
            var rd = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData).TrimEnd('\\');
            var users = Path.GetDirectoryName(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile))?.TrimEnd('\\') ?? "";
            var blocked = new List<string> { sys, pf, pf86, pd, lad, rd, users, Path.Combine(lad, "Programs"), Path.Combine(pf, "Common Files"), Path.Combine(pf86, "Common Files") };
            foreach (var b in blocked)
                if (b.Length > 0 && string.Equals(full, b, StringComparison.OrdinalIgnoreCase)) return true;
            // 任何盘符下的 Program Files / ProgramData / Users / Windows 这一层也不算
            var parent = Path.GetDirectoryName(full)?.TrimEnd('\\') ?? "";
            if (string.Equals(parent, root, StringComparison.OrdinalIgnoreCase))
            {
                var leaf = Path.GetFileName(full).ToLowerInvariant();
                if (leaf is "program files" or "program files (x86)" or "programdata" or "windows" or "users" or "$recycle.bin" or "system volume information") return true;
            }
            return false;
        }
        catch { return true; }
    }

    /// <summary>目录里是否真的存在程序文件（至少有一个 exe，或 app/resources/program/versions/bin/launcher 这类子目录）。</summary>
    public static bool IsPlausibleDir(string dir)
    {
        try
        {
            if (!Directory.Exists(dir)) return false;
            if (IsSystemLikeDir(dir)) return false;
            if (Directory.GetFiles(dir, "*.exe", SearchOption.TopDirectoryOnly).Length > 0) return true;
            foreach (var sub in new[] { "app", "resources", "versions", "bin", "launcher", "program", "program64", "lib" })
                if (Directory.Exists(Path.Combine(dir, sub))) return true;
            return false;
        }
        catch { return false; }
    }

    /// <summary>从命令行字符串里提取可执行文件路径（支持带空格的未加引号路径，例如 D:\Program Files\xx\xx.exe）。</summary>
    public static string ExtractExePath(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return "";
        var s = raw.Trim();
        if (s.StartsWith('"'))
        {
            int q = s.IndexOf('"', 1);
            if (q > 1)
            {
                try { return Environment.ExpandEnvironmentVariables(s[1..q]); } catch { return s[1..q]; }
            }
        }
        int idx = s.IndexOf(".exe", StringComparison.OrdinalIgnoreCase);
        if (idx > 0)
        {
            var p = s[..(idx + 4)].Trim().Trim('"');
            if (p.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
            {
                try { return Environment.ExpandEnvironmentVariables(p); } catch { return p; }
            }
        }
        return "";
    }

    private static string NormalizeAppDirFromExe(string exePath)
    {
        try
        {
            string? dir = Path.GetDirectoryName(exePath);
            int guard = 0;
            while (!string.IsNullOrEmpty(dir) && guard++ < 3)
            {
                string leaf = Path.GetFileName(dir.TrimEnd('\\')).ToLowerInvariant();
                if (leaf is not ("utility" or "uninstall" or "uninstaller" or "uninst")) break;
                string? parent = Path.GetDirectoryName(dir.TrimEnd('\\'));
                if (string.IsNullOrEmpty(parent) || IsSystemLikeDir(parent)) break;
                dir = parent;
            }
            return dir?.TrimEnd('\\') ?? "";
        }
        catch { return ""; }
    }

    public static LocatedInstall Locate(RegEntry? reg, string displayName, string id)
    {
        var notes = new List<string>();
        string target = RegistryService.NormalizeName(displayName);
        string idLast = RegistryService.NormalizeName(IdSegment(id));
        if (idLast.Length < 3) idLast = "";

        bool UsableCandidateDir(string? dir)
        {
            if (string.IsNullOrWhiteSpace(dir)) return false;
            if (!Directory.Exists(dir)) return false;
            if (RegistryService.IsSystemLikeOrCacheDir(dir) || IsWindowsTree(dir)) return false;
            return true;
        }

        // ---------- 1) 注册表给出的路径 ----------
        if (reg != null)
        {
            var tries = new List<(string dir, string how)>();
            var il = FileVersionProbe.CleanPath(reg.InstallLocation).TrimEnd('\\');
            if (il.Length > 3) tries.Add((il, "注册表 InstallLocation"));

            var un = ExtractExePath(reg.EffectiveUninstallString);
            if (un.Length > 0 && File.Exists(un))
            {
                var dir = NormalizeAppDirFromExe(un);
                if (dir.Length > 3) tries.Add((dir, "注册表卸载程序所在目录"));
            }

            var ic = FileVersionProbe.CleanPath(reg.DisplayIcon);
            if (ic.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) && File.Exists(ic))
            {
                var dir = NormalizeAppDirFromExe(ic);
                if (dir.Length > 3) tries.Add((dir, "注册表 DisplayIcon 所在目录"));
            }

            foreach (var (rawDir, how) in tries)
            {
                string? dir = null;
                try { dir = Path.GetFullPath(rawDir).TrimEnd('\\'); } catch { }
                if (string.IsNullOrEmpty(dir)) continue;
                if (!Directory.Exists(dir)) { notes.Add($"{how}：{dir}（不存在）"); continue; }
                if (RegistryService.IsSystemLikeOrCacheDir(dir) || IsWindowsTree(dir)) { notes.Add($"{how}：{dir}（系统目录或包缓存，不作安装目录）"); continue; }

                // ARP InstallLocation 明确给出且目录存在时直接信任（解决 LibreOffice 主程序在 program\ 子目录被判无程序文件的问题）
                bool plausible = IsPlausibleDir(dir);
                if (how == "注册表 InstallLocation" && dir.Length > 3)
                {
                    try { plausible = plausible || Directory.GetFileSystemEntries(dir).Length > 0; } catch { }
                }
                if (plausible) return new LocatedInstall { Dir = dir, How = how, Notes = notes };
                notes.Add($"{how}：{dir}（目录存在，但里面没有程序文件）");
            }
        }

        // ---------- 2) 运行中的同名进程（仅精确匹配进程名，防止把同名绿色副本/Agent 进程错配给正式版） ----------
        foreach (var p in CurrentSnapshot.Procs)
        {
            bool hit = p.Stem.Length >= 2 && (p.Stem == target || (idLast.Length >= 3 && p.Stem == idLast));
            if (!hit) continue;
            string? dir = null;
            try { dir = Path.GetDirectoryName(p.Path); } catch { }
            if (UsableCandidateDir(dir) && IsPlausibleDir(dir!))
                return new LocatedInstall { Dir = dir!, Exe = p.Path, How = "运行中的同名进程", Notes = notes };
        }

        // ---------- 3) 开始菜单同名快捷方式 ----------
        foreach (var s in CurrentSnapshot.Shortcuts)
        {
            bool hit = s.Name.Length >= 2 && (s.Name == target || (idLast.Length >= 3 && s.Name == idLast));
            if (!hit) continue;
            string? dir = null;
            try { dir = Path.GetDirectoryName(s.Target); } catch { }
            if (UsableCandidateDir(dir) && IsPlausibleDir(dir!))
                return new LocatedInstall { Dir = dir!, Exe = s.Target, How = "开始菜单快捷方式", Notes = notes };
        }

        // ---------- 4) App Paths 注册表（精确匹配键名） ----------
        foreach (var (hive, view) in new[] { (RegistryHive.LocalMachine, RegistryView.Registry64), (RegistryHive.LocalMachine, RegistryView.Registry32), (RegistryHive.CurrentUser, RegistryView.Registry64) })
        {
            try
            {
                using var bk = RegistryKey.OpenBaseKey(hive, view);
                using var ap = bk.OpenSubKey(@"SOFTWARE\Microsoft\Windows\CurrentVersion\App Paths");
                if (ap == null) continue;
                foreach (var sub in ap.GetSubKeyNames())
                {
                    var stem = RegistryService.NormalizeName(Path.GetFileNameWithoutExtension(sub));
                    if (stem.Length < 2) continue;
                    bool hit = stem == target || (idLast.Length >= 3 && stem == idLast);
                    if (!hit) continue;
                    using var k = ap.OpenSubKey(sub);
                    if (k?.GetValue(null) is string exeRaw)
                    {
                        var exe = RegistryService.CleanIconPath(exeRaw);
                        if (File.Exists(exe))
                        {
                            var dir = Path.GetDirectoryName(exe);
                            if (UsableCandidateDir(dir))
                                return new LocatedInstall { Dir = dir!, Exe = exe, How = "App Paths 注册表", Notes = notes };
                        }
                    }
                }
            }
            catch { }
        }

        // ---------- 5) 磁盘目录名强标识匹配（精确等于 ID 产品段，不做模糊 Contains） ----------
        if (idLast.Length >= 4)
        {
            foreach (var d in CurrentSnapshot.TopDirs)
            {
                string leaf;
                try { leaf = NormalizeFolder(Path.GetFileName(d)); } catch { continue; }
                if (leaf.Length >= 4 && leaf == idLast && UsableCandidateDir(d) && IsPlausibleDir(d))
                    return new LocatedInstall { Dir = d, How = "磁盘目录名匹配", Notes = notes };
            }
        }

        return new LocatedInstall { Notes = notes };
    }

    // ---------- 原生 IShellLinkW 快捷方式解析（线程级复用同一个 ShellLink COM 对象，Load 不同文件） ----------
    [ThreadStatic]
    private static IShellLinkW? _tNativeLink;
    [ThreadStatic]
    private static IPersistFile? _tNativePersist;

    private static string? TryResolveShortcutNative(string lnkPath)
    {
        try
        {
            if (_tNativeLink == null)
            {
                object raw = Activator.CreateInstance(typeof(ShellLink))!;
                _tNativeLink = (IShellLinkW)raw;
                _tNativePersist = (IPersistFile)raw;
            }
            _tNativePersist!.Load(lnkPath, 0); // STGM_READ = 0x0（切勿传 0x10，那是 STGM_SHARE_EXCLUSIVE 独占锁会拖慢数倍）
            var sb = new System.Text.StringBuilder(1024);
            _tNativeLink!.GetPath(sb, sb.Capacity, IntPtr.Zero, 0);
            string p = sb.ToString().Trim();            return p.Length > 0 ? p : null;
        }
        catch
        {
            _tNativeLink = null;
            _tNativePersist = null;
            return null;
        }
    }

    [ComImport, Guid("00021401-0000-0000-C000-000000000046")]
    private class ShellLink { }

    [ComImport, Guid("000214F9-0000-0000-C000-000000000046"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IShellLinkW
    {
        void GetPath([Out, MarshalAs(UnmanagedType.LPWStr)] System.Text.StringBuilder pszFile, int cchMaxPath, IntPtr pfd, uint fFlags);
        void GetIDList(out IntPtr ppidl);
        void SetIDList(IntPtr pidl);
        void GetDescription([Out, MarshalAs(UnmanagedType.LPWStr)] System.Text.StringBuilder pszName, int cchMaxName);
        void SetDescription([MarshalAs(UnmanagedType.LPWStr)] string pszName);
        void GetWorkingDirectory([Out, MarshalAs(UnmanagedType.LPWStr)] System.Text.StringBuilder pszDir, int cchMaxPath);
        void SetWorkingDirectory([MarshalAs(UnmanagedType.LPWStr)] string pszDir);
        void GetArguments([Out, MarshalAs(UnmanagedType.LPWStr)] System.Text.StringBuilder pszArgs, int cchMaxPath);
        void SetArguments([MarshalAs(UnmanagedType.LPWStr)] string pszArgs);
        void GetHotkey(out short pwHotkey);
        void SetHotkey(short wHotkey);
        void GetShowCmd(out int piShowCmd);
        void SetShowCmd(int iShowCmd);
        void GetIconLocation([Out, MarshalAs(UnmanagedType.LPWStr)] System.Text.StringBuilder pszIconPath, int cchIconPath, out int piIcon);
        void SetIconLocation([MarshalAs(UnmanagedType.LPWStr)] string pszIconPath, int iIcon);
        void SetRelativePath([MarshalAs(UnmanagedType.LPWStr)] string pszPathRel, uint dwReserved);
        void Resolve(IntPtr hwnd, uint fFlags);
        void SetPath([MarshalAs(UnmanagedType.LPWStr)] string pszFile);
    }

    [ComImport, Guid("0000010b-0000-0000-C000-000000000046"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IPersistFile
    {
        void GetClassID(out Guid pClassID);
        [PreserveSig] int IsDirty();
        void Load([MarshalAs(UnmanagedType.LPWStr)] string pszFileName, uint dwMode);
        void Save([MarshalAs(UnmanagedType.LPWStr)] string pszFileName, bool fRemember);
        void SaveCompleted([MarshalAs(UnmanagedType.LPWStr)] string pszFileName);
        void GetCurFile([MarshalAs(UnmanagedType.LPWStr)] out string ppszFileName);
    }
}
