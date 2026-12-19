using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace ClearLens.Models;

public sealed class DesktopIcon
{
    public string Name { get; set; } = "";
    public int X { get; set; }
    public int Y { get; set; }
}

public sealed class DesktopLayout
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string Name { get; set; } = "";
    public DateTime SavedAt { get; set; } = DateTime.Now;
    public int ScreenWidth { get; set; }
    public int ScreenHeight { get; set; }
    public List<DesktopIcon> Icons { get; set; } = new();

    [JsonIgnore] public string TimeText => SavedAt.ToString("yyyy-MM-dd HH:mm");
    [JsonIgnore] public string ResolutionText => ScreenWidth > 0 ? $"{ScreenWidth} × {ScreenHeight}" : "未知分辨率";
    [JsonIgnore] public string Summary => $"{Icons.Count} 个图标 · {ResolutionText}";
}

public static class DesktopLayoutStore
{
    private static readonly JsonSerializerOptions Opt = new()
    {
        WriteIndented = true,
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    public static string LayoutsPath => Path.Combine(Services.Storage.DataDir, "desktop-layouts.json");
    public static string AutoBaselinePath => Path.Combine(Services.Storage.DataDir, "desktop-auto-baseline.json");

    public static List<DesktopLayout> LoadLayouts()
    {
        try
        {
            if (File.Exists(LayoutsPath))
                return JsonSerializer.Deserialize<List<DesktopLayout>>(File.ReadAllText(LayoutsPath)) ?? new List<DesktopLayout>();
        }
        catch { }
        return new List<DesktopLayout>();
    }

    public static void SaveLayouts(List<DesktopLayout> layouts)
    {
        try
        {
            Directory.CreateDirectory(Services.Storage.DataDir);
            Services.AtomicFile.WriteAllText(LayoutsPath, JsonSerializer.Serialize(layouts, Opt));
        }
        catch { }
    }

    public static DesktopLayout? LoadAutoBaseline()
    {
        try
        {
            if (File.Exists(AutoBaselinePath))
                return JsonSerializer.Deserialize<DesktopLayout>(File.ReadAllText(AutoBaselinePath));
        }
        catch { }
        return null;
    }

    public static void SaveAutoBaseline(DesktopLayout layout)
    {
        try
        {
            Directory.CreateDirectory(Services.Storage.DataDir);
            Services.AtomicFile.WriteAllText(AutoBaselinePath, JsonSerializer.Serialize(layout, Opt));
        }
        catch { }
    }
}