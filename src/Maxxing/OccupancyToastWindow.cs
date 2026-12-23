using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;

namespace Maxxing;

/// <summary>
/// 占用哨兵的右下角提示卡：不抢焦点、不挡操作，点一下就结束占用。
/// </summary>
public sealed class OccupancyToastWindow : Window
{
    public event Action? ReleaseRequested;
    public event Action? OpenDetails;
    public event Action? Dismissed;

    private readonly DispatcherTimer _life = new() { Interval = TimeSpan.FromSeconds(28) };

    public OccupancyToastWindow(string path, int count, IEnumerable<string> names, bool isAdmin)
    {
        WindowStyle = WindowStyle.None;
        AllowsTransparency = true;
        Background = Brushes.Transparent;
        ShowInTaskbar = false;
        ShowActivated = false;
        Topmost = true;
        ResizeMode = ResizeMode.NoResize;
        SizeToContent = SizeToContent.Height;
        Width = 404;
        Focusable = false;
        WindowStartupLocation = WindowStartupLocation.Manual;

        var root = new StackPanel();
        var head = new Grid();
        head.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        head.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        var icon = new Border
        {
            Width = 40, Height = 40, CornerRadius = UiTokens.RadiusMd,
            Background = new SolidColorBrush(Color.FromArgb(46, 255, 196, 92)),
            Child = new TextBlock
            {
                Text = "!", FontSize = 19, FontWeight = FontWeights.Bold,
                Foreground = new SolidColorBrush(Color.FromRgb(255, 196, 92)),
                HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center
            }
        };
        Grid.SetColumn(icon, 0);
        head.Children.Add(icon);

        var texts = new StackPanel { Margin = new Thickness(12, 0, 0, 0) };
        texts.Children.Add(new TextBlock
        {
            Text = $"{count} 个程序正占着这个位置", FontSize = 14.5, FontWeight = FontWeights.SemiBold, Foreground = Brushes.White
        });
        texts.Children.Add(new TextBlock
        {
            Text = Shorten(path, 52), FontSize = 11.5, Foreground = new SolidColorBrush(Color.FromArgb(170, 205, 216, 235)),
            Margin = new Thickness(0, 4, 0, 0), TextTrimming = TextTrimming.CharacterEllipsis
        });
        Grid.SetColumn(texts, 1);
        head.Children.Add(texts);
        root.Children.Add(head);

        var chips = new WrapPanel { Margin = new Thickness(0, 12, 0, 0) };
        foreach (var n in names.Take(5))
        {
            chips.Children.Add(new Border
            {
                CornerRadius = UiTokens.RadiusSm, Background = new SolidColorBrush(Color.FromArgb(30, 255, 255, 255)),
                Padding = new Thickness(8, 3, 8, 3), Margin = new Thickness(0, 0, 6, 6),
                Child = new TextBlock { Text = n, FontSize = 11.5, Foreground = new SolidColorBrush(Color.FromRgb(209, 219, 236)) }
            });
        }
        root.Children.Add(chips);

        var actions = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 8, 0, 0) };
        var kill = ToastButton("结束占用", true);
        kill.Click += (_, _) => { ReleaseRequested?.Invoke(); Close(); };
        actions.Children.Add(kill);
        var detail = ToastButton("看看是谁", false);
        detail.Click += (_, _) => { OpenDetails?.Invoke(); Close(); };
        actions.Children.Add(detail);
        var later = ToastButton("先不管", false);
        later.Click += (_, _) => Close();
        actions.Children.Add(later);
        root.Children.Add(actions);

        if (!isAdmin)
        {
            root.Children.Add(new TextBlock
            {
                Text = "其中可能有管理员权限的进程，需要以管理员身份运行 Maxxing 才能结束。",
                FontSize = 11.5, Foreground = new SolidColorBrush(Color.FromArgb(190, 255, 196, 92)),
                TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 10, 0, 0)
            });
        }

        Content = new Border
        {
            CornerRadius = UiTokens.RadiusLg,
            Background = new SolidColorBrush(Color.FromArgb(246, 24, 29, 42)),
            BorderBrush = new SolidColorBrush(Color.FromArgb(52, 255, 255, 255)),
            BorderThickness = new Thickness(1),
            Padding = new Thickness(16, 14, 16, 14),
            Child = root
        };

        Loaded += (_, _) => Reposition();
        SizeChanged += (_, _) => Reposition();
        Closed += (_, _) => { _life.Stop(); Dismissed?.Invoke(); };
        _life.Tick += (_, _) => { _life.Stop(); Close(); };
        _life.Start();
    }

    private static Button ToastButton(string text, bool primary)
    {
        var bg = primary
            ? new SolidColorBrush(Color.FromRgb(47, 107, 255))
            : new SolidColorBrush(Color.FromArgb(26, 255, 255, 255));
        var fg = primary ? Brushes.White : new SolidColorBrush(Color.FromRgb(205, 216, 235));
        var btn = new Button
        {
            Content = new TextBlock { Text = text, FontSize = 12.5, FontWeight = FontWeights.SemiBold, Foreground = fg },
            Margin = new Thickness(0, 0, 8, 0),
            Cursor = Cursors.Hand,
            BorderThickness = new Thickness(0),
            Template = BuildTemplate(bg, new Thickness(13, 7, 13, 7)),
            Focusable = false
        };
        return btn;
    }

    private static ControlTemplate BuildTemplate(Brush background, Thickness padding)
    {
        var border = new FrameworkElementFactory(typeof(Border));
        border.SetValue(Border.CornerRadiusProperty, UiTokens.RadiusSm);
        border.SetValue(Border.BackgroundProperty, background);
        border.SetValue(Border.PaddingProperty, padding);
        var presenter = new FrameworkElementFactory(typeof(ContentPresenter));
        presenter.SetValue(HorizontalAlignmentProperty, HorizontalAlignment.Center);
        presenter.SetValue(VerticalAlignmentProperty, VerticalAlignment.Center);
        border.AppendChild(presenter);
        return new ControlTemplate(typeof(Button)) { VisualTree = border };
    }

    private static string Shorten(string path, int max) => path.Length <= max ? path : "…" + path[^(max - 1)..];

    private void Reposition()
    {
        if (!IsLoaded || ActualHeight <= 0) return;
        var wa = SystemParameters.WorkArea;
        Left = wa.Right - Width - 18;
        Top = wa.Bottom - ActualHeight - 18;
    }
}
