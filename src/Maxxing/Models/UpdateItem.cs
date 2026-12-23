using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Text.Json.Serialization;
using System.Windows.Media;

namespace Maxxing.Models;

public enum VerifyStatus
{
    Verified = 0,     // 已核验：确认可更新
    Uncertain = 1,    // 待确认：无法可靠比较
    Intercepted = 2   // 已拦截：判定为误报，实际无需更新
}

public sealed class UpdateItem : INotifyPropertyChanged
{
    public event PropertyChangedEventHandler? PropertyChanged;
    private void On([CallerMemberName] string? name = null) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
    private bool Set<T>(ref T field, T value, [CallerMemberName] string? name = null)
    {
        if (EqualityComparer<T>.Default.Equals(field, value)) return false;
        field = value; On(name); return true;
    }

    // ---------- 扫描结果（基本不变） ----------
    public string Name { get; set; } = "";
    public string Id { get; set; } = "";
    public string InstalledVersion { get; set; } = "";
    public string InstalledSource { get; set; } = "";
    public string InstallDir { get; set; } = "";
    public string LocationMethod { get; set; } = "";
    public string AvailableVersion { get; set; } = "";
    public string Source { get; set; } = "winget";
    public VerifyStatus Status { get => _status; set { if (Set(ref _status, value)) { On(nameof(BadgeText)); On(nameof(ShowConclusion)); On(nameof(HasFooterNote)); On(nameof(IsVerified)); On(nameof(IsUncertain)); On(nameof(CanSelect)); On(nameof(VersionToLabel)); On(nameof(CanIgnore)); On(nameof(ShowOpenLocation)); } } }
    private VerifyStatus _status;
    public string StatusReason { get; set; } = "";
    public string DetectedFrom { get; set; } = "";
    public string RegistryVersion { get; set; } = "";
    public string RegistryPath { get; set; } = "";
    public string FileVersion { get; set; } = "";
    public string FilePath { get; set; } = "";
    public List<string> VersionFacts { get; set; } = new();
    public string Publisher { get; set; } = "";
    public string ManifestVersion { get; set; } = "";
    public string ManifestDate { get; set; } = "";
    public string ManifestUrl { get; set; } = "";
    public string IconPath { get; set; } = "";
    public List<string> Evidence { get; set; } = new();

    // ---------- 界面状态 ----------
    public ImageSource? Icon { get => _icon; set => Set(ref _icon, value); }
    private ImageSource? _icon;

    public bool IsSelected { get => _selected; set => Set(ref _selected, value); }
    private bool _selected;

    public bool IsExpanded { get => _expanded; set => Set(ref _expanded, value); }
    private bool _expanded;

    public string UpdateState { get => _updateState; set { if (Set(ref _updateState, value)) { On(nameof(IsRunning)); On(nameof(IsIdle)); On(nameof(IsSuccess)); On(nameof(IsFailed)); On(nameof(CanUpdate)); } } }
    private string _updateState = "Idle";

    public string UpdateMessage { get => _updateMessage; set { if (Set(ref _updateMessage, value)) On(nameof(HasFooterNote)); } }
    private string _updateMessage = "";

    /// <summary>系统登记的版本号比实际安装版本旧（winget 因此误报可更新），可以把实际版本写回登记项。</summary>
    public bool NeedsRepair { get => _needsRepair; set { if (Set(ref _needsRepair, value)) On(nameof(ShowRepairButton)); } }
    private bool _needsRepair;

