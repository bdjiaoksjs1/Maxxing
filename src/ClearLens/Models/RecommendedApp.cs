using System.IO;
using ClearLens.Services;

namespace ClearLens.Models;

/// <summary>迈新「软件推荐」中的一款软件：只收录有明确官网与真实用途的工具，不写夸大宣传语。</summary>
public sealed class RecommendedApp
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    public string Category { get; set; } = "";
    public string Tagline { get; set; } = "";
    public string Description { get; set; } = "";
    public string OfficialUrl { get; set; } = "";
    public string WingetId { get; set; } = "";
    public string Publisher { get; set; } = "";
    public string License { get; set; } = "";
    /// <summary>风险等级：空 / 中 / 高。高风险工具会展示风险徽标，复制安装命令前二次确认。</summary>
    public string RiskLevel { get; set; } = "";
    public string RiskNote { get; set; } = "";
    public string Glyph { get; set; } = "\uE735";
    public string AccentHex { get; set; } = "#2F6BFF";
    public List<string> CandidatePaths { get; set; } = new();
    /// <summary>主程序的 exe 文件名（不含目录），用于在注册表、快捷方式、进程与绿色目录里匹配，例如 LocalSend 的 localsend_app.exe。</summary>
    public List<string> ExeNames { get; set; } = new();

    public string? InstalledPath { get; set; }
    public string InstalledVersion { get; set; } = "";
    /// <summary>发现这款软件的来源，例如「卸载注册表」「开始菜单快捷方式」「运行中的进程」「绿色目录扫描」。</summary>
    public string FoundVia { get; set; } = "";
    /// <summary>版本来源补充说明，例如 CiteSpace「内核版本（启动器元数据 v6.4.1）」。</summary>
    public string VersionNote { get; set; } = "";
    public bool IsInstalled { get; set; }
    public bool HasRisk => RiskLevel.Length > 0;
    public string RiskBadgeText => RiskLevel == "高" ? "高风险 · " + RiskNote : "注意 · " + RiskNote;

    public string VersionLine => IsInstalled
        ? (InstalledVersion.Length > 0 ? $"本机已安装 · v{InstalledVersion}" : "本机已安装")
          + (FoundVia.Length > 0 ? $" · 通过{FoundVia}发现" : "")
          + (VersionNote.Length > 0 ? $"（{VersionNote}）" : "")
        : "未检测到安装";
    public string SubLine
    {
        get
        {
            var parts = new List<string> { Category };
            if (IsInstalled && FoundVia.Length > 0) parts.Add(FoundVia);
            if (IsInstalled && VersionNote.Length > 0) parts.Add(VersionNote);
            return string.Join(" · ", parts);
        }
    }
    public string InfoLine
    {
        get
        {
            var parts = new List<string>();
            if (Publisher.Length > 0) parts.Add("发布者：" + Publisher);
            if (License.Length > 0) parts.Add("许可：" + License);
            return string.Join(" · ", parts);
        }
    }
    public string InstallBadgeBackground => IsInstalled ? "#E2F6EE" : "#EEF1F6";
    public string InstallBadgeForeground => IsInstalled ? "#0E8F63" : "#5F6E8C";
    public string WingetCommand => WingetId.Length > 0 ? $"winget install --id {WingetId} -e" : "";
}

public sealed class RecommendationScanResult
{
    public List<RecommendedApp> Apps { get; init; } = new();
    public string SourceSummary { get; init; } = "";
    public Dictionary<string, long> TimingsMs { get; init; } = new();
}

/// <summary>从桌面截图与已核实来源整理的推荐清单，并在运行时用多来源清单检测本机是否已安装。</summary>
public static class RecommendationCatalog
{
    private static readonly (string Category, string Glyph, string Accent)[] Meta = Array.Empty<(string, string, string)>();

    /// <summary>清单内所有主程序 exe 名，用于一次性扫描绿色版目录，避免每款软件各扫一遍磁盘。</summary>
    public static readonly string[] AllExeNames =
    {
        "Everything.exe", "WizTree64.exe", "WizTree.exe", "LightC.exe", "viap.exe",
        "geek.exe", "geek64.exe", "localsend_app.exe", "QuickLook.exe", "PureRef.exe",
        "Honeyview.exe", "Folia.exe", "SystemInformer.exe", "SystemInformer-x64.exe",
        "CiteSpace.exe",
    };

