using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace ClearLens;

/// <summary>
/// 外设品牌的图形元素。收录了矢量 logo 的品牌直接画 logo；
/// 没收录的画品牌色圆角块 + 首字母，不拿品牌名凑数。
/// </summary>
internal static class BrandGlyph
{
    /// <summary>品牌首字母，给没有 logo 的品牌兜底。</summary>
    public static string Initial(string? mark)
    {
        var text = (mark ?? "").Trim();
        return text.Length == 0 ? "?" : text[..1].ToUpperInvariant();
    }

    /// <summary>24×24 画布里的单色 logo；没数据或路径解析失败时返回 null。</summary>
    public static FrameworkElement? Logo(string? pathData, Color ink, double size)
    {
        if (string.IsNullOrWhiteSpace(pathData)) return null;
        try
        {
            var canvas = new Canvas { Width = 24, Height = 24 };
            canvas.Children.Add(new System.Windows.Shapes.Path
            {
                Data = Geometry.Parse(pathData),
                Fill = new SolidColorBrush(ink),
            });
            return new Viewbox { Width = size, Height = size, Child = canvas, Stretch = Stretch.Uniform };
        }
        catch
        {
            return null;
        }
    }

    /// <summary>品牌色圆角块 + 首字母。</summary>
    public static FrameworkElement Monogram(string? mark, Color fill, Color ink, double size)
    {
        return new Border
        {
            Width = size, Height = size, CornerRadius = new CornerRadius(size * 0.3),
            Background = new SolidColorBrush(fill),
            Child = new TextBlock
            {
                Text = Initial(mark), Foreground = new SolidColorBrush(ink), FontWeight = FontWeights.Bold,
                FontSize = size * 0.56, HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center, TextAlignment = TextAlignment.Center,
            }
        };
    }

    /// <summary>
    /// 任务栏胶囊（深色底）里用的品牌图形：有 logo 画 logo，没有就用色块首字母。
    /// 深色底上过暗的品牌色会提亮，保证看得清。
    /// </summary>
    public static FrameworkElement Capsule(string? pathData, string? mark, string colorHex, double size)
    {
        Color brand = Hex(colorHex);
        Color ink = Lift(brand);
        bool lifted = ink != brand;
        var logo = Logo(pathData, ink, size);
        if (logo != null) return logo;
        return Monogram(mark, lifted ? ink : brand, lifted ? Color.FromRgb(15, 20, 32) : Colors.White, size);
    }

    public static Color Hex(string? hex)
    {
        try { return (Color)ColorConverter.ConvertFromString(hex ?? "")!; }
        catch { return Color.FromRgb(138, 151, 173); }
    }

    /// <summary>亮度偏低的品牌色向白色混 62%：保持色相，同时能在深色底上看清。</summary>
    public static Color Lift(Color c)
    {
        double luma = 0.2126 * c.R + 0.7152 * c.G + 0.0722 * c.B;
        if (luma >= 80) return c;
        const double t = 0.62;
        return Color.FromRgb(
            (byte)Math.Round(c.R + (255 - c.R) * t),
            (byte)Math.Round(c.G + (255 - c.G) * t),
            (byte)Math.Round(c.B + (255 - c.B) * t));
    }
}