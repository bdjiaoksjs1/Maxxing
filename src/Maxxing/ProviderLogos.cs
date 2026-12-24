using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;

namespace Maxxing;

/// <summary>
/// AI 平台品牌 logo：AI额度白嫖榜 20 个平台全部使用官方原版图标（内置 Assets/Quota 离线加载，
/// 不再用字母/声波/放大镜等手绘近似图形）；其余 AI 额度平台沿用各自标识。
/// </summary>
internal static class ProviderLogos
{
    private static readonly Color SoftOfficialLogoBg = Color.FromRgb(0xF4, 0xF7, 0xFF);

    // LogoId -> Assets/Quota 下的官方图标资源文件（离线内嵌，不依赖联网）
    private static readonly Dictionary<string, string> OfficialRasterAssets = new(StringComparer.OrdinalIgnoreCase)
    {
        ["workbuddy"] = "workbuddy.png",
        ["doubao"] = "doubao.png",
        ["xfyun"] = "xfyun.png",
        ["qiniu"] = "qiniu.png",
        ["volcengine"] = "volcengine.png",
        ["unisound"] = "unisound.png",
        ["trae"] = "trae.png",
        ["zhipu"] = "zhipu.png",
        ["modelscope"] = "modelscope.png",
        ["codearts"] = "codearts.png",
        ["kimi"] = "kimi.png",
        ["siliconflow"] = "siliconflow.png",
        ["antling"] = "antling.png",
        ["qoder"] = "qoder.png",
        ["qwen"] = "qwen.png",
        ["bailian"] = "bailian.png",
        ["comate"] = "comate.png",
        ["qianfan"] = "qianfan.png",
        ["antsk"] = "antsk.png",
        ["tokenhub"] = "tokenhub.png",
        ["minimax"] = "minimax.png",
        ["deepseek"] = "deepseek.png",
    };

    /// <summary>若该 LogoId 使用内置官方图标资源，返回资源文件名（供单元测试核验资源确实内嵌且被加载）。</summary>
    public static string? OfficialAssetName(string? logoId)
        => logoId != null && OfficialRasterAssets.TryGetValue(logoId.Trim(), out var file) ? file : null;

    private const string GeminiPath =
        "M11.04 19.32Q12 21.51 12 24q0-2.49.93-4.68.96-2.19 2.58-3.81t3.81-2.55Q21.51 12 24 12q-2.49 0-4.68-.93a12.3 12.3 0 0 1-3.81-2.58 12.3 12.3 0 0 1-2.58-3.81Q12 2.49 12 0q0 2.49-.96 4.68-.93 2.19-2.55 3.81a12.3 12.3 0 0 1-3.81 2.58Q2.49 12 0 12q2.49 0 4.68.96 2.19.93 3.81 2.55t2.55 3.81";

