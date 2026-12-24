using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;

namespace Maxxing;

/// <summary>
/// 侧边栏质感图标：用同色系双色微渐变圆角徽章底座 + 饱满圆润的白色矢量图标（2.5 圆头线宽）替代原先 16px 细灰字体字形。
/// 所有几何均由精确的 Rectangle / Ellipse / Line / 简单圆弧 Path 构造，在任何 DPI 下都清晰锐利、不画歪。
/// </summary>
public partial class MainWindow
{
    private sealed record NavIconTheme(string TopColor, string BottomColor, string Glyph);

    private static readonly Brush NavGlyphWhite = FreezeBrush(new SolidColorBrush(Color.FromRgb(255, 255, 255)));

    private static SolidColorBrush FreezeBrush(SolidColorBrush b) { b.Freeze(); return b; }

    private static readonly Dictionary<string, NavIconTheme> NavIconThemes = new(StringComparer.Ordinal)
    {
        ["NavOverview"] = new("#5B9BFF", "#2F6BFF", "dashboard"),
        ["NavVerified"] = new("#38BDF8", "#0284C7", "refresh"),
        ["NavHistory"] = new("#A78BFA", "#7C3AED", "history"),
        ["NavGreen"] = new("#4ADE80", "#16A34A", "leaf"),
        ["NavPicks"] = new("#FB923C", "#EA580C", "sparkle"),
        ["NavBattery"] = new("#F472B6", "#DB2777", "battery"),
        ["NavTodo"] = new("#818CF8", "#4F46E5", "tasks"),
        ["NavRelease"] = new("#2DD4BF", "#0D9488", "unlock"),
        ["NavLayout"] = new("#38BDF8", "#2563EB", "layout"),
        ["NavUsage"] = new("#A5B4FC", "#6366F1", "chip"),
        ["NavFreeTier"] = new("#FCD34D", "#E08900", "crown"),
        ["NavTimeUse"] = new("#34D399", "#059669", "timer"),
        ["NavSettings"] = new("#94A3B8", "#475569", "sliders"),
        ["NavAbout"] = new("#60A5FA", "#2563EB", "info"),
    };

    private void ApplyNavIcons()
    {
        var buttons = new (string Name, RadioButton? Btn)[]
        {
            ("NavOverview", NavOverview), ("NavVerified", NavVerified), ("NavHistory", NavHistory),
            ("NavGreen", NavGreen), ("NavPicks", NavPicks), ("NavBattery", NavBattery),
            ("NavTodo", NavTodo), ("NavFreeTier", NavFreeTier), ("NavRelease", NavRelease),
            ("NavLayout", NavLayout), ("NavUsage", NavUsage), ("NavTimeUse", NavTimeUse),
            ("NavSettings", NavSettings), ("NavAbout", NavAbout),
        };
        foreach (var (name, btn) in buttons)
        {
            if (btn == null || !NavIconThemes.TryGetValue(name, out var theme)) continue;
            try
            {
                btn.ApplyTemplate();
                if (btn.Template.FindName("iconTile", btn) is Border tile)
                {
                    var brush = new LinearGradientBrush
                    {
                        StartPoint = new Point(0, 0),
                        EndPoint = new Point(1, 1),
                    };
                    brush.GradientStops.Add(new GradientStop((Color)ColorConverter.ConvertFromString(theme.TopColor), 0));
                    brush.GradientStops.Add(new GradientStop((Color)ColorConverter.ConvertFromString(theme.BottomColor), 1));
                    brush.Freeze();
                    tile.Background = brush;
                }
                if (btn.Template.FindName("icoCanvas", btn) is Canvas canvas)
                {
                    // 关键：画布带 ScaleTransform 缩放时，变换原点必须设为中心 (0.5,0.5)；
                    // 默认 (0,0) 会让 24×24 画布绕左上角缩小，导致所有图标统一偏左上约 3px。
                    canvas.RenderTransformOrigin = new Point(0.5, 0.5);
                    canvas.Children.Clear();
                    PopulateGlyph(canvas, theme.Glyph);
                }
            }
            catch { /* 模板切换瞬间找不到名称时跳过，下次 ApplyResponsiveLayout 会重刷 */ }
        }
    }

    private static void AddShape(Canvas canvas, Shape shape)
    {
        shape.Stroke = NavGlyphWhite;
        shape.StrokeThickness = 2.5;
        shape.StrokeStartLineCap = PenLineCap.Round;
        shape.StrokeEndLineCap = PenLineCap.Round;
        shape.StrokeLineJoin = PenLineJoin.Round;
        shape.Fill = Brushes.Transparent;
        shape.SnapsToDevicePixels = false;
        canvas.Children.Add(shape);
    }

    private static void AddFill(Canvas canvas, Shape shape)
    {
        shape.Stroke = null;
        shape.Fill = NavGlyphWhite;
        canvas.Children.Add(shape);
    }

    private static void AddRect(Canvas canvas, double x, double y, double w, double h, double r)
    {
        AddShape(canvas, new Rectangle { Width = w, Height = h, RadiusX = r, RadiusY = r, Margin = new Thickness(x, y, 0, 0) });
    }

    private static void AddCircle(Canvas canvas, double cx, double cy, double r)
    {
        AddShape(canvas, new Ellipse { Width = r * 2, Height = r * 2, Margin = new Thickness(cx - r, cy - r, 0, 0) });
    }

    private static void AddDot(Canvas canvas, double cx, double cy, double r = 1.5)
    {
        AddFill(canvas, new Ellipse { Width = r * 2, Height = r * 2, Margin = new Thickness(cx - r, cy - r, 0, 0) });
    }