    public static List<RecommendedApp> BuildAll(Dictionary<string, string>? manualPaths = null)
        => BuildAllDetailed(manualPaths).Apps;

    public static RecommendationScanResult BuildAllDetailed(Dictionary<string, string>? manualPaths = null)
    {
        var inventory = InstalledSoftwareInventory.Scan(AllExeNames);
        var detectSw = System.Diagnostics.Stopwatch.StartNew();
        var list = BuildCatalog();
        foreach (var app in list)
        {
            string? manual = null;
            manualPaths?.TryGetValue(app.Id, out manual);
            Detect(app, manual, inventory);
        }
        detectSw.Stop();
        inventory.TimingsMs["推荐匹配"] = detectSw.ElapsedMilliseconds;
        return new RecommendationScanResult { Apps = list, SourceSummary = inventory.SourceSummary, TimingsMs = inventory.TimingsMs };
    }

    internal static List<RecommendedApp> BuildCatalog()
    {
        var list = new List<RecommendedApp>
        {
            new()
            {
                Id = "everything", Name = "Everything", Category = "文件与磁盘",
                Tagline = "输入几个字，全盘文件秒出结果",
                Description = "voidtools 出品的文件名搜索工具，直接索引 NTFS 文件表，几乎不占资源。找论文、找安装包、找重复文件都比系统搜索快得多。",
                OfficialUrl = "https://www.voidtools.com/zh-cn/", WingetId = "voidtools.Everything",
                Publisher = "voidtools", License = "免费",
                Glyph = "\uE721", AccentHex = "#F08A24",
                CandidatePaths = { @"C:\Program Files\Everything\Everything.exe", @"C:\Program Files (x86)\Everything\Everything.exe" },
                ExeNames = { "Everything.exe" }
            },
            new()
            {
                Id = "wiztree", Name = "WizTree", Category = "文件与磁盘",
                Tagline = "几秒钟看清磁盘被谁占满了",
                Description = "直接读取 NTFS 主文件表（MFT）的磁盘空间分析器，比逐目录扫描快很多。适合找大文件、清理 C 盘前先看清占用结构。",
                OfficialUrl = "https://diskanalyzer.com/", WingetId = "AntibodySoftware.WizTree",
                Publisher = "Antibody Software", License = "免费个人版（有付费专业版）",
                Glyph = "\uEDA2", AccentHex = "#2F6BFF",
                CandidatePaths = { @"C:\Program Files\WizTree\WizTree64.exe", @"C:\Program Files (x86)\WizTree\WizTree64.exe", @"C:\Program Files\WizTree\WizTree.exe" },
                ExeNames = { "WizTree64.exe", "WizTree.exe" }
            },
            new()
            {
                Id = "lightc", Name = "LightC", Category = "文件与磁盘",
                Tagline = "轻量、免费的 C 盘清理与空间分析",
                Description = "用 Rust + Tauri 写的 Windows 清理工具：临时文件、缩略图、社交软件缓存、大文件、旧驱动、卸载残留都能分类查看，清理前有风险提示，支持便携模式。",
                OfficialUrl = "https://www.lightc.app/", WingetId = "",
                Publisher = "LightC 开源项目", License = "免费开源",
                RiskLevel = "中", RiskNote = "会删除临时文件与缓存，清理前请确认清单",
                Glyph = "\uE74D", AccentHex = "#12A150",
                CandidatePaths = { @"C:\Program Files\LightC\LightC.exe", @"C:\Program Files (x86)\LightC\LightC.exe" },
                ExeNames = { "LightC.exe" }
            },
            new()
            {
                Id = "viap", Name = "viap", Category = "文件与磁盘",
                Tagline = "用 NTFS 目录链接把应用和资料迁出 C 盘",
                Description = "把已安装的应用或大型数据目录搬到其他磁盘，再把原路径替换成目录链接：原路径保持不变，应用无感知、无需重装，也能随时迁回。纯本地运行。",
                OfficialUrl = "https://viap.evan666.cc/", WingetId = "",
                Publisher = "evan666", License = "免费",
                RiskLevel = "高", RiskNote = "会改 NTFS 目录链接，通常需要管理员权限，迁移前请备份",
                Glyph = "\uE8B7", AccentHex = "#6B5CE7",
                CandidatePaths = { @"C:\Program Files\viap\viap.exe", @"C:\Program Files (x86)\viap\viap.exe" },
                ExeNames = { "viap.exe" }
            },
            new()
            {
                Id = "geek", Name = "Geek Uninstaller", Category = "卸载与系统",
                Tagline = "卸载软件，顺手清掉残留",
                Description = "单文件绿色卸载工具，启动快、界面直接。卸载后会扫描注册表和残留文件；专业版还有强制删除和安装监视，免费版日常卸载已经够用。",
                OfficialUrl = "https://geekuninstaller.com/", WingetId = "GeekUninstaller.GeekUninstaller",
                Publisher = "Geek Uninstaller", License = "免费（有付费专业版）",
                RiskLevel = "中", RiskNote = "会卸载软件并清理注册表残留，操作前请确认目标",
                Glyph = "\uE74D", AccentHex = "#D9534F",
                CandidatePaths = { @"C:\Program Files\Geek Uninstaller\geek.exe", @"C:\Program Files (x86)\Geek Uninstaller\geek.exe" },
                ExeNames = { "geek.exe", "geek64.exe" }
            },
            new()
            {
                Id = "localsend", Name = "LocalSend", Category = "效率与传输",
                Tagline = "同一 Wi-Fi 下跨设备互传文件，不经过外网",
                Description = "开源的局域网文件传输工具，Windows、macOS、Linux、Android、iOS 可以互传文件和文字，不需要登录账号，也不依赖互联网连接。",
                OfficialUrl = "https://localsend.org/", WingetId = "LocalSend.LocalSend",
                Publisher = "LocalSend 开源社区", License = "开源免费（MIT）",
                Glyph = "\uE8C8", AccentHex = "#00A6A6",
                CandidatePaths = { @"C:\Program Files\LocalSend\localsend_app.exe", @"C:\Program Files (x86)\LocalSend\localsend_app.exe" },
                ExeNames = { "localsend_app.exe" }
            },
            new()
            {
                Id = "quicklook", Name = "QuickLook", Category = "效率与传输",
                Tagline = "像 macOS 一样，按空格快速预览文件",
                Description = "选中文件按空格即可预览图片、PDF、Office 文档、压缩包、视频等，不必逐个打开对应软件；支持插件扩展，后台常驻、占用很低。",
                OfficialUrl = "https://pooi.moe/QuickLook/", WingetId = "QL-Win.QuickLook",
                Publisher = "QL-Win 开源项目", License = "开源免费（MIT）",
                Glyph = "\uE7B3", AccentHex = "#2F6BFF",
                CandidatePaths = { @"C:\Program Files\QuickLook\QuickLook.exe", @"C:\Program Files (x86)\QuickLook\QuickLook.exe" },
                ExeNames = { "QuickLook.exe" }
            },
            new()
            {
                Id = "pureref", Name = "PureRef", Category = "看图与设计",
                Tagline = "把参考图都摊在一张无限画布上",
                Description = "给画师、设计师、建模师用的参考图看板：图片拖进同一张可缩放、可置顶的画布里，随意排列、翻转、调透明度、加文字备注，支持 Windows / macOS / Linux。",
                OfficialUrl = "https://www.pureref.com/", WingetId = "",
                Publisher = "PureRef", License = "付费软件（官网可下载试用）",
                Glyph = "\uE7B3", AccentHex = "#8A5CF6",
                CandidatePaths = { @"C:\Program Files\PureRef\PureRef.exe", @"C:\Program Files (x86)\PureRef\PureRef.exe" },
                ExeNames = { "PureRef.exe" }
            },
            new()
            {
                Id = "honeyview", Name = "Honeyview", Category = "看图与设计",
                Tagline = "快速、轻量的图片查看器",
                Description = "Bandisoft 出品的看图工具，支持 JPG、PNG、WebP、GIF、PSD 以及漫画压缩包直接翻阅，可无边框看图、按文件夹顺序浏览，资源占用小。",
                OfficialUrl = "https://www.bandisoft.com/honeyview/", WingetId = "Bandisoft.Honeyview",
                Publisher = "Bandisoft", License = "免费",
                Glyph = "\uEB9F", AccentHex = "#F2A33A",
                CandidatePaths = { @"C:\Program Files\Honeyview\Honeyview.exe", @"C:\Program Files (x86)\Honeyview\Honeyview.exe" },
                ExeNames = { "Honeyview.exe" }
            },
            new()
            {
                Id = "folia", Name = "Folia", Category = "音乐与阅读",
                Tagline = "把歌词做成全屏动画的开源音乐播放器",
                Description = "以全屏沉浸式歌词动画为核心的开源音乐播放器，支持本地曲库、Navidrome / OpenSubsonic 自建曲库以及在线音源，可调歌词动画、字体与 AI 动态配色。",
                OfficialUrl = "https://www.foliaplayer.com/", WingetId = "",
                Publisher = "Folia 开源项目", License = "开源免费",
                Glyph = "\uE8D6", AccentHex = "#E0558A",
                CandidatePaths = { @"C:\Program Files\Folia\Folia.exe", @"C:\Program Files (x86)\Folia\Folia.exe" },
                ExeNames = { "Folia.exe" }
            },
            new()
            {
                Id = "systeminformer", Name = "System Informer", Category = "卸载与系统",
                Tagline = "看清进程、句柄、服务到底在干什么",
                Description = "原 Process Hacker 的继任者：比任务管理器更细的进程树、句柄与模块查看、服务管理、网络连接监视。适合排查“谁占用了文件”“哪个进程在跑”。",
                OfficialUrl = "https://systeminformer.sourceforge.io/", WingetId = "WinsiderSS.SystemInformer",
                Publisher = "Winsider Seminars & Solutions", License = "开源免费（MIT）",
                RiskLevel = "高", RiskNote = "常驻管理员权限，可结束系统进程，误操作可能丢数据",
                Glyph = "\uE9D9", AccentHex = "#1F7A8C",
                CandidatePaths = { @"C:\Program Files\SystemInformer\SystemInformer.exe", @"C:\Program Files (x86)\SystemInformer\SystemInformer.exe" },
                ExeNames = { "SystemInformer.exe", "SystemInformer-x64.exe" }
            },
            new()
            {
                Id = "citespace", Name = "CiteSpace", Category = "科研工具",
                Tagline = "文献计量与科学知识图谱",
                Description = "陈超美教授开发的文献可视化分析工具，用来做关键词共现、共被引、突现词和作者/机构合作网络分析，写综述和梳理领域脉络时很常用。",
                OfficialUrl = "https://citespace.podia.com/", WingetId = "",
                Publisher = "Chaomei Chen（陈超美）", License = "以官网说明为准",
                Glyph = "\uE8A5", AccentHex = "#3B6FD4",
                CandidatePaths = { @"C:\Program Files (x86)\CiteSpace\CiteSpace.exe", @"C:\Program Files\CiteSpace\CiteSpace.exe" },
                ExeNames = { "CiteSpace.exe" }
            },
        };

        return list;
    }

