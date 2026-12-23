using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Effects;
using Maxxing.Services;

namespace Maxxing.Dialogs;

public enum ProviderConfigAction
{
    None,
    Saved,
    Cleared,
}

/// <summary>点击 AI 额度平台后弹出的配置窗口：填写 API Key / 令牌 / 数据目录，或把平台标记为已配置。</summary>
public sealed class ProviderConfigDialog : Window
{
    private static readonly FontFamily UiFont = new("Microsoft YaHei UI, Segoe UI Variable Text, Segoe UI");
    private static readonly FontFamily IconFont = new("Segoe Fluent Icons, Segoe MDL2 Assets");

    private readonly ProviderConfigGuide _guide;
    private TextBox? _txtKey;
    private TextBox? _txtKeyPlain;
    private PasswordBox? _pwdKey;
    private bool _keyVisible;
    private TextBox? _txtExtra;
    private TextBlock? _txtError;

    public ProviderConfigAction Action { get; private set; } = ProviderConfigAction.None;
    public ProviderConfig? SavedConfig { get; private set; }

    public ProviderConfigDialog(Window owner, ProviderConfigGuide guide)
    {
        _guide = guide;
        var existing = AiQuotaConfig.Get(guide.Id);

        WindowStyle = WindowStyle.None;
        AllowsTransparency = true;
        Background = Brushes.Transparent;
        ShowInTaskbar = false;
        ResizeMode = ResizeMode.NoResize;
        SizeToContent = SizeToContent.Height;
        Width = 560;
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

        // 标题栏
        var head = new Grid();
        head.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        head.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        head.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        head.MouseLeftButtonDown += (_, e) =>
        {
            if (e.ButtonState == MouseButtonState.Pressed) { try { DragMove(); } catch { } }
        };

        var iconBox = new Border
        {
            Width = 42, Height = 42, CornerRadius = UiTokens.RadiusMd,
            Background = UiTokens.Rgb(0xEE, 0xF3, 0xFF),
            VerticalAlignment = VerticalAlignment.Center,
            Child = ProviderLogos.Create(guide.Id, 28),
        };
        Grid.SetColumn(iconBox, 0);
        head.Children.Add(iconBox);

        var titleStack = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(12, 0, 10, 0) };
        titleStack.Children.Add(new TextBlock
        {
            Text = "配置 " + guide.Name, FontSize = UiTokens.Title, FontWeight = FontWeights.SemiBold,
            Foreground = UiTokens.Rgb(0x17, 0x21, 0x3A),
        });
        titleStack.Children.Add(new TextBlock
        {
            Text = guide.IsNoteOnly ? "备注只保存在本机，不上传、不随安装包分发" : "凭据用 Windows 账户加密（DPAPI）后只保存在本机，不会上传或随安装包分发", FontSize = UiTokens.Micro,
            Foreground = UiTokens.Rgb(0x8A, 0x97, 0xAD), Margin = new Thickness(0, 3, 0, 0),
        });
        Grid.SetColumn(titleStack, 1);
        head.Children.Add(titleStack);

        var btnClose = new Button
        {
            Content = "\uE711", FontFamily = IconFont, FontSize = UiTokens.Caption, Width = 30, Height = 30,
            Background = Brushes.Transparent, BorderThickness = new Thickness(0), Foreground = UiTokens.Rgb(0x6F, 0x7E, 0x99),
            Cursor = Cursors.Hand, VerticalAlignment = VerticalAlignment.Top, ToolTip = "关闭",
        };
        btnClose.Click += (_, _) => { Action = ProviderConfigAction.None; Close(); };
        Grid.SetColumn(btnClose, 2);
        head.Children.Add(btnClose);
        body.Children.Add(head);

