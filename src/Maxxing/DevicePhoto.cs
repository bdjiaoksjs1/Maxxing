using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Effects;
using System.Windows.Media.Imaging;

namespace Maxxing;

/// <summary>
/// 已收录的具体型号产品图。按设备标题匹配，找不到时回退到通用类型图形。
/// 当前使用未抠图的官方产品图，完整放在圆角相框里。
/// </summary>
internal static class DevicePhoto
{
    private static readonly (string Key, string Resource, Rect Crop)[] Catalog =
    {
        // Crop 只是裁掉原图四周多余留白，保留白底，不做抠图；让产品本身在圆角相框里占得更满。
        ("v9 pro 2", "Assets/Devices/mchose-v9-pro-2.png", new Rect(0.09, 0.06, 0.82, 0.86)),
        ("a7 v2 pro", "Assets/Devices/mchose-a7-v2-pro.png", new Rect(0.14, 0.11, 0.42, 0.77)),
        ("hero 68 he", "Assets/Devices/aula-hero68he.png", new Rect(0.0, 0.20, 1.0, 0.57)),
    };

    private static readonly Dictionary<string, BitmapImage> Cache = new(StringComparer.Ordinal);

    public static string? ResourceFor(string? title) => Find(title)?.Resource;

    private static (string Key, string Resource, Rect Crop)? Find(string? title)
    {
        var t = (title ?? "").Trim().ToLowerInvariant();
        if (t.Length == 0) return null;
        foreach (var item in Catalog)
            if (t.Contains(item.Key, StringComparison.Ordinal)) return item;
        return null;
    }

    public static FrameworkElement? Build(string? title, Color accent, double size = 80)
    {
        var entry = Find(title);
        if (entry == null) return null;
        var image = Load(entry.Value.Resource);
        if (image == null) return null;

        var radius = new CornerRadius(size * 0.27);
        var outer = new Border
        {
            Width = size, Height = size, CornerRadius = radius,
            Background = new SolidColorBrush(Color.FromRgb(250, 252, 255)),
            ClipToBounds = true
        };
        var photo = new Border
        {
            CornerRadius = radius,
            Margin = new Thickness(3),
            Background = new ImageBrush(image)
            {
                Stretch = Stretch.Uniform,
                Viewbox = entry.Value.Crop,
                ViewboxUnits = BrushMappingMode.RelativeToBoundingBox
            },
            IsHitTestVisible = true,
            ToolTip = title
        };
        var sheen = new Border
        {
            CornerRadius = radius,
            Background = new LinearGradientBrush(new GradientStopCollection
            {
                new GradientStop(Color.FromArgb(0, 255, 255, 255), 0),
                new GradientStop(Color.FromArgb(0, 255, 255, 255), 0.74),
                new GradientStop(Color.FromArgb(40, 15, 35, 80), 1)
            }, new Point(0, 0), new Point(0, 1)),
            IsHitTestVisible = false
        };
        var grid = new Grid
        {
            Width = size, Height = size,
            Effect = new DropShadowEffect
            {
                BlurRadius = 16, ShadowDepth = 2, Direction = 270, Opacity = 0.20,
                Color = Color.FromRgb(28, 46, 92)
            }
        };
        grid.Children.Add(outer);
        grid.Children.Add(photo);
        grid.Children.Add(sheen);
        grid.Children.Add(new Border
        {
            Width = size, Height = size, CornerRadius = radius,
            BorderBrush = new SolidColorBrush(Color.FromArgb(52, accent.R, accent.G, accent.B)),
            BorderThickness = new Thickness(1.5),
            IsHitTestVisible = false
        });
        RenderOptions.SetBitmapScalingMode(grid, BitmapScalingMode.HighQuality);
        return grid;
    }

    private static BitmapImage? Load(string resource)
    {
        if (Cache.TryGetValue(resource, out var cached)) return cached;
        try
        {
            var bmp = new BitmapImage();
            bmp.BeginInit();
            bmp.UriSource = new Uri($"pack://application:,,,/{resource}", UriKind.Absolute);
            bmp.CacheOption = BitmapCacheOption.OnLoad;
            bmp.CreateOptions = BitmapCreateOptions.IgnoreColorProfile;
            bmp.EndInit();
            bmp.Freeze();
            Cache[resource] = bmp;
            return bmp;
        }
        catch (IOException)
        {
            return null;
        }
        catch (NotSupportedException)
        {
            return null;
        }
    }
}