    private static void Detect(RecommendedApp app, string? manualPath, InstalledSoftwareInventory inv)
    {
        // 用户手动定位过的路径优先
        if (!string.IsNullOrWhiteSpace(manualPath) && File.Exists(manualPath))
        {
            if (ApplyInstalled(app, manualPath, "", "手动定位")) return;
        }
        foreach (var p in app.CandidatePaths)
        {
            try
            {
                if (File.Exists(p))
                {
                    ApplyInstalled(app, p, "", "标准目录");
                    return;
                }
            }
            catch { }
        }

        // 1) 全来源软件清单：卸载注册表 / MSI / Store 应用 / App Paths / 快捷方式 / 运行进程
        string appNorm = RegistryService.NormalizeName(app.Name);
        var exeNames = app.ExeNames.Where(n => !string.IsNullOrWhiteSpace(n)).ToList();
        var exeSet = new HashSet<string>(exeNames, StringComparer.OrdinalIgnoreCase);
        SoftwareEntry? bestEntry = null;
        string bestPath = "";
        int bestScore = 0;
        string fallbackSource = "";
        string fallbackVersion = "";

        foreach (var e in inv.Entries)
        {
            int nameScore = NameMatchScore(appNorm, e.NormName);
            bool directExeMatch = e.ExePath.Length > 0 && exeSet.Contains(Path.GetFileName(e.ExePath));
            if (nameScore == 0 && !directExeMatch) continue;

            string candidate = "";
            bool exeMatch = false;
            if (directExeMatch)
            {
                try { if (File.Exists(e.ExePath)) { candidate = e.ExePath; exeMatch = true; } } catch { }
            }
            if (candidate.Length == 0)
            {
                foreach (var dir in EntryDirs(e))
                {
                    candidate = InstalledSoftwareInventory.FindExeInDir(dir, exeNames);
                    if (candidate.Length > 0) { exeMatch = true; break; }
                }
            }
            if (candidate.Length > 0 && IsRejectedPath(candidate)) { candidate = ""; exeMatch = false; }
            if (nameScore == 0 && !exeMatch) continue;
            if (!exeMatch && nameScore < 100) continue;

            if (nameScore >= 100 && (fallbackSource.Length == 0 || (fallbackVersion.Length == 0 && e.Version.Length > 0)))
            {
                fallbackSource = e.Source;
                fallbackVersion = e.Version;
            }
            int score = nameScore + (exeMatch ? 140 : 0) + SourceWeight(e.Source);
            if (candidate.Length > 0 && score > bestScore)
            {
                bestScore = score;
                bestEntry = e;
                bestPath = candidate;
            }
        }

        if (bestPath.Length > 0)
        {
            if (ApplyInstalled(app, bestPath, "", bestEntry?.Source ?? "本机软件清单")) return;
        }

        // 2) 绿色版：在常用目录/固定盘浅层按目标 exe 名找到的真实文件
        foreach (var name in exeNames)
        {
            if (!inv.PortableFiles.TryGetValue(name, out var files)) continue;
            foreach (var p in files)
            {
                try
                {
                    if (File.Exists(p) && !IsRejectedPath(p) && ApplyInstalled(app, p, "", "绿色目录")) return;
                }
                catch { }
            }
        }

        // 3) 注册表/MSI 明确登记了这款软件但没给出 exe 路径：仍算已安装，并显示登记版本
        if (fallbackSource.Length > 0)
        {
            app.InstalledPath = null;
            app.FoundVia = fallbackSource;
            app.IsInstalled = true;
            app.InstalledVersion = CleanVersionText(fallbackVersion);
        }
    }

