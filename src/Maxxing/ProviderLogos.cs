using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;

namespace Maxxing;

/// <summary>
/// AI 平台品牌 logo：覆盖 WorkBuddy、DeepSeek、豆包、Codex、Gemini、Claude、Copilot、
/// Cursor、Kimi、OpenRouter、通义千问、智谱、MiniMax、Grok、Windsurf、TRAE、Qoder、
/// CodeBuddy、Antigravity、Cline。任务栏胶囊与「AI 额度」页共用，全部带品牌色。
/// </summary>
internal static class ProviderLogos
{
    private const string DeepSeekPath =
        "M23.748 4.651c-.254-.124-.364.113-.512.233-.051.04-.094.09-.137.137-.372.397-.806.657-1.373.626-.829-.046-1.537.214-2.163.848-.133-.782-.575-1.248-1.247-1.548-.352-.155-.708-.311-.955-.65-.172-.24-.219-.509-.305-.774-.055-.16-.11-.323-.293-.35-.2-.031-.278.136-.356.276-.313.572-.434 1.202-.422 1.84.027 1.436.633 2.58 1.838 3.393.137.094.172.187.129.323-.082.28-.18.553-.266.833-.055.179-.137.218-.328.14a5.5 5.5 0 0 1-1.737-1.179c-.857-.828-1.631-1.743-2.597-2.46a12 12 0 0 0-.689-.47c-.985-.957.13-1.743.387-1.836.27-.098.094-.433-.778-.428-.872.003-1.67.295-2.687.685a3 3 0 0 1-.465.136 9.6 9.6 0 0 0-2.883-.101c-1.885.21-3.39 1.1-4.497 2.622C.082 8.776-.231 10.854.152 13.02c.403 2.284 1.568 4.175 3.36 5.653 1.857 1.533 3.997 2.284 6.438 2.14 1.482-.085 3.132-.284 4.994-1.86.47.234.962.328 1.78.398.629.058 1.235-.031 1.705-.129.735-.155.684-.836.418-.961-2.155-1.004-1.682-.595-2.112-.926 1.095-1.295 2.768-3.598 3.284-6.733.05-.346.115-.834.108-1.114-.004-.171.035-.238.23-.257a4.2 4.2 0 0 0 1.545-.475c1.397-.763 1.96-2.016 2.093-3.517.02-.23-.004-.467-.247-.588M11.58 18.168c-2.088-1.642-3.101-2.183-3.52-2.16-.39.024-.32.472-.234.763.09.288.207.487.371.74.114.167.192.416-.113.603-.673.416-1.842-.14-1.897-.168-1.361-.801-2.5-1.86-3.301-3.306-.775-1.393-1.225-2.888-1.299-4.482-.02-.385.094-.522.477-.592a4.7 4.7 0 0 1 1.53-.038c2.131.311 3.946 1.264 5.467 2.774.868.86 1.525 1.887 2.202 2.89.72 1.066 1.494 2.082 2.48 2.915.348.291.626.513.892.677-.802.09-2.14.109-3.055-.615zm1.001-6.44a.306.306 0 0 1 .415-.287.3.3 0 0 1 .113.074.3.3 0 0 1 .086.214c0 .17-.136.307-.308.307a.303.303 0 0 1-.306-.307m3.11 1.596c-.2.081-.4.151-.591.16a1.25 1.25 0 0 1-.798-.254c-.274-.23-.47-.358-.551-.758a1.7 1.7 0 0 1 .015-.588c.07-.327-.007-.537-.238-.727-.188-.156-.426-.199-.689-.199a.6.6 0 0 1-.254-.078.253.253 0 0 1-.114-.358 1 1 0 0 1 .192-.21c.356-.202.767-.136 1.146.016.352.144.618.408 1.001.782.392.451.462.576.685.915.176.264.336.536.446.848.066.194-.02.353-.25.45";

    private const string GeminiPath =
        "M11.04 19.32Q12 21.51 12 24q0-2.49.93-4.68.96-2.19 2.58-3.81t3.81-2.55Q21.51 12 24 12q-2.49 0-4.68-.93a12.3 12.3 0 0 1-3.81-2.58 12.3 12.3 0 0 1-2.58-3.81Q12 2.49 12 0q0 2.49-.96 4.68-.93 2.19-2.55 3.81a12.3 12.3 0 0 1-3.81 2.58Q2.49 12 0 12q2.49 0 4.68.96 2.19.93 3.81 2.55t2.55 3.81";

