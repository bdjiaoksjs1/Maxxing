using System.IO;
using Maxxing.Models;

namespace Maxxing.Services;

public sealed class ScanProgress
{
    public string Stage { get; set; } = "";
    public int Current { get; set; }
    public int Total { get; set; }
    public string Detail { get; set; } = "";
}

public sealed class ScanOutcome
{
    public List<UpdateItem> Items { get; set; } = new();
    public int InstalledCount { get; set; }
    public int WingetMatchedCount { get; set; }
    public string WingetVersion { get; set; } = "";
    public DateTime ScanTime { get; set; } = DateTime.Now;
    public bool DeepCheck { get; set; }
    public List<string> Notices { get; set; } = new();
    public List<PortableItem> Portables { get; set; } = new();
    public List<string> SkippedForPortable { get; set; } = new();

    public int VerifiedCount => Items.Count(i => i.Status == VerifyStatus.Verified);
    public int UncertainCount => Items.Count(i => i.Status == VerifyStatus.Uncertain);
    public int InterceptedCount => Items.Count(i => i.Status == VerifyStatus.Intercepted);
    public int PortableCount => Portables.Count;
}

/// <summary>
/// 扫描与核验主流程：
/// 1) winget upgrade 清单 + winget list 全表 取并集（防漏）；
/// 2) 对每个候选软件做“实际安装版本”溯源：应用热更新状态 / 应用清单 / 版本目录 / 主程序文件 / 注册表（防版本号失真）；
/// 3) winget show 逐项回查仓库清单（防陈旧）；
/// 4) 给出三分类结论：已核验 / 待确认 / 已拦截误报。
/// </summary>
public static class ScanService
{
    private sealed class Candidate
    {
        public string Name = "";
        public string Id = "";
        public string Version = "";
        public string Available = "";
        public string Source = "";
        public bool FromUpgrade;
        public bool FromList;
        public ManifestInfo? Manifest;

        public string DetectedFrom => FromUpgrade && FromList ? "winget upgrade 与 winget list 双清单一致"
            : FromUpgrade ? "winget upgrade 清单" : "winget list 全表（补漏发现）";
    }