    private static int NameMatchScore(string norm, string entryNorm)
    {
        if (norm.Length == 0 || entryNorm.Length == 0) return 0;
        if (entryNorm == norm) return 100;
        if (norm.Length >= 4 && entryNorm.Length >= 4
            && (entryNorm.StartsWith(norm, StringComparison.Ordinal) || norm.StartsWith(entryNorm, StringComparison.Ordinal)))
            return 70;
        return 0;
    }

    private static int SourceWeight(string source) => source switch
    {
        "卸载注册表" => 30,
        "MSI" => 25,
        "开始菜单" => 20,
        "桌面" => 18,
        "启动项" => 16,
        "运行进程" => 15,
        "App Paths" => 12,
        "Store 应用" => 8,
        _ => 5,
    };

    private static IEnumerable<string> EntryDirs(SoftwareEntry e)
    {
        var dirs = new List<string>();
        void Add(string? d)
        {
            if (string.IsNullOrWhiteSpace(d)) return;
            string x;
            try { x = Path.GetFullPath(d).TrimEnd('\\'); } catch { return; }
            if (x.Length > 0 && !dirs.Contains(x, StringComparer.OrdinalIgnoreCase)) dirs.Add(x);
        }
        Add(e.InstallDir);
        try { if (e.ExePath.Length > 0) Add(Path.GetDirectoryName(e.ExePath)); } catch { }
        string iconExe = InstalledSoftwareInventory.CleanPath(e.RawIcon);
        try { if (iconExe.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) Add(Path.GetDirectoryName(iconExe)); } catch { }
        string unExe = InstallLocator.ExtractExePath(e.UninstallString);
        try { if (unExe.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) Add(Path.GetDirectoryName(unExe)); } catch { }
        return dirs;
    }

