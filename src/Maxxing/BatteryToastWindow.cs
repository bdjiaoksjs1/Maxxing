using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;

namespace Maxxing;

/// <summary>电量提醒的右下角小卡片：低电、充满、充电上限、续航偏短。不抢焦点，12 秒后自动收起。</summary>
public sealed class BatteryToastWindow : Window
{
    public event Action? Dismissed;
    public event Action? Clicked;

    private readonly DispatcherTimer _life = new() { Interval = TimeSpan.FromSeconds(12) };

    public BatteryToastWindow(string title, string text, Color accent, string glyph = "\uE7BA")
    {
        WindowStyle = WindowStyle.None;
        AllowsTransparency = true;
        Background = Brushes.Transparent;
        ShowInTaskbar = false;
        ShowActivated = false;
        Topmost = true;
        ResizeMode = ResizeMode.NoResize;
        SizeToContent = SizeToContent.Height;
        Width = 380;
        Focusable = false;
        WindowStartupLocation = WindowStartupLocation.Manual;

        var head = new Grid();
        head.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        head.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        var icon = new Border
        {
            Width = 38, Height = 38, CornerRadius = UiTokens.RadiusMd,
            Background = new SolidColorBrush(Color.FromArgb(48, accent.R, accent.G, accent.B)),
            Child = new TextBlock
            {
                Text = glyph, FontFamily = new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets"), FontSize = 17,
                Foreground = new SolidColorBrush(accent),
                HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
            },
        };
        Grid.SetColumn(icon, 0);
        head.Children.Add(icon);

        var texts = new StackPanel { Margin = new Thickness(12, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
        texts.Children.Add(new TextBlock { Text = title, FontSize = 14.5, FontWeight = FontWeights.SemiBold, Foreground = Brushes.White });
        texts.Children.Add(new TextBlock
        {
            Text = text, FontSize = 12, Foreground = new SolidColorBrush(Color.FromArgb(200, 210, 220, 238)),
            Margin = new Thickness(0, 3, 0, 0), TextWrapping = TextWrapping.Wrap, LineHeight = 18,
        });
        Grid.SetColumn(texts, 1);
        head.Children.Add(texts);

        var card = new Border
        {
            CornerRadius = UiTokens.RadiusLg,
            Background = new SolidColorBrush(Color.FromArgb(246, 24, 29, 42)),
            BorderBrush = new SolidColorBrush(Color.FromArgb(52, 255, 255, 255)),
            BorderThickness = new Thickness(1),
            Padding = new Thickness(16, 14, 16, 14),
            Child = head,
            Cursor = System.Windows.Input.Cursors.Hand,
        };
        card.MouseLeftButtonUp += (_, _) => { Clicked?.Invoke(); Close(); };
        Content = card;

        Loaded += (_, _) => Reposition();
        SizeChanged += (_, _) => Reposition();
        Closed += (_, _) => { _life.Stop(); Dismissed?.Invoke(); };
        _life.Tick += (_, _) => { _life.Stop(); Close(); };
        _life.Start();
    }

    private void Reposition()
    {
        if (!IsLoaded || ActualHeight <= 0) return;
        var wa = SystemParameters.WorkArea;
        Left = wa.Right - Width - 18;
        Top = wa.Bottom - ActualHeight - 18;
    }
}
