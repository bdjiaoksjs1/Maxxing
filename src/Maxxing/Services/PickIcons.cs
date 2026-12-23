using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace Maxxing.Services;

/// <summary>
/// 「好用软件推荐」里内置的 12 款软件原始图标（PNG 资源，来自各自官方安装包 exe）。
/// 未安装时也能显示真实图标，不再使用字体符号或首字母占位。
/// </summary>
internal static class PickIcons
{
    public static ImageSource? Load(string? id)
    {
        if (string.IsNullOrWhiteSpace(id)) return null;
        try
        {
            var uri = new Uri($"pack://application:,,,/Assets/Picks/{id.Trim().ToLowerInvariant()}.png", UriKind.Absolute);
            var sri = System.Windows.Application.GetResourceStream(uri);
            if (sri == null) return null;
            using var stream = sri.Stream;
            var bmp = new BitmapImage();
            bmp.BeginInit();
            bmp.CacheOption = BitmapCacheOption.OnLoad;
            bmp.StreamSource = stream;
            bmp.EndInit();
            bmp.Freeze();
            return bmp;
        }
        catch
        {
            return null;
        }
    }
}
