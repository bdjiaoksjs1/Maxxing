using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Security.Principal;
using System.Text;
using Maxxing.Models;
using Microsoft.Win32;

namespace Maxxing.Services;

/// <summary>
/// 占用诊断与解除引擎：
/// 1) 按目录 / 文件 / 软件名解析目标；
/// 2) 枚举目标目录内的进程、正在运行的相关服务；
/// 3) 调用 Windows Restart Manager（RmGetList）查询正在占用目标文件的进程与服务；
/// 4) 风险分级后交给用户确认，按「WM_CLOSE 温和关闭 → 停止服务 → TerminateProcess 强制结束」处理；
/// 5) 处理完重新诊断一次，用复查结果验证是否真的释放。
/// </summary>
public static class OccupancyService
{
    // ==================== 公开入口 ====================

    public static Task<OccupancyDiagnosis> DiagnoseAsync(string query, CancellationToken ct = default)
        => Task.Run(() => Diagnose(query, ct), ct);

    public static Task<ReleaseOutcome> ReleaseAsync(string query, IReadOnlyList<OccupierItem> selected, Action<string>? onLine = null, CancellationToken ct = default)
        => Task.Run(() => Release(query, selected, onLine, ct), ct);

    public static OccupancyDiagnosis Diagnose(string query, CancellationToken ct = default)
    {
        var target = ResolveTarget(query);
        var diag = new OccupancyDiagnosis
        {
            Target = target,
            ScanTime = DateTime.Now,
            IsAdmin = IsAdministrator()
        };
        if (!target.IsReady)
        {
            diag.Notice = target.Error;
            return diag;
        }

        var map = new Dictionary<string, OccupierItem>(StringComparer.OrdinalIgnoreCase);
        int selfPid = Environment.ProcessId;
        bool keywordMode = target.Kind == OccupancyTargetKind.Keyword;
        string keyword = target.Keyword ?? "";

        // ---------- ① 按路径 / 名称找正在运行的进程 ----------
        foreach (var proc in Process.GetProcesses())
        {
            ct.ThrowIfCancellationRequested();
            int pid;
            string pname = "";
            try
            {
                pid = proc.Id;
                if (pid == selfPid) continue;
                pname = proc.ProcessName;
            }
            catch { continue; }
            finally { try { proc.Dispose(); } catch { } }

            string path = GetProcessPath(pid);
            bool inDir = !string.IsNullOrEmpty(target.Directory) && !string.IsNullOrEmpty(path)
                         && OccupancyRules.IsUnderDirectory(path, target.Directory);
            bool fileTarget = target.Kind == OccupancyTargetKind.File && target.Files.Count > 0
                              && !string.IsNullOrEmpty(path) && PathsEqual(path, target.Files[0]);
            bool nameMatch = keywordMode && keyword.Length >= 2
                             && pname.Contains(keyword, StringComparison.OrdinalIgnoreCase);
            bool pathKeywordMatch = keywordMode && keyword.Length >= 4 && !string.IsNullOrEmpty(path)
                                    && path.Contains(keyword, StringComparison.OrdinalIgnoreCase);
            bool match = inDir || fileTarget || nameMatch || pathKeywordMatch;
            if (!match) continue;

            bool own = inDir || fileTarget || nameMatch || pathKeywordMatch;
            bool isSelf = OccupancyRules.IsSelfAppName(pname) || OccupancyRules.IsSelfAppName(path);
            string name = !string.IsNullOrEmpty(path) ? Path.GetFileName(path) : pname + ".exe";
            var risk = OccupancyRules.ClassifyRisk(name, own, isService: false);
            if (isSelf) risk = OccupancyRisk.Protected;
            string source = inDir || fileTarget ? "安装目录进程"
                : keywordMode ? "名称 / 路径匹配" : "路径匹配";
            var item = new OccupierItem
            {
                Pid = pid,
                Name = name,
                ExePath = path,
                Kind = OccupierKind.Process,
                Risk = risk,
                IsSelfApp = isSelf,
                SourceLabel = source,
                Reason = isSelf
                    ? "这是迈新（Maxxing）自己的程序或另一个迈新实例。结束它会让当前界面消失，迈新不会结束它。"
                    : OccupancyRules.RiskReason(name, own, false, source),
                StartTime = SafeStartTime(pid),
                IsSelected = !isSelf && OccupancyRules.DefaultSelected(risk)
            };
            item.Evidence.Add($"进程 {name}（PID {pid}）可执行文件位于 {path}，目标为 {target.DisplayPath}。");
            if (isSelf) item.Evidence.Add("进程名或路径属于迈新自身，已自动标记为不可结束。");
            map[item.Key] = item;
        }

        // ---------- ② Restart Manager 文件占用查询 ----------
        var rmRecords = new List<RmRecord>();
        if (target.Files.Count > 0)
        {
            try
            {
                rmRecords = QueryRestartManager(target.Files);
            }
            catch (Exception ex)
            {
                diag.RmNote = "Restart Manager 查询未成功：" + ex.Message;
            }
        }

        foreach (var rec in rmRecords)
        {
            if (rec.Pid == selfPid) continue;
            string svc = (rec.ServiceName ?? "").Trim();
            if (svc.Length > 0) continue; // 服务在 ③ 里统一合并

            bool exists = ProcessExists(rec.Pid);
            if (!exists) continue;
            string procPath = GetProcessPath(rec.Pid);
            string name = !string.IsNullOrWhiteSpace(procPath) ? Path.GetFileName(procPath)
                : (!string.IsNullOrWhiteSpace(rec.AppName) ? rec.AppName.Trim() : $"进程 {rec.Pid}");
            string key = "P|" + rec.Pid;
            if (map.TryGetValue(key, out var existing))
            {
                if (!existing.SourceLabel.Contains("RM", StringComparison.OrdinalIgnoreCase))
                    existing.SourceLabel += " · RM 确认占用";
                existing.Evidence.Add($"Restart Manager 报告 PID {rec.Pid} 正在占用目标文件（应用：{rec.AppName}，类型：{rec.AppType}）。");
                continue;
            }
            bool inDir = !string.IsNullOrEmpty(target.Directory) && !string.IsNullOrEmpty(procPath)
                         && OccupancyRules.IsUnderDirectory(procPath, target.Directory);
            bool isSelf = OccupancyRules.IsSelfAppName(name) || OccupancyRules.IsSelfAppName(procPath);
            var risk = OccupancyRules.ClassifyRisk(name, inDir, isService: false);
            if (isSelf) risk = OccupancyRisk.Protected;
            var item = new OccupierItem
            {
                Pid = rec.Pid,
                Name = name,
                ExePath = procPath,
                Kind = OccupierKind.Process,
                Risk = risk,
                IsSelfApp = isSelf,
                SourceLabel = "Restart Manager 报告",
                Reason = isSelf
                    ? "这是迈新（Maxxing）自己的程序或另一个迈新实例。结束它会让当前界面消失，迈新不会结束它。"
                    : (inDir
                        ? "安装目录进程，且 Restart Manager 确认正在占用目标文件。"
                        : "位于安装目录之外，但 Restart Manager 报告它正在占用目标文件。"),
                StartTime = rec.StartTime ?? SafeStartTime(rec.Pid),
                IsSelected = !isSelf && OccupancyRules.DefaultSelected(risk)
            };
            item.Evidence.Add($"Restart Manager：PID {rec.Pid}，应用“{rec.AppName}”，类型 {rec.AppType}，状态 0x{rec.AppStatus:X}，可重启={rec.Restartable}。");
            map[item.Key] = item;
        }

        // ---------- ③ 运行中的 Windows 服务 ----------
        var runningServices = EnumerateRunningServices();
        var seenServiceNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var svc in runningServices)
        {
            ct.ThrowIfCancellationRequested();
            seenServiceNames.Add(svc.ServiceName);
            bool rmHit = rmRecords.Any(r => !string.IsNullOrWhiteSpace(r.ServiceName)
                                            && string.Equals(r.ServiceName, svc.ServiceName, StringComparison.OrdinalIgnoreCase));
            string img = GetServiceImagePath(svc.ServiceName);
            bool inDir = !string.IsNullOrEmpty(target.Directory) && !string.IsNullOrEmpty(img)
                         && OccupancyRules.IsUnderDirectory(img, target.Directory);
            bool keywordHit = keywordMode && keyword.Length >= 3
                              && ((svc.DisplayName ?? "").Contains(keyword, StringComparison.OrdinalIgnoreCase)
                                  || svc.ServiceName.Contains(keyword, StringComparison.OrdinalIgnoreCase)
                                  || (!string.IsNullOrEmpty(img) && img.Contains(keyword, StringComparison.OrdinalIgnoreCase)));
            if (!inDir && !rmHit && !keywordHit) continue;

            string display = string.IsNullOrWhiteSpace(svc.DisplayName) ? svc.ServiceName : svc.DisplayName;
            // 只有可执行文件确实在目标目录里的服务才算“目标软件自己的服务”（建议关闭）；
            // 仅因名字/路径关键词命中的服务属于系统或公共组件，必须按“谨慎关闭”处理，且默认不勾选。
            bool own = inDir;
            bool shared = !inDir;
            var risk = OccupancyRules.ClassifyRisk(display, own, isService: true, svc.ServiceName);
            var item = new OccupierItem
            {
                Pid = 0,
                Name = display,
                ExePath = img,
                ServiceName = svc.ServiceName,
                ServiceDisplayName = display,
                Kind = OccupierKind.Service,
                Risk = risk,
                IsSharedService = shared,
                SourceLabel = rmHit ? "Restart Manager 报告占用" : (inDir ? "服务登记在安装目录" : "名称 / 路径匹配"),
                Reason = risk == OccupancyRisk.Protected && !OccupancyRules.IsProtectedName(display)
                    ? "受保护的 Windows 系统服务，迈新不会停止它。"
                    : (shared
                        ? "这是系统服务 / 共用组件，可能被其它设备或软件使用；停止它会影响其它设备或服务，请确认后操作。"
                        : OccupancyRules.RiskReason(display, own, true, "")),
                IsSelected = OccupancyRules.DefaultSelected(risk)
            };
            item.Evidence.Add($"服务短名 {svc.ServiceName}，可执行文件 {img}，状态 {svc.State}。");
            if (rmHit) item.Evidence.Add("Restart Manager 报告该服务正在占用目标文件。");
            map[item.Key] = item;
        }