        // 说明
        if (guide.Guide.Length > 0)
        {
            body.Children.Add(new Border
            {
                Margin = new Thickness(0, 16, 0, 0), CornerRadius = UiTokens.RadiusMd,
                Background = UiTokens.Rgb(0xF1, 0xF5, 0xFD),
                BorderBrush = UiTokens.Rgb(0xDC, 0xE6, 0xF8), BorderThickness = new Thickness(1),
                Padding = new Thickness(13, 10, 13, 10),
                Child = new TextBlock
                {
                    Text = guide.Guide, FontSize = UiTokens.Caption, Foreground = UiTokens.Rgb(0x45, 0x55, 0x7A),
                    TextWrapping = TextWrapping.Wrap, LineHeight = 20,
                },
            });
        }

        // 能力说明：明确告诉用户保存后会发生什么，避免“输入 Key 却只是标记已配置”的误导。
        var cap = CapabilityInfo(guide);
        if (cap.Text.Length > 0)
        {
            body.Children.Add(new Border
            {
                Margin = new Thickness(0, 8, 0, 0), CornerRadius = UiTokens.RadiusMd,
                Background = new SolidColorBrush(cap.NoteOnly ? Color.FromRgb(0xFF, 0xF6, 0xE5) : Color.FromRgb(0xEC, 0xF8, 0xF2)),
                BorderBrush = new SolidColorBrush(cap.NoteOnly ? Color.FromRgb(0xF0, 0xD9, 0xA8) : Color.FromRgb(0xC5, 0xE7, 0xD5)),
                BorderThickness = new Thickness(1), Padding = new Thickness(12, 8, 12, 8),
                Child = new TextBlock
                {
                    Text = cap.Text, FontSize = UiTokens.Caption, Foreground = new SolidColorBrush(cap.NoteOnly ? Color.FromRgb(0x8A, 0x5A, 0x12) : Color.FromRgb(0x1B, 0x6B, 0x48)),
                    TextWrapping = TextWrapping.Wrap, LineHeight = 18,
                },
            });
        }

        // 字段
        var fields = new StackPanel { Margin = new Thickness(0, 14, 0, 0) };
        if (guide.ShowKey)
        {
            if (guide.Kind is "token" or "apikey" or "ark")
                AddSecretField(fields, guide.KeyLabel, guide.KeyPlaceholder, existing?.ApiKey ?? "");
            else
                _txtKey = AddField(fields, guide.KeyLabel, guide.KeyPlaceholder, existing?.ApiKey ?? "", passwordLike: false);
        }
        if (guide.ShowExtra)
        {
            _txtExtra = AddField(fields, guide.ExtraLabel, guide.ExtraPlaceholder, existing?.Extra ?? "", passwordLike: false);
            if (guide.IsLocalData) AddBrowseFolderButton(fields, _txtExtra);
        }
        body.Children.Add(fields);

        if (guide.ConsoleUrl.Length > 0)
        {
            var btnConsole = new Button
            {
                Content = guide.ConsoleLabel + "  ↗", HorizontalAlignment = HorizontalAlignment.Left,
                Margin = new Thickness(0, 10, 0, 0), Padding = new Thickness(12, 6, 12, 6), FontSize = UiTokens.Caption,
            };
            if (Application.Current?.TryFindResource("SmallGhostButton") is Style ghost) btnConsole.Style = ghost;
            btnConsole.Click += (_, _) =>
            {
                try { Process.Start(new ProcessStartInfo(guide.ConsoleUrl) { UseShellExecute = true }); } catch { }
            };
            body.Children.Add(btnConsole);
        }

        _txtError = new TextBlock
        {
            Foreground = UiTokens.Rgb(0xC9, 0x3B, 0x48), FontSize = UiTokens.Caption,
            Margin = new Thickness(2, 10, 0, 0), TextWrapping = TextWrapping.Wrap, Visibility = Visibility.Collapsed,
        };
        body.Children.Add(_txtError);

