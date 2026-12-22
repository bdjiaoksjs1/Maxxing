using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Media;

namespace Maxxing.Models;

/// <summary>更新 / 解除占用遮罩里的单行步骤视图模型。</summary>
public sealed class TaskStepView : INotifyPropertyChanged
{
    private string _title = "", _subtitle = "", _trailing = "", _glyph = "\uE823", _state = "pending";
    private Brush _iconFg = Hex("#8A97B0"), _iconBg = Hex("#EDF1F8"), _rowBg = Brushes.Transparent;
    private bool _isActive;

    public string Title { get => _title; set { _title = value; OnChanged(); } }
    public string Subtitle { get => _subtitle; set { _subtitle = value; OnChanged(); } }
    public string Trailing { get => _trailing; set { _trailing = value; OnChanged(); } }
    public string Glyph { get => _glyph; set { _glyph = value; OnChanged(); } }
    public Brush IconFg { get => _iconFg; set { _iconFg = value; OnChanged(); } }
    public Brush IconBg { get => _iconBg; set { _iconBg = value; OnChanged(); } }
    public Brush RowBg { get => _rowBg; set { _rowBg = value; OnChanged(); } }
    public bool IsActive { get => _isActive; set { _isActive = value; OnChanged(); } }
    public string State { get => _state; private set { _state = value; OnChanged(); } }

    public void SetPending()
    {
        State = "pending"; Glyph = "\uE823"; IconFg = Hex("#8A97B0"); IconBg = Hex("#EDF1F8");
        RowBg = Brushes.Transparent; IsActive = false; Trailing = "";
    }

    public void SetRunning(string subtitle = "")
    {
        State = "running"; Glyph = "\uE895"; IconFg = Hex("#2F6BFF"); IconBg = Hex("#E3EDFF");
        RowBg = Hex("#EAF2FF"); IsActive = true; Trailing = "";
        if (subtitle.Length > 0) Subtitle = subtitle;
    }

    public void SetSuccess(string trailing = "", string subtitle = "")
    {
        State = "success"; Glyph = "\uE930"; IconFg = Hex("#0E8F63"); IconBg = Hex("#E2F6EE");
        RowBg = Brushes.Transparent; IsActive = false;
        if (trailing.Length > 0) Trailing = trailing;
        if (subtitle.Length > 0) Subtitle = subtitle;
    }

    public void SetFailed(string subtitle = "", string trailing = "")
    {
        State = "failed"; Glyph = "\uE783"; IconFg = Hex("#C93B48"); IconBg = Hex("#FDE8EA");
        RowBg = Hex("#FFF4F3"); IsActive = false;
        if (subtitle.Length > 0) Subtitle = subtitle;
        if (trailing.Length > 0) Trailing = trailing;
    }

    public void SetSkipped(string subtitle = "", string trailing = "")
    {
        State = "skipped"; Glyph = "\uE738"; IconFg = Hex("#8A97B0"); IconBg = Hex("#EDF1F8");
        RowBg = Brushes.Transparent; IsActive = false;
        if (subtitle.Length > 0) Subtitle = subtitle;
        if (trailing.Length > 0) Trailing = trailing;
    }

    private static Brush Hex(string hex)
    {
        try { return new SolidColorBrush((Color)ColorConverter.ConvertFromString(hex)); }
        catch { return Brushes.Gray; }
    }

    public event PropertyChangedEventHandler? PropertyChanged;
    private void OnChanged([CallerMemberName] string? name = null) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}