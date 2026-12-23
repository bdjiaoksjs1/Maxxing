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
