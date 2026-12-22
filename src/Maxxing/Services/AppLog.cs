using System;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;

namespace Maxxing.Services;

/// <summary>本地运行与错误日志。只写本机 DataDir\logs，不上传，写入前抹掉用户目录和常见密钥格式。</summary>
public static class AppLog
{
    private static readonly object Gate = new();
    private const long MaxBytes = 512 * 1024;

    public static string LogDir => Path.Combine(Storage.DataDir, "logs");
    public static string CurrentLogPath => Path.Combine(LogDir, "maxxing.log");

    public static string SanitizeText(string? text)
    {
        if (string.IsNullOrEmpty(text)) return "";
        string s = text;
        try
        {
            var profile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            if (!string.IsNullOrEmpty(profile)) s = s.Replace(profile, "%USERPROFILE%", StringComparison.OrdinalIgnoreCase);
            var data = Storage.DataDir;
            if (!string.IsNullOrEmpty(data))
            {
                s = s.Replace(data, "%LOCALAPPDATA%\\" + Path.GetFileName(data), StringComparison.OrdinalIgnoreCase);
                var local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
                if (!string.IsNullOrEmpty(local)) s = s.Replace(local, "%LOCALAPPDATA%", StringComparison.OrdinalIgnoreCase);
            }
            var roaming = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
            if (!string.IsNullOrEmpty(roaming)) s = s.Replace(roaming, "%APPDATA%", StringComparison.OrdinalIgnoreCase);
        }
        catch { }
        try
        {
            s = Regex.Replace(s, @"sk-[A-Za-z0-9_\-]{8,}", "sk-***");
            s = Regex.Replace(s, @"(?i)(bearer\s+)[A-Za-z0-9._\-]+", "$1***");
            s = Regex.Replace(s, @"(?i)((?:api[_-]?key|token|secret)[""'\s:=]+)[^\s,""']{6,}", "$1***");
        }
        catch { }
        return s;
    }

    public static void Info(string message) => Write("INFO", message, null);
    public static void Warn(string message, Exception? ex = null) => Write("WARN", message, ex);
    public static void Error(string message, Exception? ex = null) => Write("ERROR", message, ex);

    private static void Write(string level, string message, Exception? ex)
    {
        try
        {
            lock (Gate)
            {
                Directory.CreateDirectory(LogDir);
                var file = CurrentLogPath;
                if (File.Exists(file) && new FileInfo(file).Length >= MaxBytes)
                {
                    var old = file + ".old";
                    try { File.Copy(file, old, overwrite: true); } catch { }
                    File.WriteAllText(file, "");
                }
                var sb = new StringBuilder();
                sb.Append(DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss")).Append(" [").Append(level).Append("] ").Append(SanitizeText(message));
                if (ex != null)
                {
                    sb.AppendLine();
                    sb.Append(SanitizeText(ex.ToString()));
                }
                sb.AppendLine();
                File.AppendAllText(file, sb.ToString(), Encoding.UTF8);
            }
        }
        catch { /* 日志失败不能影响主程序 */ }
    }
}