    public static async Task<ScanOutcome> ScanAsync(Action<ScanProgress>? progress, bool deepCheck, CancellationToken ct = default)
    {
        var outcome = new ScanOutcome { DeepCheck = deepCheck };

        try
        {
            var vr = await WingetRunner.RunAsync("--version", 15000, ct: ct).ConfigureAwait(false);
            outcome.WingetVersion = vr.StdOut.Trim();
        }
        catch { }

        progress?.Invoke(new ScanProgress { Stage = "正在读取 winget 升级清单…" });
        var upgRes = await WingetRunner.RunAsync("upgrade --include-unknown --output-locale en-US --accept-source-agreements --disable-interactivity --no-progress", 180000, ct: ct).ConfigureAwait(false);
        var upgradeRows = WingetTableParser.Parse(upgRes.StdOut);
        if (upgradeRows.Count == 0)
            outcome.Notices.Add("winget upgrade 没有返回可解析的清单。" + FirstLine(upgRes.StdErr));

        progress?.Invoke(new ScanProgress { Stage = "正在读取已安装程序全表…" });
        var listRes = await WingetRunner.RunAsync("list --output-locale en-US --accept-source-agreements --disable-interactivity --no-progress", 180000, ct: ct).ConfigureAwait(false);
        var listRows = WingetTableParser.Parse(listRes.StdOut);
        outcome.InstalledCount = listRows.Count;
        outcome.WingetMatchedCount = listRows.Count(r => r.Source == "winget" || r.Source == "msstore");
        if (listRows.Count == 0)
            outcome.Notices.Add("winget list 没有返回可解析的内容。" + FirstLine(listRes.StdErr));

        // ---- 并集 ----
        var cands = new Dictionary<string, Candidate>(StringComparer.OrdinalIgnoreCase);
        foreach (var r in upgradeRows)
        {
            if (string.IsNullOrWhiteSpace(r.Id) || string.IsNullOrWhiteSpace(r.Available)) continue;
            cands[r.Id] = new Candidate { Name = r.Name, Id = r.Id, Version = r.Version, Available = r.Available, Source = r.Source, FromUpgrade = true };
        }
        foreach (var r in listRows)
        {
            if (string.IsNullOrWhiteSpace(r.Id) || string.IsNullOrWhiteSpace(r.Available)) continue;
            if (cands.TryGetValue(r.Id, out var c))
            {
                c.FromList = true;
                if (string.IsNullOrEmpty(c.Source)) c.Source = r.Source;
            }
            else
            {
                cands[r.Id] = new Candidate { Name = r.Name, Id = r.Id, Version = r.Version, Available = r.Available, Source = r.Source, FromList = true };
            }
        }

        progress?.Invoke(new ScanProgress { Stage = "正在读取系统安装记录…" });
        var regEntries = RegistryService.EnumerateInstalled();

        // ---- 联网复核 winget 仓库清单 ----
        if (deepCheck && cands.Count > 0)
        {
            var all = cands.Values.ToList();
            int done = 0, total = all.Count;
            progress?.Invoke(new ScanProgress { Stage = "正在回查 winget 仓库清单…", Current = 0, Total = total });
            var cache = Storage.LoadManifestCache();
            bool dirty = false;
            using var sem = new SemaphoreSlim(6);
            var tasks = all.Select(async c =>
            {
                await sem.WaitAsync(ct).ConfigureAwait(false);
                try
                {
                    string key = (c.Id + "|" + c.Available).ToLowerInvariant();
                    if (cache.TryGetValue(key, out var cached) && (DateTime.Now - cached.FetchedAt).TotalHours < 12)
                    {
                        c.Manifest = cached;
                    }
                    else
                    {
                        var args = $"show --id \"{c.Id}\" --exact --output-locale en-US --accept-source-agreements --disable-interactivity --no-progress";
                        if (string.Equals(c.Source, "msstore", StringComparison.OrdinalIgnoreCase)) args += " --source msstore";
                        try
                        {
                            var res = await WingetRunner.RunAsync(args, 30000, ct: ct).ConfigureAwait(false);
                            var info = WingetShowParser.Parse(res.StdOut);
                            if (info != null) { c.Manifest = info; cache[key] = info; dirty = true; }
                        }
                        catch { }
                    }
                }
                finally
                {
                    sem.Release();
                    int d = Interlocked.Increment(ref done);
                    progress?.Invoke(new ScanProgress { Stage = "正在回查 winget 仓库清单…", Current = d, Total = total });
                }
            }).ToList();
            await Task.WhenAll(tasks).ConfigureAwait(false);
            if (dirty) { try { Storage.SaveManifestCache(cache); } catch { } }
            int failed = cands.Values.Count(c => c.Manifest == null);
            if (failed > 0) outcome.Notices.Add($"有 {failed} 项未能完成仓库清单回查，已按本地清单判定。");
        }

        // ---- 逐项核验 ----
        progress?.Invoke(new ScanProgress { Stage = "正在溯源实际安装版本（应用清单 / 热更新状态 / 程序文件 / 注册表）…" });
        var items = new List<UpdateItem>();
        foreach (var c in cands.Values)
        {
            ct.ThrowIfCancellationRequested();
            items.Add(Classify(c, regEntries));
        }
        outcome.Items = items.OrderBy(i => (int)i.Status).ThenBy(i => i.Name, StringComparer.CurrentCultureIgnoreCase).ToList();

        // ---- 绿色版 / 便携版识别（不需要更新，从更新清单中跳过） ----
        progress?.Invoke(new ScanProgress { Stage = "正在识别绿色版与便携软件…" });
        try
        {
            var portables = PortableDetector.Detect(listRows, regEntries, s => progress?.Invoke(new ScanProgress { Stage = "正在识别绿色版与便携软件…", Detail = s }), ct);
            outcome.Portables = portables;
            // 若某个候选软件其实位于绿色版目录，直接跳过，不列入任何更新分类
            var kept = new List<UpdateItem>();
            foreach (var it in outcome.Items)
            {
                var hit = portables.FirstOrDefault(p => MatchesPortable(it, p));
                if (hit != null) outcome.SkippedForPortable.Add($"{it.Name}（{hit.DirPath}）");
                else kept.Add(it);
            }
            if (outcome.SkippedForPortable.Count > 0) outcome.Items = kept;
        }
        catch (OperationCanceledException) { throw; }
        catch { }

        outcome.ScanTime = DateTime.Now;
        return outcome;
    }

