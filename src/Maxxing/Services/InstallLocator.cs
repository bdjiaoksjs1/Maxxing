using System.Diagnostics;
using System.IO;
using System.Reflection;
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
/// 注册表给出的路径（InstallLocation / 卸载程序目录 / 图标目录）→ 运行中的进程 → 开始菜单快捷方式
/// → App Paths 注册表 → 磁盘目录名匹配。注册表路径失效（例如软件自己搬过家）时仍能找到真实安装目录。
/// </summary>
public static class InstallLocator
{
    private sealed class ShortcutInfo { public string Name = ""; public string Target = ""; }
    private sealed class ProcInfo { public string Path = ""; public string Stem = ""; }

    private static readonly Lazy<List<ProcInfo>> Procs = new(LoadProcesses);
    private static readonly Lazy<List<ShortcutInfo>> Shortcuts = new(LoadShortcuts);
    private static readonly Lazy<List<string>> TopDirs = new(LoadTopDirs);
    private static readonly Lazy<List<string>> Roaming = new(LoadRoaming);

    public static IReadOnlyList<string> AppDataDirs => Roaming.Value;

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
                var f = p.MainModule?.FileName;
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

    /// <summary>通过 WScript.Shell（COM）解析 .lnk 快捷方式的目标路径；失败返回 null。</summary>
    public static string? ResolveShortcut(string lnkPath)
    {
        try
        {
            var t = Type.GetTypeFromProgID("WScript.Shell");
            if (t == null) return null;
            var shell = Activator.CreateInstance(t);
            if (shell == null) return null;
            var sc = t.InvokeMember("CreateShortcut", BindingFlags.InvokeMethod, null, shell, new object[] { lnkPath });
            if (sc == null) return null;
            var tp = sc.GetType().InvokeMember("TargetPath", BindingFlags.GetProperty, null, sc, null) as string;
            try { System.Runtime.InteropServices.Marshal.FinalReleaseComObject(sc); } catch { }
            try { System.Runtime.InteropServices.Marshal.FinalReleaseComObject(shell); } catch { }
            return string.IsNullOrWhiteSpace(tp) ? null : tp.Trim();
        }
        catch { return null; }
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

    /// <summary>盘符根目录、Windows / 系统盘公共目录等“不可能是一款软件的安装目录”的位置。</summary>
    public static bool IsSystemLikeDir(string dir)
    {
        try
        {
            var full = Path.GetFullPath(dir).TrimEnd('\\');
            if (full.Length == 0) return true;
            var root = Path.GetPathRoot(full)?.TrimEnd('\\') ?? "";
            if (string.Equals(full, root, StringComparison.OrdinalIgnoreCase)) return true;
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

    /// <summary>目录里是否真的存在程序文件（至少有一个 exe，或 app/resources/versions/bin/launcher 这类子目录）。</summary>
    public static bool IsPlausibleDir(string dir)
    {
        try
        {
            if (!Directory.Exists(dir)) return false;
            if (IsSystemLikeDir(dir)) return false;
            if (Directory.GetFiles(dir, "*.exe", SearchOption.TopDirectoryOnly).Length > 0) return true;
            foreach (var sub in new[] { "app", "resources", "versions", "bin", "launcher" })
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
        var first = s.Split(' ')[0].Trim('"');
        try { return Environment.ExpandEnvironmentVariables(first); } catch { return first; }
    }

    public static LocatedInstall Locate(RegEntry? reg, string displayName, string id)
    {
        var notes = new List<string>();
        string target = RegistryService.NormalizeName(displayName);
        string idLast = RegistryService.NormalizeName(IdSegment(id));
        if (idLast.Length < 3) idLast = "";

        // ---------- 1) 注册表给出的路径 ----------
        if (reg != null)
        {
            var tries = new List<(string path, string how, bool isDir)>();
            var il = FileVersionProbe.CleanPath(reg.InstallLocation);
            if (il.Length > 0) tries.Add((il, "注册表 InstallLocation", true));
            var un = ExtractExePath(reg.UninstallString);
            if (un.Length > 0) tries.Add((un, "注册表卸载程序所在目录", false));
            var ic = ExtractExePath(reg.DisplayIcon);
            if (ic.Length > 0) tries.Add((ic, "注册表 DisplayIcon 所在目录", false));

            foreach (var (path, how, isDir) in tries)
            {
                string? dir = null;
                if (isDir) dir = path.TrimEnd('\\');
                else { try { dir = Path.GetDirectoryName(path); } catch { } }
                if (string.IsNullOrEmpty(dir)) continue;
                dir = dir.TrimEnd('\\');
                if (!Directory.Exists(dir)) { notes.Add($"{how}：{dir}（不存在）"); continue; }
                if (IsPlausibleDir(dir)) return new LocatedInstall { Dir = dir, How = how, Notes = notes };
                notes.Add($"{how}：{dir}（目录存在，但里面没有程序文件）");
            }
        }

        // ---------- 2) 运行中的进程（先精确、后模糊） ----------
        foreach (int pass in new[] { 0, 1 })
        {
            foreach (var p in Procs.Value)
            {
                bool hit = pass == 0
                    ? (p.Stem.Length >= 2 && (p.Stem == target || (idLast.Length >= 3 && p.Stem == idLast)))
                    : (target.Length >= 3 && p.Stem.Length >= 3 && (p.Stem.Contains(target) || target.Contains(p.Stem)))
                      || (idLast.Length >= 3 && p.Stem.Length >= 3 && p.Stem.Contains(idLast));
                if (!hit) continue;
                string? dir = null;
                try { dir = Path.GetDirectoryName(p.Path); } catch { }
                if (!string.IsNullOrEmpty(dir) && Directory.Exists(dir))
                    return new LocatedInstall { Dir = dir, Exe = p.Path, How = "运行中的进程", Notes = notes };
            }
        }

        // ---------- 3) 开始菜单快捷方式 ----------
        foreach (int pass in new[] { 0, 1 })
        {
            foreach (var s in Shortcuts.Value)
            {
                bool hit = pass == 0
                    ? (s.Name == target || (idLast.Length >= 3 && s.Name == idLast))
                    : (target.Length >= 3 && s.Name.Length >= 3 && (s.Name.Contains(target) || target.Contains(s.Name)))
                      || (idLast.Length >= 3 && s.Name.Length >= 3 && s.Name.Contains(idLast));
                if (!hit) continue;
                string? dir = null;
                try { dir = Path.GetDirectoryName(s.Target); } catch { }
                if (!string.IsNullOrEmpty(dir) && Directory.Exists(dir))
                    return new LocatedInstall { Dir = dir, Exe = s.Target, How = "开始菜单快捷方式", Notes = notes };
            }
        }

        // ---------- 4) App Paths 注册表 ----------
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
                    bool hit = stem == target || (idLast.Length >= 3 && stem == idLast)
                        || (target.Length >= 3 && stem.Length >= 3 && (stem.Contains(target) || target.Contains(stem)));
                    if (!hit) continue;
                    using var k = ap.OpenSubKey(sub);
                    if (k?.GetValue(null) is string exeRaw)
                    {
                        var exe = exeRaw.Trim().Trim('"');
                        try { exe = Environment.ExpandEnvironmentVariables(exe); } catch { }
                        if (File.Exists(exe))
                        {
                            var dir = Path.GetDirectoryName(exe);
                            if (!string.IsNullOrEmpty(dir))
                                return new LocatedInstall { Dir = dir, Exe = exe, How = "App Paths 注册表", Notes = notes };
                        }
                    }
                }
            }
            catch { }
        }

        // ---------- 5) 磁盘目录名匹配（只认强标识，且目录里必须有程序文件） ----------
        if (idLast.Length >= 3)
        {
            foreach (var d in TopDirs.Value)
            {
                string leaf;
                try { leaf = NormalizeFolder(Path.GetFileName(d)); } catch { continue; }
                if (leaf.Length < 3) continue;
                if (leaf == idLast || leaf.Contains(idLast))
                {
                    if (IsPlausibleDir(d)) return new LocatedInstall { Dir = d, How = "磁盘目录名匹配", Notes = notes };
                }
            }
        }

        return new LocatedInstall { Notes = notes };
    }
}