        // 底部按钮
        var footer = new Grid { Margin = new Thickness(0, 18, 0, 0) };
        footer.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        footer.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        footer.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        footer.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var btnClear = new Button { Content = "清除配置", Padding = new Thickness(14, 8, 14, 8), Margin = new Thickness(0, 0, 0, 0) };
        if (Application.Current?.TryFindResource("SmallGhostButton") is Style ghost2) btnClear.Style = ghost2;
        btnClear.Visibility = existing != null ? Visibility.Visible : Visibility.Collapsed;
        btnClear.Click += (_, _) =>
        {
            if (AiQuotaConfig.Get(guide.Id) != null &&
                !AppDialog.Confirm(this, "清除已保存的配置？",
                    $"将删除本机保存的「{guide.Name}」密钥 / 令牌，之后刷新不再读取该平台。", "清除配置", "取消", DialogTone.Warn))
                return;
            AiQuotaConfig.Remove(guide.Id);
            Action = ProviderConfigAction.Cleared;
            Close();
        };
        Grid.SetColumn(btnClear, 0);
        footer.Children.Add(btnClear);

        var btnCancel = new Button { Content = "取消", Padding = new Thickness(16, 8, 16, 8), IsCancel = true };
        if (Application.Current?.TryFindResource("SmallGhostButton") is Style ghost3) btnCancel.Style = ghost3;
        btnCancel.Click += (_, _) => { Action = ProviderConfigAction.None; Close(); };
        Grid.SetColumn(btnCancel, 2);
        footer.Children.Add(btnCancel);

        var btnSave = new Button
        {
            Content = guide.IsNoteOnly ? "保存记录" : (AiQuotaService.HasLiveFetch(guide.Id) ? "保存并检测" : "保存并读取"),
            Padding = new Thickness(18, 8, 18, 8), Margin = new Thickness(10, 0, 0, 0), IsDefault = true,
        };
        if (Application.Current?.TryFindResource("PrimaryButton") is Style primary) btnSave.Style = primary;
        btnSave.Click += (_, _) => Save();
        Grid.SetColumn(btnSave, 3);
        footer.Children.Add(btnSave);
        body.Children.Add(footer);