    public static bool MatchesPortable(UpdateItem item, PortableItem p)
    {
        if (!string.IsNullOrEmpty(item.InstallDir) && !string.IsNullOrEmpty(p.DirPath))
        {
            var a = item.InstallDir.TrimEnd('\\');
            var b = p.DirPath.TrimEnd('\\');
            if (a.Equals(b, StringComparison.OrdinalIgnoreCase)
                || a.StartsWith(b + "\\", StringComparison.OrdinalIgnoreCase)
                || b.StartsWith(a + "\\", StringComparison.OrdinalIgnoreCase)) return true;
        }
        if (!string.IsNullOrEmpty(item.FilePath) && !string.IsNullOrEmpty(p.ExePath)
            && item.FilePath.Equals(p.ExePath, StringComparison.OrdinalIgnoreCase)) return true;
        return false;
    }

    private static UpdateItem Classify(Candidate c, List<RegEntry> regEntries)
    {
        var item = new UpdateItem
        {
            Name = c.Name,
            Id = c.Id,
            InstalledVersion = c.Version.Trim(),
            AvailableVersion = c.Available.Trim(),
            Source = string.IsNullOrEmpty(c.Source) ? "winget" : c.Source,
            DetectedFrom = c.DetectedFrom,
        };
        var ev = new List<string>();
        string manifestNote = "";

        if (c.Manifest != null)
        {
            item.ManifestVersion = c.Manifest.Version;
            item.ManifestDate = c.Manifest.ReleaseDate;
            item.Publisher = c.Manifest.Publisher;
            item.ManifestUrl = c.Manifest.InstallerUrl;
            if (VersionMath.LooksLikeVersion(c.Manifest.Version) && !string.Equals(c.Manifest.Version, c.Available, StringComparison.OrdinalIgnoreCase))
            {
                bool take = !VersionMath.LooksLikeVersion(c.Available) || (VersionMath.TryCompare(c.Manifest.Version, c.Available, out int mc) && mc > 0);
                if (take)
                {
                    item.AvailableVersion = c.Manifest.Version.Trim();
                    manifestNote = $"（本地列表为 {c.Available}，仓库清单已更新为 {c.Manifest.Version}，以清单为准）";
                }
                else
                {
                    manifestNote = $"（本地列表为 {c.Available}，与清单 {c.Manifest.Version} 不同，保留较大者）";
                }
            }
        }

        // ---------- 实际安装版本溯源 ----------
        var reg = RegistryService.Match(c.Name, c.Id, c.Version, regEntries);
        var probe = AppVersionProbe.Probe(reg, c.Name, c.Id);
        item.RegistryVersion = reg?.DisplayVersion ?? "";
        item.RegistryPath = reg?.KeyPath ?? "";
        item.FileVersion = probe.MainExeVersion;
        item.FilePath = probe.MainExePath;
        item.InstallDir = probe.InstallDir;
        item.LocationMethod = probe.LocatedBy;
        item.VersionFacts = probe.Facts.Select(f => $"{f.Kind}|{f.Version}|{f.Label}|{f.Detail}").ToList();

        var eff = probe.Effective;
        if (eff != null && VersionMath.LooksLikeVersion(eff.Version))
        {
            item.InstalledVersion = eff.Version;
            item.InstalledSource = eff.Label;
        }
        else if (VersionMath.LooksLikeVersion(item.InstalledVersion))
        {
            item.InstalledSource = "winget 报出的已安装版本";
        }
        item.IconPath = probe.MainExePath.Length > 0 ? probe.MainExePath : (IconFallback(reg) ?? "");

        string installed = item.InstalledVersion;
        string available = item.AvailableVersion;

        // ---------- 判定（纯函数，可单测） ----------
        var decision = Decide(installed, available, eff?.Label ?? (item.InstalledSource.Length > 0 ? item.InstalledSource : null));

        // 交叉存疑：若只能取到主程序文件版本，而该程序文件的修改时间晚于清单版本的发布日期，文件版本号却更小 —— 两边的
        // 版本编号体系可能根本不一致（例如 Epic Games Launcher：清单 1.3.210.0 发布于 9 月，本机程序却在 12 月刚自更新为 0.137.0），
        // 此时绝不能拍胸脯说“更新确实可用”，归入待确认。
        if (decision.status == VerifyStatus.Verified && eff != null && eff.Kind == "mainexe"
            && probe.MainExeWriteTime.HasValue && c.Manifest != null
            && DateTime.TryParse(c.Manifest.ReleaseDate, out var relDate)
            && probe.MainExeWriteTime.Value.Date > relDate.Date.AddDays(1))
        {
            string exeDate = probe.MainExeWriteTime.Value.ToString("yyyy-MM-dd");
            string rel = relDate.ToString("yyyy-MM-dd");
            decision = (VerifyStatus.Uncertain,
                $"程序文件 {probe.MainExeName} 的修改日期为 {exeDate}，晚于清单版本 {item.AvailableVersion} 的发布日期 {rel}，但文件版本号 {probe.MainExeVersion} 却小于清单版本号 —— 两边的版本编号体系可能不一致，无法确认是否真的落后，建议打开软件查看“关于/版本”页确认。");
        }
        item.Status = decision.status;
        item.StatusReason = decision.reason;
        // 已拦截 + 注册表登记的版本号比实际版本旧 → 可以一键把正确的版本号写回登记项，让 winget 不再误报
        item.NeedsRepair = decision.status == VerifyStatus.Intercepted
            && eff != null
            && !string.IsNullOrEmpty(item.RegistryPath)
            && VersionMath.LooksLikeVersion(item.RegistryVersion)
            && VersionMath.TryCompare(item.RegistryVersion, installed, out int regCmp) && regCmp < 0;

        // ---------- 证据链 ----------
        ev.Add($"检测来源：{item.DetectedFrom}");
        if (eff != null)
            ev.Add($"实际安装版本：{eff.Version} —— 依据「{eff.Label}」：{Shorten(eff.Detail, 120)}");
        else if (VersionMath.LooksLikeVersion(item.InstalledVersion))
            ev.Add($"实际安装版本：{item.InstalledVersion} —— 依据「winget 报出的已安装版本」（本机磁盘与注册表未找到可取证的位置）");
        else
            ev.Add("实际安装版本：未能从应用自身或磁盘上取证，暂按 winget 报出的版本号显示。");
        if (probe.InstallDir.Length > 0)
        {
            var realDir = PortableRules.ResolveRealPath(probe.InstallDir);
            var linkNote = realDir.Length > 0 && !string.Equals(realDir.TrimEnd('\\'), probe.InstallDir.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase)
                ? $"，目录链接指向 {realDir}" : "";
            ev.Add($"安装位置：{probe.InstallDir}（定位方式：{probe.LocatedBy}{linkNote}）");
        }

        // 其余应用自身版本证据（解释“为什么不是注册表里那个旧版本号”）
        foreach (var f in probe.Facts)
        {
            if (ReferenceEquals(f, eff)) continue;
            if (f.Kind == "hotpatch")
            {
                ev.Add(f.Version == eff?.Version
                    ? $"热更新佐证：{f.Label} 同为 {f.Version}（{Shorten(f.Detail, 110)}）"
                    : $"热更新状态：{f.Version}（{f.Label}：{Shorten(f.Detail, 110)}）");
            }
            else if (f.Kind == "manifest")
            {
                bool lower = eff != null && VersionMath.TryCompare(f.Version, eff.Version, out int mc) && mc < 0;
                ev.Add(lower
                    ? $"安装包基础版本：{f.Version}（{f.Label}：{Shorten(f.Detail, 110)}）—— 应用通过热更新/版本目录运行在更新的 {eff!.Version} 上"
                    : $"应用清单：{f.Version}（{f.Label}：{Shorten(f.Detail, 110)}）");
            }
            else if (f.Kind == "versiondir")
            {
                bool lower = eff != null && VersionMath.TryCompare(f.Version, eff.Version, out int mc) && mc < 0;
                if (lower) ev.Add($"其他版本目录：{f.Version}（{Shorten(f.Detail, 110)}，旧版本）");
            }
        }

        // 主程序文件
        if (probe.MainExePath.Length > 0)
        {
            string tail = "";
            if (eff != null && VersionMath.TryCompare(probe.MainExeVersion, eff.Version, out int ec))
            {
                if (ec == 0) tail = "（与最终采用的版本一致）";
                else if (ec < 0) tail = "（安装包内置/旧引导程序的版本，低于实际运行版本，仅供参考）";
                else tail = "（高于最终采用的版本）";
            }
            ev.Add($"主程序文件：{probe.MainExeName} → {probe.MainExeVersion}{tail}");
        }

        // 同源佐证：安装目录里其它 exe 与最终版本一致时列出，增强可信度
        var corroborations = new List<string>();
        if (eff != null)
        {
            foreach (var o in probe.OtherExeFacts)
            {
                int eq = o.LastIndexOf(" = ", StringComparison.Ordinal);
                if (eq <= 0) continue;
                string name = o[..eq], ver = o[(eq + 3)..];
                if (VersionMath.TryCompare(ver, eff.Version, out int cc) && cc == 0) corroborations.Add($"{name} = {ver}");
                else if (VersionMath.SameMajorMinor(ver, eff.Version)) corroborations.Add($"{name} = {ver}");
            }
        }
        if (corroborations.Count > 0) ev.Add("同源佐证：" + string.Join("；", corroborations.Take(4)));

        // 注册表
        if (!string.IsNullOrEmpty(item.RegistryVersion))
        {
            bool same = eff != null && VersionMath.TryCompare(item.RegistryVersion, eff.Version, out int rc) && rc == 0;
            ev.Add($"系统登记版本：{item.RegistryVersion}（注册表 DisplayVersion{(eff != null && !same ? "，已滞后于实际版本" : "")}）");
            ev.Add($"安装记录：{item.RegistryPath}");
        }
        else
        {
            ev.Add("安装记录：未在注册表卸载项中匹配到对应条目（可能是 MSIX/商店应用）");
        }

        if (c.Manifest != null)
        {
            string date = string.IsNullOrEmpty(c.Manifest.ReleaseDate) ? "" : $"，{c.Manifest.ReleaseDate} 发布";
            ev.Add($"仓库清单回查：最新版本 {c.Manifest.Version}{date}{manifestNote}");
            if (!string.IsNullOrEmpty(c.Manifest.Publisher)) ev.Add($"发布者：{c.Manifest.Publisher}");
            if (!string.IsNullOrEmpty(c.Manifest.Sha256)) ev.Add($"安装包校验：清单提供 SHA256（{c.Manifest.Sha256[..12]}…）");
            if (!string.IsNullOrEmpty(c.Manifest.InstallerUrl)) ev.Add($"官方安装包地址：{c.Manifest.InstallerUrl}");
        }
        else
        {
            ev.Add("仓库清单回查：未执行或未取得结果");
        }
        ev.Add($"核验结论：{item.StatusReason}");
        item.Evidence = ev;
        return item;
    }