    private static bool IsRejectedPath(string path)
    {
        try
        {
            string full = Path.GetFullPath(path);
            string win = Environment.GetFolderPath(Environment.SpecialFolder.Windows).TrimEnd('\\');
            if (win.Length > 0 && full.StartsWith(win + "\\", StringComparison.OrdinalIgnoreCase)) return true;
            string temp = Path.GetTempPath().TrimEnd('\\');
            if (temp.Length > 0 && full.StartsWith(temp + "\\", StringComparison.OrdinalIgnoreCase)) return true;
            string file = Path.GetFileName(full).ToLowerInvariant();
            if (file.StartsWith("unins", StringComparison.Ordinal) || file.Contains("uninstaller")) return true;
            return false;
        }
        catch { return true; }
    }

    private static string CleanVersionText(string? raw)
    {
        string s = (raw ?? "").Trim();
        if (s.Length > 1 && (s[0] == 'v' || s[0] == 'V') && char.IsDigit(s[1])) s = s[1..];
        // 有些程序的版本资源写成 "5, 53, 0, 0"（逗号分隔），统一成点分版本号。
        bool commaVersion = s.Contains(',') && s.All(ch => char.IsDigit(ch) || ch == ',' || ch == '.' || char.IsWhiteSpace(ch));
        if (commaVersion) s = s.Replace(",", ".").Replace(" ", "");
        int cut = s.IndexOfAny(new[] { '+', ' ' });
        if (cut > 0) s = s[..cut];
        if (commaVersion)
        {
            var seg = s.Split('.');
            int n = seg.Length;
            while (n > 2 && seg[n - 1] == "0") n--;
            s = string.Join(".", seg.Take(n));
        }
        return s.Trim().TrimEnd('.', ',');
    }

