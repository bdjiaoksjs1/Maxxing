using System.IO;

namespace Maxxing.Services;

/// <summary>
/// 先写同目录临时文件、再原子替换目标文件，避免程序退出或断电时把 JSON / 配置写成半截。
/// </summary>
public static class AtomicFile
{
    public static void WriteAllText(string path, string content, System.Text.Encoding? encoding = null)
    {
        string? dir = Path.GetDirectoryName(path);
        if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
        string tmp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            File.WriteAllText(tmp, content, encoding ?? new System.Text.UTF8Encoding(false));
            File.Move(tmp, path, overwrite: true);
        }
        catch
        {
            try { if (File.Exists(tmp)) File.Delete(tmp); } catch { }
            throw;
        }
    }
}