    // ---------- 派生属性 ----------
    [JsonIgnore] public string BadgeText => Status switch { VerifyStatus.Verified => "可更新", VerifyStatus.Uncertain => "待确认", _ => "无需更新" };
    [JsonIgnore] public bool IsVerified => Status == VerifyStatus.Verified;
    [JsonIgnore] public bool IsUncertain => Status == VerifyStatus.Uncertain;
    [JsonIgnore] public bool IsIntercepted => Status == VerifyStatus.Intercepted;
    [JsonIgnore] public bool ShowRepairButton => Status == VerifyStatus.Intercepted && NeedsRepair;
    [JsonIgnore] public bool CanSelect => Status == VerifyStatus.Verified;
    [JsonIgnore] public bool IsRunning => UpdateState == "Running";
    [JsonIgnore] public bool IsIdle => UpdateState is "Idle" or "Failed";
    [JsonIgnore] public bool IsSuccess => UpdateState == "Success";
    [JsonIgnore] public bool IsFailed => UpdateState == "Failed";
    [JsonIgnore] public bool CanUpdate => IsIdle;
    [JsonIgnore] public string VersionFrom => InstalledVersion;
    [JsonIgnore] public string VersionTo => string.IsNullOrWhiteSpace(AvailableVersion) ? ManifestVersion : AvailableVersion;
    [JsonIgnore] public string VersionToLabel => Status == VerifyStatus.Verified ? "可更新至" : "仓库清单版本";
    [JsonIgnore] public bool IsSameVersion
    {
        get
        {
            string a = NormalizeVersion(InstalledVersion);
            string b = NormalizeVersion(VersionTo);
            return a.Length > 0 && a == b;
        }
    }
    private static string NormalizeVersion(string? v) => (v ?? "").Trim().TrimStart('v', 'V').Trim();
    /// <summary>卡片顶部的一句话说人话结论：只在待确认 / 已拦截时显示，帮助不了解 winget 的用户做决定。</summary>
    [JsonIgnore] public string Conclusion => Status switch
    {
        VerifyStatus.Uncertain => "拿不准是否真有新版本：可先打开软件在「关于 / 检查更新」里确认，若已是最新可点「忽略此项」。",
        VerifyStatus.Intercepted => "本机版本已达到仓库清单版本，无需更新。",
        _ => "",
    };
    [JsonIgnore] public bool ShowConclusion => Status != VerifyStatus.Verified && Conclusion.Length > 0;
    [JsonIgnore] public bool HasFooterNote => ShowConclusion || !string.IsNullOrWhiteSpace(UpdateMessage);
    [JsonIgnore] public bool CanIgnore => Status != VerifyStatus.Verified;
    [JsonIgnore] public bool HasLocation => !string.IsNullOrWhiteSpace(InstallDir) || (!string.IsNullOrWhiteSpace(FilePath) && System.IO.File.Exists(FilePath));
    /// <summary>卡片上直接显示的安装位置：优先安装目录，其次主程序所在目录；都没有时给出说明。</summary>
    [JsonIgnore] public string LocationLine
    {
        get
        {
            if (!string.IsNullOrWhiteSpace(InstallDir)) return InstallDir;
            if (!string.IsNullOrWhiteSpace(FilePath))
            {
                try
                {
                    var d = System.IO.Path.GetDirectoryName(FilePath);
                    if (!string.IsNullOrWhiteSpace(d)) return d;
                }
                catch { }
            }
            return "未定位到安装目录";
        }
    }
    [JsonIgnore] public string LocationTip
    {
        get
        {
            if (!HasLocation) return "这次扫描没能在本机磁盘上定位到它的安装目录，只看到 winget 报出的版本号。";
            var s = $"安装位置：{LocationLine}";
            if (!string.IsNullOrWhiteSpace(LocationMethod)) s += $"\n定位方式：{LocationMethod}";
            if (!string.IsNullOrWhiteSpace(FilePath)) s += $"\n主程序：{FilePath}";
            return s;
        }
    }
    [JsonIgnore] public bool ShowOpenLocation => Status != VerifyStatus.Verified && HasLocation;
    [JsonIgnore] public string InstalledVersionTip => string.IsNullOrEmpty(InstalledSource)
        ? $"实际安装版本 {InstalledVersion}"
        : $"实际安装版本 {InstalledVersion}（依据：{InstalledSource}）";
    [JsonIgnore] public string MetaLine => Source == "msstore" ? $"msstore · {Id}" : $"winget · {Id}";
    [JsonIgnore] public string SourceLabel => Source == "msstore" ? "Microsoft Store" : "winget 社区仓库";
    [JsonIgnore] public string ManifestLine => string.IsNullOrEmpty(ManifestDate)
        ? $"清单版本 {ManifestVersion}"
        : $"清单版本 {ManifestVersion} · {ManifestDate} 发布";
}