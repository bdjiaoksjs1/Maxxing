using System;
using System.Diagnostics;
using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Effects;
using Maxxing.Services;

namespace Maxxing.Dialogs;

public enum BackupAction
{
    None,
    Restored,
}

/// <summary>设置与数据的一键导出 / 恢复。默认不含 AI 密钥；含凭据时必须用备份口令加密；恢复前自动备份当前数据。</summary>
public sealed class BackupDialog : Window
{
    private static readonly FontFamily UiFont = new("Microsoft YaHei UI, Segoe UI Variable Text, Segoe UI");
    private static readonly FontFamily IconFont = new("Segoe Fluent Icons, Segoe MDL2 Assets");

    private sealed class LastBackupMeta
    {
        public DateTime At { get; set; }
        public string Path { get; set; } = "";
    }

    private static string MetaPath => System.IO.Path.Combine(Storage.DataDir, "last-backup.json");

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
            CornerRadius = UiTokens.RadiusXl,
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
            Text = "备份与恢复", FontSize = UiTokens.Title, FontWeight = FontWeights.SemiBold,
            Foreground = UiTokens.Rgb(0x17, 0x21, 0x3A),
        });
        titleStack.Children.Add(new TextBlock
        {
            Text = "把设置与本机数据打包成 zip，换电脑或重装前可一键带回",
            FontSize = UiTokens.Micro, Foreground = UiTokens.Rgb(0x8A, 0x97, 0xAD),
            Margin = new Thickness(0, 4, 0, 0),
        });
        Grid.SetColumn(titleStack, 0);
        head.Children.Add(titleStack);

        var btnClose = new Button
        {
            Content = "\uE711", FontFamily = IconFont, FontSize = UiTokens.Caption, Width = 30, Height = 30,
            Background = Brushes.Transparent, BorderThickness = new Thickness(0),
            Foreground = UiTokens.Rgb(0x6F, 0x7E, 0x99),
            Cursor = Cursors.Hand, VerticalAlignment = VerticalAlignment.Top, ToolTip = "关闭",
        };
        btnClose.Click += (_, _) => Close();
        Grid.SetColumn(btnClose, 1);
        head.Children.Add(btnClose);
        body.Children.Add(head);

        body.Children.Add(new Border
        {
            Margin = new Thickness(0, 16, 0, 0), CornerRadius = UiTokens.RadiusMd,
            Background = UiTokens.Rgb(0xF1, 0xF5, 0xFD),
            BorderBrush = UiTokens.Rgb(0xDC, 0xE6, 0xF8), BorderThickness = new Thickness(1),
            Padding = new Thickness(14, 11, 14, 11),
            Child = new TextBlock
            {
                Text = "备份内容：外观与功能设置、更新记录、桌面布局、使用时长、电量历史（含充电记录）。恢复时会覆盖这些数据，并先自动把当前数据存到数据目录的 backups 文件夹。",
                FontSize = UiTokens.Caption, Foreground = UiTokens.Rgb(0x45, 0x55, 0x7A),
                TextWrapping = TextWrapping.Wrap, LineHeight = 21,
            },
        });

        var chkCreds = new CheckBox
        {
            Content = "包含 AI 平台凭据（用备份口令加密，迁移到自己电脑时勾选）",
            Margin = new Thickness(4, 16, 0, 0), FontSize = UiTokens.Caption,
            Foreground = UiTokens.Rgb(0x3F, 0x4E, 0x6B),
            ToolTip = "不勾选时：备份不含任何 API Key / 令牌。勾选后需设置备份口令，恢复时必须输入同一口令才能解出凭据。",
        };
        body.Children.Add(chkCreds);
        body.Children.Add(new TextBlock
        {
            Text = "不勾选时备份不含任何 API Key / 令牌，可放心分享；勾选后凭据会用你设置的口令加密，忘记口令将无法恢复，请自行记牢。",
            FontSize = UiTokens.Micro, Foreground = UiTokens.Rgb(0x8A, 0x97, 0xAD),
            Margin = new Thickness(26, 6, 0, 0), TextWrapping = TextWrapping.Wrap, LineHeight = 18,
        });

        // P2-7：上次备份时间 + 打开备份文件夹
        var lastText = new TextBlock
        {
            FontSize = UiTokens.Caption, Foreground = UiTokens.Rgb(0x6B, 0x7C, 0x99),
            Margin = new Thickness(4, 14, 0, 0), TextWrapping = TextWrapping.Wrap,
        };
        var meta = ReadMeta();
        if (meta != null)
        {
            string where = File.Exists(meta.Path) ? meta.Path : System.IO.Path.GetDirectoryName(meta.Path) ?? "";
            lastText.Text = $"上次导出备份：{meta.At:yyyy-MM-dd HH:mm}　·　{where}";
        }
        else
        {
            lastText.Text = "上次导出备份：还没有导出过";
        }
        body.Children.Add(lastText);

        var folderRow = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 8, 0, 0) };
        var btnOpenRecent = MakeLink("打开最近备份位置");
        btnOpenRecent.IsEnabled = meta != null && !string.IsNullOrEmpty(meta.Path);
        btnOpenRecent.Click += (_, _) =>
        {
            try
            {
                if (meta != null && File.Exists(meta.Path)) Process.Start(new ProcessStartInfo("explorer.exe", $"/select,\"{meta.Path}\"") { UseShellExecute = true });
                else if (meta != null && Directory.Exists(System.IO.Path.GetDirectoryName(meta.Path))) Process.Start(new ProcessStartInfo("explorer.exe", $"\"{System.IO.Path.GetDirectoryName(meta.Path)}\"") { UseShellExecute = true });
            }
            catch (Exception ex) { AppLog.Warn("打开备份位置失败", ex); }
        };
        folderRow.Children.Add(btnOpenRecent);
        var btnOpenBackups = MakeLink("打开恢复前备份文件夹");
        btnOpenBackups.Margin = new Thickness(6, 0, 0, 0);
        btnOpenBackups.Click += (_, _) =>
        {
            try
            {
                var dir = System.IO.Path.Combine(Storage.DataDir, "backups");
                Directory.CreateDirectory(dir);
                Process.Start(new ProcessStartInfo("explorer.exe", $"\"{dir}\"") { UseShellExecute = true });
            }
            catch (Exception ex) { AppLog.Warn("打开 backups 文件夹失败", ex); }
        };
        folderRow.Children.Add(btnOpenBackups);
        body.Children.Add(folderRow);

        var actions = new Grid { Margin = new Thickness(0, 18, 0, 0) };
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
        Motion.AttachCloseFade(this);
    }

    private static Button MakeLink(string text)
    {
        return new Button
        {
            Content = text, FontSize = UiTokens.Caption, Foreground = UiTokens.Rgb(0x2F, 0x6B, 0xFF),
            Background = Brushes.Transparent, BorderThickness = new Thickness(0), Padding = new Thickness(4, 2, 4, 2), Cursor = Cursors.Hand,
        };
    }

    private static LastBackupMeta? ReadMeta()
    {
        try
        {
            if (File.Exists(MetaPath)) return JsonSerializer.Deserialize<LastBackupMeta>(File.ReadAllText(MetaPath));
        }
        catch { }
        return null;
    }

    private static void WriteMeta(string path)
    {
        try
        {
            Directory.CreateDirectory(Storage.DataDir);
            File.WriteAllText(MetaPath, JsonSerializer.Serialize(new LastBackupMeta { At = DateTime.Now, Path = path }));
        }
        catch { }
    }

    private void Export(Window owner, bool includeCredentials)
    {
        string? password = null;
        if (includeCredentials)
        {
            var prompt = new PasswordPromptDialog(this, "设置备份口令",
                "你将导出包含 AI 平台凭据的备份。请设置一个至少 6 位的备份口令，凭据会用这个口令加密后放进 zip；以后恢复这份备份时必须输入同一口令。口令不会保存在任何地方。",
                requireConfirm: true, okText: "继续导出") { Owner = this };
            if (prompt.ShowDialog() != true) return;
            password = prompt.Password;
        }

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
            var last = ReadMeta();
            var lastDir = last != null ? System.IO.Path.GetDirectoryName(last.Path) : null;
            if (!string.IsNullOrEmpty(lastDir) && Directory.Exists(lastDir)) sfd.InitialDirectory = lastDir;
            else
            {
                var desktop = Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);
                if (Directory.Exists(desktop)) sfd.InitialDirectory = desktop;
            }
        }
        catch { }
        if (sfd.ShowDialog(this) != true) return;
        var result = BackupService.Export(sfd.FileName, includeCredentials, credentialPassword: password);
        if (result.Ok)
        {
            WriteMeta(sfd.FileName);
            string extra = includeCredentials
                ? "\n此备份包含用你口令加密的 API 凭据，恢复时必须输入同一口令；请妥善保管备份文件和口令。"
                : "\n此备份不包含 API 密钥，可放心分享。";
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
            var last = ReadMeta();
            var lastDir = last != null ? System.IO.Path.GetDirectoryName(last.Path) : null;
            if (!string.IsNullOrEmpty(lastDir) && Directory.Exists(lastDir)) ofd.InitialDirectory = lastDir;
            else
            {
                var desktop = Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);
                if (Directory.Exists(desktop)) ofd.InitialDirectory = desktop;
            }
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
        bool encCred = m.IncludesCredentials && m.CredentialsEncrypted;
        string cred = encCred ? "包含 AI 平台凭据（已用备份口令加密）" : (m.IncludesCredentials ? "包含 AI 平台凭据（旧版备份）" : "不包含 AI 平台凭据");
        string msg = $"备份时间：{m.CreatedAt:yyyy-MM-dd HH:mm:ss}\n来源版本：{m.Version} · {m.Edition}\n包含文件：{m.Files.Count} 个（{cred}）\n\n" +
                     "恢复会覆盖当前设置、更新记录、桌面布局、使用时长、电量历史等数据；当前数据会先自动备份到数据目录的 backups 文件夹。" +
                     (m.IncludesCredentials ? "\n\n此备份含 AI 平台凭据，恢复后将覆盖本机 AI 平台配置。" : "\n\n恢复后不会改动你现有的 AI 平台凭据。");
        if (!AppDialog.Confirm(this, "从备份恢复", msg, "恢复并重启", "取消", DialogTone.Warn)) return;

        string? password = null;
        if (encCred)
        {
            var prompt = new PasswordPromptDialog(this, "输入备份口令",
                "这份备份包含用口令加密的 AI 平台凭据。请输入导出这份备份时设置的备份口令；口令不对不会覆盖当前数据。",
                requireConfirm: false, okText: "解密并恢复") { Owner = this };
            if (prompt.ShowDialog() != true) return;
            password = prompt.Password;
        }

        var result = BackupService.Restore(ofd.FileName, credentialPassword: password);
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
