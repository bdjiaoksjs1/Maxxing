using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Security;
using System.Text.Json;
using System.Text.RegularExpressions;
using Maxxing.Models;
using Microsoft.Win32;

namespace Maxxing.Services;

public sealed class ArpRepairResult
{
    public bool Success { get; set; }
    public bool NeedAdmin { get; set; }
    public bool Canceled { get; set; }
    public string Message { get; set; } = "";
    public List<string> Changes { get; set; } = new();
}

/// <summary>
/// 修复 winget 误报的根源：卸载登记（ARP）里的版本号没有跟着程序自更新一起改。
/// 做法是把实际安装版本写回 DisplayVersion；DisplayName 里带旧版本号的（WorkBuddy 5.12.3）一并更新；
/// 登记的图标 / 卸载程序路径已经失效的（程序挪过位置）顺手改回实际位置。
/// 只改版本号和失效路径，不删登记、不动程序文件。写 HKLM 需要管理员权限，必要时以管理员身份重启自身执行。
/// </summary>
public static class ArpRepairService
{
    public static (RegistryHive hive, string subKey)? ParseKeyPath(string keyPath)
    {
        if (string.IsNullOrWhiteSpace(keyPath)) return null;
        var s = keyPath.Trim();
        int i = s.IndexOf('\\');
        if (i <= 0) return null;
        var hiveStr = s[..i].ToLowerInvariant();
        var sub = s[(i + 1)..].TrimStart('\\');
        if (sub.Length == 0) return null;
        RegistryHive hive;
        switch (hiveStr)
        {
            case "localmachine":
            case "hkey_local_machine":
            case "hklm":
                hive = RegistryHive.LocalMachine;
                break;
            case "currentuser":
            case "hkey_current_user":
            case "hkcu":
                hive = RegistryHive.CurrentUser;
                break;
            case "users":
            case "hkey_users":
                hive = RegistryHive.Users;
                break;
            case "classesroot":
            case "hkey_classes_root":
                hive = RegistryHive.ClassesRoot;
                break;
            default:
                return null;
        }
        return (hive, sub);
    }

    public static ArpRepairResult RepairCore(string keyPath, string newVersion, string exePath, string installDir)
    {
        var res = new ArpRepairResult();
        var parsed = ParseKeyPath(keyPath);
        if (parsed == null)
        {
            res.Message = "登记路径不是可识别的卸载注册表项：" + keyPath;
            return res;
        }
        newVersion = (newVersion ?? "").Trim();
        if (!VersionMath.LooksLikeVersion(newVersion))
        {
            res.Message = "实际安装版本号不可用：" + newVersion;
            return res;
        }
        exePath = (exePath ?? "").Trim();
        installDir = (installDir ?? "").Trim();

        try
        {
            using var baseKey = RegistryKey.OpenBaseKey(parsed.Value.hive, RegistryView.Registry64);
            RegistryKey? key;
            try
            {
                key = baseKey.OpenSubKey(parsed.Value.subKey, writable: true);
            }
            catch (UnauthorizedAccessException)
            {
                res.NeedAdmin = true;
                res.Message = "写入系统登记需要管理员权限。";
                return res;
            }
            catch (SecurityException)
            {
                res.NeedAdmin = true;
                res.Message = "写入系统登记需要管理员权限。";
                return res;
            }
            if (key == null)
            {
                res.Message = "没有找到这条卸载登记：" + keyPath;
                return res;
            }

            using (key)
            {
                string oldVer = (key.GetValue("DisplayVersion") as string ?? "").Trim();
                string oldName = (key.GetValue("DisplayName") as string ?? "").Trim();
                if (!string.Equals(oldVer, newVersion, StringComparison.OrdinalIgnoreCase))
                {
                    key.SetValue("DisplayVersion", newVersion, RegistryValueKind.String);
                    res.Changes.Add($"登记版本：{oldVer} → {newVersion}");
                }
                // 显示名称里带着旧版本号的（“WorkBuddy 5.12.3”），一起换成实际版本
                if (oldVer.Length >= 3 && oldName.Contains(oldVer, StringComparison.OrdinalIgnoreCase))
                {
                    var newName = Regex.Replace(oldName, Regex.Escape(oldVer), newVersion, RegexOptions.IgnoreCase);
                    if (!string.Equals(newName, oldName, StringComparison.Ordinal))
                    {
                        key.SetValue("DisplayName", newName, RegistryValueKind.String);
                        res.Changes.Add($"显示名称：{oldName} → {newName}");
                    }
                }
                // 登记的图标路径已经失效（程序挪过位置）→ 改回实际主程序
                var icon = (key.GetValue("DisplayIcon") as string ?? "").Trim();
                var iconExe = IconExe(icon);
                if (iconExe.Length > 0 && !File.Exists(iconExe) && exePath.Length > 0 && File.Exists(exePath))
                {
                    key.SetValue("DisplayIcon", exePath + ",0", RegistryValueKind.String);
                    res.Changes.Add($"图标路径：{iconExe}（已不存在）→ {exePath}");
                }
                // 登记的卸载程序已经失效 → 改回安装目录里实际存在的卸载程序
                var un = (key.GetValue("UninstallString") as string ?? "").Trim();
                var unExe = CommandExe(un);
                if (unExe.Length > 0 && !File.Exists(unExe))
                {
                    var better = FindUninstaller(installDir);
                    if (better.Length > 0)
                    {
                        key.SetValue("UninstallString", "\"" + better + "\"", RegistryValueKind.String);
                        if (key.GetValue("QuietUninstallString") is string qs && qs.IndexOf(unExe, StringComparison.OrdinalIgnoreCase) >= 0)
                            key.SetValue("QuietUninstallString", "\"" + better + "\" /S", RegistryValueKind.String);
                        res.Changes.Add($"卸载程序：{unExe}（已不存在）→ {better}");
                    }
                }
            }

            res.Success = true;
            res.Message = res.Changes.Count > 0 ? "已写回实际版本。" : "登记项已经和实际版本一致，没有改动。";
            return res;
        }
        catch (UnauthorizedAccessException)
        {
            res.NeedAdmin = true;
            res.Message = "写入系统登记需要管理员权限。";
            return res;
        }
        catch (SecurityException)
        {
            res.NeedAdmin = true;
            res.Message = "写入系统登记需要管理员权限。";
            return res;
        }
        catch (Exception ex)
        {
            res.Message = ex.Message;
            return res;
        }
    }

