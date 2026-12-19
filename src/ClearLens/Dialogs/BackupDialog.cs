using System;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Effects;
using ClearLens.Services;

namespace ClearLens.Dialogs;

public enum BackupAction
{
    None,
    Restored,
}

/// <summary>设置与数据的一键导出 / 恢复。默认不含 AI 密钥；恢复前自动备份当前数据。</summary>
public sealed class BackupDialog : Window
{
    private static readonly FontFamily UiFont = new("Microsoft YaHei UI, Segoe UI Variable Text, Segoe UI");
    private static readonly FontFamily IconFont = new("Segoe Fluent Icons, Segoe MDL2 Assets");

    public BackupAction Action { get; private set; } = BackupAction.None;

    public BackupDialog(Window owner)
    {
        WindowStyle = WindowStyle.None;
        AllowsTransparency = true;
        Background = Brushes.Transparent;
        ShowInTaskbar = false;
        ResizeMode = ResizeMode.NoResize;
        SizeToContent = SizeToContent.Height;
        Width = 600;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        Owner = owner;
        FontFamily = UiFont;
        Opacity = 0;
        SnapsToDevicePixels = true;
        UseLayoutRounding = true;

        var shell = new Border
        {
            CornerRadius = new CornerRadius(22),
            Background = new SolidColorBrush(Color.FromArgb(0xFC, 0xFB, 0xFD, 0xFF)),
            BorderBrush = new SolidColorBrush(Color.FromArgb(0x30, 0x2F, 0x6B, 0xFF)),
            BorderThickness = new Thickness(1),
            Effect = new DropShadowEffect
            {
                BlurRadius = 36, ShadowDepth = 8, Direction = 270, Opacity = 0.20,
                Color = Color.FromRgb(0x12, 0x25, 0x48),
            },
        };
        var slide = new TranslateTransform(0, 10);
        shell.RenderTransform = slide;

        var body = new StackPanel { Margin = new Thickness(26, 22, 26, 22) };
        shell.Child = body;

        var head = new Grid();
        head.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        head.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        head.MouseLeftButtonDown += (_, e) =>
        {
            if (e.ButtonState == MouseButtonState.Pressed) { try { DragMove(); } catch { } }
        };
        var titleStack = new StackPanel();
        titleStack.Children.Add(new TextBlock
        {
            Text = "备份与恢复", FontSize = 19, FontWeight = FontWeights.SemiBold,
            Foreground = new SolidColorBrush(Color.FromRgb(0x17, 0x21, 0x3A)),
        });
        titleStack.Children.Add(new TextBlock
        {
            Text = "把设置与本机数据打包成 zip，换电脑或重装前可一键带回",
            FontSize = 11.5, Foreground = new SolidColorBrush(Color.FromRgb(0x8A, 0x97, 0xAD)),
            Margin = new Thickness(0, 4, 0, 0),
        });
        Grid.SetColumn(titleStack, 0);
        head.Children.Add(titleStack);

        var btnClose = new Button
        {
            Content = "\uE711", FontFamily = IconFont, FontSize = 12, Width = 30, Height = 30,
            Background = Brushes.Transparent, BorderThickness = new Thickness(0),
            Foreground = new SolidColorBrush(Color.FromRgb(0x6F, 0x7E, 0x99)),
            Cursor = Cursors.Hand, VerticalAlignment = VerticalAlignment.Top, ToolTip = "关闭",
        };
        btnClose.Click += (_, _) => Close();
        Grid.SetColumn(btnClose, 1);
        head.Children.Add(btnClose);
        body.Children.Add(head);

        body.Children.Add(new Border
        {
            Margin = new Thickness(0, 16, 0, 0), CornerRadius = new CornerRadius(12),
            Background = new SolidColorBrush(Color.FromRgb(0xF1, 0xF5, 0xFD)),
            BorderBrush = new SolidColorBrush(Color.FromRgb(0xDC, 0xE6, 0xF8)), BorderThickness = new Thickness(1),
            Padding = new Thickness(14, 11, 14, 11),
            Child = new TextBlock
            {
                Text = "备份内容：外观与功能设置、更新记录、桌面布局、使用时长、电量历史。恢复时会覆盖这些数据，并先自动把当前数据存到数据目录的 backups 文件夹。",
                FontSize = 13, Foreground = new SolidColorBrush(Color.FromRgb(0x45, 0x55, 0x7A)),
                TextWrapping = TextWrapping.Wrap, LineHeight = 21,
            },
        });

        var chkCreds = new CheckBox
        {
            Content = "包含 AI 平台凭据（明文保存，仅在迁移到自己电脑时勾选）",
            Margin = new Thickness(4, 16, 0, 0), FontSize = 13,
            Foreground = new SolidColorBrush(Color.FromRgb(0x3F, 0x4E, 0x6B)),
            ToolTip = "不勾选时：备份不含任何 API Key / 令牌。恢复不含凭据的备份也不会删除现有凭据。",
        };
        body.Children.Add(chkCreds);
        body.Children.Add(new TextBlock
        {
            Text = "不勾选时备份不含任何 API Key / 令牌；分享备份前请确认未勾选此项。",
            FontSize = 11.5, Foreground = new SolidColorBrush(Color.FromRgb(0x8A, 0x97, 0xAD)),
            Margin = new Thickness(26, 6, 0, 0), TextWrapping = TextWrapping.Wrap,
        });

        var actions = new Grid { Margin = new Thickness(0, 20, 0, 0) };
        actions.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        actions.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        actions.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var btnExport = new Button { Content = "导出备份…", Padding = new Thickness(18, 9, 18, 9), IsDefault = true };
        if (Application.Current?.TryFindResource("PrimaryButton") is Style primary) btnExport.Style = primary;
        btnExport.Click += (_, _) => Export(owner, chkCreds.IsChecked == true);
        Grid.SetColumn(btnExport, 1);
        actions.Children.Add(btnExport);

        var btnRestore = new Button { Content = "从备份恢复…", Padding = new Thickness(16, 9, 16, 9), Margin = new Thickness(10, 0, 0, 0) };
        if (Application.Current?.TryFindResource("SmallGhostButton") is Style ghost) btnRestore.Style = ghost;
        btnRestore.Click += (_, _) => Restore(owner);
        Grid.SetColumn(btnRestore, 2);
        actions.Children.Add(btnRestore);
        body.Children.Add(actions);

        Content = shell;
        Loaded += (_, _) =>
        {
            BeginAnimation(OpacityProperty, new System.Windows.Media.Animation.DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(160)));
            slide.BeginAnimation(TranslateTransform.YProperty, new System.Windows.Media.Animation.DoubleAnimation(10, 0, TimeSpan.FromMilliseconds(180)));
        };
    }

    private void Export(Window owner, bool includeCredentials)
    {
        var sfd = new Microsoft.Win32.SaveFileDialog
        {
            Title = "导出 Maxxing 备份",
            Filter = "Maxxing 备份 (*.zip)|*.zip",
            FileName = $"Maxxing备份-{DateTime.Now:yyyyMMdd-HHmm}.zip",
            AddExtension = true,
            DefaultExt = ".zip",
        };
        try
        {
            var desktop = Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);
            if (Directory.Exists(desktop)) sfd.InitialDirectory = desktop;
        }
        catch { }
        if (sfd.ShowDialog(this) != true) return;
        var result = BackupService.Export(sfd.FileName, includeCredentials);
        if (result.Ok)
        {
            string extra = includeCredentials ? "\n注意：此备份包含明文 API 密钥，请妥善保管，不要发给别人。" : "\n此备份不包含 API 密钥。";
            AppDialog.Success(this, "备份已导出", $"已导出 {result.Files} 个文件（{FormatSize(result.Bytes)}）到：\n{sfd.FileName}{extra}");
            AppLog.Info($"导出备份：{result.Files} 个文件，含凭据={includeCredentials}");
        }
        else
        {
            AppDialog.Error(this, "导出失败", result.Message);
        }
    }

    private void Restore(Window owner)
    {
        var ofd = new Microsoft.Win32.OpenFileDialog
        {
            Title = "选择 Maxxing 备份",
            Filter = "Maxxing 备份 (*.zip)|*.zip|所有文件 (*.*)|*.*",
            CheckFileExists = true,
        };
        try
        {
            var desktop = Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);
            if (Directory.Exists(desktop)) ofd.InitialDirectory = desktop;
        }
        catch { }
        if (ofd.ShowDialog(this) != true) return;
        var check = BackupService.Inspect(ofd.FileName);
        if (!check.Ok || check.Manifest == null)
        {
            AppDialog.Error(this, "无法使用此备份", check.Message);
            return;
        }
        var m = check.Manifest;
        string cred = m.IncludesCredentials ? "包含 AI 平台凭据" : "不包含 AI 平台凭据";
        string msg = $"备份时间：{m.CreatedAt:yyyy-MM-dd HH:mm:ss}\n来源版本：{m.Version} · {m.Edition}\n包含文件：{m.Files.Count} 个（{cred}）\n\n" +
                     "恢复会覆盖当前设置、更新记录、桌面布局、使用时长、电量历史等数据；当前数据会先自动备份到数据目录的 backups 文件夹。" +
                     (m.IncludesCredentials ? "\n\n此备份含明文凭据，恢复后将覆盖本机 AI 平台配置。" : "\n\n恢复后不会改动你现有的 AI 平台凭据。");
        if (!AppDialog.Confirm(this, "从备份恢复", msg, "恢复并重启", "取消", DialogTone.Warn)) return;
        var result = BackupService.Restore(ofd.FileName);
        if (result.Ok)
        {
            AppLog.Info($"恢复备份：{result.Files} 个文件");
            AppDialog.Success(this, "恢复完成", $"已恢复 {result.Files} 个文件，应用将重新启动以加载新数据。");
            Action = BackupAction.Restored;
            Close();
        }
        else
        {
            AppDialog.Error(this, "恢复失败", result.Message + "\n\n当前数据没有被覆盖。");
        }
    }

    private static string FormatSize(long bytes)
    {
        if (bytes < 1024) return $"{bytes} B";
        if (bytes < 1024 * 1024) return $"{bytes / 1024.0:0.#} KB";
        return $"{bytes / 1024.0 / 1024.0:0.##} MB";
    }
}