        // RM 报告了、但服务枚举里没出现的服务（极少见），补一条保守条目
        foreach (var rec in rmRecords)
        {
            string svc = (rec.ServiceName ?? "").Trim();
            if (svc.Length == 0 || seenServiceNames.Contains(svc)) continue;
            string img = GetServiceImagePath(svc);
            bool inDir = !string.IsNullOrEmpty(target.Directory) && !string.IsNullOrEmpty(img)
                         && OccupancyRules.IsUnderDirectory(img, target.Directory);
            var risk = OccupancyRules.ClassifyRisk(svc, inDir, true, svc);
            var item = new OccupierItem
            {
                Pid = 0,
                Name = svc,
                ExePath = img,
                ServiceName = svc,
                Kind = OccupierKind.Service,
                Risk = risk,
                IsSharedService = !inDir,
                SourceLabel = "Restart Manager 报告占用",
                Reason = OccupancyRules.RiskReason(svc, inDir, true, ""),
                IsSelected = OccupancyRules.DefaultSelected(risk)
            };
            item.Evidence.Add($"Restart Manager 报告服务 {svc} 正在占用目标文件。");
            map[item.Key] = item;
        }

        diag.Occupiers = map.Values
            .OrderBy(o => (int)o.Risk)
            .ThenBy(o => o.IsService ? 1 : 0)
            .ThenBy(o => o.Name, StringComparer.CurrentCultureIgnoreCase)
            .ToList();

