using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Text.Json.Serialization;
using System.Windows.Media;

namespace ClearLens.Models;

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
    public VerifyStatus Status { get; set; }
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

    public string UpdateMessage { get => _updateMessage; set => Set(ref _updateMessage, value); }
    private string _updateMessage = "";

    /// <summary>系统登记的版本号比实际安装版本旧（winget 因此误报可更新），可以把实际版本写回登记项。</summary>
    public bool NeedsRepair { get => _needsRepair; set { if (Set(ref _needsRepair, value)) On(nameof(ShowRepairButton)); } }
    private bool _needsRepair;

    // ---------- 派生属性 ----------
    [JsonIgnore] public string BadgeText => Status switch { VerifyStatus.Verified => "已核验", VerifyStatus.Uncertain => "待确认", _ => "已拦截误报" };
    [JsonIgnore] public string Letter => string.IsNullOrWhiteSpace(Name) ? "?" : Name.Trim()[..1].ToUpperInvariant();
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
    [JsonIgnore] public string VersionTo => AvailableVersion;
    [JsonIgnore] public string InstalledVersionTip => string.IsNullOrEmpty(InstalledSource)
        ? $"实际安装版本 {InstalledVersion}"
        : $"实际安装版本 {InstalledVersion}（依据：{InstalledSource}）";
    [JsonIgnore] public string MetaLine => Source == "msstore" ? $"msstore · {Id}" : $"winget · {Id}";
    [JsonIgnore] public string SourceLabel => Source == "msstore" ? "Microsoft Store" : "winget 社区仓库";
    [JsonIgnore] public string ManifestLine => string.IsNullOrEmpty(ManifestDate)
        ? $"清单版本 {ManifestVersion}"
        : $"清单版本 {ManifestVersion} · {ManifestDate} 发布";
}