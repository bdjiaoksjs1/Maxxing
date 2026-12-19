using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Windows.Media;

namespace ClearLens.Models;

/// <summary>绿色版 / 便携版软件（没有安装记录、没有卸载程序、不需要更新）。</summary>
public sealed class PortableItem : INotifyPropertyChanged
{
    public event PropertyChangedEventHandler? PropertyChanged;
    private void On([CallerMemberName] string? name = null) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));

    public string Name { get; set; } = "";
    public string Version { get; set; } = "";
    public string Publisher { get; set; } = "";
    public string ProductName { get; set; } = "";
    public string ExePath { get; set; } = "";
    public string ExeName { get; set; } = "";
    public string DirPath { get; set; } = "";
    public string DirSizeText { get; set; } = "";
    public string SourceLabel { get; set; } = "";
    public string FactsSummary { get; set; } = "";
    public List<string> Evidence { get; set; } = new();

    public ImageSource? Icon { get; set; }

    private bool _expanded;
    public bool IsExpanded { get => _expanded; set { if (_expanded != value) { _expanded = value; On(); } } }

    public string Letter => string.IsNullOrWhiteSpace(Name) ? "?" : Name.Trim()[..1].ToUpperInvariant();
    public string VersionText => string.IsNullOrWhiteSpace(Version) ? "版本未知" : $"版本 {Version}";
    public bool HasIcon => Icon != null;
}