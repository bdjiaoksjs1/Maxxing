using System.Diagnostics;
using System.IO;
using System.Text;

namespace Maxxing.Services;

public sealed record WingetResult(int ExitCode, string StdOut, string StdErr);

public static class WingetRunner
{
    private static string? _resolved;

    public static string? ResolveWingetPath()
    {
        if (_resolved != null) return _resolved.Length == 0 ? null : _resolved;
        var pathEnv = Environment.GetEnvironmentVariable("PATH") ?? "";
        foreach (var dir in pathEnv.Split(';', StringSplitOptions.RemoveEmptyEntries))
        {
            try
            {
                var p = Path.Combine(dir.Trim().Trim('"'), "winget.exe");
                if (File.Exists(p)) { _resolved = p; return p; }
            }
            catch { }
        }
        var fallback = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Microsoft", "WindowsApps", "winget.exe");
        if (File.Exists(fallback)) { _resolved = fallback; return fallback; }
        // 没找到不写死缓存：用户运行期间补装了「应用安装程序」后，下次重试能重新找到 winget。
        return null;
    }

    public static async Task<WingetResult> RunAsync(string arguments, int timeoutMs = 240000, Action<string>? onLine = null, CancellationToken ct = default)
    {
        var exe = ResolveWingetPath() ?? throw new InvalidOperationException("未找到 winget.exe（Windows 包管理器）。请确认系统已安装“应用安装程序”。");
        var psi = new ProcessStartInfo
        {
            FileName = exe,
            Arguments = arguments,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
        };
        using var proc = new Process { StartInfo = psi };
        var stdout = new StringBuilder();
        var stderr = new StringBuilder();
        var gate = new object();
        proc.OutputDataReceived += (_, e) =>
        {
            if (e.Data == null) return;
            lock (gate) stdout.AppendLine(e.Data);
            if (onLine != null) { try { onLine(e.Data); } catch { } }
        };
        proc.ErrorDataReceived += (_, e) =>
        {
            if (e.Data == null) return;
            lock (gate) stderr.AppendLine(e.Data);
        };
        proc.Start();
        proc.BeginOutputReadLine();
        proc.BeginErrorReadLine();

        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeoutCts.CancelAfter(timeoutMs);
        try
        {
            await proc.WaitForExitAsync(timeoutCts.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            try { if (!proc.HasExited) proc.Kill(entireProcessTree: true); } catch { }
            if (ct.IsCancellationRequested) throw;
            throw new TimeoutException("winget 执行超时。");
        }
        proc.WaitForExit(); // 等异步输出回调全部结束
        string so, se;
        lock (gate) { so = stdout.ToString(); se = stderr.ToString(); }
        return new WingetResult(proc.ExitCode, so, se);
    }
}