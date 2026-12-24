using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Markup;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Effects;

namespace Maxxing.Dialogs;

/// <summary>提示语气，决定图标与配色。</summary>
public enum DialogTone
{
    Info,
    Success,
    Warn,
    Error,
}

/// <summary>与主界面同一套视觉的提示框，替代系统 MessageBox。</summary>
public static class AppDialog
{
    private static readonly FontFamily UiFont = new("Microsoft YaHei UI, Segoe UI Variable Text, Segoe UI");
    private static readonly FontFamily IconFont = new("Segoe Fluent Icons, Segoe MDL2 Assets");

    private sealed record ToneStyle(string Glyph, Color Accent, Color Soft);

    private static ToneStyle StyleOf(DialogTone tone) => tone switch
    {
        DialogTone.Success => new ToneStyle("\uE930", Color.FromRgb(0x0E, 0x8F, 0x63), Color.FromRgb(0xE2, 0xF6, 0xEE)),
        DialogTone.Warn => new ToneStyle("\uE7BA", Color.FromRgb(0xB8, 0x6E, 0x00), Color.FromRgb(0xFF, 0xF1, 0xD9)),
        DialogTone.Error => new ToneStyle("\uE783", Color.FromRgb(0xC9, 0x3B, 0x48), Color.FromRgb(0xFD, 0xE8, 0xEA)),
        _ => new ToneStyle("\uE946", Color.FromRgb(0x2F, 0x6B, 0xFF), Color.FromRgb(0xE8, 0xF0, 0xFF)),
    };

    public static void Info(Window? owner, string title, string message) =>
        Show(owner, title, message, DialogTone.Info, null, null);

    public static void Success(Window? owner, string title, string message) =>
        Show(owner, title, message, DialogTone.Success, null, null);

    public static void Warn(Window? owner, string title, string message) =>
        Show(owner, title, message, DialogTone.Warn, null, null);

    public static void Error(Window? owner, string title, string message) =>
        Show(owner, title, message, DialogTone.Error, null, null);

    public static bool Confirm(
        Window? owner,
        string title,
        string message,
        string confirmText = "继续",
        string cancelText = "取消",
        DialogTone tone = DialogTone.Warn) =>
        Show(owner, title, message, tone, confirmText, cancelText);

    private static bool Show(
        Window? owner,
        string title,
        string message,
        DialogTone tone,
        string? confirmText,
        string? cancelText)
    {
        var style = StyleOf(tone);
        var accent = new SolidColorBrush(style.Accent);

        var win = new Window
        {
            WindowStyle = WindowStyle.None,
            AllowsTransparency = true,
            Background = Brushes.Transparent,
            ShowInTaskbar = false,
            ResizeMode = ResizeMode.NoResize,
            SizeToContent = SizeToContent.Height,
            Width = 452,
            WindowStartupLocation = owner is null ? WindowStartupLocation.CenterScreen : WindowStartupLocation.CenterOwner,
            Owner = owner,
            FontFamily = UiFont,
            Opacity = 0,
            SnapsToDevicePixels = true,
            UseLayoutRounding = true,
        };

        var shell = new Border
        {
            CornerRadius = UiTokens.RadiusXl,
            Background = new SolidColorBrush(Color.FromArgb(0xFC, 0xFB, 0xFD, 0xFF)),
            BorderBrush = new SolidColorBrush(Color.FromArgb(0x2E, 0x2F, 0x6B, 0xFF)),
            BorderThickness = new Thickness(1),
            Effect = new DropShadowEffect
            {
                BlurRadius = 36,
                ShadowDepth = 8,
                Direction = 270,
                Opacity = 0.20,
                Color = Color.FromRgb(0x12, 0x25, 0x48),
            },
        };
        var slide = new TranslateTransform(0, 10);
        shell.RenderTransform = slide;

        var body = new StackPanel { Margin = new Thickness(26, 24, 26, 22) };

        var head = new Grid();
        head.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        head.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        head.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var mark = new Border
        {
            Width = 40,
            Height = 40,
            CornerRadius = UiTokens.RadiusMd,
            Background = new SolidColorBrush(style.Soft),
            VerticalAlignment = VerticalAlignment.Center,
            Child = new TextBlock
            {
                Text = style.Glyph,
                FontFamily = IconFont,
                FontSize = UiTokens.Title,
                Foreground = accent,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
            },
        };
        head.Children.Add(mark);

        var titleText = new TextBlock
        {
            Text = title,
            FontSize = UiTokens.Title,
            FontWeight = FontWeights.SemiBold,
            Foreground = UiTokens.Rgb(0x17, 0x21, 0x3A),
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(14, 0, 12, 0),
            TextWrapping = TextWrapping.Wrap,
        };
        Grid.SetColumn(titleText, 1);
        head.Children.Add(titleText);

        var close = new Button
        {
            Content = new TextBlock { Text = "\uE711", FontFamily = IconFont, FontSize = UiTokens.Micro },
            Width = 30,
            Height = 30,
            Foreground = UiTokens.Rgb(0x8A, 0x97, 0xB0),
            Cursor = Cursors.Hand,
            ToolTip = "关闭",
            Template = ButtonTemplate("#00FFFFFF", "FillHoverBrush", "FillSubtleBrush"),
            VerticalAlignment = VerticalAlignment.Top,
        };
        close.Click += (_, _) => win.Close();
        Grid.SetColumn(close, 2);
        head.Children.Add(close);

        body.Children.Add(head);

        body.Children.Add(new TextBlock
        {
            Text = message,
            FontSize = UiTokens.Body,
            Foreground = UiTokens.Rgb(0x4E, 0x5D, 0x7A),
            TextWrapping = TextWrapping.Wrap,
            LineHeight = 24,
            Margin = new Thickness(0, 16, 0, 0),
        });

        var actions = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Right,
            Margin = new Thickness(0, 22, 0, 0),
        };