    /// <summary>按平台 id 返回品牌 logo；未知平台返回系统通用应用图标，界面不再用字母/文字占位。</summary>
    public static FrameworkElement Create(string? id, double size)
    {
        if (size <= 0) return new Grid();
        switch ((id ?? "").Trim().ToLowerInvariant())
        {
            case "qwen":
            case "zhipu":
                // 蓝色系官方标识在深色任务栏胶囊上需要浅色圆角底托衬托，在白嫖榜浅色卡片上同样干净。
                return OfficialAssetName(id) is { } softAsset
                    ? Tile(size, SoftOfficialLogoBg, Raster(softAsset, size * 0.76), 0.24)
                    : null!;
            case "workbuddy":
            case "doubao":
            case "xfyun":
            case "qiniu":
            case "volcengine":
            case "unisound":
            case "trae":
            case "modelscope":
            case "codearts":
            case "kimi":
            case "siliconflow":
            case "antling":
            case "qoder":
            case "bailian":
            case "comate":
            case "qianfan":
            case "antsk":
            case "tokenhub":
            case "minimax":
            case "deepseek":
                return OfficialAssetName(id) is { } officialAsset ? Raster(officialAsset, size) : null!;
            case "codex":
                return Tile(size, Color.FromRgb(0x10, 0xA3, 0x7F), Raster("codex.png", size * 0.72), 0.28);
            case "gemini":
                return GeminiStar(size);
            case "claude":
                return Tile(size, Color.FromRgb(0xD9, 0x77, 0x57), CanvasIcon(size * 0.66, c =>
                {
                    c.Children.Add(Stroke("M12 4.4v15.2", 2.05));
                    c.Children.Add(Stroke("M5.4 8.2l13.2 7.6", 2.05));
                    c.Children.Add(Stroke("M18.6 8.2L5.4 15.8", 2.05));
                }), 0.27);
            case "copilot":
                return TileGradient(size, Color.FromRgb(0x6E, 0x56, 0xCF), Color.FromRgb(0x2F, 0x80, 0xED), CanvasIcon(size * 0.7, c =>
                {
                    c.Children.Add(Fill("M4.5 6.8h15a1.9 1.9 0 0 1 1.9 1.9v6.6a1.9 1.9 0 0 1-1.9 1.9h-4.1L12 20.6l-3.4-3.4H4.5a1.9 1.9 0 0 1-1.9-1.9V8.7a1.9 1.9 0 0 1 1.9-1.9z", Brushes.White));
                    c.Children.Add(Dot(7.1, 10.7, 2.5, 3.2, new SolidColorBrush(Color.FromRgb(0x4B, 0x52, 0xC4))));
                    c.Children.Add(Dot(14.4, 10.7, 2.5, 3.2, new SolidColorBrush(Color.FromRgb(0x4B, 0x52, 0xC4))));
                }), 0.27);
            case "cursor":
                return Tile(size, Color.FromRgb(0x11, 0x13, 0x18), CanvasIcon(size * 0.64, c =>
                {
                    c.Children.Add(Fill("M5 3.4L19.4 10.6l-6.5 1.9L10.3 19z", Brushes.White));
                    c.Children.Add(Stroke("M5 3.4l5.3 15.6", 1.3, 0.55));
                }), 0.27);
            case "openrouter":
                return Tile(size, Color.FromRgb(0x0F, 0x17, 0x2A), CanvasIcon(size * 0.68, c =>
                {
                    c.Children.Add(Stroke("M6.2 7.2h4.6l2.6 4.8h5M6.2 16.8h4.6l2.6-4.8", 1.75));
                    c.Children.Add(Dot(4.3, 5.5, 3.2, 3.2, Brushes.White));
                    c.Children.Add(Dot(4.3, 15.1, 3.2, 3.2, Brushes.White));
                    c.Children.Add(Dot(17.2, 10.4, 3.2, 3.2, Brushes.White));
                }), 0.27);
            case "grok":
                return Tile(size, Color.FromRgb(0x10, 0x10, 0x12), CanvasIcon(size * 0.66, c =>
                {
                    c.Children.Add(Stroke("M5.8 18.2L18.2 5.8", 2.5));
                    c.Children.Add(Stroke("M17.9 5.9A8.2 8.2 0 0 1 6 17.8", 1.35, 0.85));
                }), 0.27);
            case "windsurf":
                return TileGradient(size, Color.FromRgb(0x0F, 0xB5, 0xA5), Color.FromRgb(0x0A, 0x8F, 0xB8), CanvasIcon(size * 0.72, c =>
                {
                    c.Children.Add(Fill("M12 3.6c3.3 3.2 5 6.7 5 10.4H8.3c.2-3.7 1.4-7.2 3.7-10.4z", Brushes.White));
                    c.Children.Add(Stroke("M3.8 17.4c2.1 1.4 4 1.4 6 0s3.9-1.4 6 0 3.8 1.4 4.4.2", 1.75));
                }), 0.27);
            case "codebuddy":
                return TileGradient(size, Color.FromRgb(0x2B, 0x7F, 0xFF), Color.FromRgb(0x22, 0xC7, 0xE8), CanvasIcon(size * 0.7, c =>
                {
                    c.Children.Add(Fill("M4 5.4h16a2 2 0 0 1 2 2v7.2a2 2 0 0 1-2 2h-5.7L10 20v-3.4H4a2 2 0 0 1-2-2V7.4a2 2 0 0 1 2-2z", Brushes.White));
                    c.Children.Add(Dot(7.4, 10.4, 2.3, 2.3, new SolidColorBrush(Color.FromRgb(0x2B, 0x7F, 0xFF))));
                    c.Children.Add(Dot(14.3, 10.4, 2.3, 2.3, new SolidColorBrush(Color.FromRgb(0x2B, 0x7F, 0xFF))));
                }), 0.27);
            case "antigravity":
                return TileGradient(size, Color.FromRgb(0x42, 0x85, 0xF4), Color.FromRgb(0x8B, 0x5C, 0xF6), CanvasIcon(size * 0.72, c =>
                {
                    c.Children.Add(Stroke("M4.6 18.6c.4-7 3.1-11.3 7.4-14.2 4.3 2.9 7 7.2 7.4 14.2", 2.25));
                    c.Children.Add(Dot(9.8, 10.8, 4.4, 4.4, Brushes.Transparent, 1.9, Brushes.White));
                }), 0.27);
            case "cline":
                return TileGradient(size, Color.FromRgb(0x6C, 0x5C, 0xE7), Color.FromRgb(0x3B, 0x82, 0xF6), CanvasIcon(size * 0.68, c =>
                {
                    c.Children.Add(Stroke("M7.4 8L3.5 12l3.9 4M16.6 8l3.9 4-3.9 4M13.8 6l-3.6 12", 2.05));
                }), 0.27);
            default:
                return new Image
                {
                    Source = Services.IconService.GetGenericAppIcon(), Width = size, Height = size, Stretch = Stretch.Uniform,
                    HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
                };
        }
    }