    /// <summary>先直接修复；碰到需要管理员权限的登记项（HKLM），以管理员身份重启自身执行同一套修复。</summary>
    public static async Task<ArpRepairResult> RepairAsync(UpdateItem item)
    {
        var direct = RepairCore(item.RegistryPath, item.InstalledVersion, item.FilePath, item.InstallDir);
        if (direct.Success || !direct.NeedAdmin) return direct;
        return await RepairElevatedAsync(item);
    }

    private static async Task<ArpRepairResult> RepairElevatedAsync(UpdateItem item)
    {
        var res = new ArpRepairResult();
        string self = Environment.ProcessPath ?? "";
        if (self.Length == 0)
        {
            res.Message = "找不到当前程序的位置，无法以管理员身份重试。";
            return res;
        }
        string outFile = Path.Combine(Path.GetTempPath(), "Maxxing_fixarp_" + Guid.NewGuid().ToString("N") + ".json");
        string args = $"--fix-arp {Q(item.RegistryPath)} {Q(item.InstalledVersion)} {Q(item.FilePath)} {Q(item.InstallDir)} --out {Q(outFile)}";
        try
        {
            var psi = new ProcessStartInfo
            {
                FileName = self,
                Arguments = args,
                UseShellExecute = true,
                Verb = "runas",
                WindowStyle = ProcessWindowStyle.Hidden,
            };
            using var p = Process.Start(psi);
            if (p == null)
            {
                res.Message = "无法启动管理员进程。";
                return res;
            }
            await p.WaitForExitAsync();
            if (File.Exists(outFile))
            {
                try
                {
                    var r = JsonSerializer.Deserialize<ArpRepairResult>(File.ReadAllText(outFile),
                        new JsonSerializerOptions { PropertyNameCaseInsensitive = true });
                    try { File.Delete(outFile); } catch { }
                    if (r != null) return r;
                }
                catch { }
            }
            res.Message = $"管理员进程已退出（退出码 {p.ExitCode}），没有返回修复结果。";
            return res;
        }
        catch (Win32Exception ex) when (ex.NativeErrorCode == 1223)
        {
            res.Canceled = true;
            res.Message = "已取消管理员授权，登记项没有改动。";
            return res;
        }
        catch (Exception ex)
        {
            res.Message = ex.Message;
            return res;
        }
    }

    private static string Q(string? s) => "\"" + (s ?? "").Replace("\"", "").TrimEnd('\\') + "\"";

    internal static string IconExe(string icon)
    {
        if (string.IsNullOrWhiteSpace(icon)) return "";
        var s = icon.Trim();
        s = Regex.Replace(s, @",\s*-?\d+\s*$", "").Trim().Trim('"').Trim();
        if (s.StartsWith("@", StringComparison.Ordinal)) s = s[1..].Trim('"').Trim();
        if (s.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) || s.EndsWith(".ico", StringComparison.OrdinalIgnoreCase)) return s;
        return "";
    }

    internal static string CommandExe(string command)
    {
        if (string.IsNullOrWhiteSpace(command)) return "";
        var s = command.Trim();
        if (s.StartsWith("\"", StringComparison.Ordinal))
        {
            int end = s.IndexOf('"', 1);
            return end > 1 ? s[1..end] : s.Trim('"');
        }
        var m = Regex.Match(s, @"^(.+?\.exe)(\s|$)", RegexOptions.IgnoreCase);
        if (m.Success) return m.Groups[1].Value.Trim();
        return s.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ? s : "";
    }

    private static string FindUninstaller(string installDir)
    {
        try
        {
            if (string.IsNullOrWhiteSpace(installDir) || !Directory.Exists(installDir)) return "";
            foreach (var f in Directory.EnumerateFiles(installDir, "*.exe", SearchOption.TopDirectoryOnly))
                if (PortableRules.HasUninstallerName(f)) return f;
        }
        catch { }
        return "";
    }
}