        if (confirmText is null)
        {
            actions.Children.Add(PrimaryButton("知道了", win, true));
        }
        else
        {
            var cancel = new Button
            {
                Content = cancelText ?? "取消",
                FontSize = UiTokens.Body,
                FontWeight = FontWeights.SemiBold,
                Foreground = UiTokens.Rgb(0x43, 0x52, 0x6F),
                Padding = new Thickness(20, 9, 20, 9),
                BorderThickness = new Thickness(0),
                Cursor = Cursors.Hand,
                Template = ButtonTemplate("FillHoverBrush", "FillSubtleBrush", "StrokeBrush"),
                Margin = new Thickness(0, 0, 10, 0),
            };
            cancel.Click += (_, _) => win.Close();
            actions.Children.Add(cancel);
            actions.Children.Add(PrimaryButton(confirmText, win, true));
        }

        body.Children.Add(actions);
        shell.Child = body;

        var root = new Grid { Margin = new Thickness(22) };
        root.Children.Add(shell);
        win.Content = root;

        shell.MouseLeftButtonDown += (_, e) =>
        {
            if (e.ButtonState == MouseButtonState.Pressed)
            {
                try { win.DragMove(); } catch { /* 拖动失败不影响使用 */ }
            }
        };

        win.Loaded += (_, _) =>
        {
            win.BeginAnimation(UIElement.OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(130))
            {
                EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut },
            });
            slide.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(10, 0, TimeSpan.FromMilliseconds(170))
            {
                EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut },
            });
        };
        Motion.AttachCloseFade(win);

        win.PreviewKeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape)
            {
                win.Close();
                e.Handled = true;
            }
            else if (e.Key == Key.Enter && confirmText is not null)
            {
                win.DialogResult = true;
                e.Handled = true;
            }
        };

        return win.ShowDialog() == true;
    }

    /// <summary>
    /// QQ 式首次关闭询问框：让用户选择「最小化到系统托盘」还是「直接退出程序」，并可勾选不再提醒。
    /// 返回 (confirmed, action: "tray"|"exit", dontAskAgain)。
    /// </summary>
    public static (bool Confirmed, string Action, bool DontAskAgain) PromptCloseAction(Window? owner, string currentAction = "tray", System.Action<Window>? previewCallback = null)
    {
        string selectedAction = string.Equals(currentAction, "exit", StringComparison.OrdinalIgnoreCase) ? "exit" : "tray";
        bool confirmed = false;
        bool dontAsk = true;

        var win = new Window
        {
            WindowStyle = WindowStyle.None,
            AllowsTransparency = true,
            Background = Brushes.Transparent,
            ShowInTaskbar = false,
            ResizeMode = ResizeMode.NoResize,
            SizeToContent = SizeToContent.Height,
            Width = 540,
            WindowStartupLocation = owner != null && owner.IsVisible ? WindowStartupLocation.CenterOwner : WindowStartupLocation.CenterScreen,
            Owner = owner != null && owner.IsVisible ? owner : null,
            FontFamily = UiFont,
            Opacity = 0,
            SnapsToDevicePixels = true,
            UseLayoutRounding = true,
        };

        var shell = new Border
        {
            CornerRadius = UiTokens.RadiusXl,
            Background = new SolidColorBrush(Color.FromRgb(0xFB, 0xFD, 0xFF)),
            BorderBrush = new SolidColorBrush(Color.FromArgb(0x2E, 0x2F, 0x6B, 0xFF)),
            BorderThickness = new Thickness(1),
            Effect = new DropShadowEffect { BlurRadius = 36, ShadowDepth = 8, Direction = 270, Opacity = 0.20, Color = Color.FromRgb(0x12, 0x25, 0x48) },
        };
        var slide = new TranslateTransform(0, 10);
        shell.RenderTransform = slide;
        var body = new StackPanel { Margin = new Thickness(28, 24, 28, 24) };

        // 标题栏
        var head = new Grid();
        head.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        head.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        head.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var iconBox = new Border
        {
            Width = 42, Height = 42, CornerRadius = new CornerRadius(12),
            Background = new SolidColorBrush(Color.FromRgb(0xE8, 0xF0, 0xFF)),
                Child = MakeVectorIcon("M5,4 H19 A2,2 0 0 1 21,6 V15 A2,2 0 0 1 19,17 H12 L7,21 V17 H5 A2,2 0 0 1 3,15 V6 A2,2 0 0 1 5,4 Z", Color.FromRgb(0x2F, 0x6B, 0xFF), 23),
        };
        Grid.SetColumn(iconBox, 0);
        head.Children.Add(iconBox);
        var titlePanel = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(14, 0, 0, 0) };
        titlePanel.Children.Add(new TextBlock { Text = "关闭提示", FontSize = 21, FontWeight = FontWeights.Bold, Foreground = UiTokens.Rgb(0x1F, 0x2B, 0x44) });
        titlePanel.Children.Add(new TextBlock { Text = "选择点击右上角 × 时的默认处理方式", FontSize = 13.5, Foreground = UiTokens.Rgb(0x73, 0x81, 0x9E), Margin = new Thickness(0, 3, 0, 0) });
        Grid.SetColumn(titlePanel, 1);
        head.Children.Add(titlePanel);

        var closeX = new Button
        {
            Content = MakeVectorIcon("M5,5 L15,15 M15,5 L5,15", Color.FromRgb(0x73, 0x81, 0x9E), 14), Width = 34, Height = 34,
            Background = Brushes.Transparent, BorderThickness = new Thickness(0), Cursor = Cursors.Hand,
            Foreground = UiTokens.Rgb(0x73, 0x81, 0x9E), Template = ButtonTemplate("Transparent", "FillHoverBrush", "FillSubtleBrush"),
            VerticalAlignment = VerticalAlignment.Top,
        };
        closeX.Click += (_, _) => win.Close();
        Grid.SetColumn(closeX, 2);
        head.Children.Add(closeX);
        body.Children.Add(head);

        // 两张可点击单选卡片
        Border? cardTray = null, cardExit = null;
        TextBlock? dotTray = null, dotExit = null;

        void RefreshSelectionVisual()
        {
            bool isTray = selectedAction == "tray";
            if (cardTray != null)
            {
                cardTray.Background = isTray ? new SolidColorBrush(Color.FromRgb(0xEE, 0xF4, 0xFF)) : Brushes.White;
                cardTray.BorderBrush = isTray ? new SolidColorBrush(Color.FromRgb(0x2F, 0x6B, 0xFF)) : new SolidColorBrush(Color.FromRgb(0xDC, 0xE4, 0xF2));
                cardTray.BorderThickness = new Thickness(isTray ? 2 : 1.4);
            }
            if (cardExit != null)
            {
                cardExit.Background = !isTray ? new SolidColorBrush(Color.FromRgb(0xEE, 0xF4, 0xFF)) : Brushes.White;
                cardExit.BorderBrush = !isTray ? new SolidColorBrush(Color.FromRgb(0x2F, 0x6B, 0xFF)) : new SolidColorBrush(Color.FromRgb(0xDC, 0xE4, 0xF2));
                cardExit.BorderThickness = new Thickness(!isTray ? 2 : 1.4);
            }
            if (dotTray != null)
            {
                dotTray.Text = isTray ? "\uE73A" : "\uE739";
                dotTray.Foreground = isTray ? new SolidColorBrush(Color.FromRgb(0x2F, 0x6B, 0xFF)) : UiTokens.Rgb(0xA8, 0xB2, 0xC8);
            }
            if (dotExit != null)
            {
                dotExit.Text = !isTray ? "\uE73A" : "\uE739";
                dotExit.Foreground = !isTray ? new SolidColorBrush(Color.FromRgb(0x2F, 0x6B, 0xFF)) : UiTokens.Rgb(0xA8, 0xB2, 0xC8);
            }
        }

        Border BuildOptionCard(string action, string glyph, string title, string desc, bool isRecommended, out TextBlock dotOut)
        {
            var cardBorder = new Border
            {
                CornerRadius = new CornerRadius(14),
                Margin = new Thickness(0, 16, 0, 0),
                Padding = new Thickness(18, 16, 18, 16),
                Cursor = Cursors.Hand,
            };
            var grid = new Grid();
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var gIcon = new Border
            {
                Width = 44, Height = 44, CornerRadius = new CornerRadius(12),
                Background = new SolidColorBrush(action == "tray" ? Color.FromRgb(0xE4, 0xF6, 0xEE) : Color.FromRgb(0xFF, 0xF0, 0xE6)),
                Child = MakeVectorIcon(
                    action == "tray"
                        ? "M5,13 L5,19 L19,19 L19,13 M12,4 L12,15 M7.5,10.5 L12,15 L16.5,10.5"
                        : "M12,3 L12,12 M6.8,5.5 A8,8 0 1 0 17.2,5.5",
                    action == "tray" ? Color.FromRgb(0x0E, 0x8F, 0x63) : Color.FromRgb(0xD9, 0x6A, 0x1B), 24),
            };
            Grid.SetColumn(gIcon, 0);
            grid.Children.Add(gIcon);

            var txt = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(14, 0, 10, 0) };
            var tRow = new StackPanel { Orientation = Orientation.Horizontal };
            tRow.Children.Add(new TextBlock { Text = title, FontSize = 16, FontWeight = FontWeights.SemiBold, Foreground = UiTokens.Rgb(0x1F, 0x2B, 0x44), VerticalAlignment = VerticalAlignment.Center });
            if (isRecommended)
            {
                tRow.Children.Add(new Border
                {
                    CornerRadius = new CornerRadius(5), Padding = new Thickness(6, 1, 6, 1), Margin = new Thickness(8, 0, 0, 0),
                    Background = new SolidColorBrush(Color.FromRgb(0xE4, 0xF6, 0xEE)), VerticalAlignment = VerticalAlignment.Center,
                    Child = new TextBlock { Text = "推荐", FontSize = 11, FontWeight = FontWeights.SemiBold, Foreground = UiTokens.Rgb(0x0E, 0x8F, 0x63) },
                });
            }
            txt.Children.Add(tRow);
            txt.Children.Add(new TextBlock { Text = desc, FontSize = 12.5, Foreground = UiTokens.Rgb(0x6B, 0x7A, 0x96), TextWrapping = TextWrapping.Wrap, LineHeight = 19, Margin = new Thickness(0, 5, 0, 0) });
            Grid.SetColumn(txt, 1);
            grid.Children.Add(txt);

            var dot = new TextBlock { FontFamily = IconFont, FontSize = 20, VerticalAlignment = VerticalAlignment.Center };
            dotOut = dot;
            Grid.SetColumn(dot, 2);
            grid.Children.Add(dot);

            cardBorder.Child = grid;
            cardBorder.MouseLeftButtonUp += (_, _) => { selectedAction = action; RefreshSelectionVisual(); };
            return cardBorder;
        }

        cardTray = BuildOptionCard("tray", "\uE7F4", "最小化到系统托盘", "不退出程序，继续在后台提供外设电量、AI 额度与桌面恢复服务，点击托盘图标随时唤回。", true, out dotTray);
        cardExit = BuildOptionCard("exit", "\uE8BB", "直接退出程序", "完全关闭 Maxxing 所有窗口与后台服务，释放运行内存与资源。", false, out dotExit);
        body.Children.Add(cardTray);
        body.Children.Add(cardExit);
        RefreshSelectionVisual();

        var chk = new CheckBox
        {
            Content = new TextBlock
            {
                Text = "不再提醒，记住我的选择（可在「设置 → 关闭按钮行为」中修改）",
                FontSize = 13.5, Foreground = UiTokens.Rgb(0x43, 0x52, 0x6E),
                TextWrapping = TextWrapping.Wrap, LineHeight = 20,
            },
            IsChecked = dontAsk, Margin = new Thickness(4, 18, 0, 0),
            HorizontalAlignment = HorizontalAlignment.Stretch,
            VerticalContentAlignment = VerticalAlignment.Center,
        };
        body.Children.Add(chk);

        var actions = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 22, 0, 0) };
        var cancel = new Button
        {
            Content = "取消（留在当前界面）",
            FontSize = 14, FontWeight = FontWeights.SemiBold,
            Foreground = UiTokens.Rgb(0x43, 0x52, 0x6F),
            Padding = new Thickness(18, 9, 18, 9),
            BorderThickness = new Thickness(0), Cursor = Cursors.Hand,
            Template = ButtonTemplate("FillHoverBrush", "FillSubtleBrush", "StrokeBrush"),
            Margin = new Thickness(0, 0, 12, 0),
        };
        cancel.Click += (_, _) => { confirmed = false; win.Close(); };
        var okBtn = new Button { Content = "确定", FontSize = 15, FontWeight = FontWeights.SemiBold, Foreground = Brushes.White, BorderThickness = new Thickness(0), Cursor = Cursors.Hand, Template = ButtonTemplate("BrandBrush", "BrandHoverBrush", "BrandPressedBrush") };
        okBtn.Padding = new Thickness(28, 10, 28, 10);
        okBtn.FontSize = 15;
        okBtn.Click += (_, _) =>
        {
            confirmed = true;
            dontAsk = chk.IsChecked == true;
            win.DialogResult = true;
        };
        actions.Children.Add(cancel);
        actions.Children.Add(okBtn);
        body.Children.Add(actions);

        shell.Child = body;
        var root = new Grid { Margin = new Thickness(22) };
        root.Children.Add(shell);
        win.Content = root;

        shell.MouseLeftButtonDown += (_, e) =>
        {
            if (e.ButtonState == MouseButtonState.Pressed)
            {
                try { win.DragMove(); } catch { }
            }
        };
        win.Loaded += (_, _) =>
        {
            win.BeginAnimation(UIElement.OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(130)) { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut } });
            slide.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(10, 0, TimeSpan.FromMilliseconds(170)) { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut } });
        };
        Motion.AttachCloseFade(win);
        win.PreviewKeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape) { confirmed = false; win.Close(); e.Handled = true; }
            else if (e.Key == Key.Enter) { confirmed = true; dontAsk = chk.IsChecked == true; win.DialogResult = true; e.Handled = true; }
        };

        if (previewCallback != null)
        {
            // UI 测试离线预览：不进入模态循环，交由测试代码在屏幕外截图后关闭
            win.Opacity = 1;
            slide.Y = 0;
            previewCallback(win);
            return (false, selectedAction, dontAsk);
        }
        bool ok = win.ShowDialog() == true;
        return (ok && confirmed, selectedAction == "exit" ? "exit" : "tray", dontAsk);
    }
    private static System.Windows.Shapes.Path MakeVectorIcon(string pathData, Color color, double size)
    {
        return new System.Windows.Shapes.Path
        {
            Data = Geometry.Parse(pathData),
            Stroke = new SolidColorBrush(color),
            StrokeThickness = 2.1,
            StrokeLineJoin = PenLineJoin.Round,
            StrokeStartLineCap = PenLineCap.Round,
            StrokeEndLineCap = PenLineCap.Round,
            Width = size,
            Height = size,
            Stretch = Stretch.Uniform,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
        };
    }

    private static Button PrimaryButton(string text, Window win, bool result)
    {
        var button = new Button
        {
            Content = text,
            FontSize = UiTokens.Body,
            FontWeight = FontWeights.SemiBold,
            Foreground = Brushes.White,
            Padding = new Thickness(20, 9, 20, 9),
            BorderThickness = new Thickness(0),
            Cursor = Cursors.Hand,
            Template = ButtonTemplate("BrandBrush", "BrandHoverBrush", "BrandPressedBrush"),
        };
        button.Click += (_, _) =>
        {
            if (result) win.DialogResult = true;
            else win.Close();
        };
        return button;
    }

    private static ControlTemplate ButtonTemplate(string background, string hover, string pressed)
    {
        // 参数既可以是色值字面量（#RRGGBB），也可以是 App.xaml 的 Token 键
        static string Resolve(string value) => value.StartsWith("#") ? value : $"{{DynamicResource {value}}}";
        var xaml = $$"""
            <ControlTemplate xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation" xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml" TargetType="Button">
              <Border x:Name="bd" CornerRadius="11" Background="{{Resolve(background)}}" Padding="{TemplateBinding Padding}">
                <ContentPresenter HorizontalAlignment="Center" VerticalAlignment="Center"/>
              </Border>
              <ControlTemplate.Triggers>
                <Trigger Property="IsMouseOver" Value="True">
                  <Setter TargetName="bd" Property="Background" Value="{{Resolve(hover)}}"/>
                </Trigger>
                <Trigger Property="IsPressed" Value="True">
                  <Setter TargetName="bd" Property="Background" Value="{{Resolve(pressed)}}"/>
                </Trigger>
              </ControlTemplate.Triggers>
            </ControlTemplate>
            """;
        return (ControlTemplate)XamlReader.Parse(xaml);
    }
}