    /// <summary>
    /// 判定规则（纯函数）：给定“实际安装版本”、清单版本与版本依据来源，返回三分类结论与一句话理由。
    /// 实际安装版本优先来自应用自身证据（热更新状态、应用清单、版本目录），其次主程序文件，最后才是注册表。
    /// </summary>
    public static (VerifyStatus status, string reason) Decide(string? installedRaw, string? availableRaw, string? sourceLabel = null)
    {
        string installed = (installedRaw ?? "").Trim();
        string available = (availableRaw ?? "").Trim();
        string src = string.IsNullOrWhiteSpace(sourceLabel) ? "系统登记" : sourceLabel!.Trim();

        if (!VersionMath.LooksLikeVersion(installed))
            return (VerifyStatus.Uncertain, "系统没有登记这项软件的当前版本号（显示为 Unknown），磁盘上也没找到可用的版本信息，无法判断是否真的需要更新。");
        if (!VersionMath.LooksLikeVersion(available))
            return (VerifyStatus.Uncertain, "清单里的可用版本号无法识别，无法比较。");
        if (!VersionMath.TryCompare(installed, available, out int cmp))
            return (VerifyStatus.Uncertain, $"版本号格式无法比较（{installed} 与 {available}），无法判断。");
        if (cmp == 0)
            return (VerifyStatus.Intercepted, $"实际安装版本已是 {installed}（依据：{src}），与清单最新版本 {available} 相同；没有可用的更新，winget 的提示来自不准确的已安装版本登记，属于误报。");
        if (cmp > 0)
            return (VerifyStatus.Intercepted, $"实际安装版本 {installed}（依据：{src}）已高于清单最新版本 {available}，无需更新 —— 属于误报。");
        if (VersionMath.IsPlaceholderPair(installed, available))
            return (VerifyStatus.Uncertain, $"当前版本号 {installed} 疑似应用商店/系统的占位版本号，与可用版本 {available} 格式差异极大，无法确认是否有更新。");
        if (src.Contains("winget 报出"))
            return (VerifyStatus.Verified, $"未能在本机磁盘/注册表直接取证，按 winget 报出的已安装版本 {installed} 与清单最新版本 {available} 比较：{installed} 早于 {available}，倾向于存在更新。");
        return (VerifyStatus.Verified, $"实际安装版本 {installed}（依据：{src}）早于清单最新版本 {available}，更新确实可用。");
    }

    private static string? IconFallback(RegEntry? reg)
    {
        if (reg == null) return null;
        try
        {
            var ic = FileVersionProbe.CleanPath(reg.DisplayIcon);
            if (ic.Length > 0 && File.Exists(ic)) return ic;
            var dir = FileVersionProbe.CleanPath(reg.InstallLocation);
            if (dir.Length > 0 && Directory.Exists(dir))
            {
                var exe = Directory.GetFiles(dir, "*.exe", SearchOption.TopDirectoryOnly).FirstOrDefault();
                if (exe != null) return exe;
            }
        }
        catch { }
        return null;
    }

    private static string Shorten(string s, int max)
    {
        if (string.IsNullOrEmpty(s) || s.Length <= max) return s;
        return "…" + s[^(max - 1)..];
    }

    private static string FirstLine(string s)
    {
        if (string.IsNullOrWhiteSpace(s)) return "";
        var line = s.Split('\n').Select(x => x.Trim()).FirstOrDefault(x => x.Length > 0) ?? "";
        return line.Length > 120 ? line[..120] : line;
    }
}