    private static bool ApplyInstalled(RecommendedApp app, string path, string sourceNote, string foundVia)
    {
        try
        {
            app.InstalledPath = path;
            app.FoundVia = foundVia;
            app.IsInstalled = true;
            string launcherVer = "";
            try
            {
                var vi = System.Diagnostics.FileVersionInfo.GetVersionInfo(path);
                launcherVer = CleanVersionText(vi.ProductVersion ?? vi.FileVersion ?? "");
            }
            catch { }

            if (app.Id == "citespace")
            {
                // CiteSpace 外层启动器的版本元数据经常落后于真正的内核 jar（如启动器写 6.4.1，app\CiteSpace-6.4.2.jar 才是实际内核）
                string? kernel = FindCiteSpaceKernelVersion(path);
                if (!string.IsNullOrEmpty(kernel) && kernel != launcherVer)
                {
                    app.InstalledVersion = kernel;
                    app.VersionNote = launcherVer.Length > 0 ? $"内核版本；启动器元数据写的是 v{launcherVer}" : "内核版本";
                    return true;
                }
            }
            app.InstalledVersion = launcherVer;
            if (sourceNote.Length > 0) app.VersionNote = sourceNote;
            return true;
        }
        catch { return false; }
    }

    private static string? FindCiteSpaceKernelVersion(string launcherExePath)
    {
        try
        {
            string? dir = Path.GetDirectoryName(launcherExePath);
            if (string.IsNullOrEmpty(dir)) return null;
            string appDir = Path.Combine(dir, "app");
            if (!Directory.Exists(appDir)) return null;
            string? best = null;
            Version? bestVer = null;
            foreach (var jar in Directory.GetFiles(appDir, "CiteSpace-*.jar"))
            {
                string fileName = Path.GetFileNameWithoutExtension(jar);
                string verText = fileName["CiteSpace-".Length..];
                if (!Version.TryParse(verText, out var ver)) continue;
                if (bestVer == null || ver > bestVer) { bestVer = ver; best = verText; }
            }
            return best;
        }
        catch { return null; }
    }
}
