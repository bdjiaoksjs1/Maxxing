using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Text.Json.Serialization;
using System.Windows.Media;

namespace Maxxing.Models;

public enum OccupancyRisk
{
    Safe = 0,       // 建议关闭：位于目标安装目录内的自有进程 / 服务
    Caution = 1,    // 谨慎关闭：目录外进程、服务、Explorer 等
    Protected = 2   // 受保护：Windows 核心进程，绝不允许结束
}

public enum OccupierKind
{
    Process = 0,
    Service = 1
}

public enum OccupancyTargetKind
{
    Directory = 0,
    File = 1,
    Keyword = 2
}

/// <summary>要诊断的目标：软件安装目录、单个文件，或按软件名 / 进程名搜索。</summary>
public sealed class OccupancyTarget
{
    public string Query { get; set; } = "";
    public OccupancyTargetKind Kind { get; set; }
    public string DisplayName { get; set; } = "";
    public string DisplayPath { get; set; } = "";
    public string Directory { get; set; } = "";
    public string Keyword { get; set; } = "";
    public List<string> Files { get; set; } = new();
    public bool IsReady { get; set; }
    public string Error { get; set; } = "";
    [JsonIgnore] public string KindLabel => Kind switch
    {
        OccupancyTargetKind.Directory => "安装目录",
        OccupancyTargetKind.File => "文件",
        _ => "软件名 / 进程名"
    };
}

/// <summary>一个占用目标文件或目标目录的进程 / 服务。</summary>
public sealed class OccupierItem : INotifyPropertyChanged
{
    public event PropertyChangedEventHandler? PropertyChanged;
    private void On([CallerMemberName] string? name = null) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));

    public int Pid { get; set; }
    public string Name { get; set; } = "";
    public string ExePath { get; set; } = "";
    public string ServiceName { get; set; } = "";
    public string ServiceDisplayName { get; set; } = "";
    public OccupierKind Kind { get; set; }
    public OccupancyRisk Risk { get; set; }
    public string Reason { get; set; } = "";
    public string SourceLabel { get; set; } = "";
    public DateTime? StartTime { get; set; }
    public List<string> Evidence { get; set; } = new();
    /// <summary>迈新自己的进程 / 另一个迈新实例，绝对不允许结束。</summary>
    public bool IsSelfApp { get; set; }
    /// <summary>系统服务 / 共用组件（不在目标目录里的服务），可能被其它设备或软件使用。</summary>
    public bool IsSharedService { get; set; }

    public ImageSource? Icon { get; set; }
    public bool IsSelected
    {
        get => _selected && CanSelect;
        set
        {
            bool v = value && CanSelect;
            if (_selected == v) return;
            _selected = v;
            On();
            On(nameof(SelectionGlyph));
        }
    }
    private bool _selected;

    [JsonIgnore] public bool IsService => Kind == OccupierKind.Service;
    [JsonIgnore] public bool IsProtected => Risk == OccupancyRisk.Protected;
    [JsonIgnore] public bool CanSelect => !IsProtected && !IsSelfApp;
    [JsonIgnore] public string RiskLabel => IsSelfApp ? "迈新自身 · 不可结束" : Risk switch
    {
        OccupancyRisk.Safe => "建议关闭",
        OccupancyRisk.Caution => "谨慎关闭",
        _ => "受保护"
    };
    [JsonIgnore] public string KindLabel => IsSelfApp ? "当前程序自身" : IsService ? "Windows 服务" : "进程";
    [JsonIgnore] public string PathTooltip => IsService
        ? PathLine
        : $"真实路径（已展开符号链接 / 目录联接）：{PathLine}";
    [JsonIgnore] public string MetaLine => IsService
        ? (string.IsNullOrEmpty(ServiceName) ? $"Windows 服务 · {SourceLabel}" : $"服务 {ServiceName} · {SourceLabel}")
        : (Pid > 0 ? $"PID {Pid} · {SourceLabel}" : SourceLabel);
    [JsonIgnore] public string PathLine
    {
        get
        {
            if (!string.IsNullOrWhiteSpace(ExePath)) return ExePath;
            return IsService ? "由服务控制管理器管理" : "路径不可读取";
        }
    }
    [JsonIgnore] public string SelectionGlyph => IsSelected ? "\uE930" : "";
    [JsonIgnore] public string Key => IsService ? "S|" + ServiceName.ToLowerInvariant() : "P|" + Pid;
}

/// <summary>一次占用诊断的完整结果。</summary>
public sealed class OccupancyDiagnosis
{
    public OccupancyTarget Target { get; set; } = new();
    public List<OccupierItem> Occupiers { get; set; } = new();
    public DateTime ScanTime { get; set; } = DateTime.Now;
    public bool IsAdmin { get; set; }
    public string Notice { get; set; } = "";
    public string RmNote { get; set; } = "";
    public int SafeCount => Occupiers.Count(o => o.Risk == OccupancyRisk.Safe);
    public int CautionCount => Occupiers.Count(o => o.Risk == OccupancyRisk.Caution);
    public int ProtectedCount => Occupiers.Count(o => o.Risk == OccupancyRisk.Protected);
    public int SelectableCount => Occupiers.Count(o => o.CanSelect);
}

public sealed class ReleaseActionResult
{
    public string Name { get; set; } = "";
    public string Method { get; set; } = "";
    public bool Success { get; set; }
    public string Detail { get; set; } = "";
}

/// <summary>解除占用动作的结果与复查结果。</summary>
public sealed class ReleaseOutcome
{
    public List<ReleaseActionResult> Actions { get; set; } = new();
    public OccupancyDiagnosis FinalDiagnosis { get; set; } = new();
    public bool FullyReleased { get; set; }
    public bool AnySuccess { get; set; }
    public string Summary { get; set; } = "";
}