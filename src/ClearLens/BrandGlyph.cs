using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace ClearLens;

/// <summary>
/// 外设品牌的图形元素。收录了矢量 logo 的品牌直接画 logo；
/// 没收录的用通用外设图形兜底，不再拿品牌首字母凑数。
/// </summary>
internal static class BrandGlyph
{
    /// <summary>品牌首字母（仅保留给旧测试与兼容调用，界面不再使用）。</summary>
    public static string Initial(string? mark)
    {
        var text = (mark ?? "").Trim();
        return text.Length == 0 ? "?" : text[..1].ToUpperInvariant();
    }

    /// <summary>把原始 viewBox 的矢量路径按比例居中缩放进 24×24 画布；没数据或路径解析失败时返回 null。</summary>
    public static FrameworkElement? Logo(string? pathData, Color ink, double size, double viewWidth = 24, double viewHeight = 24)
    {
        if (string.IsNullOrWhiteSpace(pathData)) return null;
        try
        {
            double vw = viewWidth > 0 ? viewWidth : 24;
            double vh = viewHeight > 0 ? viewHeight : 24;
            double scale = Math.Min(24 / vw, 24 / vh);
            double dx = (24 - vw * scale) / 2;
            double dy = (24 - vh * scale) / 2;
            var canvas = new Canvas { Width = 24, Height = 24 };
            var path = new System.Windows.Shapes.Path
            {
                Data = Geometry.Parse(pathData),
                Fill = new SolidColorBrush(ink),
                RenderTransform = new TransformGroup
                {
                    Children = { new ScaleTransform(scale, scale), new TranslateTransform(dx, dy) }
                }
            };
            canvas.Children.Add(path);
            return new Viewbox { Width = size, Height = size, Child = canvas, Stretch = Stretch.Uniform };
        }
        catch
        {
            return null;
        }
    }

    /// <summary>通用外设图形：四个圆角小方块。用于没有收录官方 logo 的品牌，避免任何首字母占位。</summary>
    public static FrameworkElement Neutral(Color ink, double size)
    {
        var canvas = new Canvas { Width = 24, Height = 24 };
        var brush = new SolidColorBrush(ink);
        foreach (var (x, y) in new[] { (4.0, 4.0), (14.0, 4.0), (4.0, 14.0), (14.0, 14.0) })
        {
            var r = new System.Windows.Shapes.Rectangle
            {
                Width = 6, Height = 6, RadiusX = 1.5, RadiusY = 1.5, Fill = brush
            };
            Canvas.SetLeft(r, x);
            Canvas.SetTop(r, y);
            canvas.Children.Add(r);
        }
        return new Viewbox { Width = size, Height = size, Child = canvas, Stretch = Stretch.Uniform };
    }

    /// <summary>品牌色圆角块 + 通用外设图形（没有 logo 时的兜底，不再显示字母）。</summary>
    public static FrameworkElement Monogram(string? mark, Color fill, Color ink, double size)
    {
        return new Border
        {
            Width = size, Height = size, CornerRadius = new CornerRadius(size * 0.3),
            Background = new SolidColorBrush(fill),
            Child = Neutral(ink, size * 0.58),
        };
    }

    /// <summary>
    /// 任务栏胶囊（深色底）里用的品牌图形：有 logo 画 logo，没有就用品牌色块 + 通用外设图形。
    /// 深色底上过暗的品牌色会提亮，保证看得清。
    /// </summary>
    public static FrameworkElement Capsule(string? pathData, string? mark, string colorHex, double size, double viewWidth = 24, double viewHeight = 24)
    {
        Color brand = Hex(colorHex);
        Color ink = Lift(brand);
        bool lifted = ink != brand;
        var logo = Logo(pathData, ink, size, viewWidth, viewHeight);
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