    /// <summary>按平台 id 返回品牌 logo；未知平台返回系统通用应用图标，界面不再用字母/文字占位。</summary>
    public static FrameworkElement Create(string? id, double size)
    {
        if (size <= 0) return new Grid();
        switch ((id ?? "").Trim().ToLowerInvariant())
        {
            case "workbuddy":
                return Raster("workbuddy.png", size);
            case "doubao":
                return Raster("doubao.png", size);
            case "deepseek":
                return Tile(size, Color.FromRgb(0x4D, 0x6B, 0xFE), WhiteVector(DeepSeekPath, size * 0.68), 0.28);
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
            case "kimi":
                return Tile(size, Color.FromRgb(0x16, 0x17, 0x1A), CanvasIcon(size * 0.64, c =>
                {
                    c.Children.Add(Stroke("M8.2 5.2v13.6", 2.15));
                    c.Children.Add(Stroke("M15.8 5.4l-6.9 6.6", 2.15));
                    c.Children.Add(Stroke("M9.7 11.6l6.4 7.2", 2.15));
                    c.Children.Add(Dot(17.1, 5.0, 2.6, 2.6, new SolidColorBrush(Color.FromRgb(0x4D, 0x9C, 0xFF))));
                }), 0.27);
            case "openrouter":
                return Tile(size, Color.FromRgb(0x0F, 0x17, 0x2A), CanvasIcon(size * 0.68, c =>
                {
                    c.Children.Add(Stroke("M6.2 7.2h4.6l2.6 4.8h5M6.2 16.8h4.6l2.6-4.8", 1.75));
                    c.Children.Add(Dot(4.3, 5.5, 3.2, 3.2, Brushes.White));
                    c.Children.Add(Dot(4.3, 15.1, 3.2, 3.2, Brushes.White));
                    c.Children.Add(Dot(17.2, 10.4, 3.2, 3.2, Brushes.White));
                }), 0.27);
            case "qwen":
                return TileGradient(size, Color.FromRgb(0x5B, 0x5B, 0xF0), Color.FromRgb(0x8B, 0x5C, 0xFF), CanvasIcon(size * 0.7, c =>
                {
                    c.Children.Add(Stroke("M12 3.9a8.1 8.1 0 1 0 4.7 14.7", 2.25));
                    c.Children.Add(Stroke("M16.7 16.2l4 4", 2.25));
                }), 0.27);
            case "zhipu":
                return Tile(size, Color.FromRgb(0x3B, 0x5B, 0xFF), CanvasIcon(size * 0.64, c =>
                {
                    c.Children.Add(Stroke("M6 6.6h12L7 17.4h11", 2.35));
                }), 0.27);
            case "minimax":
                return TileGradient(size, Color.FromRgb(0xFF, 0x4D, 0x4F), Color.FromRgb(0xFF, 0x8A, 0x3D), CanvasIcon(size * 0.7, c =>
                {
                    c.Children.Add(Stroke("M4.4 16.8V8.2l4.3 4.5L12 7.4l3.3 5.3 4.3-4.5v8.6", 2.05));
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
            case "trae":
                return TileGradient(size, Color.FromRgb(0xFF, 0x3D, 0x81), Color.FromRgb(0x7C, 0x4D, 0xFF), CanvasIcon(size * 0.64, c =>
                {
                    c.Children.Add(Stroke("M5.2 5.4h13.6M12 5.4v13.4", 2.55));
                    c.Children.Add(Dot(16.2, 15.2, 2.4, 2.4, Brushes.White));
                }), 0.27);
            case "qoder":
                return TileGradient(size, Color.FromRgb(0x2B, 0x4D, 0xFF), Color.FromRgb(0x6C, 0x3B, 0xFF), CanvasIcon(size * 0.7, c =>
                {
                    c.Children.Add(Stroke("M12 3.9a8.1 8.1 0 1 0 4.7 14.7", 2.25));
                    c.Children.Add(Stroke("M15.8 15.8l4.5 4.5", 2.25));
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
            case "xfyun":
                return TileGradient(size, Color.FromRgb(0x1E, 0x6F, 0xFF), Color.FromRgb(0x4C, 0x9B, 0xFF), CanvasIcon(size * 0.66, c =>
                {
                    c.Children.Add(Stroke("M7 9v6M12 5.4v13.2M17 9v6", 2.2));
                }), 0.27);
            case "qiniu":
                return TileGradient(size, Color.FromRgb(0x0A, 0x6C, 0xFF), Color.FromRgb(0x2D, 0x9B, 0xFF), CanvasIcon(size * 0.66, c =>
                {
                    c.Children.Add(Stroke("M6.4 7.6h11.2M14.8 7.6L10 18.4", 2.3));
                }), 0.27);
            case "unisound":
                return TileGradient(size, Color.FromRgb(0x2B, 0x7D, 0xE9), Color.FromRgb(0x22, 0xC7, 0xE8), CanvasIcon(size * 0.68, c =>
                {
                    c.Children.Add(Stroke("M9 7.6a6.2 6.2 0 0 0 0 8.8M13.2 9.4a3.7 3.7 0 0 0 0 5.2", 2.1));
                    c.Children.Add(Dot(16.4, 10.8, 2.6, 2.6, Brushes.White));
                }), 0.27);
            case "modelscope":
                return TileGradient(size, Color.FromRgb(0x5B, 0x5F, 0xEF), Color.FromRgb(0x8E, 0x7B, 0xFF), CanvasIcon(size * 0.7, c =>
                {
                    c.Children.Add(Stroke("M4.8 9.2L12 5.2l7.2 4L12 13.2z", 1.9));
                    c.Children.Add(Stroke("M6.8 12.4v3.6l5.2 2.9 5.2-2.9v-3.6", 1.9));
                }), 0.27);
            case "codearts":
                return TileGradient(size, Color.FromRgb(0xC7, 0x29, 0x2B), Color.FromRgb(0xF0, 0x56, 0x4F), CanvasIcon(size * 0.66, c =>
                {
                    c.Children.Add(Stroke("M8.6 8.2L5 12l3.6 3.8M15.4 8.2L19 12l-3.6 3.8M13.4 6.6l-2.8 10.8", 2.0));
                }), 0.27);
            case "comate":
                return TileGradient(size, Color.FromRgb(0x29, 0x32, 0xE1), Color.FromRgb(0x4E, 0x6B, 0xFF), CanvasIcon(size * 0.68, c =>
                {
                    c.Children.Add(Stroke("M16.6 8.4a6.2 6.2 0 1 0 0 7.2", 2.35));
                }), 0.27);
            case "qianfan":
                return TileGradient(size, Color.FromRgb(0x24, 0x68, 0xF2), Color.FromRgb(0x56, 0xA8, 0xFF), CanvasIcon(size * 0.68, c =>
                {
                    c.Children.Add(Fill("M12.6 4.4l6 13.4h-6z", Brushes.White));
                    c.Children.Add(Fill("M10.4 9.2L6 17.8h4.4z", new SolidColorBrush(Color.FromArgb(0xB0, 0xFF, 0xFF, 0xFF))));
                    c.Children.Add(Stroke("M4.6 19.2h14.8", 1.6, 0.9));
                }), 0.27);
            case "antling":
                return TileGradient(size, Color.FromRgb(0x16, 0x77, 0xFF), Color.FromRgb(0x4A, 0xA6, 0xFF), CanvasIcon(size * 0.68, c =>
                {
                    c.Children.Add(Stroke("M7.4 6.6v11.2h10", 2.3));
                    c.Children.Add(Dot(14.8, 6.8, 2.8, 2.8, Brushes.White));
                }), 0.27);
            case "antsk":
                return TileGradient(size, Color.FromRgb(0x1A, 0x70, 0xFF), Color.FromRgb(0x00, 0xB8, 0xFF), CanvasIcon(size * 0.66, c =>
                {
                    c.Children.Add(Stroke("M6.2 7.2h11.6M12 7.2v11.2", 2.3));
                    c.Children.Add(Dot(15.2, 14.2, 2.6, 2.6, Brushes.White));
                }), 0.27);
            case "siliconflow":
                return TileGradient(size, Color.FromRgb(0x7C, 0x3A, 0xED), Color.FromRgb(0xC0, 0x44, 0xF0), CanvasIcon(size * 0.72, c =>
                {
                    c.Children.Add(Stroke("M5 9.4c2-2 4-2 6 0s4 2 6 0", 1.95));
                    c.Children.Add(Stroke("M7 14.6c2-2 4-2 6 0s4 2 6 0", 1.95, 0.9));
                }), 0.27);
            case "tokenhub":
                return TileGradient(size, Color.FromRgb(0x00, 0x6E, 0xFF), Color.FromRgb(0x00, 0xC2, 0xFF), CanvasIcon(size * 0.68, c =>
                {
                    c.Children.Add(Stroke("M12 4.8v4M12 15.2v4M4.8 12h4M15.2 12h4", 1.9));
                    c.Children.Add(Dot(8.4, 8.4, 7.2, 7.2, Brushes.Transparent, 1.95, Brushes.White));
                    c.Children.Add(Dot(10.2, 10.2, 3.6, 3.6, Brushes.White));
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