    private static void AddPath(Canvas canvas, string data)
    {
        AddShape(canvas, new Path
        {
            Data = Geometry.Parse(data),
            Width = 24,
            Height = 24,
            Stretch = Stretch.None,
        });
    }

    private static void PopulateGlyph(Canvas canvas, string key)
    {
        switch (key)
        {
            case "dashboard":
                AddRect(canvas, 3.5, 3.5, 7, 7, 2);
                AddRect(canvas, 13.5, 3.5, 7, 7, 2);
                AddRect(canvas, 3.5, 13.5, 7, 7, 2);
                AddRect(canvas, 13.5, 13.5, 7, 7, 2);
                break;

            case "refresh":
                // Lucide 风格双弧循环箭头，上下弧同心于 (12,12)
                AddPath(canvas, "M 20.5 10.8 A 8.5 8.5 0 0 0 5.8 5.8 L 3.5 8.2 M 3.2 3.8 L 3.5 8.2 L 7.9 7.9");
                AddPath(canvas, "M 3.5 13.2 A 8.5 8.5 0 0 0 18.2 18.2 L 20.5 15.8 M 20.8 20.2 L 20.5 15.8 L 16.1 16.1");
                break;

            case "history":
                AddCircle(canvas, 12, 12, 8.5);
                AddPath(canvas, "M 12 7.1 L 12 12 L 15.4 14");
                break;

            case "leaf":
                AddPath(canvas, "M 19.5 4.5 C 11 4.5 4.5 9.5 4.5 16.5 C 4.5 18.5 5.5 19.5 7.5 19.5 C 15 19.5 19.5 13.5 19.5 4.5 Z");
                AddPath(canvas, "M 5 19 L 14.5 9.5");
                break;

            case "sparkle":
                AddPath(canvas, "M 12 3.2 L 14.4 9.6 L 20.8 12 L 14.4 14.4 L 12 20.8 L 9.6 14.4 L 3.2 12 L 9.6 9.6 Z");
                AddDot(canvas, 19, 4.5, 1.3);
                break;

            case "battery":
                AddRect(canvas, 2.5, 7, 17.5, 10, 3);
                AddPath(canvas, "M 21.5 10.5 L 21.5 13.5");
                AddPath(canvas, "M 12 9.5 L 9.6 12.2 L 12.4 12.2 L 10.8 14.5");
                break;

            case "tasks":
                AddPath(canvas, "M 3.2 6.5 L 5.2 8.5 L 8.4 5.1 M 11.2 6.8 L 20.5 6.8");
                AddPath(canvas, "M 3.2 13.5 L 5.2 15.5 L 8.4 12.1 M 11.2 13.8 L 20.5 13.8");
                AddPath(canvas, "M 3.5 20 L 7.5 20 M 11.2 20.2 L 20.5 20.2");
                break;

            case "unlock":
                AddRect(canvas, 4.5, 10.8, 15, 9.8, 2.8);
                AddPath(canvas, "M 8 10.8 L 8 7.2 A 4 4 0 0 1 15.6 5.4");
                AddDot(canvas, 12, 14.6, 1.5);
                AddPath(canvas, "M 12 15.6 L 12 17.6");
                break;

            case "layout":
                AddRect(canvas, 3, 4, 18, 16, 2.8);
                AddPath(canvas, "M 3 10 L 21 10 M 10 10 L 10 20");
                break;

            case "chip":
                AddRect(canvas, 6, 6, 12, 12, 3);
                AddRect(canvas, 9.6, 9.6, 4.8, 4.8, 1.2);
                AddPath(canvas, "M 9.5 2.8 L 9.5 6 M 14.5 2.8 L 14.5 6 M 9.5 18 L 9.5 21.2 M 14.5 18 L 14.5 21.2");
                AddPath(canvas, "M 2.8 9.5 L 6 9.5 M 2.8 14.5 L 6 14.5 M 18 9.5 L 21.2 9.5 M 18 14.5 L 21.2 14.5");
                break;

            case "crown":
            {
                // 皇冠用饱满实心白填充，在金色渐变底座上极其醒目
                var crown = new Path
                {
                    Data = Geometry.Parse("M 4 16.9 L 2.8 6.6 L 8.2 10.6 L 12 4.2 L 15.8 10.6 L 21.2 6.6 L 20 16.9 Z"),
                    Fill = NavGlyphWhite,
                    Stretch = Stretch.None,
                    Width = 24,
                    Height = 24,
                    StrokeLineJoin = PenLineJoin.Round,
                };
                canvas.Children.Add(crown);
                AddPath(canvas, "M 4.5 19.8 L 19.5 19.8");
                break;
            }

            case "timer":
                AddCircle(canvas, 12, 13.2, 7.8);
                AddPath(canvas, "M 12 5.4 L 12 2.8 M 9.2 2.8 L 14.8 2.8 M 18.4 6.4 L 20 4.8");
                AddPath(canvas, "M 12 9.5 L 12 13.2 L 14.8 14.6");
                break;

            case "sliders":
                AddPath(canvas, "M 3.5 6.8 L 5.8 6.8 M 11.2 6.8 L 20.5 6.8");
                AddCircle(canvas, 8.5, 6.8, 2.4);
                AddPath(canvas, "M 3.5 12 L 12.8 12 M 18.2 12 L 20.5 12");
                AddCircle(canvas, 15.5, 12, 2.4);
                AddPath(canvas, "M 3.5 17.2 L 6.8 17.2 M 12.2 17.2 L 20.5 17.2");
                AddCircle(canvas, 9.5, 17.2, 2.4);
                break;

            case "info":
            default:
                AddCircle(canvas, 12, 12, 8.6);
                AddPath(canvas, "M 12 11.2 L 12 16.4");
                AddDot(canvas, 12, 7.7, 1.5);
                break;
        }
    }
}
