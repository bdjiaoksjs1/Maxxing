using System.Windows;
using System.Windows.Input;
using System.Windows.Media;

namespace Maxxing;

public partial class ConfirmDialog : Window
{
    public ConfirmDialog(string title, string message, string confirmText = "确认", bool danger = false)
    {
        InitializeComponent();
        TxtTitle.Text = title;
        TxtMessage.Text = message;
        BtnOk.Content = confirmText;
        if (danger)
        {
            BtnOk.Background = new SolidColorBrush(Color.FromRgb(0xE5, 0x48, 0x4D));
            BtnOk.Foreground = Brushes.White;
        }
        // 旧版确认框原本没有进场动画，与其它弹窗不一致；这里补上淡入与退出淡出
        Loaded += (_, _) => BeginAnimation(OpacityProperty, Motion.FromTo(0, 1, Motion.Fast));
        Motion.AttachCloseFade(this);
    }

    private void Ok_Click(object sender, RoutedEventArgs e) => DialogResult = true;
    private void Cancel_Click(object sender, RoutedEventArgs e) => DialogResult = false;

    private void Root_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ButtonState == MouseButtonState.Pressed)
        {
            try { DragMove(); } catch { }
        }
    }
}
