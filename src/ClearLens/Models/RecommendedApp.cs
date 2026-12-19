using System.IO;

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
    public string Glyph { get; set; } = "\uE735";
    public string AccentHex { get; set; } = "#2F6BFF";
    public List<string> CandidatePaths { get; set; } = new();

    public string? InstalledPath { get; set; }
    public string InstalledVersion { get; set; } = "";
    public bool IsInstalled => !string.IsNullOrEmpty(InstalledPath);

    public string VersionLine => IsInstalled
        ? (InstalledVersion.Length > 0 ? $"本机已安装 · v{InstalledVersion}" : "本机已安装")
        : "本机未检测到";

    public string InstallBadgeBackground => IsInstalled ? "#E2F6EE" : "#EEF1F6";
    public string InstallBadgeForeground => IsInstalled ? "#0E8F63" : "#5F6E8C";
    public string WingetCommand => WingetId.Length > 0 ? $"winget install --id {WingetId} -e" : "";
}

/// <summary>从桌面截图与已核实来源整理的推荐清单，并在运行时检测本机是否已安装。</summary>
public static class RecommendationCatalog
{
    private static readonly (string Category, string Glyph, string Accent)[] Meta = Array.Empty<(string, string, string)>();

    public static List<RecommendedApp> BuildAll()
    {
        var list = new List<RecommendedApp>
        {
            new()
            {
                Id = "everything", Name = "Everything", Category = "文件与磁盘",
                Tagline = "输入几个字，全盘文件秒出结果",
                Description = "voidtools 出品的文件名搜索工具，直接索引 NTFS 文件表，几乎不占资源。找论文、找安装包、找重复文件都比系统搜索快得多。",
                OfficialUrl = "https://www.voidtools.com/zh-cn/", WingetId = "voidtools.Everything",
                Glyph = "\uE721", AccentHex = "#F08A24",
                CandidatePaths = { @"C:\Program Files\Everything\Everything.exe", @"C:\Program Files (x86)\Everything\Everything.exe" }
            },
            new()
            {
                Id = "wiztree", Name = "WizTree", Category = "文件与磁盘",
                Tagline = "几秒钟看清磁盘被谁占满了",
                Description = "直接读取 NTFS 主文件表（MFT）的磁盘空间分析器，比逐目录扫描快很多。适合找大文件、清理 C 盘前先看清占用结构。",
                OfficialUrl = "https://diskanalyzer.com/", WingetId = "AntibodySoftware.WizTree",
                Glyph = "\uEDA2", AccentHex = "#2F6BFF",
                CandidatePaths = { @"C:\Program Files\WizTree\WizTree64.exe", @"C:\Program Files (x86)\WizTree\WizTree64.exe", @"C:\Program Files\WizTree\WizTree.exe" }
            },
            new()
            {
                Id = "lightc", Name = "LightC", Category = "文件与磁盘",
                Tagline = "轻量、免费的 C 盘清理与空间分析",
                Description = "用 Rust + Tauri 写的 Windows 清理工具：临时文件、缩略图、社交软件缓存、大文件、旧驱动、卸载残留都能分类查看，清理前有风险提示，支持便携模式。",
                OfficialUrl = "https://www.lightc.app/", WingetId = "",
                Glyph = "\uE74D", AccentHex = "#12A150",
                CandidatePaths = { @"C:\Program Files\LightC\LightC.exe", @"C:\Program Files (x86)\LightC\LightC.exe" }
            },
            new()
            {
                Id = "viap", Name = "viap", Category = "文件与磁盘",
                Tagline = "用 NTFS 目录链接把应用和资料迁出 C 盘",
                Description = "把已安装的应用或大型数据目录搬到其他磁盘，再把原路径替换成目录链接：原路径保持不变，应用无感知、无需重装，也能随时迁回。纯本地运行。",
                OfficialUrl = "https://viap.evan666.cc/", WingetId = "",
                Glyph = "\uE8B7", AccentHex = "#6B5CE7",
                CandidatePaths = { @"C:\Program Files\viap\viap.exe", @"C:\Program Files (x86)\viap\viap.exe" }
            },
            new()
            {
                Id = "geek", Name = "Geek Uninstaller", Category = "卸载与系统",
                Tagline = "卸载软件，顺手清掉残留",
                Description = "单文件绿色卸载工具，启动快、界面直接。卸载后会扫描注册表和残留文件；专业版还有强制删除和安装监视，免费版日常卸载已经够用。",
                OfficialUrl = "https://geekuninstaller.com/", WingetId = "GeekUninstaller.GeekUninstaller",
                Glyph = "\uE74D", AccentHex = "#D9534F",
                CandidatePaths = { @"C:\Program Files\Geek Uninstaller\geek.exe", @"C:\Program Files (x86)\Geek Uninstaller\geek.exe" }
            },
            new()
            {
                Id = "localsend", Name = "LocalSend", Category = "效率与传输",
                Tagline = "同一 Wi-Fi 下跨设备互传文件，不经过外网",
                Description = "开源的局域网文件传输工具，Windows、macOS、Linux、Android、iOS 可以互传文件和文字，不需要登录账号，也不依赖互联网连接。",
                OfficialUrl = "https://localsend.org/", WingetId = "LocalSend.LocalSend",
                Glyph = "\uE8C8", AccentHex = "#00A6A6",
                CandidatePaths = { @"C:\Program Files\LocalSend\localsend_app.exe", @"C:\Program Files (x86)\LocalSend\localsend_app.exe" }
            },
            new()
            {
                Id = "quicklook", Name = "QuickLook", Category = "效率与传输",
                Tagline = "像 macOS 一样，按空格快速预览文件",
                Description = "选中文件按空格即可预览图片、PDF、Office 文档、压缩包、视频等，不必逐个打开对应软件；支持插件扩展，后台常驻、占用很低。",
                OfficialUrl = "https://pooi.moe/QuickLook/", WingetId = "QL-Win.QuickLook",
                Glyph = "\uE7B3", AccentHex = "#2F6BFF",
                CandidatePaths = { @"C:\Program Files\QuickLook\QuickLook.exe", @"C:\Program Files (x86)\QuickLook\QuickLook.exe" }
            },
            new()
            {
                Id = "pureref", Name = "PureRef", Category = "看图与设计",
                Tagline = "把参考图都摊在一张无限画布上",
                Description = "给画师、设计师、建模师用的参考图看板：图片拖进同一张可缩放、可置顶的画布里，随意排列、翻转、调透明度、加文字备注，支持 Windows / macOS / Linux。",
                OfficialUrl = "https://www.pureref.com/", WingetId = "",
                Glyph = "\uE7B3", AccentHex = "#8A5CF6",
                CandidatePaths = { @"C:\Program Files\PureRef\PureRef.exe", @"C:\Program Files (x86)\PureRef\PureRef.exe" }
            },
            new()
            {
                Id = "honeyview", Name = "Honeyview", Category = "看图与设计",
                Tagline = "快速、轻量的图片查看器",
                Description = "Bandisoft 出品的看图工具，支持 JPG、PNG、WebP、GIF、PSD 以及漫画压缩包直接翻阅，可无边框看图、按文件夹顺序浏览，资源占用小。",
                OfficialUrl = "https://www.bandisoft.com/honeyview/", WingetId = "Bandisoft.Honeyview",
                Glyph = "\uEB9F", AccentHex = "#F2A33A",
                CandidatePaths = { @"C:\Program Files\Honeyview\Honeyview.exe", @"C:\Program Files (x86)\Honeyview\Honeyview.exe" }
            },
            new()
            {
                Id = "folia", Name = "Folia", Category = "音乐与阅读",
                Tagline = "把歌词做成全屏动画的开源音乐播放器",
                Description = "以全屏沉浸式歌词动画为核心的开源音乐播放器，支持本地曲库、Navidrome / OpenSubsonic 自建曲库以及在线音源，可调歌词动画、字体与 AI 动态配色。",
                OfficialUrl = "https://www.foliaplayer.com/", WingetId = "",
                Glyph = "\uE8D6", AccentHex = "#E0558A",
                CandidatePaths = { @"C:\Program Files\Folia\Folia.exe", @"C:\Program Files (x86)\Folia\Folia.exe" }
            },
            new()
            {
                Id = "systeminformer", Name = "System Informer", Category = "卸载与系统",
                Tagline = "看清进程、句柄、服务到底在干什么",
                Description = "原 Process Hacker 的继任者：比任务管理器更细的进程树、句柄与模块查看、服务管理、网络连接监视。适合排查“谁占用了文件”“哪个进程在跑”。",
                OfficialUrl = "https://systeminformer.sourceforge.io/", WingetId = "WinsiderSS.SystemInformer",
                Glyph = "\uE9D9", AccentHex = "#1F7A8C",
                CandidatePaths = { @"C:\Program Files\SystemInformer\SystemInformer.exe", @"C:\Program Files (x86)\SystemInformer\SystemInformer.exe" }
            },
            new()
            {
                Id = "citespace", Name = "CiteSpace", Category = "科研工具",
                Tagline = "文献计量与科学知识图谱",
                Description = "陈超美教授开发的文献可视化分析工具，用来做关键词共现、共被引、突现词和作者/机构合作网络分析，写综述和梳理领域脉络时很常用。",
                OfficialUrl = "https://citespace.podia.com/", WingetId = "",
                Glyph = "\uE8A5", AccentHex = "#3B6FD4",
                CandidatePaths = { @"C:\Program Files (x86)\CiteSpace\CiteSpace.exe", @"C:\Program Files\CiteSpace\CiteSpace.exe" }
            },
            new()
            {
                Id = "desktopok", Name = "DesktopOK", Category = "效率与传输",
                Tagline = "保存并恢复桌面图标位置（迈新已内置同款能力）",
                Description = "SoftwareOK 的免费小工具，用来保存桌面图标布局、在分辨率切换后恢复。迈新现在内置了「桌面布局」页，支持手动保存/恢复与分辨率变化后自动还原，可以不依赖它。",
                OfficialUrl = "https://www.softwareok.com/?seite=Freeware/DesktopOK", WingetId = "SoftwareOK.DesktopOK",
                Glyph = "\uE8FD", AccentHex = "#4E5D7A",
                CandidatePaths = { @"C:\Program Files\DesktopOK\DesktopOK.exe", @"C:\Program Files (x86)\DesktopOK\DesktopOK.exe" }
            }
        };

        foreach (var app in list) Detect(app);
        return list;
    }

    private static void Detect(RecommendedApp app)
    {
        foreach (var p in app.CandidatePaths)
        {
            try
            {
                if (File.Exists(p))
                {
                    app.InstalledPath = p;
                    var vi = System.Diagnostics.FileVersionInfo.GetVersionInfo(p);
                    app.InstalledVersion = vi.ProductVersion ?? vi.FileVersion ?? "";
                    int plus = app.InstalledVersion.IndexOfAny(new[] { '+', ' ' });
                    if (plus > 0) app.InstalledVersion = app.InstalledVersion[..plus];
                    return;
                }
            }
            catch { }
        }
    }
}