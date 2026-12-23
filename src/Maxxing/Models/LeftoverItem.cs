using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Text;
using System.Windows.Media;
using Maxxing.Services;

namespace Maxxing.Models;

/// <summary>可更新页“旧版本残留”提示里的一行：把 LeftoverEntry 和现场检查（是否还被引用）组装成界面要用的文案。</summary>
public sealed class LeftoverItem : INotifyPropertyChanged
{
    public event PropertyChangedEventHandler? PropertyChanged;
    private void On([CallerMemberName] string? name = null) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));

    public LeftoverEntry Entry { get; }
    public LeftoverItem(LeftoverEntry entry) => Entry = entry;

    public string Name => Entry.Name;
    public string Id => Entry.Id;
    public string OldDir => Entry.OldDir;
    public string NewDir => Entry.NewDir;

    public string SizeText
    {
        get
        {
            var s = Entry.SizeBytes > 0 ? LeftoverService.FormatSize(Entry.SizeBytes) : "大小未知";
            return Entry.SizeComplete ? s : s + "（未统计完）";
        }
    }

    public string DetailLine
    {
        get
        {
            var sb = new StringBuilder();
            sb.Append(string.IsNullOrWhiteSpace(Entry.OldVersion) ? "旧版本仍在硬盘上" : $"旧版 {Entry.OldVersion} 仍在硬盘上");
            if (Entry.FileCount > 0) sb.Append($" · {Entry.FileCount:N0} 个文件");
            if (!string.IsNullOrWhiteSpace(Entry.NewDir))
                sb.Append($" · 新版{(string.IsNullOrWhiteSpace(Entry.NewVersion) ? "" : " " + Entry.NewVersion)}在 {Entry.NewDir}");
            return sb.ToString();
        }
    }

    private ImageSource? _icon;
    public ImageSource? Icon { get => _icon; set { if (ReferenceEquals(_icon, value)) return; _icon = value; On(); } }

    private bool _inUse;
    public bool InUse { get => _inUse; set { if (_inUse == value) return; _inUse = value; On(); On(nameof(CanClean)); On(nameof(CheckLine)); } }

    private string _inUseReason = "";
    public string InUseReason { get => _inUseReason; set { if (_inUseReason == value) return; _inUseReason = value; On(); On(nameof(CheckLine)); } }

    private bool _busy;
    public bool Busy { get => _busy; set { if (_busy == value) return; _busy = value; On(); On(nameof(CanClean)); On(nameof(CleanButtonText)); } }

    public bool CanClean => !InUse && !Busy;
    public string CleanButtonText => Busy ? "正在移到回收站…" : "移到回收站";

    public string CheckLine => InUse
        ? (string.IsNullOrWhiteSpace(InUseReason) ? "可能还在被使用，暂不建议清理" : $"还在被使用：{InUseReason}，暂不建议清理")
        : "没有发现进程、快捷方式或卸载登记还引用它，可以放心清理";
}