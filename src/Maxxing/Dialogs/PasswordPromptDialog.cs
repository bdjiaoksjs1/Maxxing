using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Effects;

namespace Maxxing.Dialogs;

/// <summary>输入备份口令的小弹窗：导出含凭据的备份时设置口令（需二次确认），恢复时输入口令。</summary>
public sealed class PasswordPromptDialog : Window
{
    private static readonly FontFamily UiFont = new("Microsoft YaHei UI, Segoe UI Variable Text, Segoe UI");
    private readonly PasswordBox _pwd;
    private readonly PasswordBox? _confirm;
    private readonly TextBlock _error;

    public string Password { get; private set; } = "";

    public PasswordPromptDialog(Window owner, string title, string message, bool requireConfirm, string okText = "确定")
    {
        Title = title;
        WindowStyle = WindowStyle.None;
        AllowsTransparency = true;
        Background = Brushes.Transparent;
        ShowInTaskbar = false;
        ResizeMode = ResizeMode.NoResize;
        SizeToContent = SizeToContent.Height;
        Width = 460;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        Owner = owner;
        FontFamily = UiFont;
        SnapsToDevicePixels = true;
        UseLayoutRounding = true;

        var shell = new Border
        {
            CornerRadius = UiTokens.RadiusXl,
            Background = new SolidColorBrush(Color.FromArgb(0xFC, 0xFB, 0xFD, 0xFF)),
            BorderBrush = new SolidColorBrush(Color.FromArgb(0x30, 0x2F, 0x6B, 0xFF)),
            BorderThickness = new Thickness(1),
            Effect = new DropShadowEffect { BlurRadius = 32, ShadowDepth = 8, Direction = 270, Opacity = 0.20, Color = Color.FromRgb(0x12, 0x25, 0x48) },
        };
        var body = new StackPanel { Margin = new Thickness(24, 20, 24, 20) };
        shell.Child = body;

        var head = new Grid();
        head.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        head.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        head.Children.Add(new TextBlock { Text = title, FontSize = UiTokens.Title, FontWeight = FontWeights.SemiBold, Foreground = UiTokens.Rgb(0x17, 0x21, 0x3A) });
        var btnClose = new Button
        {
            Content = "\uE711", FontFamily = new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets"), FontSize = UiTokens.Caption, Width = 30, Height = 30,
            Background = Brushes.Transparent, BorderThickness = new Thickness(0), Cursor = Cursors.Hand,
            Foreground = UiTokens.Rgb(0x6F, 0x7E, 0x99), ToolTip = "关闭",
        };
        btnClose.Click += (_, _) => { DialogResult = false; };
        Grid.SetColumn(btnClose, 1);
        head.Children.Add(btnClose);
        body.Children.Add(head);

        body.Children.Add(new TextBlock
        {
            Text = message, FontSize = UiTokens.Caption, Foreground = UiTokens.Rgb(0x45, 0x55, 0x7A),
            TextWrapping = TextWrapping.Wrap, LineHeight = 21, Margin = new Thickness(0, 12, 0, 0),
        });

        body.Children.Add(new TextBlock { Text = requireConfirm ? "设置备份口令（至少 6 位）" : "备份口令", FontSize = UiTokens.Caption, FontWeight = FontWeights.SemiBold, Foreground = UiTokens.Rgb(0x3F, 0x4E, 0x6B), Margin = new Thickness(0, 14, 0, 6) });
        _pwd = MakeBox();
        body.Children.Add(_pwd);

        if (requireConfirm)
        {
            body.Children.Add(new TextBlock { Text = "再输入一次确认", FontSize = UiTokens.Caption, FontWeight = FontWeights.SemiBold, Foreground = UiTokens.Rgb(0x3F, 0x4E, 0x6B), Margin = new Thickness(0, 10, 0, 6) });
            _confirm = MakeBox();
            body.Children.Add(_confirm);
        }

        _error = new TextBlock { Foreground = UiTokens.Rgb(0xC9, 0x3B, 0x48), FontSize = UiTokens.Caption, Margin = new Thickness(2, 8, 0, 0), TextWrapping = TextWrapping.Wrap, Visibility = Visibility.Collapsed };
        body.Children.Add(_error);

        var footer = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 16, 0, 0) };
        var btnCancel = new Button { Content = "取消", Padding = new Thickness(16, 8, 16, 8), IsCancel = true };
        if (Application.Current?.TryFindResource("SmallGhostButton") is Style ghost) btnCancel.Style = ghost;
        btnCancel.Click += (_, _) => { DialogResult = false; };
        footer.Children.Add(btnCancel);
        var btnOk = new Button { Content = okText, Padding = new Thickness(18, 8, 18, 8), Margin = new Thickness(10, 0, 0, 0), IsDefault = true };
        if (Application.Current?.TryFindResource("PrimaryButton") is Style primary) btnOk.Style = primary;
        btnOk.Click += (_, _) => Submit();
        footer.Children.Add(btnOk);
        body.Children.Add(footer);

        Content = shell;
        Loaded += (_, _) =>
        {
            BringIntoView();
            Keyboard.Focus(_pwd);
        };
        Motion.AttachCloseFade(this);
    }

    private static PasswordBox MakeBox() => new()
    {
        FontSize = UiTokens.Body, Padding = new Thickness(11, 9, 11, 9), Height = 40, MaxLength = 256,
        Background = Brushes.White, Foreground = UiTokens.Rgb(0x17, 0x21, 0x3A),
        BorderBrush = UiTokens.Rgb(0xC9, 0xD5, 0xEA), BorderThickness = new Thickness(1),
        VerticalContentAlignment = VerticalAlignment.Center,
    };

    private void Submit()
    {
        string pwd = _pwd.Password;
        if (pwd.Length < 6)
        {
            _error.Text = "口令至少需要 6 位，请重新输入。";
            _error.Visibility = Visibility.Visible;
            Keyboard.Focus(_pwd);
            return;
        }
        if (_confirm != null && _confirm.Password != pwd)
        {
            _error.Text = "两次输入的口令不一致，请重新确认。";
            _error.Visibility = Visibility.Visible;
            Keyboard.Focus(_confirm);
            return;
        }
        Password = pwd;
        DialogResult = true;
    }
}