        if (keywordMode && diag.Occupiers.Count == 0)
            diag.Notice = $"没有找到与“{keyword}”相关的正在运行进程、服务或占用记录。可以试试输入软件完整安装目录，或点击「浏览文件夹」选择它。";
        return diag;
    }

    private static ReleaseOutcome Release(string query, IReadOnlyList<OccupierItem> selected, Action<string>? log, CancellationToken ct)
    {
        var outcome = new ReleaseOutcome();
        log?.Invoke($"开始解除占用：已选 {selected.Count} 个占用者");
        log?.Invoke($"处理顺序：温和关闭 → 停止服务 → 强制结束；每步都会等待并检查。");
        log?.Invoke("");

        foreach (var item in selected)
        {
            ct.ThrowIfCancellationRequested();
            if (item.IsSelfApp)
            {
                log?.Invoke($"⊘ 跳过迈新自身：{item.Name}");
                outcome.Actions.Add(new ReleaseActionResult { Name = item.Name, Method = "跳过", Success = false, Detail = "迈新自身，不可结束" });
                continue;
            }
            if (item.IsProtected)
            {
                log?.Invoke($"⊘ 跳过受保护项：{item.Name}");
                outcome.Actions.Add(new ReleaseActionResult { Name = item.Name, Method = "跳过", Success = false, Detail = "受保护" });
                continue;
            }
            try
            {
                if (item.IsService) StopServiceAndLog(item, outcome, log);
                else KillProcessAndLog(item, outcome, log);
            }
            catch (Exception ex)
            {
                log?.Invoke($"✗ 处理 {item.Name} 失败：{FriendlyError(ex)}");
                outcome.Actions.Add(new ReleaseActionResult { Name = item.Name, Method = "失败", Success = false, Detail = FriendlyError(ex) });
            }
            Thread.Sleep(150);
        }

        log?.Invoke("");
        log?.Invoke("正在复查占用情况…");
        Thread.Sleep(650);
        var after = Diagnose(query, ct);
        outcome.FinalDiagnosis = after;
        outcome.AnySuccess = outcome.Actions.Any(a => a.Success);
        outcome.FullyReleased = after.Occupiers.Count == 0;
        if (outcome.FullyReleased)
        {
            outcome.Summary = "✓ 已解除占用并复查：没有发现剩余占用者，文件锁已释放。";
        }
        else
        {
            var names = after.Occupiers.Take(3).Select(o => o.Name).ToList();
            string more = after.Occupiers.Count > 3 ? " 等" : "";
            outcome.Summary = $"处理完成，但复查仍发现 {after.Occupiers.Count} 个占用者：{string.Join("、", names)}{more}。";
            if (!after.IsAdmin && after.Occupiers.Any(o => o.Risk != OccupancyRisk.Protected))
                outcome.Summary += " 若提示权限不足，请以管理员身份重启迈新后再试。";
        }
        log?.Invoke(outcome.Summary);
        return outcome;
    }

    private static void KillProcessAndLog(OccupierItem item, ReleaseOutcome outcome, Action<string>? log)
    {
        string display = $"{item.Name}（PID {item.Pid}）";
        Process? proc = null;
        try
        {
            proc = Process.GetProcessById(item.Pid);
        }
        catch (ArgumentException)
        {
            log?.Invoke($"• {display} 已经退出，无需处理");
            outcome.Actions.Add(new ReleaseActionResult { Name = item.Name, Method = "无需处理", Success = true, Detail = "进程已经退出" });
            return;
        }

        try
        {
            if (proc.HasExited)
            {
                log?.Invoke($"• {display} 已经退出");
                outcome.Actions.Add(new ReleaseActionResult { Name = item.Name, Method = "无需处理", Success = true, Detail = "进程已经退出" });
                return;
            }
            // 防止 PID 被复用：进程名或启动时间对不上就跳过
            string actual = proc.ProcessName + ".exe";
            if (!string.IsNullOrEmpty(item.Name) && !string.Equals(actual, item.Name, StringComparison.OrdinalIgnoreCase)
                && !string.Equals(proc.ProcessName, Path.GetFileNameWithoutExtension(item.Name), StringComparison.OrdinalIgnoreCase))
            {
                log?.Invoke($"⊘ PID {item.Pid} 现在属于另一个进程（{actual}），已跳过");
                outcome.Actions.Add(new ReleaseActionResult { Name = item.Name, Method = "已跳过", Success = false, Detail = "PID 已被复用" });
                return;
            }
            if (item.StartTime.HasValue)
            {
                try
                {
                    var st = proc.StartTime;
                    if (Math.Abs((st - item.StartTime.Value).TotalSeconds) > 2.5)
                    {
                        log?.Invoke($"⊘ PID {item.Pid} 的启动时间与诊断时不一致，已跳过");
                        outcome.Actions.Add(new ReleaseActionResult { Name = item.Name, Method = "已跳过", Success = false, Detail = "PID 已被复用" });
                        return;
                    }
                }
                catch { }
            }

            // 第一步：温和关闭（只对带主窗口的进程发 WM_CLOSE）
            bool exited = false;
            try
            {
                if (proc.MainWindowHandle != IntPtr.Zero)
                {
                    PostMessage(proc.MainWindowHandle, WM_CLOSE, IntPtr.Zero, IntPtr.Zero);
                    log?.Invoke($"→ 已向 {display} 发送关闭消息，等待它自行退出…");
                    exited = proc.WaitForExit(2500);
                    if (exited)
                    {
                        log?.Invoke($"✓ 已温和关闭 {display}");
                        outcome.Actions.Add(new ReleaseActionResult { Name = item.Name, Method = "温和关闭", Success = true, Detail = "通过关闭消息正常退出" });
                        return;
                    }
                    log?.Invoke($"  等待 2.5 秒后仍在运行，改用强制结束…");
                }
            }
            catch (Exception ex) when (ex is InvalidOperationException or Win32Exception)
            {
                // 读取 MainWindowHandle / 等待过程中退出或权限受限，继续尝试结束
            }

            // 第二步：强制结束
            log?.Invoke($"→ 正在强制结束 {display}…");
            proc.Kill();
            try { exited = proc.WaitForExit(3000) || proc.HasExited; } catch { exited = true; }
            if (exited)
            {
                log?.Invoke($"✓ 已强制结束 {display}");
                outcome.Actions.Add(new ReleaseActionResult { Name = item.Name, Method = "强制结束", Success = true, Detail = "TerminateProcess 成功" });
            }
            else
            {
                log?.Invoke($"✗ {display} 仍未退出");
                outcome.Actions.Add(new ReleaseActionResult { Name = item.Name, Method = "强制结束", Success = false, Detail = "等待退出超时" });
            }
        }
        catch (Win32Exception ex) when (ex.NativeErrorCode == 5)
        {
            log?.Invoke($"✗ 权限不足，无法结束 {display}。请以管理员身份重启迈新后重试。");
            outcome.Actions.Add(new ReleaseActionResult { Name = item.Name, Method = "强制结束", Success = false, Detail = "权限不足（需要管理员身份）" });
        }
        catch (Win32Exception ex)
        {
            log?.Invoke($"✗ 无法结束 {display}：{ex.Message}（Win32 {ex.NativeErrorCode}）");
            outcome.Actions.Add(new ReleaseActionResult { Name = item.Name, Method = "强制结束", Success = false, Detail = ex.Message });
        }
        catch (InvalidOperationException)
        {
            log?.Invoke($"• {display} 在结束前已经退出");
            outcome.Actions.Add(new ReleaseActionResult { Name = item.Name, Method = "无需处理", Success = true, Detail = "进程已经退出" });
        }
        finally { try { proc?.Dispose(); } catch { } }
    }

    private static void StopServiceAndLog(OccupierItem item, ReleaseOutcome outcome, Action<string>? log)
    {
        string display = string.IsNullOrEmpty(item.ServiceDisplayName) ? item.Name : item.ServiceDisplayName;
        log?.Invoke($"→ 正在停止服务 {display}（{item.ServiceName}）…");
        var (ok, detail) = StopService(item.ServiceName);
        if (ok)
        {
            log?.Invoke($"✓ 已停止服务 {display}");
            outcome.Actions.Add(new ReleaseActionResult { Name = display, Method = "停止服务", Success = true, Detail = detail });
        }
        else
        {
            log?.Invoke($"✗ 停止服务 {display} 失败：{detail}");
            outcome.Actions.Add(new ReleaseActionResult { Name = display, Method = "停止服务", Success = false, Detail = detail });
        }
    }

    private static string FriendlyError(Exception ex) => ex is Win32Exception w
        ? (w.NativeErrorCode == 5 ? "权限不足（需要管理员身份）" : $"{w.Message}（Win32 {w.NativeErrorCode}）")
        : ex.Message;

    // ==================== 目标解析 ====================

    private static OccupancyTarget ResolveTarget(string? query)
    {
        string raw = (query ?? "").Trim().Trim('"').Trim();
        var t = new OccupancyTarget { Query = raw, DisplayName = raw, DisplayPath = raw };
        if (raw.Length == 0)
        {
            t.Error = "请输入软件名称、进程名、exe 文件或安装目录。";
            return t;
        }

        try
        {
            if (File.Exists(raw))
            {
                string full = Path.GetFullPath(raw);
                var fi = new FileInfo(full);
                t.Kind = OccupancyTargetKind.File;
                t.Directory = fi.DirectoryName ?? "";
                t.DisplayName = fi.Name;
                t.DisplayPath = full;
                t.Files.Add(full);
                // 同时把同目录顶层的 exe / dll 纳入文件占用查询
                foreach (var f in CollectFilesForDirectory(t.Directory))
                    if (!PathsEqual(f, full)) t.Files.Add(f);
                t.IsReady = true;
                return t;
            }

            if (Directory.Exists(raw))
            {
                string full = OccupancyRules.NormalizePath(raw);
                if (OccupancyRules.IsTooBroadDirectory(full))
                {
                    t.Error = "这个目录范围太大（例如整个磁盘、Windows、Program Files 或用户目录）。请选择某一个软件自己的安装目录，避免把无关进程都扫进来。";
                    return t;
                }
                t.Kind = OccupancyTargetKind.Directory;
                t.Directory = full;
                t.DisplayName = new DirectoryInfo(full).Name;
                if (string.IsNullOrEmpty(t.DisplayName)) t.DisplayName = full;
                t.DisplayPath = full;
                t.Files = CollectFilesForDirectory(full);
                t.IsReady = true;
                return t;
            }
        }
        catch (Exception ex)
        {
            t.Error = "无法读取该路径：" + ex.Message;
            return t;
        }

        // ---------- 按软件名 / 进程名：先查卸载注册表，再查正在运行的进程 ----------
        RegEntry? reg = null;
        try
        {
            var norm = RegistryService.NormalizeName(raw);
            if (norm.Length >= 2)
            {
                reg = RegistryService.EnumerateInstalled().FirstOrDefault(e =>
                    !string.IsNullOrEmpty(e.NormName)
                    && (e.NormName.Equals(norm, StringComparison.OrdinalIgnoreCase)
                        || (norm.Length >= 3 && e.NormName.Contains(norm, StringComparison.OrdinalIgnoreCase))
                        || (e.NormName.Length >= 3 && norm.Contains(e.NormName, StringComparison.OrdinalIgnoreCase))));
            }
        }
        catch { }

        if (reg != null && TryGetInstallDir(reg, out string regDir) && Directory.Exists(regDir) && !OccupancyRules.IsTooBroadDirectory(regDir))
        {
            string full = OccupancyRules.NormalizePath(regDir);
            t.Kind = OccupancyTargetKind.Directory;
            t.Directory = full;
            t.Keyword = raw;
            t.DisplayName = reg.DisplayName;
            t.DisplayPath = full;
            t.Files = CollectFilesForDirectory(full);
            t.IsReady = true;
            return t;
        }

        string? hitPath = FindProcessPathByKeyword(raw);
        if (!string.IsNullOrEmpty(hitPath))
        {
            t.Kind = OccupancyTargetKind.Keyword;
            t.Keyword = raw;
            t.DisplayName = raw;
            t.Directory = "";
            t.DisplayPath = Path.GetDirectoryName(hitPath) ?? hitPath;
            t.Files.Add(hitPath);
            t.IsReady = true;
            return t;
        }

        t.Error = $"没有找到与“{raw}”相关的已安装软件或正在运行的进程。请尝试输入完整安装目录，或点击「浏览文件夹」选择软件所在文件夹。";
        return t;
    }

    private static List<string> CollectFilesForDirectory(string dir)
    {
        var result = new List<string>();
        try
        {
            if (string.IsNullOrEmpty(dir) || !Directory.Exists(dir)) return result;
            var exts = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { ".exe", ".dll", ".node", ".ocx" };
            var files = Directory.EnumerateFiles(dir, "*", SearchOption.TopDirectoryOnly)
                .Where(f => exts.Contains(Path.GetExtension(f)))
                .OrderByDescending(f => Path.GetExtension(f).Equals(".exe", StringComparison.OrdinalIgnoreCase))
                .ThenBy(f => Path.GetFileName(f), StringComparer.OrdinalIgnoreCase)
                .Take(48)
                .ToList();
            result.AddRange(files);
        }
        catch { }
        return result;
    }

    private static bool TryGetInstallDir(RegEntry e, out string dir)
    {
        dir = "";
        try
        {
            if (!string.IsNullOrWhiteSpace(e.InstallLocation) && Directory.Exists(e.InstallLocation.Trim().Trim('"')))
            {
                dir = e.InstallLocation.Trim().Trim('"');
                return true;
            }
            foreach (var raw in new[] { e.DisplayIcon, e.UninstallString })
            {
                var p = ExtractPathFromCommand(raw);
                if (p.Length == 0) continue;
                if (File.Exists(p)) { dir = Path.GetDirectoryName(p) ?? ""; if (dir.Length > 0) return true; }
                if (Directory.Exists(p)) { dir = p; return true; }
            }
        }
        catch { }
        return false;
    }

    private static string ExtractPathFromCommand(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return "";
        var s = raw.Trim();
        if (s.StartsWith('"'))
        {
            int end = s.IndexOf('"', 1);
            if (end > 1) return s[1..end].Trim();
        }
        int comma = s.IndexOf(',');
        if (comma > 0) s = s[..comma];
        int exe = s.IndexOf(".exe", StringComparison.OrdinalIgnoreCase);
        if (exe > 0) return s[..(exe + 4)].Trim();
        int sp = s.IndexOf(' ');
        return (sp > 0 ? s[..sp] : s).Trim();
    }

    private static string? FindProcessPathByKeyword(string keyword)
    {
        try
        {
            foreach (var p in Process.GetProcesses())
            {
                try
                {
                    int pid = p.Id;
                    if (pid == Environment.ProcessId) continue;
                    string pname = p.ProcessName;
                    bool nameHit = keyword.Length >= 2 && pname.Contains(keyword, StringComparison.OrdinalIgnoreCase);
                    string path = GetProcessPath(pid);
                    bool pathHit = keyword.Length >= 4 && !string.IsNullOrEmpty(path)
                                   && path.Contains(keyword, StringComparison.OrdinalIgnoreCase);
                    if (!nameHit && !pathHit) continue;
                    if (!string.IsNullOrEmpty(path) && File.Exists(path)) return path;
                }
                catch { }
                finally { try { p.Dispose(); } catch { } }
            }
        }
        catch { }
        return null;
    }

    // ==================== Windows 进程 / 路径 ====================

    public static bool IsAdministrator()
    {
        try
        {
            using var id = WindowsIdentity.GetCurrent();
            return new WindowsPrincipal(id).IsInRole(WindowsBuiltInRole.Administrator);
        }
        catch { return false; }
    }

    private static bool PathsEqual(string a, string b)
    {
        try { return OccupancyRules.NormalizePath(a).Equals(OccupancyRules.NormalizePath(b), StringComparison.OrdinalIgnoreCase); }
        catch { return false; }
    }

    private static DateTime? SafeStartTime(int pid)
    {
        try { using var p = Process.GetProcessById(pid); return p.StartTime; }
        catch { return null; }
    }

    private static bool ProcessExists(int pid)
    {
        try { using var p = Process.GetProcessById(pid); return !p.HasExited; }
        catch { return false; }
    }

    public static string GetProcessPath(int pid)
    {
        IntPtr h = OpenProcess(PROCESS_QUERY_LIMITED_INFORMATION, false, pid);
        if (h == IntPtr.Zero) return "";
        try
        {
            var sb = new StringBuilder(1024);
            uint size = (uint)sb.Capacity;
            if (QueryFullProcessImageName(h, 0, sb, ref size)) return ResolveFinalPath(sb.ToString());
            return "";
        }
        finally { CloseHandle(h); }
    }

    /// <summary>把符号链接 / 目录联接（包括 subst 盘符）展开成最终真实路径，保证界面显示的路径和系统实际路径一致。</summary>
    private static string ResolveFinalPath(string path)
    {
        if (string.IsNullOrWhiteSpace(path)) return "";
        IntPtr h = IntPtr.Zero;
        try
        {
            const uint FILE_READ_ATTRIBUTES = 0x80;
            const uint FILE_SHARE_ALL = 0x7;
            const uint OPEN_EXISTING = 3;
            const uint FILE_FLAG_BACKUP_SEMANTICS = 0x02000000;
            h = CreateFileW(path, FILE_READ_ATTRIBUTES, FILE_SHARE_ALL, IntPtr.Zero, OPEN_EXISTING, FILE_FLAG_BACKUP_SEMANTICS, IntPtr.Zero);
            if (h == IntPtr.Zero || h == new IntPtr(-1)) return path;
            var sb = new StringBuilder(1024);
            uint len = GetFinalPathNameByHandleW(h, sb, (uint)sb.Capacity, 0);
            if (len == 0 || len >= sb.Capacity) return path;
            string final = sb.ToString();
            if (final.StartsWith(@"\\?\UNC\", StringComparison.Ordinal)) final = @"\\" + final[8..];
            else if (final.StartsWith(@"\\?\", StringComparison.Ordinal)) final = final[4..];
            return final;
        }
        catch { return path; }
        finally { if (h != IntPtr.Zero && h != new IntPtr(-1)) CloseHandle(h); }
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr CreateFileW(string lpFileName, uint dwDesiredAccess, uint dwShareMode, IntPtr lpSecurityAttributes, uint dwCreationDisposition, uint dwFlagsAndAttributes, IntPtr hTemplateFile);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern uint GetFinalPathNameByHandleW(IntPtr hFile, StringBuilder lpszFilePath, uint cchFilePath, uint dwFlags);

    // ==================== Restart Manager ====================

    private sealed class RmRecord
    {
        public int Pid;
        public string AppName = "";
        public string ServiceName = "";
        public string AppType = "";
        public uint AppStatus;
        public bool Restartable;
        public DateTime? StartTime;
    }

    private static List<RmRecord> QueryRestartManager(List<string> files)
    {
        var result = new List<RmRecord>();
        var existing = files.Where(File.Exists).Distinct(StringComparer.OrdinalIgnoreCase).Take(64).ToArray();
        if (existing.Length == 0) return result;

        var key = new StringBuilder(64);
        int rc = RmStartSession(out uint session, 0, key);
        if (rc != 0) throw new Win32Exception(rc, "无法启动 Restart Manager 会话");
        try
        {
            rc = RmRegisterResources(session, (uint)existing.Length, existing, 0, IntPtr.Zero, 0, IntPtr.Zero);
            if (rc != 0) throw new Win32Exception(rc, "无法向 Restart Manager 登记文件");

            uint needed = 0, count = 0, reasons = 0;
            rc = RmGetList(session, out needed, ref count, null, out reasons);
            if (rc == ERROR_MORE_DATA && needed > 0)
            {
                var infos = new RM_PROCESS_INFO[needed];
                count = needed;
                rc = RmGetList(session, out needed, ref count, infos, out reasons);
                if (rc != 0) throw new Win32Exception(rc, "读取 Restart Manager 占用列表失败");
                for (int i = 0; i < count && i < infos.Length; i++)
                {
                    var info = infos[i];
                    result.Add(new RmRecord
                    {
                        Pid = info.Process.dwProcessId,
                        AppName = (info.strAppName ?? "").Trim(),
                        ServiceName = (info.strServiceShortName ?? "").Trim(),
                        AppType = AppTypeText(info.ApplicationType),
                        AppStatus = info.AppStatus,
                        Restartable = info.bRestartable,
                        StartTime = FileTimeToLocal(info.Process.ProcessStartTime)
                    });
                }
            }
            else if (rc != 0)
            {
                throw new Win32Exception(rc, "Restart Manager 查询失败");
            }
        }
        finally { RmEndSession(session); }
        return result;
    }

    private static string AppTypeText(int t) => t switch
    {
        1 => "主窗口程序", 2 => "后台窗口程序", 3 => "Windows 服务", 4 => "资源管理器",
        5 => "控制台程序", 1000 => "关键系统进程", _ => "其他"
    };

    private static DateTime? FileTimeToLocal(FILETIME ft)
    {
        long v = ((long)ft.dwHighDateTime << 32) | ft.dwLowDateTime;
        if (v <= 0) return null;
        try { return DateTime.FromFileTime(v); }
        catch { return null; }
    }

    // ==================== Windows 服务（SCM） ====================

    private sealed class ServiceInfo
    {
        public string ServiceName = "";
        public string DisplayName = "";
        public string State = "";
    }

    private static List<ServiceInfo> EnumerateRunningServices()
    {
        var list = new List<ServiceInfo>();
        IntPtr mgr = OpenSCManager(null, null, SC_MANAGER_CONNECT | SC_MANAGER_ENUMERATE_SERVICE);
        if (mgr == IntPtr.Zero) return list;
        try
        {
            uint resume = 0;
            int structSize = Marshal.SizeOf<ENUM_SERVICE_STATUS_PROCESS>();
            for (int guard = 0; guard < 8; guard++)
            {
                int bufSize = 256 * 1024;
                IntPtr buf = Marshal.AllocHGlobal(bufSize);
                try
                {
                    bool ok = EnumServicesStatusEx(mgr, SC_ENUM_PROCESS_INFO, SERVICE_WIN32, SERVICE_STATE_ALL,
                        buf, (uint)bufSize, out uint needed, out uint returned, ref resume, null);
                    if (!ok)
                    {
                        int err = Marshal.GetLastWin32Error();
                        if (err != ERROR_MORE_DATA || needed == 0) break;
                        Marshal.FreeHGlobal(buf);
                        buf = Marshal.AllocHGlobal((int)needed);
                        bufSize = (int)needed;
                        ok = EnumServicesStatusEx(mgr, SC_ENUM_PROCESS_INFO, SERVICE_WIN32, SERVICE_STATE_ALL,
                            buf, (uint)bufSize, out needed, out returned, ref resume, null);
                        if (!ok) break;
                    }
                    for (int i = 0; i < returned; i++)
                    {
                        var esp = Marshal.PtrToStructure<ENUM_SERVICE_STATUS_PROCESS>(IntPtr.Add(buf, i * structSize));
                        uint state = esp.ServiceStatusProcess.dwCurrentState;
                        if (state != SERVICE_RUNNING && state != SERVICE_START_PENDING && state != SERVICE_PAUSED
                            && state != SERVICE_CONTINUE_PENDING && state != SERVICE_PAUSE_PENDING) continue;
                        list.Add(new ServiceInfo
                        {
                            ServiceName = esp.lpServiceName ?? "",
                            DisplayName = esp.lpDisplayName ?? "",
                            State = state switch { SERVICE_RUNNING => "运行中", SERVICE_PAUSED => "已暂停", _ => "切换中" }
                        });
                    }
                    if (resume == 0) break;
                }
                finally { try { Marshal.FreeHGlobal(buf); } catch { } }
            }
        }
        catch { }
        finally { CloseServiceHandle(mgr); }
        return list;
    }

    private static string GetServiceImagePath(string serviceName)
    {
        try
        {
            using var k = Registry.LocalMachine.OpenSubKey($@"SYSTEM\CurrentControlSet\Services\{serviceName}");
            return OccupancyRules.NormalizeServiceImagePath(k?.GetValue("ImagePath") as string);
        }
        catch { return ""; }
    }

    private static (bool ok, string detail) StopService(string serviceName)
    {
        IntPtr mgr = OpenSCManager(null, null, SC_MANAGER_CONNECT);
        if (mgr == IntPtr.Zero)
        {
            int e = Marshal.GetLastWin32Error();
            return (false, e == 5 ? "权限不足（需要管理员身份）" : $"无法连接服务控制管理器（Win32 {e}）");
        }
        IntPtr svc = IntPtr.Zero;
        try
        {
            svc = OpenService(mgr, serviceName, SERVICE_STOP | SERVICE_QUERY_STATUS);
            if (svc == IntPtr.Zero)
            {
                int e = Marshal.GetLastWin32Error();
                return (false, e switch { 5 => "权限不足（需要管理员身份）", 1060 => "服务不存在", _ => $"无法打开服务（Win32 {e}）" });
            }
            var status = new SERVICE_STATUS();
            if (!ControlService(svc, SERVICE_CONTROL_STOP, ref status))
            {
                int e = Marshal.GetLastWin32Error();
                if (e == ERROR_SERVICE_NOT_ACTIVE) return (true, "服务本来就已停止");
                return (false, e switch
                {
                    5 => "权限不足（需要管理员身份）",
                    1052 => "该服务不接受停止命令（受保护或由系统托管）",
                    _ => $"ControlService 失败（Win32 {e}）"
                });
            }
            var sw = Stopwatch.StartNew();
            while (sw.Elapsed < TimeSpan.FromSeconds(8))
            {
                if (QueryServiceStatus(svc, ref status))
                {
                    if (status.dwCurrentState == SERVICE_STOPPED) return (true, "服务已停止");
                }
                Thread.Sleep(180);
            }
            return (false, "服务停止等待超时（8 秒）");
        }
        finally
        {
            if (svc != IntPtr.Zero) CloseServiceHandle(svc);
            CloseServiceHandle(mgr);
        }
    }

    // ==================== P/Invoke ====================

    private const uint PROCESS_QUERY_LIMITED_INFORMATION = 0x1000;
    private const uint WM_CLOSE = 0x0010;
    private const int ERROR_MORE_DATA = 234;

    private const uint SC_MANAGER_CONNECT = 0x0001;
    private const uint SC_MANAGER_ENUMERATE_SERVICE = 0x0004;
    private const uint SERVICE_STOP = 0x0010;
    private const uint SERVICE_QUERY_STATUS = 0x0004;
    private const uint SERVICE_WIN32 = 0x00000030;
    private const uint SERVICE_STATE_ALL = 0x00000003;
    private const int SC_ENUM_PROCESS_INFO = 0;
    private const uint SERVICE_CONTROL_STOP = 0x00000001;
    private const uint SERVICE_STOPPED = 0x00000001;
    private const uint SERVICE_START_PENDING = 0x00000002;
    private const uint SERVICE_STOP_PENDING = 0x00000003;
    private const uint SERVICE_RUNNING = 0x00000004;
    private const uint SERVICE_CONTINUE_PENDING = 0x00000005;
    private const uint SERVICE_PAUSE_PENDING = 0x00000006;
    private const uint SERVICE_PAUSED = 0x00000007;
    private const int ERROR_SERVICE_NOT_ACTIVE = 1062;

    [StructLayout(LayoutKind.Sequential)]
    private struct FILETIME { public uint dwLowDateTime; public uint dwHighDateTime; }

    [StructLayout(LayoutKind.Sequential)]
    private struct RM_UNIQUE_PROCESS { public int dwProcessId; public FILETIME ProcessStartTime; }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct RM_PROCESS_INFO
    {
        public RM_UNIQUE_PROCESS Process;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 256)] public string strAppName;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 64)] public string strServiceShortName;
        public int ApplicationType;
        public uint AppStatus;
        public uint TSSessionId;
        [MarshalAs(UnmanagedType.Bool)] public bool bRestartable;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct SERVICE_STATUS
    {
        public uint dwServiceType;
        public uint dwCurrentState;
        public uint dwControlsAccepted;
        public uint dwWin32ExitCode;
        public uint dwServiceSpecificExitCode;
        public uint dwCheckPoint;
        public uint dwWaitHint;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct SERVICE_STATUS_PROCESS
    {
        public uint dwServiceType;
        public uint dwCurrentState;
        public uint dwControlsAccepted;
        public uint dwWin32ExitCode;
        public uint dwServiceSpecificExitCode;
        public uint dwCheckPoint;
        public uint dwWaitHint;
        public uint dwProcessId;
        public uint dwServiceFlags;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct ENUM_SERVICE_STATUS_PROCESS
    {
        public string lpServiceName;
        public string lpDisplayName;
        public SERVICE_STATUS_PROCESS ServiceStatusProcess;
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr OpenProcess(uint access, bool inherit, int pid);

    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern bool QueryFullProcessImageName(IntPtr hProcess, uint flags, StringBuilder exeName, ref uint size);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool CloseHandle(IntPtr handle);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool PostMessage(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam);

    [DllImport("rstrtmgr.dll", CharSet = CharSet.Unicode)]
    private static extern int RmStartSession(out uint pSessionHandle, int dwSessionFlags, StringBuilder strSessionKey);

    [DllImport("rstrtmgr.dll", CharSet = CharSet.Unicode)]
    private static extern int RmRegisterResources(uint pSessionHandle, uint nFiles, string[] rgsFilenames,
        uint nApplications, IntPtr rgApplications, uint nServices, IntPtr rgsServiceNames);

    [DllImport("rstrtmgr.dll")]
    private static extern int RmGetList(uint dwSessionHandle, out uint pnProcInfoNeeded, ref uint pnProcInfo,
        [In, Out] RM_PROCESS_INFO[]? rgAffectedApps, out uint lpdwRebootReasons);

    [DllImport("rstrtmgr.dll")]
    private static extern int RmEndSession(uint pSessionHandle);

    [DllImport("advapi32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern IntPtr OpenSCManager(string? machineName, string? databaseName, uint desiredAccess);

    [DllImport("advapi32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern IntPtr OpenService(IntPtr hSCManager, string serviceName, uint desiredAccess);

    [DllImport("advapi32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern bool EnumServicesStatusEx(IntPtr hSCManager, int infoLevel, uint serviceType, uint serviceState,
        IntPtr services, uint bufSize, out uint bytesNeeded, out uint servicesReturned, ref uint resumeHandle, string? groupName);

    [DllImport("advapi32.dll", SetLastError = true)]
    private static extern bool ControlService(IntPtr hService, uint control, ref SERVICE_STATUS status);

    [DllImport("advapi32.dll", SetLastError = true)]
    private static extern bool QueryServiceStatus(IntPtr hService, ref SERVICE_STATUS status);

    [DllImport("advapi32.dll", SetLastError = true)]
    private static extern bool CloseServiceHandle(IntPtr hSCObject);
}