        Content = shell;
        Loaded += (_, _) =>
        {
            BeginAnimation(OpacityProperty, new System.Windows.Media.Animation.DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(160)));
            slide.BeginAnimation(TranslateTransform.YProperty, new System.Windows.Media.Animation.DoubleAnimation(10, 0, TimeSpan.FromMilliseconds(180)));
            if (_pwdKey != null) Keyboard.Focus(_pwdKey);
            else if (_txtKeyPlain != null) Keyboard.Focus(_txtKeyPlain);
            else if (_txtKey != null) Keyboard.Focus(_txtKey);
            else if (_txtExtra != null) Keyboard.Focus(_txtExtra);
        };
        Motion.AttachCloseFade(this);
    }

    private static (string Text, bool NoteOnly) CapabilityInfo(ProviderConfigGuide guide)
    {
        if (guide.IsNoteOnly)
            return ("该平台没有公开的个人额度查询接口：这里只保存备注并标记为已配置，不会联网检测，也不会上传任何内容。", true);
        if (guide.Id == "deepseek")
        {
            if (AiQuotaService.HasLiveFetch(guide.Id))
                return ("填写 API Key 后点击「保存并检测」会立即调用 DeepSeek 官方余额接口；只填目录则读取本机 DeepSeek Harness 缓存。两项都留空不会保存。", false);
        }
        if (AiQuotaService.HasLiveFetch(guide.Id))
            return ("保存后会立即用你填写的凭据联网检测；成功会显示实时额度/余额，凭据无效或接口不可用会直接显示具体原因。", false);
        return ("保存后会从本机读取数据；如果本机还没有安装或登录对应程序，请先完成安装和登录。", false);
    }

    private bool KeyVisible => _pwdKey != null && _keyVisible;

    private string CurrentKeyValue()
    {
        if (_pwdKey == null) return (_txtKey?.Text ?? "").Trim();
        return (_keyVisible ? (_txtKeyPlain?.Text ?? "") : _pwdKey.Password).Trim();
    }

    private void AddSecretField(StackPanel parent, string label, string placeholder, string value)
    {
        parent.Children.Add(new TextBlock
        {
            Text = label, FontSize = UiTokens.Caption, FontWeight = FontWeights.SemiBold,
            Foreground = UiTokens.Rgb(0x3F, 0x4E, 0x6B), Margin = new Thickness(2, 0, 0, 6),
        });
        var grid = new Grid();
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var mono = new FontFamily("Consolas, Cascadia Mono, Microsoft YaHei UI");
        _pwdKey = new PasswordBox
        {
            Password = value, FontSize = UiTokens.Body, Padding = new Thickness(11, 9, 11, 9), Height = 40, MaxLength = 2048,
            FontFamily = mono,
            Background = Brushes.White, Foreground = UiTokens.Rgb(0x17, 0x21, 0x3A),
            BorderBrush = UiTokens.Rgb(0xC9, 0xD5, 0xEA), BorderThickness = new Thickness(1),
            VerticalContentAlignment = VerticalAlignment.Center, ToolTip = placeholder,
        };
        _txtKeyPlain = new TextBox
        {
            Text = value, FontSize = UiTokens.Body, Padding = new Thickness(11, 9, 11, 9), Height = 40, MaxLength = 2048,
            FontFamily = mono,
            Background = Brushes.White, Foreground = UiTokens.Rgb(0x17, 0x21, 0x3A),
            BorderBrush = UiTokens.Rgb(0xC9, 0xD5, 0xEA), BorderThickness = new Thickness(1),
            VerticalContentAlignment = VerticalAlignment.Center, ToolTip = placeholder,
            Visibility = Visibility.Collapsed,
        };
        var toggle = new Button
        {
            Content = "显示", MinWidth = 54, Height = 40, Margin = new Thickness(8, 0, 0, 0),
            FontSize = UiTokens.Caption, Cursor = Cursors.Hand, ToolTip = "显示或隐藏输入内容",
        };
        if (Application.Current?.TryFindResource("SmallGhostButton") is Style ghost) toggle.Style = ghost;
        toggle.Click += (_, _) =>
        {
            if (!_keyVisible)
            {
                _txtKeyPlain.Text = _pwdKey.Password;
                _pwdKey.Visibility = Visibility.Collapsed;
                _txtKeyPlain.Visibility = Visibility.Visible;
                _keyVisible = true;
                toggle.Content = "隐藏";
                Keyboard.Focus(_txtKeyPlain);
                _txtKeyPlain.CaretIndex = _txtKeyPlain.Text.Length;
            }
            else
            {
                _pwdKey.Password = _txtKeyPlain.Text;
                _txtKeyPlain.Visibility = Visibility.Collapsed;
                _pwdKey.Visibility = Visibility.Visible;
                _keyVisible = false;
                toggle.Content = "显示";
                Keyboard.Focus(_pwdKey);
            }
        };
        Grid.SetColumn(_pwdKey, 0);
        Grid.SetColumn(_txtKeyPlain, 0);
        Grid.SetColumn(toggle, 1);
        grid.Children.Add(_pwdKey);
        grid.Children.Add(_txtKeyPlain);
        grid.Children.Add(toggle);
        parent.Children.Add(grid);
    }

    private static TextBox AddField(StackPanel parent, string label, string placeholder, string value, bool passwordLike)
    {
        parent.Children.Add(new TextBlock
        {
            Text = label, FontSize = UiTokens.Caption, FontWeight = FontWeights.SemiBold,
            Foreground = UiTokens.Rgb(0x3F, 0x4E, 0x6B), Margin = new Thickness(2, 0, 0, 6),
        });
        var tb = new TextBox
        {
            Text = value, FontSize = UiTokens.Body, Padding = new Thickness(11, 9, 11, 9), Height = 40,
            Background = Brushes.White, Foreground = UiTokens.Rgb(0x17, 0x21, 0x3A),
            BorderBrush = UiTokens.Rgb(0xC9, 0xD5, 0xEA), BorderThickness = new Thickness(1),
            VerticalContentAlignment = VerticalAlignment.Center, MaxLength = 2048,
            ToolTip = placeholder,
        };
        if (passwordLike) tb.FontFamily = new FontFamily("Consolas, Cascadia Mono, Microsoft YaHei UI");
        parent.Children.Add(tb);
        return tb;
    }

    private static void AddBrowseFolderButton(StackPanel parent, TextBox target)
    {
        var btn = new Button { Content = "选择文件夹…", HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 7, 0, 0), Padding = new Thickness(11, 5, 11, 5), FontSize = UiTokens.Caption };
        if (Application.Current?.TryFindResource("SmallGhostButton") is Style ghost) btn.Style = ghost;
        btn.Click += (_, _) =>
        {
            try
            {
                var dlg = new Microsoft.Win32.OpenFolderDialog { Title = "选择数据目录", Multiselect = false };
                if (dlg.ShowDialog() == true) target.Text = dlg.FolderName;
            }
            catch { }
        };
        parent.Children.Add(btn);
    }

    private void ShowError(string text)
    {
        if (_txtError == null) return;
        _txtError.Text = text;
        _txtError.Visibility = Visibility.Visible;
    }

    private void Save()
    {
        string key = CurrentKeyValue();
        string extra = (_txtExtra?.Text ?? "").Trim();
        bool empty = key.Length == 0 && extra.Length == 0;
        bool existing = AiQuotaConfig.Get(_guide.Id) != null;
        bool requiresInput = _guide.Kind is "apikey" or "ark" or "local_data" or "deepseek";
        if (empty && _guide.Kind != "presence")
        {
            // 已有配置却被留空保存：先确认，避免误把已保存的密钥清掉（取消后保留原配置，弹窗不关）。
            if (existing)
            {
                bool ok = AppDialog.Confirm(this, "清除已保存的配置？",
                    $"「{_guide.Name}」的密钥 / 令牌目前留空。继续保存会清除本机已保存的配置，下次刷新将不再读取该平台。",
                    "清除配置", "返回修改", DialogTone.Warn);
                if (!ok) return;
                AiQuotaConfig.Remove(_guide.Id);
                Action = ProviderConfigAction.Cleared;
                SavedConfig = null;
                AppLog.Info($"AI 额度：用户确认清除了「{_guide.Name}」的配置");
                Close();
                return;
            }
            if (requiresInput)
            {
                ShowError(_guide.Kind == "local_data" ? "请填写或选择数据目录，或点击取消。"
                    : _guide.Kind == "deepseek" ? "请填写 DeepSeek API Key 或选择数据目录，或点击取消。"
                    : "请填写 API Key，或点击取消。");
                return;
            }
        }
        if (_guide.Kind is "apikey" or "ark" && key.Length == 0)
        {
            ShowError("请填写 API Key，或点击取消。");
            return;
        }
        if (_guide.ExtraRequired && extra.Length == 0)
        {
            ShowError("请填写 " + _guide.ExtraLabel + "，或点击取消。");
            return;
        }
        var cfg = new ProviderConfig { Id = _guide.Id, ApiKey = key, Extra = extra };
        try
        {
            AiQuotaConfig.Save(cfg);
        }
        catch (Exception ex)
        {
            AppLog.Error("保存 AI 平台配置失败", ex);
            ShowError("保存失败：无法用当前 Windows 账户加密凭据（" + ex.Message + "）。配置没有被改动。");
            return;
        }
        SavedConfig = cfg;
        Action = ProviderConfigAction.Saved;
        Close();
    }
}