    private static FrameworkElement Raster(string fileName, double size)
    {
        try
        {
            var sri = Application.GetResourceStream(new Uri($"pack://application:,,,/Assets/Quota/{fileName}", UriKind.Absolute));
            if (sri != null)
            {
                using var stream = sri.Stream;
                var bmp = new BitmapImage();
                bmp.BeginInit();
                bmp.CacheOption = BitmapCacheOption.OnLoad;
                bmp.StreamSource = stream;
                bmp.EndInit();
                bmp.Freeze();
                var img = new Image
                {
                    Source = bmp, Width = size, Height = size, Stretch = Stretch.Uniform,
                    HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
                    Tag = "official-logo:" + fileName,
                };
                RenderOptions.SetBitmapScalingMode(img, BitmapScalingMode.HighQuality);
                return img;
            }
        }
        catch { }
        return new Image
        {
            Source = Services.IconService.GetGenericAppIcon(), Width = size, Height = size, Stretch = Stretch.Uniform,
            HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
        };
    }

    /// <summary>品牌色圆角底 + 白色图形，在深色任务栏与浅色卡片上都足够醒目。</summary>
    private static FrameworkElement Tile(double size, Color background, FrameworkElement? child, double radiusFactor)
    {
        var host = new Grid { Width = size, Height = size };
        if (child != null)
        {
            child.HorizontalAlignment = HorizontalAlignment.Center;
            child.VerticalAlignment = VerticalAlignment.Center;
            host.Children.Add(child);
        }
        var border = new Border
        {
            Width = size, Height = size, CornerRadius = new CornerRadius(size * radiusFactor),
            Background = new SolidColorBrush(background), Child = host,
        };
        border.Clip = new RectangleGeometry(new Rect(0, 0, size, size), size * radiusFactor, size * radiusFactor);
        return border;
    }

    private static FrameworkElement TileGradient(double size, Color a, Color b, FrameworkElement? child, double radiusFactor)
    {
        var brush = new LinearGradientBrush { StartPoint = new Point(0, 0), EndPoint = new Point(1, 1) };
        brush.GradientStops.Add(new GradientStop(a, 0));
        brush.GradientStops.Add(new GradientStop(b, 1));
        brush.Freeze();
        var host = new Grid { Width = size, Height = size };
        if (child != null)
        {
            child.HorizontalAlignment = HorizontalAlignment.Center;
            child.VerticalAlignment = VerticalAlignment.Center;
            host.Children.Add(child);
        }
        var border = new Border
        {
            Width = size, Height = size, CornerRadius = new CornerRadius(size * radiusFactor),
            Background = brush, Child = host,
        };
        border.Clip = new RectangleGeometry(new Rect(0, 0, size, size), size * radiusFactor, size * radiusFactor);
        return border;
    }

    private static FrameworkElement CanvasIcon(double size, Action<Canvas> build)
    {
        var canvas = new Canvas { Width = 24, Height = 24 };
        build(canvas);
        return new Viewbox
        {
            Width = size, Height = size, Stretch = Stretch.Uniform, Child = canvas,
            HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
        };
    }

    private static Path Stroke(string data, double thickness, double opacity = 1) => new()
    {
        Data = Geometry.Parse(data), Stroke = Brushes.White, StrokeThickness = thickness, Opacity = opacity,
        StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round, StrokeLineJoin = PenLineJoin.Round,
        Fill = Brushes.Transparent,
    };

    private static Path Fill(string data, Brush brush) => new()
    {
        Data = Geometry.Parse(data), Fill = brush,
    };

    private static Ellipse Dot(double left, double top, double width, double height, Brush fill, double? strokeThickness = null, Brush? stroke = null)
    {
        var e = new Ellipse { Width = width, Height = height, Fill = fill };
        if (strokeThickness.HasValue && stroke != null)
        {
            e.Stroke = stroke;
            e.StrokeThickness = strokeThickness.Value;
        }
        Canvas.SetLeft(e, left);
        Canvas.SetTop(e, top);
        return e;
    }

    private static FrameworkElement WhiteVector(string pathData, double size)
        => Vector(pathData, new SolidColorBrush(Colors.White), size);

    private static FrameworkElement Vector(string pathData, Brush fill, double size)
    {
        var canvas = new Canvas { Width = 24, Height = 24 };
        canvas.Children.Add(new Path { Data = Geometry.Parse(pathData), Fill = fill });
        return new Viewbox
        {
            Width = size, Height = size, Stretch = Stretch.Uniform, Child = canvas,
            HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
        };
    }

    private static FrameworkElement GeminiStar(double size)
    {
        var brush = new LinearGradientBrush { StartPoint = new Point(0.08, 0.08), EndPoint = new Point(0.92, 0.92) };
        brush.GradientStops.Add(new GradientStop(Color.FromRgb(0x4E, 0x8C, 0xFF), 0.0));
        brush.GradientStops.Add(new GradientStop(Color.FromRgb(0x8C, 0x72, 0xE8), 0.48));
        brush.GradientStops.Add(new GradientStop(Color.FromRgb(0xD9, 0x65, 0x8F), 1.0));
        brush.Freeze();
        return Vector(GeminiPath, brush, size);
    }
}