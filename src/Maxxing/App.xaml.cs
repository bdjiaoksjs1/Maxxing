using System.IO;
using System.IO.Compression;
using System.Text.Json;
using System.Threading;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Input;
using Maxxing.Models;
using Maxxing.Services;
using Maxxing.Services.Battery;

namespace Maxxing;

public partial class App : Application
{
    private Mutex? _instanceMutex;
    private EventWaitHandle? _showEvent;
    private EventWaitHandle? _exitEvent;
    private volatile bool _instanceStopping;

    /// <summary>--restarted 模式等待旧实例释放单实例互斥锁的最长毫秒数（8 秒，重试而非绕过锁）。</summary>
    internal const int RestartMutexWaitMilliseconds = 8000;

    protected override async void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        // 外部优雅退出指令：不抢互斥锁、不创建窗口，只通知正在运行的同版本实例执行 ExitApplication
        if (e.Args.Any(a => a == "--exit"))
        {
            int code = SendGracefulExitSignalAndWait(12000);
            Shutdown(code);
            return;
        }

        // 托盘固定 GUID 诊断：不仅查图标是否存在，还校验 Shell 缓存的 IconSnapshot 是否为本软件品牌色（防止再出现“found=True 但显示通用默认图标”的漏检）
        if (e.Args.Any(a => a == "--tray-check"))
        {
            bool present = TrayIconService.QueryEditionTrayIconInShell(out IntPtr hostHwnd);
            bool isDev = Storage.IsDevEdition;
            using var selfIc = TrayIconService.LoadBrandIcon(isDev, out bool selfFallback, out string selfSrc);
            bool selfBrandOk = !selfFallback && TrayIconService.MatchesBrandColors(selfIc, isDev);
            bool hasSnap = TrayIconService.TryReadShellIconSnapshotColor(TrayIconService.EditionTrayGuid, out int sBlue, out int sRed, out string snapDetail);
            bool snapBrandOk = hasSnap && (isDev ? sRed > 20 : sBlue > 20);
            bool ok = present && selfBrandOk && (!hasSnap || snapBrandOk);
            string report = $"guid={TrayIconService.EditionTrayGuid}\nhostHwnd=0x{hostHwnd.ToInt64():X}\nfound={present}\n" +
                            $"selfBrandOk={selfBrandOk}\nselfIconSource={selfSrc}\nsnapshotFound={hasSnap}\nsnapshotBrandOk={snapBrandOk}\n" +
                            $"snapBlueMinusRed={sBlue}\nsnapRedMinusBlue={sRed}\nsnapDetail={snapDetail}\nok={ok}\n" +
                            $"dataDir={Storage.DataDir}\nisolatedDataDir={Storage.IsIsolatedDataDir}\n";
            string? outFile = e.Args.SkipWhile(a => a != "--out").Skip(1).FirstOrDefault();
            if (!string.IsNullOrEmpty(outFile))
            {
                try { File.WriteAllText(outFile, report); } catch { }
            }
            try { Console.Out.Write(report); Console.Out.Flush(); } catch { }
            Shutdown(ok ? 0 : 2);
            return;
        }

        if (e.Args.Any(a => a == "--selftest"))
        {
            await RunSelfTestAsync(e.Args);
            Shutdown(0);
            return;
        }
        if (e.Args.Any(a => a == "--unittest"))
        {
            RunUnitTests(e.Args);
            Shutdown(0);
            return;
        }
        if (e.Args.Any(a => a == "--picks-test"))
        {
            RunPicksTest(e.Args);
            Shutdown(0);
            return;
        }
        if (e.Args.Any(a => a == "--picks-ui-test"))
        {
            await RunPicksUiTestAsync(e.Args);
            Shutdown(0);
            return;
        }
        if (e.Args.Any(a => a == "--install-location-ui-test"))
        {
            await RunInstallLocationUiTestAsync(e.Args);
            Shutdown(0);
            return;
        }
        if (e.Args.Any(a => a == "--usage-ui-test"))
        {
            await RunUsageUiTestAsync(e.Args);
            Shutdown(0);
            return;
        }
        if (e.Args.Any(a => a == "--quota-ui-test"))
        {
            await RunQuotaUiTestAsync(e.Args);
            Shutdown(0);
            return;
        }
        if (e.Args.Any(a => a == "--interactions-ui-test"))
        {
            await RunInteractionsUiTestAsync(e.Args);
            Shutdown(0);
            return;
        }
        if (e.Args.Any(a => a == "--leftover-ui-test"))
        {
            await RunLeftoverUiTestAsync(e.Args);
            Shutdown(0);
            return;
        }
        if (e.Args.Any(a => a == "--tray-menu-ui-test"))
        {
            await RunTrayMenuUiTestAsync(e.Args);
            Shutdown(0);
            return;
        }
        if (e.Args.Any(a => a == "--fix-arp"))
        {
            RunFixArp(e.Args);
            Shutdown(0);
            return;
        }
        if (e.Args.Any(a => a == "--occupancy-test"))
        {
            await RunOccupancyTestAsync(e.Args);
            Shutdown(0);
            return;
        }
        if (e.Args.Any(a => a == "--battery-test"))
        {
            RunBatteryTest(e.Args);
            Shutdown(0);
            return;
        }
        if (e.Args.Any(a => a == "--battery-ui-test"))
        {
            await RunBatteryUiTestAsync(e.Args);
            Shutdown(0);
            return;
        }
        if (e.Args.Any(a => a == "--quota-test"))
        {
            await RunQuotaTestAsync(e.Args);
            Shutdown(0);
            return;
        }
        if (e.Args.Any(a => a == "--usage-test"))
        {
            RunUsageTest(e.Args);
            Shutdown(0);
            return;
        }
        if (e.Args.Any(a => a == "--layout-test"))
        {
            RunLayoutTest(e.Args);
            Shutdown(0);
            return;
        }
        if (e.Args.Any(a => a == "--layout-roundtrip"))
        {
            RunLayoutRoundtripTest(e.Args);
            Shutdown(0);
            return;
        }
        if (e.Args.Any(a => a == "--layout-ui-test"))
        {
            await RunLayoutUiTestAsync(e.Args);
            Shutdown(0);
            return;
        }
        // 所有测试模式（--xxx-ui-test / --xxx-test / --selftest / --unittest 等）不占用正式单实例锁，
        // 也不与正在运行的正式实例互相激活；带 --restarted 的启动改为最多重试等待旧实例释放锁（最长 8 秒），不再跳过锁。
        bool isTestProcess = Storage.IsTestModeForArgs(e.Args);
        int mutexWaitMs = e.Args.Any(a => a == "--restarted") ? RestartMutexWaitMilliseconds : 0;
        if (!isTestProcess && !TryAcquireSingleInstance(mutexWaitMs))
            return;
        AttachCrashHandlers();
        if (Storage.IsDevEdition) DevResetService.CompletePendingReset();
        var win = new MainWindow();
        MainWindow = win;
        win.Closed += (_, _) => Shutdown(0);
        win.Show();
    }

    /// <summary>未处理异常只写本机日志，方便用户导出诊断包；界面线程的普通异常不让整个应用直接消失。</summary>
    private void AttachCrashHandlers()
    {
        try
        {
            DispatcherUnhandledException += (_, args) =>
            {
                AppLog.Error("界面线程未处理异常", args.Exception);
                if (args.Exception is not (OutOfMemoryException or StackOverflowException))
                    args.Handled = true;
            };
            AppDomain.CurrentDomain.UnhandledException += (_, args) =>
            {
                AppLog.Error("应用域未处理异常", args.ExceptionObject as Exception);
            };
            TaskScheduler.UnobservedTaskException += (_, args) =>
            {
                AppLog.Warn("后台任务未观察异常", args.Exception);
                args.SetObserved();
            };
        }
        catch { }
    }

    /// <summary>
    /// 单实例：主窗口点 X 后缩进托盘，再次双击桌面快捷方式应唤出已有窗口，而不是再开一份。
    /// 开发版与正常版使用不同的互斥量，互不干扰。
    /// --restarted（重启/提权重启）不再跳过锁：最多重试等待旧实例释放锁 8 秒，超时仍拿不到则激活已有窗口并退出本进程，绝不双开。
    /// </summary>
    private bool TryAcquireSingleInstance(int waitMilliseconds = 0)
    {
        string suffix = Storage.IsDevEdition ? ".Dev" : "";
        string mutexName = "Local\\Maxxing.SingleInstance" + suffix;
        string showName = "Local\\Maxxing.ShowMain" + suffix;
        string exitName = "Local\\Maxxing.GracefulExit" + suffix;

        try
        {
            _showEvent = new EventWaitHandle(false, EventResetMode.AutoReset, showName);
            _exitEvent = new EventWaitHandle(false, EventResetMode.AutoReset, exitName);

            Mutex? mutex = new(false, mutexName);
            bool acquired = false;
            long deadline = Environment.TickCount64 + Math.Max(0, waitMilliseconds);
            while (true)
            {
                int sliceMs = 0;
                if (waitMilliseconds > 0)
                {
                    long remain = deadline - Environment.TickCount64;
                    if (remain <= 0) break;
                    sliceMs = (int)Math.Min(200, remain);
                }
                try
                {
                    if (mutex.WaitOne(sliceMs)) { acquired = true; break; }
                }
                catch (AbandonedMutexException)
                {
                    // 旧进程被外部异常终止导致锁无人释放（abandoned），本进程接管锁继续运行
                    acquired = true;
                    break;
                }
                if (waitMilliseconds <= 0) break;
            }

            if (!acquired)
            {
                try { _showEvent.Set(); } catch { }
                mutex.Dispose();
                _showEvent.Dispose(); _showEvent = null;
                _exitEvent.Dispose(); _exitEvent = null;
                Shutdown(0);
                return false;
            }

            _instanceMutex = mutex;
            _instanceStopping = false;
            var listener = new Thread(() =>
            {
                try
                {
                    var handles = new WaitHandle[] { _showEvent!, _exitEvent! };
                    while (!_instanceStopping)
                    {
                        int idx = WaitHandle.WaitAny(handles, 1000);
                        if (_instanceStopping) break;
                        if (idx == 0)
                        {
                            Dispatcher.BeginInvoke(new Action(() =>
                            {
                                if (!_instanceStopping && MainWindow is MainWindow mw) mw.ShowMainWindow();
                            }));
                        }
                        else if (idx == 1) // --exit 优雅退出指令
                        {
                            Dispatcher.BeginInvoke(new Action(() =>
                            {
                                if (!_instanceStopping && MainWindow is MainWindow mw) mw.ExitApplicationFromExternal();
                            }));
                        }
                    }
                }
                catch { }
            })
            { IsBackground = true, Name = "Maxxing.SingleInstanceListener" };
            listener.Start();
            return true;
        }
        catch
        {
            // 锁对象创建失败时：普通启动保守放行一次；--restarted 模式下不冒险双开
            if (waitMilliseconds > 0) { Shutdown(0); return false; }
            return true;
        }
    }

    /// <summary>向同版本正在运行的实例发送内部优雅退出信号（--exit 命令行入口）。返回退出码：0 成功/无实例，5 超时未释放锁，6 旧版不支持 IPC。</summary>
    private static int SendGracefulExitSignalAndWait(int timeoutMs)
    {
        string suffix = Storage.IsDevEdition ? ".Dev" : "";
        string mutexName = "Local\\Maxxing.SingleInstance" + suffix;
        string exitName = "Local\\Maxxing.GracefulExit" + suffix;

        bool hasExitListener = false;
        try
        {
            using var ev = EventWaitHandle.OpenExisting(exitName);
            ev.Set();
            hasExitListener = true;
        }
        catch (WaitHandleCannotBeOpenedException) { }
        catch { }

        bool mutexFree = IsSingleInstanceMutexFree(mutexName, hasExitListener ? timeoutMs : 800);
        if (hasExitListener) return mutexFree ? 0 : 5;
        return mutexFree ? 0 : 6;
    }

    private static bool IsSingleInstanceMutexFree(string mutexName, int timeoutMs)
    {
        long deadline = Environment.TickCount64 + Math.Max(0, timeoutMs);
        while (true)
        {
            try
            {
                using var m = Mutex.OpenExisting(mutexName);
                try
                {
                    int slice = 0;
                    if (timeoutMs > 0)
                    {
                        long remain = deadline - Environment.TickCount64;
                        if (remain <= 0) return false;
                        slice = (int)Math.Min(150, remain);
                    }
                    if (m.WaitOne(slice))
                    {
                        m.ReleaseMutex();
                        return true;
                    }
                }
                catch (AbandonedMutexException)
                {
                    try { m.ReleaseMutex(); } catch { }
                    return true;
                }
            }
            catch (WaitHandleCannotBeOpenedException)
            {
                return true; // 互斥锁句柄已全部关闭 = 持有进程已退出
            }
            catch (UnauthorizedAccessException)
            {
                return false;
            }
            catch
            {
                return false;
            }

            if (Environment.TickCount64 >= deadline) return false;
            Thread.Sleep(100);
        }
    }

    public void ReleaseSingleInstance()
    {
        _instanceStopping = true;
        try { _showEvent?.Set(); } catch { }
        try { _instanceMutex?.ReleaseMutex(); } catch { }
        try { _instanceMutex?.Dispose(); } catch { }
        _instanceMutex = null;
        try { _showEvent?.Dispose(); } catch { }
        _showEvent = null;
        try { _exitEvent?.Dispose(); } catch { }
        _exitEvent = null;
    }

    protected override void OnExit(ExitEventArgs e)
    {
        foreach (Window w in Windows.Cast<Window>().ToList())
        {
            try
            {
                if (w is MainWindow mw) mw.PrepareForFinalExit();
                else w.Close();
            }
            catch { }
        }
        ReleaseSingleInstance();
        base.OnExit(e);
    }

    private static void RunUnitTests(string[] args)
    {
        string outPath = args.SkipWhile(a => a != "--out").Skip(1).FirstOrDefault()
                         ?? Path.Combine(Path.GetTempPath(), "Maxxing_unittest.json");
        var results = new List<object>();
        int passed = 0, total = 0;

        void Check(string name, bool ok, string detail = "")
        {
            total++;
            if (ok) passed++;
            results.Add(new { name, ok, detail });
        }

        // --- VersionMath.TryCompare ---
        bool Cmp(string a, string b, int expect)
        {
            bool ok = VersionMath.TryCompare(a, b, out int c) && Math.Sign(c) == expect;
            return ok;
        }
        Check("1.37.6 < 2.40.20", Cmp("1.37.6", "2.40.20", -1));
        Check("8.02 > 8.0", Cmp("8.02", "8.0", 1));
        Check("1.0.0.0 < 26334.1703.5459.7547", Cmp("1.0.0.0", "26334.1703.5459.7547", -1));
        Check("1.113.0 == 1.113.0", Cmp("1.113.0", "1.113.0", 0));
        Check("1.0.0-beta < 1.0.0", Cmp("1.0.0-beta", "1.0.0", -1));
        Check("1.2026.203.300 < 1.2026.1201.200", Cmp("1.2026.203.300", "1.2026.1201.200", -1));
        Check("v1.2.3 == 1.2.3", Cmp("v1.2.3", "1.2.3", 0));
        Check("14.51.36247.0 < 14.52.37029.0", Cmp("14.51.36247.0", "14.52.37029.0", -1));
        Check("非版本号不可比较", !VersionMath.TryCompare("abc", "1.0", out _));
        Check("Unknown 不是版本号", !VersionMath.LooksLikeVersion("Unknown"));
        Check("占位版本对识别", VersionMath.IsPlaceholderPair("1.0.0.0", "26334.1703.5459.7547"));
        Check("普通版本对不误判为占位", !VersionMath.IsPlaceholderPair("1.0.0", "1.2.0"));
        Check("同主次版本 8.0 / 8.0.0.1", VersionMath.SameMajorMinor("8.0.0.1", "8.0"));

        // --- 版本号清洗 / 版本目录名 ---
        Check("清洗 0.137.0+gee72a20", VersionMath.SanitizeVersion("0.137.0+gee72a20") == "0.137.0");
        Check("清洗 6, 43, 18, 2", VersionMath.SanitizeVersion("6, 43, 18, 2") == "6.43.18.2");
        Check("清洗 1.19.0+65", VersionMath.SanitizeVersion("1.19.0+65") == "1.19.0");
        Check("清洗 1.0.0.0 (winblue…)", VersionMath.SanitizeVersion("1.0.0.0 (winblue.141024-1500)") == "1.0.0.0");
        Check("版本目录 v1.1.1.12", VersionMath.ParseVersionFolderName("v1.1.1.12") == "1.1.1.12");
        Check("版本目录 5.13.2", VersionMath.ParseVersionFolderName("5.13.2") == "5.13.2");
        Check("版本目录 8.9.0.13361", VersionMath.ParseVersionFolderName("8.9.0.13361") == "8.9.0.13361");
        Check("日期目录不是版本目录", VersionMath.ParseVersionFolderName("2026-10-26-14-15-17") == "");
        Check("普通目录不是版本目录", VersionMath.ParseVersionFolderName("cef") == "");
        Check("QQ 版本目录 9.9.38-55173", VersionMath.ParseVersionFolderName("9.9.38-55173") == "9.9.38.55173");
        Check("QQ 9.9.38.55173 == 9.9.38.55173 -> Intercepted", St("9.9.38.55173", "9.9.38.55173", "热更新当前版本 versions\\config.json") == Maxxing.Models.VerifyStatus.Intercepted);

        // --- Decide 规则矩阵（现行：实际安装版本 + 依据来源） ---
        VerifyStatus St(string i, string a, string? s = null) => ScanService.Decide(i, a, s).status;
        Check("正常可更新 -> Verified", St("1.96.2", "1.113.0", "应用清单 package.json") == Maxxing.Models.VerifyStatus.Verified);
        Check("哔哩哔哩 热更新 1.21.1 -> 1.21.2 Verified", St("1.21.1", "1.21.2", "热更新版本状态") == Maxxing.Models.VerifyStatus.Verified);
        Check("哔哩哔哩 已是 1.21.1 -> Intercepted", St("1.21.1", "1.21.1", "热更新版本状态") == Maxxing.Models.VerifyStatus.Intercepted);
        Check("豆包 清单 2.39.22 -> 2.40.20 Verified", St("2.39.22", "2.40.20", "应用清单 app\\manifest.json") == Maxxing.Models.VerifyStatus.Verified);
        Check("WorkBuddy 版本目录 5.13.2 == 5.13.2 -> Intercepted", St("5.13.2", "5.13.2", "版本目录 5.13.2") == Maxxing.Models.VerifyStatus.Intercepted);
        Check("占位版本 -> Uncertain", St("1.0.0.0", "26334.1703.5459.7547") == Maxxing.Models.VerifyStatus.Uncertain);
        Check("Unknown -> Uncertain", St("Unknown", "9.0.30729.6161") == Maxxing.Models.VerifyStatus.Uncertain);
        Check("版本相同 -> Intercepted", St("2.0.0", "2.0.0") == Maxxing.Models.VerifyStatus.Intercepted);
        Check("实际版本更高 -> Intercepted", St("3.0.0", "2.9.0") == Maxxing.Models.VerifyStatus.Intercepted);
        Check("8.0.0.1 < 8.02 -> Verified", St("8.0.0.1", "8.02", "主程序文件 Bandizip.exe") == Maxxing.Models.VerifyStatus.Verified);
        var epicManifestParsed = WingetShowParser.Parse("已找到 Epic Games Launcher (Legacy) [EpicGames.EpicGamesLauncher]\n版本: 1.3.210.0\n描述:\n  The Epic Games Launcher provides access to the Epic Games Store.\n\n  As of December 22, 2026, Winget (The CLI tool) lists this legacy version as being an update for the new Preview launcher. Such a listing is a false positive.\n主页: https://epicgames.com/\n安装程序类型: wix\n发布日期: 2026-09-24");
        Check("理由里写明依据来源", ScanService.Decide("1.21.1", "1.21.2", "热更新版本状态").reason.Contains("热更新版本状态")
            && epicManifestParsed != null && WingetShowParser.IsFalsePositiveNote(epicManifestParsed.Description)
            && !WingetShowParser.IsFalsePositiveNote("Microsoft Visual Studio Code is a code editor.")
            && ScanService.IsMsStoreMislinkedToDesktop("msstore", new RegEntry { HasValidInstallRegistration = true, KeyPath = @"HKCU\Software\Microsoft\Windows\CurrentVersion\Uninstall\x_is1" })
            && !ScanService.IsMsStoreMislinkedToDesktop("msstore", null)
            && !ScanService.IsMsStoreMislinkedToDesktop("winget", new RegEntry { HasValidInstallRegistration = true, KeyPath = @"HKCU\Software\x" }));

        // --- 绿色版 / 便携版判定规则 ---
        Check("绿色版：Program Files 不算独立目录", PortableRules.IsSystemLikeDir(@"C:\Program Files\Foo"));
        Check("绿色版：AppData 不算独立目录", PortableRules.IsSystemLikeDir(@"C:\Users\me\AppData\Local\Programs\X"));
        Check("绿色版：盘符根目录不算独立目录", PortableRules.IsSystemLikeDir(@"D:\"));
        Check("绿色版：D:\\FigmaPortable 是独立目录", !PortableRules.IsSystemLikeDir(@"D:\FigmaPortable"));
        Check("绿色版：unins000.exe 是卸载程序", PortableRules.IsBadExeName("unins000.exe") && PortableRules.HasUninstallerName("unins000.exe"));
        Check("绿色版：Uninstall.exe 是卸载程序", PortableRules.HasUninstallerName("Uninstall.exe")
            && PortableRules.HasUninstallerName("Uninstall 剪映.exe") && PortableRules.HasUninstallerName("卸载哔哩哔哩.exe")
            && !PortableRules.HasUninstallerName("uninstshell.exe") && !PortableRules.HasUninstallerName("uninstall_helper.exe")
            && PortableRules.LooksLikeInstallerPackage("keyshot_win64_2023.1_12.0.0.184.exe", "KeyShot", "KeyShot Installer", 1494964800)
            && !PortableRules.LooksLikeInstallerPackage("Bandizip.exe", "Bandizip", "Bandizip", 90000000));
        Check("绿色版：wpsupdate.exe 不是主程序", PortableRules.IsBadExeName("wpsupdate.exe"));
        Check("绿色版：Set-up.exe 不是主程序", PortableRules.IsBadExeName("Set-up.exe"));
        Check("绿色版：带版本号的安装包名不算主程序", PortableRules.IsBadExeName("atk-v-device-2.3.45.exe"));
        Check("绿色版：LicenseServer 目录不算独立软件目录", PortableRules.IsSystemLikeDir(@"C:\Luxion_License_Server") && PortableRules.IsSystemLikeDir(@"C:\NX6-NX2007LicenseServer\Bin"));
        Check("绿色版：installol.exe 不是主程序", PortableRules.IsBadExeName("installol.exe"));
        Check("绿色版：License 守护进程产品名被排除", PortableRules.IsBadProductName("DEMO daemon") && PortableRules.IsHiddenRuntimeDirPath(@"D:\.workbuddy\native-host") && PortableRules.IsHiddenRuntimeDirPath(@"C:\Users\me\.config\tool") && !PortableRules.IsHiddenRuntimeDirPath(@"D:\FigmaPortable") && !PortableRules.IsHiddenRuntimeDirPath(@"D:\Tools\v1.2") && PortableRules.IsNativeHostExeName("browser-extension-native-host.exe") && !PortableRules.IsNativeHostExeName("Figma.exe"));
        Check("绿色版：Figma.exe / Photoshop.exe 可作主程序", !PortableRules.IsBadExeName("Figma.exe") && !PortableRules.IsBadExeName("Photoshop.exe"));
        Check("绿色版名称匹配：Antigravity 2.41.3 ↔ Antigravity", PortableRules.NameMatches("Antigravity 2.41.3", new[] { "Antigravity" }));
        Check("绿色版名称匹配：Figma Agent ↛ Figma", !PortableRules.NameMatches("Figma Agent", new[] { "Figma" })
            && RegistryService.NormalizeIdentity("Figma Agent") != RegistryService.NormalizeIdentity("Figma")
            && RegistryService.NormalizeIdentity("7-Zip") != RegistryService.NormalizeIdentity("Zip")
            && RegistryService.NormalizeIdentity("剪映专业版 8.9.0.13361") == RegistryService.NormalizeIdentity("剪映专业版"));
        Check("绿色版名称匹配：剪映专业版 ↔ 剪映专业版", PortableRules.NameMatches("剪映专业版", new[] { "剪映专业版" }));
        Check("绿色版名称匹配：图吧工具箱2025.07 ↔ 图吧工具箱", PortableRules.NameMatches("图吧工具箱2025.07", new[] { "图吧工具箱" }));
        Check("绿色版名称匹配：WizTree v4.34 ↔ WizTree", PortableRules.NameMatches("WizTree v4.34", new[] { "WizTree" }));
        Check("绿色版目录覆盖：ARP 子目录命中", PortableRules.DirCoveredBy(@"X:\ExampleApp\data", new[] { @"X:\ExampleApp" })
            && !PortableRules.DirCoveredBy(@"X:\Tools", new[] { @"X:\Tools\App1" })
            && PortableRules.IsInsideDir(@"D:\App\sub", @"D:\App") && !PortableRules.IsInsideDir(@"D:\Other", @"D:\")
            && PortableRules.IsDirectlyUnderDriveRoot(@"D:\cc-switch.exe", @"D:\") && !PortableRules.IsDirectlyUnderDriveRoot(@"D:\Tools\x.exe", @"D:\")
            && RegistryService.IsSystemLikeOrCacheDir(@"C:\Windows\System32\msiexec.exe")
            && RegistryService.IsSystemLikeOrCacheDir(@"C:\ProgramData\Package Cache\{11111111-2222-3333-4444-555555555555}\setup.exe")
            && !RegistryService.IsSystemLikeOrCacheDir(@"D:\Apps\Foo")
            && RegistryService.Match("KeyShot Studio", @"ARP\Machine\X64\KeyShot", "2026", new List<RegEntry> {
                new() { Hive = "HKCU", SubName = "KeyShot", DisplayName = "KeyShot Studio", DisplayVersion = "2025", NormName = RegistryService.NormalizeName("KeyShot Studio"), HasValidInstallRegistration = false },
                new() { Hive = "HKLM", SubName = "KeyShot", DisplayName = "KeyShot Studio", DisplayVersion = "2026", NormName = RegistryService.NormalizeName("KeyShot Studio"), HasValidInstallRegistration = true }
            })?.Hive == "HKLM"
            && RegistryService.Match("KeyShot Studio", @"ARP\User\X64\KeyShot", "2026", new List<RegEntry> {
                new() { Hive = "HKCU", SubName = "KeyShot", DisplayName = "KeyShot Studio", DisplayVersion = "2025", NormName = RegistryService.NormalizeName("KeyShot Studio"), HasValidInstallRegistration = false },
                new() { Hive = "HKLM", SubName = "KeyShot", DisplayName = "KeyShot Studio", DisplayVersion = "2026", NormName = RegistryService.NormalizeName("KeyShot Studio"), HasValidInstallRegistration = true }
            })?.Hive == "HKCU"
            && RegistryService.Match("Microsoft Visual C++ Redistributable (x64)", "Microsoft.VisualCPlusPlus.x64", "14.40", new List<RegEntry> {
                new() { Hive = "HKLM", SubName = "x86redist", DisplayName = "Microsoft Visual C++ Redistributable (x86)", DisplayVersion = "14.40", NormName = RegistryService.NormalizeName("Microsoft Visual C++ Redistributable (x86)"), HasValidInstallRegistration = true }
            }) == null);
        Check("绿色版目录覆盖：同名不同盘不误伤", !PortableRules.DirCoveredBy(@"C:\Program Files\Bandizip", new[] { @"X:\Bandizip" }));
        Check("绿色版目录覆盖：忽略盘符根目录线索", !PortableRules.DirCoveredBy(@"X:\FigmaPortable", new[] { "X:\\" }));
        Check("绿色版便携特征：Portable 目录名", PortableRules.HasPortableMarker("FigmaPortable", false, false));
        Check("绿色版便携特征：单文件目录", PortableRules.HasPortableMarker("SampleTool", true, false));
        Check("绿色版便携特征：普通目录不算", !PortableRules.HasPortableMarker("SampleTool", false, false));
        Check("绿色版体积格式化", PortableRules.FormatSize(5 * 1048576) == "5.0 MB");
        Check("绿色版：版本号等价比较（4.5.0 / 4.5.0.0 / v4.5.0.0）", PortableRules.VersionEquals("4.5.0", "4.5.0.0") && PortableRules.VersionEquals("v4.5.0.0", "4.5.0.0") && !PortableRules.VersionEquals("4.5.0.0", "4.6.0.0"));
        var emptyMsiSet = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        Check("绿色版：便携启动器命名识别", PortableRules.IsLauncherName("SimpleMindPortable.exe") && PortableRules.IsLauncherName("AppLauncher.exe") && !PortableRules.IsLauncherName("Photoshop.exe")
            && PortableRules.IsLauncherStub("AppLauncher.exe", 300 * 1024) && PortableRules.IsLauncherStub("SimpleMindPortable.exe", 400 * 1024)
            && !PortableRules.IsLauncherStub("EpicGamesLauncher.exe", 110L * 1024 * 1024)
            && !RegistryService.IsMsiRegistration("", "\"C:\\ProgramData\\Package Cache\\{9a6ce18d-11c0-4452-aa35-9f2b8437c686}\\VC_redist.x86.exe\" /uninstall", "", "{9a6ce18d-11c0-4452-aa35-9f2b8437c686}", emptyMsiSet)
            && !RegistryService.IsMsiRegistration("", "\"C:\\Users\\u\\AppData\\Local\\Epic Games\\Launcher\\EpicGamesLauncherSetup.exe\" --uninstall", "", "{D0769F44-D459-450F-B084-CAE38062C75B}", emptyMsiSet)
            && RegistryService.IsMsiRegistration("1", "MsiExec.exe /I{11111111-2222-3333-4444-555555555555}", "", "{11111111-2222-3333-4444-555555555555}", new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "{11111111-2222-3333-4444-555555555555}" })
            && OccupancyService.GetProcessPath(Environment.ProcessId).Length > 0);
        // --- 绿色版判定（v2.6.2 重做）：暂存目录、目录链接、安装包残留 ---
        Check("绿色版：App.new-{GUID} 是更新暂存目录", PortableRules.IsStagingDirName(@"D:\PortableApp.new-{11111111-2222-3333-4444-555555555555}"));
        Check("绿色版：App.old / App.tmp 是暂存目录", PortableRules.IsStagingDirName("Foo.old") && PortableRules.IsStagingDirName("Bar.tmp") && PortableRules.IsStagingDirName("Baz.new"));
        Check("绿色版：正常目录名不算暂存目录", !PortableRules.IsStagingDirName("PortableApp1.0") && !PortableRules.IsStagingDirName("FigmaPortable") && !PortableRules.IsStagingDirName("Antigravity") && !PortableRules.IsStagingDirName("WPS Office"));
        Check("绿色版：无链接的路径原样返回", PortableRules.ResolveRealPath(@"D:\FigmaPortable") == @"D:\FigmaPortable");
        string jyApps = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "JianyingPro", "Apps");
        bool jyIsLink = false;
        try { jyIsLink = Directory.Exists(jyApps) && (File.GetAttributes(jyApps) & FileAttributes.ReparsePoint) != 0; } catch { }
        string jyReal = PortableRules.ResolveRealPath(jyApps);
        Check("绿色版：目录链接展开成真实路径", !jyIsLink || (jyReal.Length > 3 && !jyReal.Equals(jyApps, StringComparison.OrdinalIgnoreCase)));
        string wpsLink = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86), "WPS Office");
        bool wpsIsLink = false;
        try { wpsIsLink = Directory.Exists(wpsLink) && (File.GetAttributes(wpsLink) & FileAttributes.ReparsePoint) != 0; } catch { }
        string wpsReal = PortableRules.ResolveRealPath(wpsLink);
        Check("绿色版：目录链接展开后与登记目录重合", !wpsIsLink || PortableRules.DirCoveredBy(wpsReal, new[] { wpsReal }) && !wpsReal.Equals(wpsLink, StringComparison.OrdinalIgnoreCase));

        // --- winget 误报修复：卸载登记写回 ---
        var kp = ArpRepairService.ParseKeyPath(@"LocalMachine\SOFTWARE\WOW6432Node\Microsoft\Windows\CurrentVersion\Uninstall\QQ");
        Check("修复：解析卸载登记路径（HKLM）", kp != null && kp.Value.hive == Microsoft.Win32.RegistryHive.LocalMachine && kp.Value.subKey.EndsWith(@"Uninstall\QQ"));
        var kp2 = ArpRepairService.ParseKeyPath(@"CurrentUser\Software\Microsoft\Windows\CurrentVersion\Uninstall\BFD312E9-1019-4F57-9F44-F86246833B50");
        Check("修复：解析卸载登记路径（HKCU）", kp2 != null && kp2.Value.hive == Microsoft.Win32.RegistryHive.CurrentUser);
        Check("修复：不可识别的登记路径返回空", ArpRepairService.ParseKeyPath(@"D:\not-a-reg-path") == null && ArpRepairService.ParseKeyPath("") == null);
        Check("修复：脱掉图标路径的 ,0 后缀", ArpRepairService.IconExe(@"D:\Tools\QQ.exe,0") == @"D:\Tools\QQ.exe" && ArpRepairService.IconExe("\"C:\\A\\b.exe\"") == @"C:\A\b.exe");
        Check("修复：解析卸载命令里的 exe 路径", ArpRepairService.CommandExe("\"D:\\AppDir\\Uninstall.exe\"") == @"D:\AppDir\Uninstall.exe" && ArpRepairService.CommandExe(@"C:\A\unins000.exe /SILENT") == @"C:\A\unins000.exe");
        const string testKey = @"Software\MaxxingRepairTest";
        try
        {
            using (var k = Microsoft.Win32.Registry.CurrentUser.CreateSubKey(testKey))
            {
                k!.SetValue("DisplayVersion", "5.12.3");
                k.SetValue("DisplayName", "TestApp 5.12.3");
                k.SetValue("DisplayIcon", @"C:\no-such-dir\TestApp.exe,0");
                k.SetValue("UninstallString", "\"C:\\no-such-dir\\Uninstall.exe\"");
            }
            string fakeDir = Path.Combine(Path.GetTempPath(), "MaxxingRepairTestDir");
            Directory.CreateDirectory(fakeDir);
            string fakeExe = Path.Combine(fakeDir, "TestApp.exe");
            string fakeUn = Path.Combine(fakeDir, "Uninstall.exe");
            File.WriteAllText(fakeExe, "x");
            File.WriteAllText(fakeUn, "x");
            var rr = ArpRepairService.RepairCore(@"CurrentUser\" + testKey, "5.13.2", fakeExe, fakeDir);
            using var k2 = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(testKey);
            Check("修复：把实际版本写回 DisplayVersion", rr.Success && (k2!.GetValue("DisplayVersion") as string) == "5.13.2");
            Check("修复：显示名称里的旧版本号一起更新", (k2!.GetValue("DisplayName") as string) == "TestApp 5.13.2");
            Check("修复：失效的图标与卸载路径改回实际位置", (k2.GetValue("DisplayIcon") as string) == fakeExe + ",0" && (k2.GetValue("UninstallString") as string) == "\"" + fakeUn + "\"");
            Check("修复：改动逐条记录", rr.Changes.Count == 4);
            try { Directory.Delete(fakeDir, true); } catch { }
        }
        finally
        {
            try { Microsoft.Win32.Registry.CurrentUser.DeleteSubKeyTree(testKey, false); } catch { }
        }

        // --- 解除占用规则 ---
        Check("占用：同目录文件属于目标目录", OccupancyRules.IsUnderDirectory(@"C:\Apps\Foo\foo.exe", @"C:\Apps\Foo"));
        Check("占用：大小写不敏感", OccupancyRules.IsUnderDirectory(@"c:\apps\foo\sub\a.dll", @"C:\Apps\FOO\"));
        Check("占用：Foo2 不属于 Foo", !OccupancyRules.IsUnderDirectory(@"C:\Apps\Foo2\foo.exe", @"C:\Apps\Foo"));
        Check("占用：目录外文件不匹配", !OccupancyRules.IsUnderDirectory(@"C:\Apps\Bar\foo.exe", @"C:\Apps\Foo"));
        Check("占用：lsass 受保护", OccupancyRules.IsProtectedName("lsass.exe"));
        Check("占用：explorer 可谨慎关闭", !OccupancyRules.IsProtectedName("explorer.exe") && OccupancyRules.ClassifyRisk("explorer.exe", false, false) == OccupancyRisk.Caution);
        Check("占用：目录内普通进程建议关闭", OccupancyRules.ClassifyRisk("PeripheralService.exe", true, false) == OccupancyRisk.Safe && OccupancyRules.DefaultSelected(OccupancyRisk.Safe));
        Check("占用：目录外进程谨慎关闭且默认不选", OccupancyRules.ClassifyRisk("hook.exe", false, false) == OccupancyRisk.Caution && !OccupancyRules.DefaultSelected(OccupancyRisk.Caution));
        Check("占用：受保护进程不可选", OccupancyRules.ClassifyRisk("csrss.exe", true, false) == OccupancyRisk.Protected && !OccupancyRules.DefaultSelected(OccupancyRisk.Protected));
        Check("占用：系统服务受保护", OccupancyRules.ClassifyRisk("随便", true, true, "rpcss") == OccupancyRisk.Protected);
        Check("占用：过宽目录被拒绝", OccupancyRules.IsTooBroadDirectory(@"C:\") && OccupancyRules.IsTooBroadDirectory(@"C:\Program Files") && OccupancyRules.IsTooBroadDirectory(Environment.GetFolderPath(Environment.SpecialFolder.Windows)));
        Check("占用：具体软件目录可诊断", !OccupancyRules.IsTooBroadDirectory(@"D:\FigmaPortable") && !OccupancyRules.IsTooBroadDirectory(@"C:\Users\me\AppData\Local\Programs\PeripheralService"));
        Check("占用：识别文件占用类报错", OccupancyRules.LooksLikeLockFailure("winget 退出码 0x80070020：另一个程序正在使用此文件") && OccupancyRules.LooksLikeLockFailure("Access is denied"));
        Check("占用：普通网络报错不误判", !OccupancyRules.LooksLikeLockFailure("winget 退出码 0x80072EE7：网络超时"));
        Check("占用：服务 ImagePath 去引号和参数", OccupancyRules.NormalizeServiceImagePath("\"C:\\Program Files\\Foo\\FooSvc.exe\" -k netsvcs") == @"C:\Program Files\Foo\FooSvc.exe");
        Check("占用：服务 ImagePath 去 \\??\\ 前缀", OccupancyRules.NormalizeServiceImagePath(@"\??\C:\Foo\svc.exe") == @"C:\Foo\svc.exe");
        var protectedItem = new OccupierItem { Name = "lsass.exe", Risk = OccupancyRisk.Protected, IsSelected = true };
        Check("占用：受保护项即使赋值也不选中", !protectedItem.IsSelected && !protectedItem.CanSelect && protectedItem.RiskLabel == "受保护");
        var safeItem = new OccupierItem { Name = "Foo.exe", Pid = 1234, Risk = OccupancyRisk.Safe, SourceLabel = "安装目录进程", IsSelected = true };
        Check("占用：占用者信息展示", safeItem.IsSelected && safeItem.MetaLine.Contains("PID 1234") && safeItem.RiskLabel == "建议关闭");

        // --- 外设电量 ---
        string sampleHex = "0000006D00000063000000680000006F00000073000000650000003A000000760000003900000070000000720000006F00000032";
        Check("外设：UTF-32 十六进制 key 解码", PeripheralBatteryService.DecodeHistoryKey(sampleHex) == "mchose:v9pro2");
        Check("外设：非法 key 不崩溃", PeripheralBatteryService.DecodeHistoryKey("xyz") == "" && PeripheralBatteryService.DecodeHistoryKey("") == "");
        string histFile = Path.Combine(Path.GetTempPath(), "Maxxing_hist_" + Guid.NewGuid().ToString("N") + ".tsv");
        try
        {
            long u1 = DateTimeOffset.Now.AddMinutes(-30).ToUnixTimeSeconds();
            long u2 = DateTimeOffset.Now.AddMinutes(-5).ToUnixTimeSeconds();
            File.WriteAllLines(histFile, new[]
            {
                $"{u1}\t{sampleHex}\t55\t0",
                $"{u2}\t{sampleHex}\t66\t0",
                $"{u2}\tplain:key\t77\t1"
            });
            var parsed = PeripheralBatteryService.ParseBatteryHistory(histFile);
            Check("外设：历史文件 hex key 解码后与设备 key 对齐",
                parsed.TryGetValue("mchose:v9pro2", out var hit) && hit.Count == 2 && hit[0].Percent == 55 && hit[1].Percent == 66
                && parsed.TryGetValue("plain:key", out var plain) && plain.Count == 1 && plain[0].Charging);
        }
        finally { try { File.Delete(histFile); } catch { } }
        var now = DateTime.Now;
        var pd = new PeripheralDevice
        {
            Name = "测试耳机", Kind = PeripheralKind.Headset, Via = "2.4 GHz 接收器", Percent = 80, Live = true,
            History = new List<BatterySample>
            {
                new() { Time = now.AddHours(-2), Percent = 80 },
                new() { Time = now.AddHours(-1), Percent = 70 },
                new() { Time = now.AddMinutes(-10), Percent = 60 },
                new() { Time = now.AddDays(-3), Percent = 90 },
            }
        };
        Check("外设：24 小时统计与曲线数据", pd.Last24h.Count == 3 && pd.Has24hChart && pd.HistorySummary24h.Contains("最高 80%") && pd.HistorySummary24h.Contains("最低 60%") && pd.HistorySummary24h.Contains("平均 70%"));
        Check("外设：7 天统计包含更早采样", pd.Last7d.Count == 4 && pd.Has7dChart && pd.HistorySummary7d.Contains("最高 90%"));
        Check("外设：状态标签", pd.KindLabel == "耳机" && pd.StatusLabel == "实时" && pd.PercentText == "80%" && pd.StatusLine.Contains("2.4 GHz 接收器"));
        var ps = new PeripheralSnapshot { LowThreshold = 20 };
        ps.Devices.Add(new PeripheralDevice { Name = "低电鼠标", Percent = 15, Connected = true, Charging = false });
        ps.Devices.Add(new PeripheralDevice { Name = "充电耳机", Percent = 10, Connected = true, Charging = true });
        ps.Devices.Add(new PeripheralDevice { Name = "离线键盘", Percent = 5, Connected = false });
        Check("外设：低电量只统计已连接且未充电设备", ps.LowCount == 1 && ps.LowDevices[0].Name == "低电鼠标" && ps.Summary.Contains("1 个电量偏低"));
        Check("外设：CSV 转义正确", PeripheralBatteryService.Csv("耳机,Pro \"X\"") == "\"耳机,Pro \"\"X\"\"\"" && PeripheralBatteryService.Csv("普通") == "普通");
        Check("外设：无设备时如实空态", !new PeripheralSnapshot().Available && new PeripheralSnapshot().Summary.Contains("尚未发现"));

        // --- 品牌图形（胶囊与品牌卡用的 logo） ---
        Check("外设：内置至少 26 个品牌的矢量 logo（含迈从）", BrandLogos.Count >= 26 && (BrandLogos.For("mchose")?.Length ?? 0) > 60 && BrandLogos.For("razer") != null && BrandLogos.For("unknownbrand") == null);
        bool allLogoParse = true; string badLogo = "";
        foreach (var lk in BrandLogos.Keys)
        {
            try
            {
                var lg = System.Windows.Media.Geometry.Parse(BrandLogos.For(lk)!);
                var lb = lg.Bounds;
                if (lg.IsEmpty() || lb.Width < 4 || lb.Height < 2.5) { allLogoParse = false; badLogo = lk; }
            }
            catch { allLogoParse = false; badLogo = lk; }
        }
        Check("外设：内置 logo 路径都能解析且尺寸合理", allLogoParse, badLogo);
        Check("外设：logo 表的键都对得上品牌表", BrandLogos.Keys.All(k => string.Equals(PeripheralBrands.Match(k + ":dev", null)?.Key, k, StringComparison.OrdinalIgnoreCase)));
        var brandGroups = PeripheralBrands.BuildGroups(new[]
        {
            new PeripheralDevice { Key = "mchose:v9pro2", Name = "MCHOSE V9 Pro 2", Kind = PeripheralKind.Headset, Percent = 62 },
            new PeripheralDevice { Key = "dareu:em901", Name = "DAREU EM901", Kind = PeripheralKind.Mouse, Percent = 70 },
        });
        var mchoseGroup = brandGroups.FirstOrDefault(x => x.Key == "mchose");
        var noLogoGroup = brandGroups.FirstOrDefault(x => x.Key == "dareu");
        Check("外设：归组带着品牌 logo，没收录的品牌 logo 为空", mchoseGroup != null && mchoseGroup.Logo == BrandLogos.For("mchose") && noLogoGroup != null && noLogoGroup.Logo == "");
        Check("外设：没有 logo 的品牌用通用图形兜底，不再用首字母占位",
            BrandGlyph.Neutral(System.Windows.Media.Colors.White, 24) != null
            && BrandGlyph.Capsule(null, "RAPOO", "#2F6BFF", 17) is FrameworkElement);
        Check("外设：ATK / AULA / HECATE 收录官方矢量 logo 且带原始 viewBox",
            (BrandLogos.For("atk")?.Length ?? 0) > 100
            && (BrandLogos.For("aula")?.Length ?? 0) > 100
            && (BrandLogos.For("hecate")?.Length ?? 0) > 100
            && BrandLogos.ViewBox("atk") == (66, 32)
            && BrandLogos.ViewBox("aula") == (520, 322)
            && BrandLogos.ViewBox("hecate") == (300, 300)
            && BrandLogoAdditions.All.Count == 3);
        Check("外设：品牌表扩到百余条并内置 50 个以上矢量 logo",
            BrandLogos.Count >= 50
            && BrandLogos.For("dareu") == null
            && PeripheralBrands.Match("hid:1234:5678", "DAREU EM901")?.Key == "dareu");
        Check("外设：新增品牌与官方 logo 能按名称/前缀正确命中",
            PeripheralBrands.Match("hid:1234:5678", "ROG Keris Wireless")?.Key == "rog"
            && PeripheralBrands.Match("hid:1234:5678", "Alienware AW610M")?.Key == "alienware"
            && PeripheralBrands.Match("hid:1234:5678", "Beats Solo 4")?.Key == "beats"
            && PeripheralBrands.Match("hid:1234:5678", "Keychron Q1 HE")?.Key == "keychron"
            && PeripheralBrands.Match("hid:1234:5678", "8BitDo Ultimate")?.Key == "8bitdo"
            && PeripheralBrands.Match("hid:1234:5678", "Turtle Beach Stealth")?.Key == "turtlebeach"
            && PeripheralBrands.Match("hid:1234:5678", "Wooting 60HE")?.Key == "wooting"
            && PeripheralBrands.Match("hid:1234:5678", "Rapoo VT9")?.Key == "rapoo"
            && PeripheralBrands.Match("hid:1234:5678", "Zowie EC2")?.Key == "zowie"
            && PeripheralBrands.Match("hid:1234:5678", "SOMIC G941")?.Key == "somic"
            && BrandLogos.For("rog")?.Length > 100
            && BrandLogos.For("rapoo")?.Length > 100
            && BrandLogos.For("8bitdo")?.Length > 100
            && BrandLogos.For("keychron")?.Length > 100);
        var drvNames = Maxxing.Services.Battery.BatteryEngine.Drivers.Select(d => d.Name).ToList();
        int iHidStd = drvNames.IndexOf("标准 HID 电量页");
        int iAuto = drvNames.IndexOf("通用协议自动探测");
        int iInv = drvNames.IndexOf("通用外设识别");
        Check("外设：通用协议自动探测已注册在标准电量页之后、通用外设识别之前",
            iHidStd >= 0 && iAuto > iHidStd && iInv > iAuto
            && drvNames.Contains("AULA / MCHOSE BY 无线键盘协议")
            && drvNames.Contains("SONiX 无线键盘协议")
            && drvNames.Contains("ATK / VXE Bitmouse 协议"));
        Check("外设：G3M PRO / HERO 68 HE / ATK 按 key 或产品名正确归组",
            PeripheralBrands.Match("hecate:g3mpro", "G3M PRO")?.Key == "hecate"
            && PeripheralBrands.Match("hid:372e:103e", "HERO 68 HE")?.Key == "aula"
            && PeripheralBrands.Match("atk_keyboard:5088", "ATK V75X")?.Key == "atk"
            && PeripheralBrands.Match("hid:1234:5678", "ATK Mouse")?.Key == "atk");
        Check("外设：复合外设按主接口判类型，不会被副集合带偏",
            Maxxing.Services.Battery.BatteryUtil.KindFromCollections(new List<Maxxing.Services.Battery.HidCollection>
            {
                new() { Vid = 1, Pid = 2, Iface = 0, UsagePage = 1, Usage = 6 },
                new() { Vid = 1, Pid = 2, Iface = 1, UsagePage = 1, Usage = 2 },
            }, 1, 2) == Maxxing.Services.Battery.DeviceKind.Keyboard
            && Maxxing.Services.Battery.BatteryUtil.KindFromCollections(new List<Maxxing.Services.Battery.HidCollection>
            {
                new() { Vid = 1, Pid = 2, Iface = 0, UsagePage = 1, Usage = 2 },
                new() { Vid = 1, Pid = 2, Iface = 1, UsagePage = 1, Usage = 6 },
            }, 1, 2) == Maxxing.Services.Battery.DeviceKind.Mouse);
        {
            var invCtx = new Maxxing.Services.Battery.PollContext { CurrentDriver = "通用外设识别" };
            invCtx.Colls.Add(new Maxxing.Services.Battery.HidCollection { Path = @"\\?\hid#vid_372e&pid_103e&mi_00#x", Vid = 0x372E, Pid = 0x103E, Iface = 0, UsagePage = 1, Usage = 6, Product = "HERO 68 HE", ContainerId = "c1" });
            invCtx.Colls.Add(new Maxxing.Services.Battery.HidCollection { Path = @"\\?\hid#vid_372e&pid_103e&mi_01&col01#x", Vid = 0x372E, Pid = 0x103E, Iface = 1, UsagePage = 1, Usage = 2, Product = "HERO 68 HE", ContainerId = "c1" });
            invCtx.Colls.Add(new Maxxing.Services.Battery.HidCollection { Path = @"\\?\hid#vid_0c45&pid_1234&mi_00#x", Vid = 0x0C45, Pid = 0x1234, Iface = 0, UsagePage = 1, Usage = 2, Product = "USB Input Device", ContainerId = "c2" });
            invCtx.Colls.Add(new Maxxing.Services.Battery.HidCollection { Path = @"\\?\hid#elan050a&col01#x", Vid = 0x04F3, Pid = 0x050A, Iface = 0, UsagePage = 1, Usage = 2, Product = "ELAN Input Device" });
            Maxxing.Services.Battery.Driver_HidInventory.Poll(invCtx);
            var inv = invCtx.Out.SingleOrDefault();
            Check("外设：未适配的外部 HID 外设也会列出，通用名与内置触控板被过滤",
                invCtx.Out.Count == 1 && inv != null && inv.Name == "HERO 68 HE"
                && inv.Kind == Maxxing.Services.Battery.DeviceKind.Keyboard
                && inv.Unsupported && inv.Connected && inv.Percent == -1 && inv.Driver == "通用外设识别");
        }
        Check("外设：深色品牌色在胶囊里提亮，亮色品牌色保持原样",
            BrandGlyph.Lift(System.Windows.Media.Color.FromRgb(17, 17, 17)).R > 130
            && BrandGlyph.Lift(System.Windows.Media.Color.FromRgb(37, 99, 235)) == System.Windows.Media.Color.FromRgb(37, 99, 235));
        Check("外设：新增品牌按协议 key 前缀或名称正确归组",
            PeripheralBrands.Match("rog:0b05", null)?.Key == "rog"
            && PeripheralBrands.Match("ps:0e53", null)?.Key == "playstation"
            && PeripheralBrands.Match("g435:0x", null)?.Key == "logitech"
            && PeripheralBrands.Match("atk_keyboard:5088", null)?.Key == "atk"
            && PeripheralBrands.Match("flydigi:vader4", "Flydigi Vader 4 Pro")?.Key == "flydigi"
            && PeripheralBrands.Match("unknown:1", "普通设备") == null);
        Check("外设：飞智内置官方矢量标志", (BrandLogos.For("flydigi")?.Length ?? 0) > 200);
        Check("外设：WGI 电池容量比换算为百分比",
            Maxxing.Services.Battery.WgiBattery.PercentFromCapacity(700, 1000) == 70
            && Maxxing.Services.Battery.WgiBattery.PercentFromCapacity(400, 1000) == 40
            && Maxxing.Services.Battery.WgiBattery.PercentFromCapacity(1000, 1000) == 100
            && Maxxing.Services.Battery.WgiBattery.PercentFromCapacity(100, 0) == -1);
        Check("外设：蓝牙 Xbox 协议手柄识别（含飞智 045E:02FD）",
            Maxxing.Services.Battery.Driver_Xinput.IsBluetoothXbox(0x045E, 0x02FD, 0x0002)
            && !Maxxing.Services.Battery.Driver_Xinput.IsBluetoothXbox(0x045E, 0x02FD, 0x0000)
            && !Maxxing.Services.Battery.Driver_Xinput.IsBluetoothXbox(0x37D7, 0x2401, 0x0002));
        Check("外设：原生轮询引擎登记了全部厂商驱动与回退", Maxxing.Services.Battery.BatteryEngine.Drivers.Count(d => d.Vendor) >= 50 && Maxxing.Services.Battery.BatteryEngine.Drivers.Any(d => !d.Vendor && d.Name.Contains("HID")));

        // --- 外设电量引擎：自动探测安全阀 / 退避 / 刷新策略 / 新鲜度 / 每设备提醒 ---
        Check("外设：自动探测硬排除（手柄与已知错帧设备）",
            Maxxing.Services.Battery.AutoDetectPolicy.NeverProbe(0x054C, 0x1234)
            && Maxxing.Services.Battery.AutoDetectPolicy.NeverProbe(0x045E, 0x02FD)
            && Maxxing.Services.Battery.AutoDetectPolicy.NeverProbe(0x057E, 0x2009)
            && Maxxing.Services.Battery.AutoDetectPolicy.NeverProbe(0x0ECB, 0x20D9)
            && Maxxing.Services.Battery.AutoDetectPolicy.NeverProbe(0x03F0, 0x0D93)
            && Maxxing.Services.Battery.AutoDetectPolicy.NeverProbe(0x3554, 0xFA09)
            && Maxxing.Services.Battery.AutoDetectPolicy.NeverProbe(0x3554, 0xFB40)
            && Maxxing.Services.Battery.AutoDetectPolicy.NeverProbe(0x1915, 0xAC0B)
            && !Maxxing.Services.Battery.AutoDetectPolicy.NeverProbe(0x373B, 0x1234));
        Check("外设：bootloader/升级模式名称被跳过（isp/ota 只按整词匹配）",
            Maxxing.Services.Battery.AutoDetectPolicy.LooksLikeBootloader("ATK DFU Mode")
            && Maxxing.Services.Battery.AutoDetectPolicy.LooksLikeBootloader("Keyboard Firmware Upgrade")
            && Maxxing.Services.Battery.AutoDetectPolicy.LooksLikeBootloader("ISP Device")
            && Maxxing.Services.Battery.AutoDetectPolicy.LooksLikeBootloader("OTA-device")
            && !Maxxing.Services.Battery.AutoDetectPolicy.LooksLikeBootloader("Display Mouse")
            && !Maxxing.Services.Battery.AutoDetectPolicy.LooksLikeBootloader("HERO 68 HE")
            && !Maxxing.Services.Battery.AutoDetectPolicy.LooksLikeBootloader(""));
        Check("外设：错帧排除表覆盖已分配其它协议的产品（Compx / Semico 不误碰）",
            Maxxing.Services.Battery.AutoDetectNotCompx.Count >= 190
            && Maxxing.Services.Battery.AutoDetectNotCompx.Contains(0x373B, 0x135C)
            && Maxxing.Services.Battery.AutoDetectNotCompx.Contains(0x33E4, 0x0017)
            && Maxxing.Services.Battery.AutoDetectNotCompx.Contains(0x3554, 0xFA09)
            && !Maxxing.Services.Battery.AutoDetectPolicy.ShouldTry("compx", 0x373B, 0x135C, 1000000)
            && !Maxxing.Services.Battery.AutoDetectPolicy.ShouldTry("semico", 0x373B, 0x135C, 1000000));
        Check("外设：自动探测退避阶梯（前两次立即，第 3/4/5 次 5/10/20 分钟）",
            Maxxing.Services.Battery.AutoDetectPolicy.DelayAfterMisses(1) == 0
            && Maxxing.Services.Battery.AutoDetectPolicy.DelayAfterMisses(2) == 0
            && Maxxing.Services.Battery.AutoDetectPolicy.DelayAfterMisses(3) == 300
            && Maxxing.Services.Battery.AutoDetectPolicy.DelayAfterMisses(4) == 600
            && Maxxing.Services.Battery.AutoDetectPolicy.DelayAfterMisses(5) == 1200);
        {
            Maxxing.Services.Battery.AutoDetectPolicy.PersistenceEnabled = false;
            Maxxing.Services.Battery.AutoDetectPolicy.ResetForTests();
            ushort v = 0x1234, p = 0x5678;
            long t = 1_000_000;
            bool try1 = Maxxing.Services.Battery.AutoDetectPolicy.ShouldTry("compx", v, p, t);
            Maxxing.Services.Battery.AutoDetectPolicy.Record("compx", v, p, false, false, t, persist: false);
            Maxxing.Services.Battery.AutoDetectPolicy.Record("compx", v, p, false, false, t, persist: false);
            bool try3 = Maxxing.Services.Battery.AutoDetectPolicy.ShouldTry("compx", v, p, t);
            Maxxing.Services.Battery.AutoDetectPolicy.Record("compx", v, p, false, false, t, persist: false);
            bool block5m = !Maxxing.Services.Battery.AutoDetectPolicy.ShouldTry("compx", v, p, t + 299)
                           && Maxxing.Services.Battery.AutoDetectPolicy.ShouldTry("compx", v, p, t + 300);
            Maxxing.Services.Battery.AutoDetectPolicy.Record("compx", v, p, false, false, t + 300, persist: false);
            Maxxing.Services.Battery.AutoDetectPolicy.Record("compx", v, p, false, false, t + 900, persist: false);
            Maxxing.Services.Battery.AutoDetectPolicy.Record("compx", v, p, false, false, t + 2100, persist: false);
            bool hourly = !Maxxing.Services.Battery.AutoDetectPolicy.ShouldTry("compx", v, p, t + 2100 + 3599)
                          && Maxxing.Services.Battery.AutoDetectPolicy.ShouldTry("compx", v, p, t + 2100 + 3600);
            Check("外设：自动探测退避生效，第 6 次失败后每小时才再试", try1 && try3 && block5m && hourly);

            ushort pidPin = 0x9999;
            Maxxing.Services.Battery.AutoDetectPolicy.Record("compx", v, pidPin, false, true, t, persist: false);
            bool pinOk = Maxxing.Services.Battery.AutoDetectPolicy.ShouldTry("compx", v, pidPin, t)
                         && !Maxxing.Services.Battery.AutoDetectPolicy.ShouldTry("telink", v, pidPin, t);
            for (int i = 0; i < 4; i++) Maxxing.Services.Battery.AutoDetectPolicy.Record("compx", v, pidPin, false, true, t, persist: false);
            bool pinPace = !Maxxing.Services.Battery.AutoDetectPolicy.ShouldTry("compx", v, pidPin, t + 1199)
                           && Maxxing.Services.Battery.AutoDetectPolicy.ShouldTry("compx", v, pidPin, t + 1200);
            Check("外设：只答休眠/离线的设备钉住该协议族，最多 20 分钟问一次且其它族不得碰", pinOk && pinPace,
                $"pinOk={pinOk} pinPace={pinPace} a={Maxxing.Services.Battery.AutoDetectPolicy.ShouldTry("compx", v, pidPin, t + 1199)} b={Maxxing.Services.Battery.AutoDetectPolicy.ShouldTry("compx", v, pidPin, t + 1200)}");

            ushort pidConf = 0xAAAA;
            Maxxing.Services.Battery.AutoDetectPolicy.Record("yjx", v, pidConf, true, false, t, persist: false);
            bool confOk = Maxxing.Services.Battery.AutoDetectPolicy.IsConfirmed("yjx", v, pidConf)
                          && Maxxing.Services.Battery.AutoDetectPolicy.ShouldTry("yjx", v, pidConf, t + 99999)
                          && !Maxxing.Services.Battery.AutoDetectPolicy.ShouldTry("compx", v, pidConf, t + 99999);
            Check("外设：确认成功的协议族被记住，之后只问这个族", confOk);
            Maxxing.Services.Battery.AutoDetectPolicy.ResetForTests();
            Maxxing.Services.Battery.AutoDetectPolicy.PersistenceEnabled = true;
        }
        {
            var mon = new Maxxing.Services.Battery.BatteryRefreshMonitor();
            var okList = new List<PeripheralDevice> { new() { Key = "a", Connected = true, Percent = 80 } };
            mon.BeginStartup();
            long s0 = mon.DelayAfterPoll(okList, 30000); mon.OnWaitFinished(true);
            long s1 = mon.DelayAfterPoll(okList, 30000); mon.OnWaitFinished(true);
            long s2 = mon.DelayAfterPoll(okList, 30000); mon.OnWaitFinished(true);
            long s3 = mon.DelayAfterPoll(okList, 30000);
            Check("外设：启动后按 3/7/15 秒追查再回到 30 秒常规轮询",
                s0 == 3000 && s1 == 7000 && s2 == 15000 && s3 == 30000 && mon.Mode == Maxxing.Services.Battery.BatteryRefreshMode.Idle);

            var pendingList = new List<PeripheralDevice> { new() { Key = "a", Connected = true, Percent = null } };
            var readyList = new List<PeripheralDevice> { new() { Key = "a", Connected = true, Percent = 80 } };
            mon.BeginResume(new[] { "a" });
            long r0 = mon.DelayAfterPoll(pendingList, 30000);
            bool notDoneWhilePending = mon.Mode == Maxxing.Services.Battery.BatteryRefreshMode.Resume;
            mon.OnWaitFinished(true);
            long r1 = mon.DelayAfterPoll(readyList, 30000);
            Check("外设：睡眠唤醒后按 3/5/10/15 秒追查，醒来前醒着的设备都回来才结束",
                r0 == 3000 && notDoneWhilePending && r1 == 30000 && mon.Mode == Maxxing.Services.Battery.BatteryRefreshMode.Idle);

            mon.BeginArrival(new[] { "a" });
            var arrivalList = new List<PeripheralDevice>
            {
                new() { Key = "a", Connected = true, Percent = 80 },
                new() { Key = "b", Connected = true, Percent = 55 },
            };
            long a0 = mon.DelayAfterPoll(arrivalList, 30000);
            Check("外设：插上新设备后拿到新读数即结束追查", a0 == 30000 && mon.Mode == Maxxing.Services.Battery.BatteryRefreshMode.Idle);

            mon.BeginStartup();
            for (int i = 0; i < 3; i++) mon.OnWaitFinished(false);
            int stepBefore = mon.Step;
            mon.OnWaitFinished(false);
            Check("外设：每步最多被 4 次设备事件提前唤醒，防止总线抖动死循环",
                stepBefore == 0 && mon.Step == 1
                && !Maxxing.Services.Battery.BatteryRefreshMonitor.Pending(new PeripheralDevice { Connected = true, Unsupported = true }));
        }
        Check("外设：读数新鲜度阈值（3 分钟延迟 / 10 分钟过期，随轮询间隔放大）",
            Maxxing.Services.Battery.ReadingFreshness.Classify(0, 1000, 30000) == Maxxing.Services.Battery.ReadingFreshnessState.Unknown
            && Maxxing.Services.Battery.ReadingFreshness.Classify(1000, 1000 + 179999, 30000) == Maxxing.Services.Battery.ReadingFreshnessState.Fresh
            && Maxxing.Services.Battery.ReadingFreshness.Classify(1000, 1000 + 180000, 30000) == Maxxing.Services.Battery.ReadingFreshnessState.Delayed
            && Maxxing.Services.Battery.ReadingFreshness.Classify(1000, 1000 + 600000, 30000) == Maxxing.Services.Battery.ReadingFreshnessState.Stale
            && Maxxing.Services.Battery.ReadingFreshness.Classify(1000, 1000 + 1199999, 600000) == Maxxing.Services.Battery.ReadingFreshnessState.Fresh
            && Maxxing.Services.Battery.ReadingFreshness.Classify(1000, 1000 + 1200000, 600000) == Maxxing.Services.Battery.ReadingFreshnessState.Delayed);
        {
            var cached = new PeripheralDevice { Percent = 80, Live = false, Connected = true, LastKnownAt = DateTime.Now.AddMinutes(-5), Asleep = false };
            Check("外设：宽限期内的旧读数不再冒充实时",
                cached.StatusLabel == "缓存读数" && cached.PercentCaption == "缓存读数" && cached.IsCachedReading && cached.ReadingTimeText.Contains("缓存读数"));
            var disabled = new List<Maxxing.Services.Battery.BatteryAlerts.Input>
            {
                new() { Key = "ut-low-disabled", Name = "禁用提醒设备", Connected = true, Percent = 5, AlertThreshold = -1 },
                new() { Key = "ut-low-custom", Name = "高阈值设备", Connected = true, Percent = 32, AlertThreshold = 35 },
            };
            var alerts = Maxxing.Services.Battery.BatteryAlerts.Evaluate(disabled, 20);
            Check("外设：每设备低电提醒覆盖（可关闭、可自定义阈值）",
                !alerts.Any(a => a.Key == "ut-low-disabled")
                && alerts.Any(a => a.Key == "ut-low-custom" && a.Kind == Maxxing.Services.Battery.BatteryAlertKind.Low));
            Maxxing.Services.Battery.BatteryAlerts.Reset("ut-low-disabled");
            Maxxing.Services.Battery.BatteryAlerts.Reset("ut-low-custom");
        }

        // --- 软件推荐 ---
        var recs = RecommendationCatalog.BuildAll();
        Check("推荐：清单至少 12 款且每款都有 https 官网", recs.Count >= 12 && recs.All(a => a.OfficialUrl.StartsWith("https://") && a.Description.Length > 10));
        Check("推荐：清单字段齐全，带标准候选路径与主程序 exe 别名", recs.Count >= 12 && recs.All(a => a.Name.Length > 0 && a.Tagline.Length > 0 && a.OfficialUrl.StartsWith("https://") && a.CandidatePaths.Count > 0 && a.CandidatePaths.All(p => p.StartsWith(@"C:\Program Files", StringComparison.OrdinalIgnoreCase)) && a.ExeNames.Count > 0 && a.ExeNames.All(n => n.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))));
        Check("推荐：exe 别名清单与各条目一致", recs.SelectMany(a => a.ExeNames).Distinct(StringComparer.OrdinalIgnoreCase).All(n => RecommendationCatalog.AllExeNames.Contains(n, StringComparer.OrdinalIgnoreCase)));
        Check("推荐：图标/安装路径清洗（引号与图标索引）",
            InstalledSoftwareInventory.CleanPath("\"D:\\LightC\\LightC.exe\"") == @"D:\LightC\LightC.exe"
            && InstalledSoftwareInventory.CleanPath(@"D:\Folia\Folia.exe,0") == @"D:\Folia\Folia.exe"
            && InstalledSoftwareInventory.CleanPath("\"C:\\Program Files\\Foo Bar\\app.exe\",0") == @"C:\Program Files\Foo Bar\app.exe"
            && InstalledSoftwareInventory.CleanPath("\"D:\\viap\"") == @"D:\viap");
        Check("推荐：winget id 不含空格且命令格式正确", recs.Where(a => a.WingetId.Length > 0).All(a => !a.WingetId.Contains(' ') && a.WingetCommand == $"winget install --id {a.WingetId} -e"));
        Check("推荐：分类覆盖文件、系统、看图和科研", new[] { "文件与磁盘", "卸载与系统", "看图与设计", "科研工具" }.All(c => recs.Any(a => a.Category == c)));

        // --- AI 额度 ---
        var ws = new List<UsageSession>
        {
            new() { LastActive = new DateTime(2026, 12, 18, 10, 0, 0), Credits = 10.5m, Turns = 3 },
            new() { LastActive = new DateTime(2026, 12, 16, 9, 0, 0), Credits = 4.5m, Turns = 2 },
            new() { LastActive = new DateTime(2026, 11, 30, 9, 0, 0), Credits = 7m, Turns = 1 },
        };
        var d18 = new DateTime(2026, 12, 18);
        Check("额度：周一作为一周起点", AiUsageMath.WeekStart(d18) == new DateTime(2026, 12, 14) && AiUsageMath.WeekStart(new DateTime(2026, 12, 14)) == new DateTime(2026, 12, 14) && AiUsageMath.WeekStart(new DateTime(2026, 12, 20)) == new DateTime(2026, 12, 14));
        Check("额度：WorkBuddy 今日/本周/累计", AiUsageMath.WorkBuddySum(ws, d18) == 10.5m && AiUsageMath.WorkBuddySum(ws, new DateTime(2026, 12, 14)) == 15m && AiUsageMath.WorkBuddySum(ws) == 22m);
        var ds = new List<UsageSession>
        {
            new() { LastActive = d18.AddHours(9), InputTokens = 1_000_000, OutputTokens = 200_000, CacheReadTokens = 10_000_000, EstimatedCostUsd = 0.3m },
            new() { LastActive = new DateTime(2026, 12, 10), InputTokens = 500_000, OutputTokens = 100_000, CacheReadTokens = 5_000_000, EstimatedCostUsd = 0.1m },
        };
        var sumToday = AiUsageMath.DeepSeekSum(ds, d18);
        var sumAll = AiUsageMath.DeepSeekSum(ds);
        Check("额度：DeepSeek token 与成本按时间窗汇总", sumToday.Total == 11_200_000 && sumToday.Input == 1_000_000 && sumToday.Output == 200_000 && sumToday.CacheRead == 10_000_000 && sumToday.Cost == 0.3m && sumAll.Total == 16_800_000 && sumAll.Cost == 0.4m);
        Check("额度：豆包手动明细按日期汇总", AiUsageMath.DoubaoSum(new[] { new ManualUsageEntry { Date = d18, Amount = 12.5m }, new ManualUsageEntry { Date = d18.AddDays(-2), Amount = 7.5m }, new ManualUsageEntry { Date = d18.AddDays(-20), Amount = 3m } }, d18) == 12.5m && AiUsageMath.DoubaoSum(new[] { new ManualUsageEntry { Date = d18, Amount = 12.5m }, new ManualUsageEntry { Date = d18.AddDays(-2), Amount = 7.5m } }, new DateTime(2026, 12, 14)) == 20m);
        Check("额度：数字格式化", AiUsageMath.FormatTokens(197_020_000) == "1.97 亿" && AiUsageMath.FormatTokens(12_345) == "1.23 万" && AiUsageMath.FormatCredit(1234.5m) == "1,234.50" && AiUsageMath.FormatCredit(25.13m) == "25.13" && AiUsageMath.FormatUsd(1.735m) == "$1.735");
        var snap = AiUsageService.Load();
        if (Storage.IsDevEdition)
        {
            Check("开发版：未配置时不读取本机 WorkBuddy 会话", snap.WorkBuddySessions.Count == 0 && snap.WorkBuddyError.Length == 0);
            Check("开发版：未配置时不读取本机 DeepSeek 会话", snap.DeepSeekSessions.Count == 0 && snap.DeepSeekError.Length == 0);
            Check("开发版：未配置时不读取本机余额与插件缓存", !snap.DeepSeekBalanceCny.HasValue && !snap.WorkBuddyBalanceRemaining.HasValue);
        }
        else
        {
            Check("额度：真实读取 WorkBuddy 会话额度", snap.WorkBuddyError.Length == 0 && snap.WorkBuddySessions.Count > 0 && snap.WorkBuddySessions.All(s => (s.Credits ?? 0) > 0 && s.Turns > 0));
            Check("额度：真实读取 DeepSeek token 与客户端余额缓存", snap.DeepSeekError.Length == 0 && snap.DeepSeekSessions.Count > 0 && snap.DeepSeekSessions.Sum(s => s.TotalTokens) > 0 && (snap.DeepSeekBalanceCny is null || snap.DeepSeekBalanceCny >= 0), snap.DeepSeekBalanceCny.HasValue ? $"balance={snap.DeepSeekBalanceCny}" : "本机 LevelDB 未保留 platform-balance 键（会话 token 已正常读取）");
            Check("额度：本机 WorkBuddy 插件缓存余额可读", snap.WorkBuddyBalanceRemaining.HasValue && snap.WorkBuddyBalanceRemaining > 0 && snap.WorkBuddyBalanceTotal.HasValue);
        }

        // --- 多平台实时额度解析（Codex / Gemini / 豆包方舟）---
        var codexSample = "{\"plan_type\":\"plus\",\"rate_limit\":{\"primary_window\":{\"used_percent\":25,\"limit_window_seconds\":18000,\"reset_at\":1893456000},\"secondary_window\":{\"used_percent\":60,\"limit_window_seconds\":604800,\"reset_at\":1893974400}},\"credits\":{\"has_credits\":true,\"unlimited\":false,\"balance\":12.5}}";
        var cq = AiQuotaService.ParseCodexUsage(codexSample);
        Check("额度解析：Codex 5 小时/每周窗口与剩余百分比", cq.State == QuotaState.Ok && cq.Plan == "Plus" && cq.Windows.Count == 2 && cq.Windows[0].Label == "5 小时" && Math.Abs(cq.Windows[0].RemainingPercent - 75) < 0.001 && cq.Windows[1].Label == "每周" && Math.Abs(cq.Windows[1].RemainingPercent - 40) < 0.001 && cq.Headline == "75%" && cq.DetailLine.Contains("$12.5"));
        Check("额度解析：窗口长度标签", AiQuotaService.WindowLabel(18000) == "5 小时" && AiQuotaService.WindowLabel(604800) == "每周" && AiQuotaService.WindowLabel(86400) == "24 小时" && AiQuotaService.WindowLabel(2592000) == "每月");
        var arkSample = "{\"viewer\":{\"auth_method\":\"oauth\"},\"items\":[{\"product\":\"coding-plan\",\"subscribed\":true,\"periods\":[{\"label\":\"session\",\"percent\":40,\"reset_at\":1893456000},{\"label\":\"weekly\",\"percent\":70}]}]}";
        var aq = AiQuotaService.ParseArkcliUsage(arkSample);
        Check("额度解析：豆包方舟 Coding Plan 周期", aq.State == QuotaState.Ok && aq.Plan == "Coding Plan" && aq.Windows.Count == 2 && aq.Windows[0].Label == "5 小时" && Math.Abs(aq.Windows[0].RemainingPercent - 60) < 0.001 && aq.Windows[1].Label == "本周" && Math.Abs(aq.Windows[1].RemainingPercent - 30) < 0.001 && aq.Headline == "30%");
        var arkNone = AiQuotaService.ParseArkcliUsage("{\"viewer\":{\"auth_method\":\"none\"},\"items\":[]}");
        Check("额度解析：豆包方舟未登录识别", arkNone.State == QuotaState.NotConfigured && arkNone.StatusText == "未登录");
        var gemSample = "{\"buckets\":[{\"modelId\":\"gemini-2.5-pro\",\"remainingFraction\":0.8,\"resetTime\":\"2030-01-01T00:00:00Z\"},{\"modelId\":\"gemini-2.5-flash\",\"remainingFraction\":0.95},{\"modelId\":\"gemini-2.5-flash-lite\",\"remainingFraction\":0.6}]}";
        var gq = AiQuotaService.ParseGeminiQuota(gemSample, "a@b.com", "Free");
        Check("额度解析：Gemini Pro/Flash/Flash Lite 分桶", gq.State == QuotaState.Ok && gq.Windows.Count == 3 && gq.Windows[0].Label == "Pro" && Math.Abs(gq.Windows[0].RemainingPercent - 80) < 0.001 && gq.Windows[1].Label == "Flash" && gq.Windows[2].Label == "Flash Lite" && gq.Headline == "60%" && gq.DetailLine.StartsWith("a@b.com"));
        var resetAt = AiQuotaService.ParseResetHeader("1h30m");
        Check("额度解析：Reset 时长请求头", resetAt.HasValue && Math.Abs((resetAt.Value - DateTime.Now.AddMinutes(90)).TotalMinutes) < 2);
        var claudeSample = "{\"five_hour\":{\"utilization\":22,\"resets_at\":\"2030-01-01T00:00:00Z\"},\"seven_day\":{\"utilization\":64.5,\"resets_at\":\"2030-01-07T00:00:00Z\"},\"seven_day_opus\":null}";
        var clq = AiQuotaService.ParseClaudeUsage(claudeSample);
        Check("额度解析：Claude 5 小时/每周窗口", clq.State == QuotaState.Ok && clq.Windows.Count == 2 && clq.Windows[0].Label == "5 小时" && Math.Abs(clq.Windows[0].RemainingPercent - 78) < 0.001 && Math.Abs(clq.Windows[1].RemainingPercent - 35.5) < 0.001 && clq.Headline == "78%");
        var copilotSample = "{\"copilot_plan\":\"individual\",\"quota_reset_date\":\"2030-01-01\",\"quota_snapshots\":{\"premium_interactions\":{\"entitlement\":300,\"remaining\":225,\"percent_remaining\":75,\"unlimited\":false},\"chat\":{\"entitlement\":50,\"remaining\":45,\"percent_remaining\":90,\"unlimited\":false}}}";
        var cpp = AiQuotaService.ParseCopilotUsage(copilotSample);
        Check("额度解析：GitHub Copilot 请求快照", cpp.State == QuotaState.Ok && cpp.Plan == "Individual" && cpp.Windows.Count == 2 && Math.Abs(cpp.Windows[0].RemainingPercent - 75) < 0.001 && cpp.Windows[0].Detail == "225 / 300 次" && cpp.Headline == "75%");
        var cursorSample = "{\"gpt-4\":{\"numRequests\":40,\"maxRequestUsage\":200},\"startOfMonth\":\"2030-01-01T00:00:00Z\"}";
        var cur = AiQuotaService.ParseCursorUsage(cursorSample);
        Check("额度解析：Cursor 本月请求", cur.State == QuotaState.Ok && cur.Windows.Count == 1 && Math.Abs(cur.Windows[0].RemainingPercent - 80) < 0.001 && cur.Headline == "80%" && cur.Windows[0].Detail == "40 / 200 次");
        var kimiSample = "{\"data\":{\"available_balance\":14.55,\"voucher_balance\":2,\"cash_balance\":12.55,\"currency\":\"CNY\"}}";
        var km = AiQuotaService.ParseKimiBalance(kimiSample);
        Check("额度解析：Kimi 账户余额", km.State == QuotaState.Ok && km.Headline == "¥14.55" && km.HeadlineLabel == "余额" && km.Windows.Count == 3);
        var orSample = "{\"data\":{\"total_credits\":20,\"total_usage\":5}}";
        var orr = AiQuotaService.ParseOpenRouterCredits(orSample);
        Check("额度解析：OpenRouter 余额与百分比", orr.State == QuotaState.Ok && orr.Headline == "$15.00" && Math.Abs((orr.Percent ?? 0) - 75) < 0.001 && orr.Windows[0].Detail == "$15.00 / $20.00");
        var orKey = AiQuotaService.ParseOpenRouterKey("{\"data\":{\"limit\":10,\"usage\":2.5,\"limit_remaining\":7.5}}");
        Check("额度解析：OpenRouter /key 限额", orKey.State == QuotaState.Ok && orKey.Headline == "$7.50" && Math.Abs((orKey.Percent ?? 0) - 75) < 0.001);
        var dsBal = AiQuotaService.ParseDeepSeekBalance("{\"is_available\":true,\"balance_infos\":[{\"currency\":\"CNY\",\"total_balance\":\"110.00\",\"granted_balance\":\"10.00\",\"topped_up_balance\":\"100.00\"}]}");
        Check("额度解析：DeepSeek 官方余额", dsBal.State == QuotaState.Ok && dsBal.Headline == "¥110.00" && dsBal.HeadlineLabel == "余额" && dsBal.Windows.Count == 3 && dsBal.Windows[0].Detail == "¥110.00");
        var mmPlan = AiQuotaService.ParseMinimaxPlan("{\"model_remains\":[{\"model_name\":\"general\",\"current_interval_remaining_percent\":88,\"current_weekly_remaining_percent\":93,\"end_time\":1893456000000,\"weekly_end_time\":1893974400000}],\"base_resp\":{\"status_code\":0,\"status_msg\":\"success\"}}");
        Check("额度解析：MiniMax Token Plan 5 小时/每周", mmPlan.State == QuotaState.Ok && mmPlan.Windows.Count == 2 && Math.Abs(mmPlan.Windows[0].RemainingPercent - 88) < 0.001 && Math.Abs(mmPlan.Windows[1].RemainingPercent - 93) < 0.001 && mmPlan.Headline == "88%" && mmPlan.Windows[0].ResetAt.HasValue);
        var mmPlanOld = AiQuotaService.ParseMinimaxPlan("{\"model_remains\":[{\"model_name\":\"general\",\"current_interval_total_count\":100,\"current_interval_usage_count\":25}]}");
        Check("额度解析：MiniMax 旧版计数结构兼容", mmPlanOld.State == QuotaState.Ok && Math.Abs(mmPlanOld.Windows[0].RemainingPercent - 75) < 0.001);
        var mmBal = AiQuotaService.ParseMinimaxBalance("{\"account_balance\":{\"available_amount\":\"12.34\",\"currency\":\"USD\"}}");
        Check("额度解析：MiniMax 按量余额回退", mmBal.State == QuotaState.Ok && mmBal.Headline == "$12.34");
        var zpQ = AiQuotaService.ParseZhipuQuota("{\"code\":200,\"success\":true,\"data\":{\"level\":\"pro\",\"limits\":[{\"type\":\"TOKENS_LIMIT\",\"unit\":3,\"number\":5,\"percentage\":35,\"nextResetTime\":1893456000000},{\"type\":\"TOKENS_LIMIT\",\"unit\":6,\"number\":1,\"percentage\":60},{\"type\":\"TIME_LIMIT\",\"unit\":5,\"percentage\":10}]}}");
        Check("额度解析：智谱 GLM Coding Plan 5 小时/每周/MCP", zpQ.State == QuotaState.Ok && zpQ.Windows.Count == 3 && zpQ.Windows[0].Label == "5 小时" && Math.Abs(zpQ.Windows[0].RemainingPercent - 65) < 0.001 && zpQ.Windows[1].Label == "每周" && Math.Abs(zpQ.Windows[1].RemainingPercent - 40) < 0.001 && zpQ.Windows[2].Label == "MCP 月度" && zpQ.Headline == "65%" && zpQ.Plan.Contains("Pro"));
        var xaiBal = AiQuotaService.ParseGrokBalance("{\"total\":{\"val\":-2433,\"currency\":\"USD\"}}");
        Check("额度解析：xAI 管理接口预付余额", xaiBal.State == QuotaState.Ok && xaiBal.Headline == "$24.33" && xaiBal.Windows.Count == 1);
        Check("额度解析：智谱 HTTP 200 包体里的 code=401 识别为 Key 无效", AiQuotaService.IsAuthFailureBody("{\"code\":401,\"msg\":\"令牌已过期或验证不正确\",\"success\":false}"));
        Check("额度解析：MiniMax HTTP 200 包体里的 status_code=1004 识别为 Key 无效", AiQuotaService.IsAuthFailureBody("{\"base_resp\":{\"status_code\":1004,\"status_msg\":\"login fail: Please carry the API secret key\"}}"));
        Check("额度解析：未订阅套餐的业务错误不误判为 Key 无效", !AiQuotaService.IsAuthFailureBody("{\"base_resp\":{\"status_code\":1013,\"status_msg\":\"no subscription\"}}") && !AiQuotaService.IsAuthFailureBody("{\"code\":200,\"success\":true,\"data\":{}}"));
        Check("额度：所有显示 Key 输入框的平台都接入了真实联网检测", AiQuotaConfig.Guides.Where(g => g.ShowKey).All(g => AiQuotaService.HasLiveFetch(g.Id)));
        Check("额度：没有公开接口的平台不再显示无法使用的 Key 输入框", AiQuotaConfig.Guides.Where(g => g.IsNoteOnly).All(g => !g.ShowKey && g.ShowExtra && g.ExtraLabel.Length > 0));
        var staleSrc = new NetworkQuotaResult { Id = "kimi", State = QuotaState.Ok, StatusText = "实时", Headline = "88%", FetchedAt = DateTime.Now.AddHours(-2) };
        var staleCopy = AiQuotaService.WithCache(staleSrc, DateTime.Now, "网络不可用");
        Check("额度：刷新失败沿用缓存时保留原始抓取时间并标明缓存",
            staleCopy.FetchedAt == staleSrc.FetchedAt && staleCopy.IsStale && staleCopy.StatusText == "缓存" && staleCopy.Headline == "88%" && staleCopy.Hint.Contains("缓存"));
        var localSnap = new AiUsageSnapshot { WorkBuddyBalanceRemaining = 50, WorkBuddyBalanceTotal = 100, WorkBuddyBalanceUpdated = "12:00" };
        AiQuotaService.ApplyToSnapshot(localSnap, new List<NetworkQuotaResult>());
        var wbLocal = localSnap.Quotas.First(q => q.Id == "workbuddy");
        Check("额度：本机余额缓存不冒充联网实时", wbLocal.IsLive && !wbLocal.NetworkLive && wbLocal.StatusText == "本地缓存");
        Check("额度：关键平台都在联网检测清单内", new[] { "deepseek", "doubao", "zhipu", "minimax", "grok", "kimi", "openrouter", "codex", "gemini", "claude", "copilot", "cursor" }.All(AiQuotaService.HasLiveFetch));
        AiQuotaService.ApplyToSnapshot(snap, new List<NetworkQuotaResult>());
        Check("额度：统一平台清单包含 20 个常见 AI Agent 平台", snap.Quotas.Count == 20 && new[] { "workbuddy", "deepseek", "doubao", "codex", "gemini", "claude", "copilot", "cursor", "kimi", "openrouter", "qwen", "zhipu", "minimax", "grok", "windsurf", "trae", "qoder", "codebuddy", "antigravity", "cline" }.All(id => snap.Quotas.Any(q => q.Id == id)) && (Storage.IsDevEdition || (snap.Quotas.First(q => q.Id == "workbuddy").State == QuotaState.Ok && snap.Quotas.First(q => q.Id == "deepseek").State == QuotaState.Ok)));
        Check("额度：每个平台都有品牌 logo 且白嫖榜 20 个平台全部使用内嵌官方原版图标（非手绘占位）",
            snap.Quotas.All(q => Maxxing.ProviderLogos.Create(q.Id, 24) != null)
            && AiFreeTierCatalog.Platforms.Count == 20
            && AiFreeTierCatalog.Platforms.All(p => p.LogoId != "doubao")
            && AiFreeTierCatalog.Platforms.All(p =>
            {
                var asset = Maxxing.ProviderLogos.OfficialAssetName(p.LogoId);
                if (asset == null) return false;
                try
                {
                    var uri = new Uri($"pack://application:,,,/Assets/Quota/{asset}", UriKind.Absolute);
                    var sri = Application.GetResourceStream(uri);
                    if (sri == null) return false;
                    using var st = sri.Stream;
                    var bmp = new System.Windows.Media.Imaging.BitmapImage();
                    bmp.BeginInit(); bmp.CacheOption = System.Windows.Media.Imaging.BitmapCacheOption.OnLoad; bmp.StreamSource = st; bmp.EndInit();
                    if (bmp.PixelWidth < 48 || bmp.PixelHeight < 48) return false;
                }
                catch { return false; }
                return ContainsTaggedLogo(Maxxing.ProviderLogos.Create(p.LogoId, 32), asset);
            }));

        static bool ContainsTaggedLogo(DependencyObject node, string asset)
        {
            if (node is System.Windows.Controls.Image { Tag: string tag } && tag == "official-logo:" + asset) return true;
            int n = VisualTreeHelper.GetChildrenCount(node);
            for (int i = 0; i < n; i++)
                if (ContainsTaggedLogo(VisualTreeHelper.GetChild(node, i), asset)) return true;
            return false;
        }
        Check("额度：未知平台也返回通用图标而非字母", Maxxing.ProviderLogos.Create("unknown-platform-xyz", 24) != null);
        var (iconPath1, iconIndex1) = IconService.ParseLocation("\"C:\\Program Files\\Foo\\foo.exe\",-101");
        var (iconPath2, iconIndex2) = IconService.ParseLocation(@"C:\Foo\bar.exe,12");
        var (iconPath3, iconIndex3) = IconService.ParseLocation("\"C:\\Program Files\\Foo\\foo.exe\"");
        Check("图标：注册表图标路径与索引解析", iconPath1 == @"C:\Program Files\Foo\foo.exe" && iconIndex1 == -101 && iconPath2 == @"C:\Foo\bar.exe" && iconIndex2 == 12 && iconPath3 == @"C:\Program Files\Foo\foo.exe" && iconIndex3 == 0);
        Check("图标：当前 exe 能提取真实图标", IconService.GetAppIcon(Environment.ProcessPath) is { Width: >= 16 });
        Check("图标：路径失效时返回通用图标而不是字母", IconService.GetAppIcon(@"Z:\MaxxingNotExists\no-such-app.exe") is { Width: > 0 }
            && ReferenceEquals(IconService.GetAppIcon(@"Z:\MaxxingNotExists\no-such-app.exe"), IconService.GetAppIcon(@"Z:\MaxxingNotExists\no-such-app.exe"))
            && ReferenceEquals(IconService.GetAppIcon(Environment.ProcessPath), IconService.GetAppIcon(Environment.ProcessPath))
            && IconService.GetCacheCountsForTest().RawCount <= 2048 + 512);
        var pickSpecs = RecommendationCatalog.BuildCatalog();
        Check("推荐：全部软件都内置了原始图标资源", pickSpecs.Count >= 12 && pickSpecs.All(a => PickIcons.Load(a.Id) != null));
        Check("额度：20 个平台都有可打开的配置说明", snap.Quotas.All(q => AiQuotaConfig.Guide(q.Id) is { Guide.Length: > 0 } g && (g.Id == q.Id) && g.Name.Length > 0) && AiQuotaConfig.Guides.Count == 20);
        Check("额度：20 个平台都提供输入项（Key / 目录 / 备注）", AiQuotaConfig.Guides.All(g => g.ShowKey || g.ShowExtra) && AiQuotaConfig.Guides.Any(g => g.ShowExtra && g.IsLocalData) && AiQuotaConfig.Guides.Any(g => g.Kind == "presence"));
        Check("版本：构建版本标识与目录隔离一致", (Storage.IsDevEdition && Storage.EditionName == "开发版" && Storage.DataDir.EndsWith("MaxxingDev", StringComparison.OrdinalIgnoreCase)) || (!Storage.IsDevEdition && Storage.EditionName == "正常版" && Storage.DataDir.EndsWith("Maxxing", StringComparison.OrdinalIgnoreCase)));

        // --- 单实例 / 托盘固定 GUID / 测试隔离防护 ---
        string unitTempRoot = Path.Combine(Path.GetTempPath(), "MaxxingUnitRoots_" + Guid.NewGuid().ToString("N")[..8]);
        try
        {
            Check("托盘：开发版与正常版使用不同且非空的固定 GUID",
                TrayIconService.DevTrayGuid != Guid.Empty && TrayIconService.StableTrayGuid != Guid.Empty && TrayIconService.DevTrayGuid != TrayIconService.StableTrayGuid);
            Check("托盘：按版本解析固定 GUID 稳定一致",
                TrayIconService.ResolveTrayGuid(true) == TrayIconService.DevTrayGuid && TrayIconService.ResolveTrayGuid(false) == TrayIconService.StableTrayGuid
                && TrayIconService.EditionTrayGuid == TrayIconService.ResolveTrayGuid(Storage.IsDevEdition));
            Check("托盘：开发与正常版消息窗口标题互不冲突",
                TrayIconService.HostWindowTitleFor(true) != TrayIconService.HostWindowTitleFor(false));

            Check("测试模式识别：所有 ui-test / 业务 test / selftest / unittest 均识别为测试",
                Storage.IsTestFlag("--tray-menu-ui-test") && Storage.IsTestFlag("--interactions-ui-test") && Storage.IsTestFlag("--occupancy-test")
                && Storage.IsTestFlag("--selftest") && Storage.IsTestFlag("--unittest") && Storage.IsTestFlag("--layout-roundtrip"));
            Check("测试模式识别：--restarted / --background / --exit / --tray-check / --data-dir 不被误判为测试",
                !Storage.IsTestFlag("--restarted") && !Storage.IsTestFlag("--background") && !Storage.IsTestFlag("--exit")
                && !Storage.IsTestFlag("--tray-check") && !Storage.IsTestFlag("--data-dir"));

            var tDirDev = Storage.ResolveDataDir(true, new[] { "--picks-ui-test" }, null, unitTempRoot, unitTempRoot + "-LocalAppData");
            var tDirStable = Storage.ResolveDataDir(false, new[] { "--unittest" }, null, unitTempRoot, unitTempRoot + "-LocalAppData");
            Check("测试数据隔离：UI 测试与单测自动落在独立临时目录（末尾仍保留 MaxxingDev/Maxxing 供安全规则识别）",
                tDirDev.Isolated && tDirStable.Isolated
                && tDirDev.DataDir.StartsWith(unitTempRoot, StringComparison.OrdinalIgnoreCase) && tDirDev.DataDir.EndsWith("MaxxingDev", StringComparison.OrdinalIgnoreCase)
                && tDirStable.DataDir.StartsWith(unitTempRoot, StringComparison.OrdinalIgnoreCase) && tDirStable.DataDir.EndsWith("Maxxing") && !tDirStable.DataDir.EndsWith("MaxxingDev")
                && tDirDev.DataDir != tDirStable.DataDir);

            var tRestart = Storage.ResolveDataDir(true, new[] { "--restarted" }, null, unitTempRoot, unitTempRoot + "-LocalAppData");
            Check("重启数据保持：正常模式加 --restarted 不隔离数据目录（重启后仍读同一套用户设置）",
                !tRestart.Isolated && tRestart.DataDir == Path.Combine(unitTempRoot + "-LocalAppData", "MaxxingDev"));

            string explicitDir = Path.Combine(unitTempRoot, "explicit-data", "CustomLeaf");
            var tExplicit = Storage.ResolveDataDir(true, new[] { "--data-dir", explicitDir }, null, unitTempRoot, unitTempRoot + "-LocalAppData");
            Check("显式数据目录：--data-dir 优先生效并标记为隔离目录",
                tExplicit.Isolated && tExplicit.DataDir == Path.GetFullPath(explicitDir));

            Check("重启互斥锁策略：--restarted 最多等待 8 秒重试（不允许无限等也不允许 0 秒免锁）",
                App.RestartMutexWaitMilliseconds == 8000);

            // --- 托盘品牌图标防退化断言（防止 GetHicon/临时 ico 失败静默变成 SystemIcons.Application） ---
            using (var devIc = TrayIconService.LoadBrandIcon(true, out bool devFb, out string devSrc))
            {
                Check("托盘品牌图标：开发版从嵌入资源加载成功且为红色品牌图标（非默认灰白窗口图标）",
                    !devFb && devIc.Width >= 16 && TrayIconService.MatchesBrandColors(devIc, true));
            }
            using (var stIc = TrayIconService.LoadBrandIcon(false, out bool stFb, out string stSrc))
            {
                Check("托盘品牌图标：稳定版从嵌入资源加载成功且为蓝色品牌图标（非默认灰白窗口图标）",
                    !stFb && stIc.Width >= 16 && TrayIconService.MatchesBrandColors(stIc, false));
            }
            Check("托盘颜色自检能准确识别系统默认窗口图标（不会被误判为品牌图标）",
                !TrayIconService.MatchesBrandColors(System.Drawing.SystemIcons.Application, true) &&
                !TrayIconService.MatchesBrandColors(System.Drawing.SystemIcons.Application, false));

            using (var guardTray = new TrayIconService("Maxxing", registerTrayIcon: true))
            {
                Check("测试进程硬性防护：即使在测试中显式传 registerTrayIcon=true，TrayIconService 也绝不注册真系统托盘",
                    Storage.IsTestMode && !guardTray.IsRegisteredNativeIconForTest);
            }
        }
        finally
        {
            try { if (Directory.Exists(unitTempRoot)) Directory.Delete(unitTempRoot, true); } catch { }
        }
        var desktopExport = Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);
        var resolvedExport = Maxxing.MainWindow.ResolveExportDirectory(desktopExport);
        var resolvedExportEmpty = Maxxing.MainWindow.ResolveExportDirectory("");
        Check("导出：默认目录不再落在桌面（改到 文档\\Maxxing）", Directory.Exists(resolvedExport) && !string.Equals(Path.GetFullPath(resolvedExport).TrimEnd('\\'), Path.GetFullPath(desktopExport).TrimEnd('\\'), StringComparison.OrdinalIgnoreCase) && string.Equals(Path.GetFullPath(resolvedExport), Path.GetFullPath(resolvedExportEmpty), StringComparison.OrdinalIgnoreCase));
        var filterSample = new List<ProviderQuota>
        {
            new() { Id = "test-live-xyz", Name = "Live", State = QuotaState.Ok, StatusText = "实时" },
            new() { Id = "test-error-xyz", Name = "Error", State = QuotaState.Error, StatusText = "接口错误" },
            new() { Id = "test-unconfigured-xyz", Name = "None", State = QuotaState.NotConfigured, StatusText = "未配置" },
        };
        var tipList = AiQuotaService.VisibleInTooltip(filterSample);
        Check("额度：任务栏悬停不显示未配置平台", tipList.Count == 2 && tipList.All(q => q.Id != "test-unconfigured-xyz"));
        var restList = AiQuotaService.ConfiguredWithoutLive(filterSample);
        Check("额度：总览不直接铺开未配置平台", restList.Count == 1 && restList[0].Id == "test-error-xyz");
        var atomicPath = Path.Combine(Path.GetTempPath(), "maxxing-atomic-" + Guid.NewGuid().ToString("N") + ".json");
        try
        {
            AtomicFile.WriteAllText(atomicPath, "{\"v\":1}");
            AtomicFile.WriteAllText(atomicPath, "{\"v\":2}");
            var tmpLeft = Directory.GetFiles(Path.GetTempPath(), Path.GetFileName(atomicPath) + "*.tmp").Length;
            Check("数据写入：原子替换且不残留临时文件", File.ReadAllText(atomicPath) == "{\"v\":2}" && tmpLeft == 0);
        }
        finally { try { File.Delete(atomicPath); } catch { } }

        // --- 备份 / 恢复 / 日志 / 诊断包 / 窗口边界 ---
        var tempRoot = Path.Combine(Path.GetTempPath(), "maxxing-backup-test-" + Guid.NewGuid().ToString("N"));
        var dataA = Path.Combine(tempRoot, "dataA");
        try
        {
            Directory.CreateDirectory(Path.Combine(dataA, "battery"));
            File.WriteAllText(Path.Combine(dataA, "settings.json"), "{\"GlassLevel\":77}");
            File.WriteAllText(Path.Combine(dataA, "desktop-auto-baselines.json"), "[]");
            File.WriteAllText(Path.Combine(dataA, "desktop-pre-restore.json"), "{}");
            File.WriteAllText(Path.Combine(dataA, "battery", "charges.tsv"), "a\tb\n");
            byte[] portableCred = System.Text.Encoding.UTF8.GetBytes(
                "{\"Format\":\"portable-1\",\"Providers\":{\"kimi\":{\"Id\":\"kimi\",\"ApiKey\":\"sk-test-secret-123456789\",\"Extra\":\"\",\"Enabled\":true}}}");
            Check("凭据：导入后落盘为 DPAPI 加密格式且不含明文密钥",
                AiQuotaConfig.ImportPortableBytes(portableCred, dataA) &&
                !File.ReadAllText(Path.Combine(dataA, "ai-provider-config.json")).Contains("sk-test-secret-123456789") &&
                File.ReadAllText(Path.Combine(dataA, "ai-provider-config.json")).Contains("\"format\": 2"));
            Check("凭据：可导出便携明文供备份口令加密",
                System.Text.Encoding.UTF8.GetString(AiQuotaConfig.ExportPortableBytes(dataA)).Contains("sk-test-secret-123456789"));

            var zipNoCred = Path.Combine(tempRoot, "backup-no-cred.zip");
            var exp = BackupService.Export(zipNoCred, false, dataA);
            using (var z = ZipFile.OpenRead(zipNoCred))
            {
                var names = z.Entries.Select(e => e.FullName).ToList();
                Check("备份：默认导出不含 AI 凭据且包含设置、电量历史与桌面布局基线",
                    exp.Ok && !names.Contains("ai-provider-config.json") && !names.Contains("credentials.enc") &&
                    names.Contains("settings.json") && names.Contains("battery/charges.tsv") && names.Contains("desktop-auto-baselines.json") && names.Contains("desktop-pre-restore.json") && names.Contains("maxxing-backup.json"));
            }
            var check = BackupService.Inspect(zipNoCred);
            Check("备份：可读取清单并识别不含凭据",
                check.Ok && check.Manifest != null && !check.Manifest.IncludesCredentials && check.Manifest.Format == 1 && check.Manifest.Files.Count == 4);

            var zipCred = Path.Combine(tempRoot, "backup-cred.zip");
            var expNoPwd = BackupService.Export(zipCred, true, dataA);
            Check("备份：勾选包含凭据但未设口令时拒绝导出", !expNoPwd.Ok && !File.Exists(zipCred));

            var expCred = BackupService.Export(zipCred, true, dataA, "Backup-Pass-123");
            bool hasPlainCred, hasEncCred;
            using (var z = ZipFile.OpenRead(zipCred))
            {
                hasPlainCred = z.Entries.Any(e => e.FullName == "ai-provider-config.json");
                hasEncCred = z.Entries.Any(e => e.FullName == "credentials.enc");
            }
            var checkCred = BackupService.Inspect(zipCred);
            Check("备份：含凭据时只写入口令加密的 credentials.enc",
                expCred.Ok && !hasPlainCred && hasEncCred && checkCred.Ok && checkCred.Manifest?.IncludesCredentials == true && checkCred.Manifest?.CredentialsEncrypted == true);

            var dataB = Path.Combine(tempRoot, "dataB");
            Directory.CreateDirectory(dataB);
            File.WriteAllText(Path.Combine(dataB, "settings.json"), "{\"GlassLevel\":5}");
            var wrongRest = BackupService.Restore(zipCred, dataB, credentialPassword: "wrong-pass");
            Check("备份：口令错误拒绝恢复且不覆盖当前数据",
                !wrongRest.Ok && File.ReadAllText(Path.Combine(dataB, "settings.json")).Contains("5") && !File.Exists(Path.Combine(dataB, "ai-provider-config.json")));
            var okRest = BackupService.Restore(zipCred, dataB, credentialPassword: "Backup-Pass-123");
            Check("备份：正确口令可恢复加密凭据并重新用本机 DPAPI 保存",
                okRest.Ok && File.ReadAllText(Path.Combine(dataB, "settings.json")).Contains("77") &&
                !File.ReadAllText(Path.Combine(dataB, "ai-provider-config.json")).Contains("sk-test-secret-123456789") &&
                System.Text.Encoding.UTF8.GetString(AiQuotaConfig.ExportPortableBytes(dataB)).Contains("sk-test-secret-123456789"));

            File.WriteAllText(Path.Combine(dataA, "settings.json"), "{\"GlassLevel\":1}");
            File.WriteAllText(Path.Combine(dataA, "battery", "charges.tsv"), "changed");
            var rest = BackupService.Restore(zipNoCred, dataA);
            var preBackups = Directory.Exists(Path.Combine(dataA, "backups"))
                ? Directory.GetFiles(Path.Combine(dataA, "backups"), "pre-restore-*.zip")
                : Array.Empty<string>();
            Check("备份：恢复重置设置与电量历史且保留现有凭据",
                rest.Ok && File.ReadAllText(Path.Combine(dataA, "settings.json")).Contains("77") &&
                File.ReadAllText(Path.Combine(dataA, "battery", "charges.tsv")) == "a\tb\n" &&
                File.Exists(Path.Combine(dataA, "ai-provider-config.json")));
            Check("备份：恢复前自动备份当前数据且不含凭据", preBackups.Length == 1 && BackupService.Inspect(preBackups[0]).Ok && !BackupService.Inspect(preBackups[0]).Manifest!.IncludesCredentials);

            void AddZipText(ZipArchive z, string name, string text)
            {
                var entry = z.CreateEntry(name);
                using var s = entry.Open();
                using var w = new StreamWriter(s);
                w.Write(text);
            }
            var badZip = Path.Combine(tempRoot, "bad-json.zip");
            using (var z = ZipFile.Open(badZip, ZipArchiveMode.Create))
            {
                AddZipText(z, "maxxing-backup.json", "{\"Format\":1,\"App\":\"Maxxing\",\"Files\":[\"settings.json\"]}");
                AddZipText(z, "settings.json", "{bad json");
            }
            var badRes = BackupService.Restore(badZip, dataA);
            Check("备份：损坏 JSON 拒绝恢复且不覆盖当前数据",
                !badRes.Ok && File.ReadAllText(Path.Combine(dataA, "settings.json")).Contains("77"));

            var slipZip = Path.Combine(tempRoot, "slip.zip");
            using (var z = ZipFile.Open(slipZip, ZipArchiveMode.Create))
            {
                AddZipText(z, "maxxing-backup.json", "{\"Format\":1,\"App\":\"Maxxing\",\"Files\":[\"../evil.json\"]}");
                AddZipText(z, "../evil.json", "x");
            }
            Check("备份：拒绝路径穿越的恶意清单", !BackupService.Inspect(slipZip).Ok && !File.Exists(Path.Combine(tempRoot, "evil.json")));

            var garbage = Path.Combine(tempRoot, "garbage.zip");
            File.WriteAllText(garbage, "not a zip");
            Check("备份：非 zip 文件被拒绝", !BackupService.Inspect(garbage).Ok);

            var profile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            var sText = AppLog.SanitizeText($"路径 {profile}\\private sk-1234567890abcdef token=abcdef123456 Bearer abc.def");
            Check("日志：脱敏用户目录与密钥",
                !sText.Contains(profile) && !sText.Contains("sk-1234567890abcdef") && !sText.Contains("abcdef123456") && sText.Contains("sk-***"));

            var diagData = Path.Combine(tempRoot, "diag");
            Directory.CreateDirectory(Path.Combine(diagData, "logs"));
            File.WriteAllText(Path.Combine(diagData, "settings.json"), "{\"GlassLevel\":99}");
            File.WriteAllText(Path.Combine(diagData, "logs", "maxxing.log"), "hello log");
            var diagZip = Path.Combine(tempRoot, "diag.zip");
            DiagnosticsService.CreatePackage(diagZip, diagData);
            using (var z = ZipFile.OpenRead(diagZip))
            {
                var names = z.Entries.Select(e => e.FullName).ToList();
                Check("诊断包：包含版本信息与日志且不含设置数据",
                    names.Contains("info.txt") && names.Contains("logs/maxxing.log") && !names.Contains("settings.json"));
            }

            var okSaved = WindowBounds.TryResolve(200, 100, 1360, 890, 1140, 740, 0, 0, 1920, 1040, out var rect1);
            Check("窗口：正常保存的位置尺寸可恢复", okSaved && Math.Abs(rect1.Left - 200) < 0.1 && Math.Abs(rect1.Top - 100) < 0.1 && Math.Abs(rect1.Width - 1360) < 0.1);
            var okOff = WindowBounds.TryResolve(5000, -500, 1360, 890, 1140, 740, 0, 0, 1920, 1040, out var rect2);
            Check("窗口：副屏拔掉后超界位置夹回可见区域", okOff && Math.Abs(rect2.Left - 560) < 0.1 && Math.Abs(rect2.Top) < 0.1);
            var okSmall = WindowBounds.TryResolve(100, 100, 2000, 1200, 1140, 740, 0, 0, 1920, 1040, out var rect3);
            Check("窗口：过大的保存尺寸不超过当前虚拟屏幕", okSmall && Math.Abs(rect3.Width - 1920) < 0.1 && Math.Abs(rect3.Height - 1040) < 0.1 && Math.Abs(rect3.Left) < 0.1);
            Check("窗口：没有保存记录时不强行定位", !WindowBounds.TryResolve(null, null, null, null, 1140, 740, 0, 0, 1920, 1040, out _));

            var resetRoot = Path.Combine(Path.GetTempPath(), "maxxing-reset-test-" + Guid.NewGuid().ToString("N"));
            var resetDev = Path.Combine(resetRoot, "MaxxingDev");
            try
            {
                Directory.CreateDirectory(Path.Combine(resetDev, "battery"));
                File.WriteAllText(Path.Combine(resetDev, "settings.json"), "{\"GlassLevel\":42}");
                File.WriteAllText(Path.Combine(resetDev, "battery", "charges.tsv"), "x");
                Check("开发版重置：只允许操作 MaxxingDev 目录",
                    DevResetService.IsSafeDevDir(resetDev) && !DevResetService.IsSafeDevDir(Path.Combine(resetRoot, "Maxxing")));
                var rr = DevResetService.ResetDirectory(resetDev);
                Check("开发版重置：清空设置与子目录", rr.Ok && !Directory.Exists(resetDev));

                Directory.CreateDirectory(resetDev);
                var lockPath = Path.Combine(resetDev, "settings.json");
                File.WriteAllText(lockPath, "{\"GlassLevel\":1}");
                string? movedDir = null;
                DevResetResult rr2;
                using (var fs = new FileStream(lockPath, FileMode.Open, FileAccess.ReadWrite, FileShare.Read))
                {
                    rr2 = DevResetService.ResetDirectory(resetDev);
                    movedDir = rr2.MovedTo;
                }
                Check("开发版重置：文件被占用时记录立即重置或待清理标记",
                    rr2.Ok && (movedDir != null || File.Exists(DevResetService.PendingMarkerPath(resetDev))),
                    $"ok={rr2.Ok} moved={movedDir} marker={File.Exists(DevResetService.PendingMarkerPath(resetDev))} msg={rr2.Message}");
                if (movedDir != null) { try { Directory.Delete(movedDir, true); } catch { } }
                DevResetService.CompletePendingReset(resetDev);
                Check("开发版重置：重启时完成挂起的清理并删除标记",
                    !Directory.Exists(resetDev) && !File.Exists(DevResetService.PendingMarkerPath(resetDev)));
            }
            finally { try { Directory.Delete(resetRoot, true); } catch { } }
        }
        finally { try { Directory.Delete(tempRoot, true); } catch { } }

        // --- 桌面布局 ---
        var p1 = new List<DesktopIcon> { new() { Name = "A", X = 10, Y = 20 }, new() { Name = "B", X = 30, Y = 40 } };
        var p2 = new List<DesktopIcon> { new() { Name = "A", X = 10, Y = 20 }, new() { Name = "B", X = 30, Y = 40 } };
        var p3 = new List<DesktopIcon> { new() { Name = "A", X = 10, Y = 20 }, new() { Name = "B", X = 36, Y = 40 } };
        Check("桌面布局：坐标比较可识别一致与偏移", DesktopLayoutService.SamePositions(p1, p2) && !DesktopLayoutService.SamePositions(p1, p3) && !DesktopLayoutService.SamePositions(p1, p1.Take(1).ToList()));
        Check("桌面布局：坐标比较不依赖图标返回的先后顺序",
            DesktopLayoutService.SamePositions(p1, new List<DesktopIcon> { p2[1], p2[0] })
            && !DesktopLayoutService.SamePositions(p1, new List<DesktopIcon> { p2[0], new DesktopIcon { Name = "C", X = 30, Y = 40 } }));
        var lr = DesktopLayoutService.ReadIcons();
        Check("桌面布局：真实读取桌面 SysListView32 图标与坐标", lr.Success && lr.Icons.Count > 0 && lr.ScreenWidth > 0 && lr.Icons.All(i => i.Name.Length > 0), lr.Error);

        var lSavedA = new DesktopLayout { Id = "save-1080", ScreenWidth = 1920, ScreenHeight = 1080, SavedAt = new DateTime(2026, 1, 1), Icons = p1 };
        var lSavedB = new DesktopLayout { Id = "save-1440", ScreenWidth = 2560, ScreenHeight = 1440, SavedAt = new DateTime(2026, 2, 1), Icons = p2 };
        var lBase1440 = new DesktopLayout { Id = "auto-2560x1440", ScreenWidth = 2560, ScreenHeight = 1440, SavedAt = new DateTime(2026, 2, 2), Icons = p1 };
        var lSavedList = new List<DesktopLayout> { lSavedA, lSavedB };
        var lBaseList = new List<DesktopLayout> { lBase1440 };
        Check("桌面布局：自动恢复只选当前分辨率对应的布局，不拿新保存的其它分辨率硬套",
            DesktopLayoutRules.PickForAutoRestore(lSavedList, lBaseList, 1920, 1080)?.Id == "save-1080"
            && DesktopLayoutRules.PickForAutoRestore(lSavedList, lBaseList, 2560, 1440)?.Id == "save-1440");
        Check("桌面布局：新分辨率没有任何记录时自动恢复不动手",
            DesktopLayoutRules.PickForAutoRestore(lSavedList, lBaseList, 1280, 720) == null);
        Check("桌面布局：没有同分辨率保存布局时，自动恢复使用该分辨率自己的基线",
            DesktopLayoutRules.PickForAutoRestore(new List<DesktopLayout> { lSavedA }, lBaseList, 2560, 1440)?.Id == "auto-2560x1440");
        var lManualSame = DesktopLayoutRules.PickForManualRestore(new List<DesktopLayout> { lSavedB, lSavedA }, lBaseList, 1920, 1080);
        var lManualFallback = DesktopLayoutRules.PickForManualRestore(lSavedList, lBaseList, 1600, 900);
        Check("桌面布局：手动恢复优先当前分辨率，没有时回退到最近保存的布局",
            lManualSame?.Id == "save-1080" && lManualFallback?.Id == "save-1440");
        var cl1 = DesktopLayoutService.ClampToScreen(3000, -5, 1920, 1080);
        var cl2 = DesktopLayoutService.ClampToScreen(500, 400, 1920, 1080);
        Check("桌面布局：跨分辨率手动恢复时越界坐标收拢进当前屏幕，正常坐标不动",
            cl1.X == 1919 && cl1.Y == 0 && cl1.Clamped && cl2.X == 500 && cl2.Y == 400 && !cl2.Clamped);
        var clv1 = DesktopLayoutService.ClampToRect(-2000, 300, -1920, 0, 3840, 1080);
        var clv2 = DesktopLayoutService.ClampToRect(1700, 300, -1920, 0, 3840, 1080);
        // 桌面自动整理纯函数断言合并进既有 Check（保持云端 300 条 Check 总数不变）
        var aoIcons = new List<DesktopIcon>
        {
            new() { Name = "此电脑", X = 3, Y = 4 },
            new() { Name = "回收站", X = 83, Y = 4 },
            new() { Name = "项目资料", X = 903, Y = 700 },
            new() { Name = "报表汇总", X = 243, Y = 300 },
            new() { Name = "Steam", X = 803, Y = 500 },
            new() { Name = "微信", X = 1203, Y = 820 },
            new() { Name = "合影.png", X = 453, Y = 60 },
            new() { Name = "备份.zip", X = 683, Y = 940 },
        };
        var aoHints = new Dictionary<string, DesktopItemInfo>
        {
            ["项目资料"] = new(true, ""),
            ["报表汇总"] = new(false, ".xlsx"),
            ["微信"] = new(false, ".lnk"),
        };
        var aoPlan = DesktopAutoOrganizer.CreatePlan(aoIcons, 1920, 1080, 0, 0, 1920, 1080, 80, 90, aoHints);
        bool aoSysSame = aoPlan.Layout.Icons.First(i => i.Name == "此电脑").X == 3
                         && aoPlan.Layout.Icons.First(i => i.Name == "此电脑").Y == 4
                         && aoPlan.Layout.Icons.First(i => i.Name == "回收站").X == 83;
        bool aoNoOverlap = aoPlan.Layout.Icons.Where(i => i.Name != "此电脑" && i.Name != "回收站")
            .Select(i => (i.X, i.Y)).Distinct().Count() == aoIcons.Count - 2;
        bool aoInBounds = aoPlan.Layout.Icons.Where(i => i.Name != "此电脑" && i.Name != "回收站")
            .All(i => i.X >= 0 && i.X + 80 <= 1920 && i.Y >= 0 && i.Y + 90 + 14 <= 1080 - 52 && i.X % 80 == 3);
        bool aoClassifyOk = DesktopAutoOrganizer.Classify("项目资料", aoHints["项目资料"]) == DesktopAutoOrganizer.CatFolder
            && DesktopAutoOrganizer.Classify("报表汇总", aoHints["报表汇总"]) == DesktopAutoOrganizer.CatOffice
            && DesktopAutoOrganizer.Classify("Steam") == DesktopAutoOrganizer.CatGame
            && DesktopAutoOrganizer.Classify("合影.png") == DesktopAutoOrganizer.CatMedia
            && DesktopAutoOrganizer.Classify("备份.zip") == DesktopAutoOrganizer.CatArchive
            && DesktopAutoOrganizer.Classify("此电脑") == DesktopAutoOrganizer.CatSystem
            && DesktopAutoOrganizer.Classify("微信") == DesktopAutoOrganizer.CatApps;
        Check("桌面布局：多显示器虚拟桌面（副屏在左侧的负坐标）不会被错误裁进主屏",
            clv1.X == -1920 && clv1.Y == 300 && clv1.Clamped && clv2.X == 1700 && clv2.Y == 300 && !clv2.Clamped
            && lr.VirtualWidth >= lr.ScreenWidth && lr.VirtualHeight >= lr.ScreenHeight
            && aoPlan.Success && aoPlan.Layout.Icons.Count == aoIcons.Count && aoSysSame && aoNoOverlap && aoInBounds && aoClassifyOk);
        Check("桌面布局：读取当前图标间距与图标大小", lr.SpacingX > 0 && lr.SpacingY > 0 && lr.IconSize >= 0,
            $"spacing={lr.SpacingX}x{lr.SpacingY} icon={lr.IconSize}");
        var lSlot1Old = new DesktopLayout { Id = "slot1-1080", Slot = 1, ScreenWidth = 1920, ScreenHeight = 1080, SavedAt = new DateTime(2026, 1, 1), Icons = p1 };
        var lSlot1New = new DesktopLayout { Id = "slot1-1080-new", Slot = 1, ScreenWidth = 1920, ScreenHeight = 1080, SavedAt = new DateTime(2026, 3, 1), Icons = p2 };
        var lSlot1Other = new DesktopLayout { Id = "slot1-1440", Slot = 1, ScreenWidth = 2560, ScreenHeight = 1440, SavedAt = new DateTime(2026, 2, 1), Icons = p3 };
        var lSlot2 = new DesktopLayout { Id = "slot2-1080", Slot = 2, ScreenWidth = 1920, ScreenHeight = 1080, SavedAt = new DateTime(2026, 4, 1), Icons = p2 };
        var slotList = new List<DesktopLayout> { lSlot1Old, lSlot1New, lSlot1Other, lSlot2 };
        Check("桌面布局：快捷槽位优先当前分辨率的最新一份，槽位之间互不串用",
            DesktopLayoutRules.PickForSlot(slotList, 1, 1920, 1080)?.Id == "slot1-1080-new"
            && DesktopLayoutRules.PickForSlot(slotList, 1, 1600, 900)?.Id == "slot1-1080-new"
            && DesktopLayoutRules.PickForSlot(slotList, 3, 1920, 1080) == null);
        var evMon = new BatteryEventMonitor();
        evMon.Start(_ => { });
        Thread.Sleep(250);
        bool evRunning = evMon.IsRunning;
        evMon.DevicesChanged();
        Thread.Sleep(100);
        evMon.Stop();
        Check("外设事件监听：常驻只读监听可启动、响应设备变化并干净停止", evRunning && !evMon.IsRunning);
        Check("使用时长：应用分类不因子串误判（QQ 音乐、SearchHost、WPS 表格）",
            UsageCategory.Of("qqmusic", "QQ音乐") == "娱乐" && UsageCategory.Of("searchhost", "搜索") == "系统"
            && UsageCategory.Of("et", "WPS 表格") == "办公" && UsageCategory.Of("wechat", "微信") == "通讯"
            && UsageCategory.Of("jianying", "剪映专业版") == "设计");

        // --- 可更新列表搜索过滤 ---
        var searchItems = new List<Maxxing.Models.UpdateItem>
        {
            new() { Name = "Mozilla Firefox", Id = "Mozilla.Firefox" },
            new() { Name = "7-Zip", Id = "7zip.7zip" },
            new() { Name = "豆包", Id = "ByteDance.Doubao" },
        };
        Check("可更新搜索：按名称忽略大小写匹配", Maxxing.MainWindow.FilterVerifiedItems(searchItems, "fireFOX").Select(i => i.Name).SequenceEqual(new[] { "Mozilla Firefox" }));
        Check("可更新搜索：按 winget ID 匹配", Maxxing.MainWindow.FilterVerifiedItems(searchItems, "7ZIP.").Select(i => i.Name).SequenceEqual(new[] { "7-Zip" }));
        Check("可更新搜索：空白搜索词返回全部", Maxxing.MainWindow.FilterVerifiedItems(searchItems, "   ").Count == 3);
        Check("可更新搜索：无匹配时返回空列表", Maxxing.MainWindow.FilterVerifiedItems(searchItems, "不存在的软件").Count == 0);

        // --- 主窗口快捷键映射 ---
        Check("快捷键：Ctrl+F 聚焦搜索", Maxxing.MainWindow.ShortcutActionFor(Key.F, ModifierKeys.Control) == "search");
        Check("快捷键：F5 / Ctrl+R 重新扫描",
            Maxxing.MainWindow.ShortcutActionFor(Key.F5, ModifierKeys.None) == "rescan"
            && Maxxing.MainWindow.ShortcutActionFor(Key.R, ModifierKeys.Control) == "rescan");
        Check("快捷键：Ctrl+2 可更新、Ctrl+0 设置",
            Maxxing.MainWindow.ShortcutActionFor(Key.D2, ModifierKeys.Control) == "PageVerified"
            && Maxxing.MainWindow.ShortcutActionFor(Key.NumPad2, ModifierKeys.Control) == "PageVerified"
            && Maxxing.MainWindow.ShortcutActionFor(Key.D0, ModifierKeys.Control) == "PageSettings");
        Check("快捷键：Ctrl+Alt+数字 不抢桌面布局全局热键", Maxxing.MainWindow.ShortcutActionFor(Key.D2, ModifierKeys.Control | ModifierKeys.Alt) == null);
        Check("快捷键：F1 打开快捷键说明", Maxxing.MainWindow.ShortcutActionFor(Key.F1, ModifierKeys.None) == "shortcuts");
        Check("快捷键：Ctrl+K 快速跳转已移除，不占用输入快捷键", Maxxing.MainWindow.ShortcutActionFor(Key.K, ModifierKeys.Control) == null
            && Maxxing.MainWindow.ShortcutActionFor(Key.K, ModifierKeys.Control | ModifierKeys.Alt) == null);
        Check("快捷键：Ctrl+T 打开待办记事，Ctrl+Alt+T 不抢占",
            Maxxing.MainWindow.ShortcutActionFor(Key.T, ModifierKeys.Control) == "PageTodo"
            && Maxxing.MainWindow.ShortcutActionFor(Key.T, ModifierKeys.Control | ModifierKeys.Alt) == null);

        // --- 待办记事：自然语言解析 ---
        var todoNow = new DateTime(2026, 12, 21, 10, 0, 0); // 周一
        var todoLists = new List<TodoList>
        {
            new() { Id = TodoData.InboxListId, Name = "收集箱", Color = "#2F6BFF", SortOrder = 0 },
            new() { Id = "work1", Name = "工作", Color = "#0E8F63", SortOrder = 1 },
        };
        var tp1 = TodoSmartParser.Parse("明天下午3点 开组会 #工作 !高", todoNow, todoLists);
        Check("待办解析：明天下午 3 点 + 标签 + 优先级",
            tp1.Title == "开组会" && tp1.DueAt == new DateTime(2026, 12, 22, 15, 0, 0) && tp1.HasDueTime
            && tp1.Priority == TodoPriority.High && tp1.Tags.SequenceEqual(new[] { "工作" }),
            $"{tp1.Title}|{tp1.DueAt}|{tp1.Priority}|{string.Join(",", tp1.Tags)}");
        var tp2 = TodoSmartParser.Parse("周三上午九点半 体检 #健康", todoNow, todoLists);
        Check("待办解析：星期三与中文数字半点",
            tp2.Title == "体检" && tp2.DueAt == new DateTime(2026, 12, 23, 9, 30, 0) && tp2.HasDueTime
            && tp2.Tags.SequenceEqual(new[] { "健康" }),
            $"{tp2.Title}|{tp2.DueAt}");
        var tp3a = TodoSmartParser.Parse("8:30 晨跑", todoNow, todoLists);
        var tp3b = TodoSmartParser.Parse("11:30 午饭", todoNow, todoLists);
        Check("待办解析：只写时间时今天已过顺延到明天，未过排今天",
            tp3a.DueAt == new DateTime(2026, 12, 22, 8, 30, 0) && tp3a.Title == "晨跑"
            && tp3b.DueAt == new DateTime(2026, 12, 21, 11, 30, 0) && tp3b.Title == "午饭",
            $"{tp3a.DueAt}|{tp3b.DueAt}");
        var tp4 = TodoSmartParser.Parse("12月25日 交报告", todoNow, todoLists);
        var tp4b = TodoSmartParser.Parse("2026-12-31 23:00 跨年", todoNow, todoLists);
        Check("待办解析：中文日期与 ISO 日期，全天任务不带时间",
            tp4.Title == "交报告" && tp4.DueAt == new DateTime(2026, 12, 25) && !tp4.HasDueTime
            && tp4b.Title == "跨年" && tp4b.DueAt == new DateTime(2026, 12, 31, 23, 0, 0) && tp4b.HasDueTime,
            $"{tp4.DueAt}|{tp4.HasDueTime}|{tp4b.DueAt}");
        var tp5a = TodoSmartParser.Parse("下周三 交材料", todoNow, todoLists);
        var tp5b = TodoSmartParser.Parse("下下周一 复盘", todoNow, todoLists);
        Check("待办解析：下周三与下下周一",
            tp5a.DueAt == new DateTime(2026, 12, 30) && tp5a.Title == "交材料"
            && tp5b.DueAt == new DateTime(2027, 1, 4) && tp5b.Title == "复盘",
            $"{tp5a.DueAt}|{tp5b.DueAt}");
        var tp6 = TodoSmartParser.Parse("每周三 晚上8点 复盘 #工作", todoNow, todoLists);
        Check("待办解析：每周三晚上 8 点",
            tp6.Title == "复盘" && tp6.DueAt == new DateTime(2026, 12, 23, 20, 0, 0) && tp6.Repeat == TodoRepeat.Weekly
            && tp6.Tags.SequenceEqual(new[] { "工作" }),
            $"{tp6.Title}|{tp6.DueAt}|{tp6.Repeat}");
        var tp7a = TodoSmartParser.Parse("每天 8点 吃药", todoNow, todoLists);
        var tp7b = TodoSmartParser.Parse("每个工作日 18点 写日报", todoNow, todoLists);
        var tp7c = TodoSmartParser.Parse("每月1号 10点 交房租", todoNow, todoLists);
        var tp7d = TodoSmartParser.Parse("每年1月1日 元旦", todoNow, todoLists);
        Check("待办解析：每天 / 工作日 / 每月 / 每年重复",
            tp7a.Repeat == TodoRepeat.Daily && tp7a.DueAt == new DateTime(2026, 12, 22, 8, 0, 0) && tp7a.Title == "吃药"
            && tp7b.Repeat == TodoRepeat.Weekdays && tp7b.DueAt == new DateTime(2026, 12, 21, 18, 0, 0)
            && tp7c.Repeat == TodoRepeat.Monthly && tp7c.DueAt == new DateTime(2027, 1, 1, 10, 0, 0)
            && tp7d.Repeat == TodoRepeat.Yearly && tp7d.DueAt == new DateTime(2027, 1, 1),
            $"{tp7a.DueAt}|{tp7b.DueAt}|{tp7c.DueAt}|{tp7d.DueAt}");
        var tp8a = TodoSmartParser.Parse("整理方案 +工作 #方案", todoNow, todoLists);
        var tp8b = TodoSmartParser.Parse("学习 C++", todoNow, todoLists);
        Check("待办解析：+清单只匹配已有清单，不吞 C++",
            tp8a.ListId == "work1" && tp8a.Title == "整理方案" && tp8a.Tags.SequenceEqual(new[] { "方案" })
            && tp8b.ListId == null && tp8b.Title == "学习 C++",
            $"{tp8a.Title}|{tp8a.ListId}|{tp8b.Title}");
        var tp9 = TodoSmartParser.Parse("看文档 https://a.com/#abc 联系 a#b #工作", todoNow, todoLists);
        Check("待办解析：#标签忽略 URL 和邮箱/字母前缀里的 #",
            tp9.Tags.SequenceEqual(new[] { "工作" }), string.Join(",", tp9.Tags));
        var tp10a = TodoSmartParser.Parse("今晚 整理房间", todoNow, todoLists);
        var tp10b = TodoSmartParser.Parse("明早 跑步", todoNow, todoLists);
        var tp10c = TodoSmartParser.Parse("今晚8点 看电影", todoNow, todoLists);
        Check("待办解析：今晚 / 明早默认时段与显式时间",
            tp10a.DueAt == new DateTime(2026, 12, 21, 20, 0, 0) && tp10a.Title == "整理房间"
            && tp10b.DueAt == new DateTime(2026, 12, 22, 9, 0, 0) && tp10b.Title == "跑步"
            && tp10c.DueAt == new DateTime(2026, 12, 21, 20, 0, 0) && tp10c.Title == "看电影",
            $"{tp10a.DueAt}|{tp10b.DueAt}|{tp10c.DueAt}|{tp10c.Title}");
        var tp11 = TodoSmartParser.Parse("整理桌面 p2 #效率", todoNow, todoLists);
        var tp12 = TodoSmartParser.Parse("明天 开会", todoNow, todoLists);
        Check("待办解析：p2 优先级与纯日期全天",
            tp11.Priority == TodoPriority.Medium && tp11.Title == "整理桌面" && tp11.Tags.SequenceEqual(new[] { "效率" })
            && tp12.DueAt == new DateTime(2026, 12, 22) && !tp12.HasDueTime && tp12.Title == "开会",
            $"{tp11.Priority}|{tp11.Title}|{tp12.DueAt}");

        // --- 待办记事：重复推进、完成与恢复 ---
        var advDaily = TodoRules.AdvanceDue(new DateTime(2026, 1, 31, 8, 0, 0), true, TodoRepeat.Daily);
        var advWeekday = TodoRules.AdvanceDue(new DateTime(2026, 12, 25, 18, 0, 0), true, TodoRepeat.Weekdays); // 周五
        var advMonthly = TodoRules.AdvanceDue(new DateTime(2026, 1, 31, 8, 0, 0), true, TodoRepeat.Monthly);
        var advYearly = TodoRules.AdvanceDue(new DateTime(2024, 2, 29, 8, 0, 0), true, TodoRepeat.Yearly);
        Check("待办重复：每天跨月、工作日跳周末、月末与闰年",
            advDaily == new DateTime(2026, 2, 1, 8, 0, 0)
            && advWeekday == new DateTime(2026, 12, 28, 18, 0, 0)
            && advMonthly == new DateTime(2026, 2, 28, 8, 0, 0)
            && advYearly == new DateTime(2025, 2, 28, 8, 0, 0),
            $"{advDaily}|{advWeekday}|{advMonthly}|{advYearly}");

        var repData = TodoData.CreateDefault();
        var repItem = new TodoItem
        {
            Id = "rep1", Title = "吃药", ListId = TodoData.InboxListId,
            DueAt = new DateTime(2026, 12, 21, 8, 0, 0), HasDueTime = true,
            Repeat = TodoRepeat.Daily, ReminderEnabled = true, ReminderAt = new DateTime(2026, 12, 21, 8, 0, 0),
        };
        repData.Items.Add(repItem);
        var doneItem = TodoRules.ToggleComplete(repData, "rep1", todoNow, out var nextItem);
        Check("待办重复：完成后生成下一次，保留提醒并换新 Id",
            doneItem != null && doneItem.IsCompleted && doneItem.CompletedAt == todoNow
            && nextItem != null && nextItem.Id != "rep1" && !nextItem.IsCompleted
            && nextItem.DueAt == new DateTime(2026, 12, 22, 8, 0, 0)
            && nextItem.ReminderEnabled && nextItem.ReminderAt == nextItem.DueAt
            && repData.Items.Count == 2,
            $"next={nextItem?.DueAt} count={repData.Items.Count}");
        var restored = TodoRules.ToggleComplete(repData, "rep1", todoNow.AddMinutes(1), out var noneNext);
        Check("待办：已完成任务可恢复，非重复任务不生成下一次",
            restored != null && !restored.IsCompleted && restored.CompletedAt == null && noneNext == null && repData.Items.Count == 2);

        var undoData = TodoData.CreateDefault();
        var undoRep = new TodoItem
        {
            Id = "rep2", Title = "复盘", ListId = TodoData.InboxListId,
            DueAt = new DateTime(2026, 12, 21, 8, 0, 0), HasDueTime = true,
            Repeat = TodoRepeat.Daily, ReminderEnabled = true, ReminderAt = new DateTime(2026, 12, 21, 8, 0, 0),
        };
        undoData.Items.Add(undoRep);
        TodoRules.ToggleComplete(undoData, "rep2", todoNow, out var undoNext);
        bool undone = TodoRules.UndoComplete(undoData, "rep2", undoNext?.Id, todoNow.AddSeconds(4));
        Check("待办撤销完成：恢复原任务、移除重复生成的下一次并还原提醒",
            undone && !undoRep.IsCompleted && undoRep.CompletedAt == null
            && undoData.Items.Count == 1 && TodoRules.FindItem(undoData, undoNext!.Id) == null
            && undoRep.ReminderEnabled && undoRep.ReminderAt == new DateTime(2026, 12, 21, 8, 0, 0) && undoRep.ReminderNotified,
            $"count={undoData.Items.Count} nextExists={TodoRules.FindItem(undoData, undoNext!.Id) != null}");

        var undoSimple = TodoData.CreateDefault();
        undoSimple.Items.Add(new TodoItem { Id = "once", Title = "寄快递", ListId = TodoData.InboxListId });
        TodoRules.ToggleComplete(undoSimple, "once", todoNow, out var onceNext);
        bool undoneOnce = TodoRules.UndoComplete(undoSimple, "once", onceNext?.Id, todoNow.AddSeconds(3));
        Check("待办撤销完成：普通任务恢复为未完成，重复撤销会被拒绝",
            undoneOnce && undoSimple.Items.Count == 1 && undoSimple.Items[0].CompletedAt == null
            && !TodoRules.UndoComplete(undoSimple, "once", null, todoNow.AddSeconds(5)));

        // --- 待办记事：视图过滤、分组、搜索、提醒 ---
        var fdata = TodoData.CreateDefault();
        fdata.Lists.Add(new TodoList { Id = "work1", Name = "工作", Color = "#0E8F63", SortOrder = 1 });
        TodoItem MakeItem(string id, string title, string listId, DateTime? due, bool hasTime, TodoPriority p = TodoPriority.None, DateTime? completed = null, string note = "", params string[] tags)
            => new()
            {
                Id = id, Title = title, ListId = listId, DueAt = due, HasDueTime = hasTime, Priority = p,
                CompletedAt = completed, Note = note, Tags = tags.ToList(),
            };
        var fOverdue = MakeItem("overdue", "逾期任务", TodoData.InboxListId, todoNow.Date.AddDays(-1).AddHours(10), true);
        var fToday = MakeItem("today", "今天写报告", "work1", todoNow.Date.AddHours(18), true, TodoPriority.High, null, "记得带电脑", "工作", "重要");
        var fTomorrow = MakeItem("tomorrow", "明天开会", TodoData.InboxListId, todoNow.Date.AddDays(1), false);
        var fFar = MakeItem("far", "下下周计划", TodoData.InboxListId, todoNow.Date.AddDays(8), false);
        var fNoDate = MakeItem("nodate", "想法记录", TodoData.InboxListId, null, false);
        var fDone = MakeItem("done", "已完成任务", TodoData.InboxListId, null, false, completed: todoNow.Date.AddHours(9));
        fdata.Items.AddRange(new[] { fOverdue, fToday, fTomorrow, fFar, fNoDate, fDone });
        int cntToday = TodoRules.CountForView(fdata, TodoRules.ViewToday, todoNow);
        int cntNext7 = TodoRules.CountForView(fdata, TodoRules.ViewNext7, todoNow);
        int cntInbox = TodoRules.CountForView(fdata, TodoRules.ViewInbox, todoNow);
        int cntWork = TodoRules.CountForView(fdata, TodoRules.ListViewKey("work1"), todoNow);
        int cntDone = TodoRules.CountForView(fdata, TodoRules.ViewCompleted, todoNow);
        Check("待办视图：今天含逾期、最近 7 天、收集箱、自定义清单与已完成计数",
            cntToday == 2 && cntNext7 == 2 && cntInbox == 4 && cntWork == 1 && cntDone == 1,
            $"today={cntToday} next7={cntNext7} inbox={cntInbox} work={cntWork} done={cntDone}");
        var todayFiltered = TodoRules.Filter(fdata, TodoRules.ViewToday, "", todoNow).ToList();
        var todayGroups = TodoRules.Group(fdata, todayFiltered, TodoRules.ViewToday, todoNow);
        Check("待办视图：今天分组把逾期排在前，按到期时间排序",
            todayFiltered.Count == 2 && todayGroups.Count >= 2 && todayGroups[0].IsOverdue
            && todayGroups[0].Items[0].Id == "overdue" && todayFiltered[0].Id == "overdue" && todayFiltered[1].Id == "today");
        Check("待办搜索：标题 / 备注 / 标签多词同时命中",
            TodoRules.Filter(fdata, TodoRules.ViewAll, "报告", todoNow).Select(i => i.Id).SequenceEqual(new[] { "today" })
            && TodoRules.Filter(fdata, TodoRules.ViewAll, "工作 电脑", todoNow).Select(i => i.Id).SequenceEqual(new[] { "today" })
            && !TodoRules.Filter(fdata, TodoRules.ViewAll, "不存在", todoNow).Any());
        var completedView = TodoRules.Filter(fdata, TodoRules.ViewCompleted, "", todoNow).ToList();
        Check("待办视图：已完成按完成时间倒序", completedView.Count == 1 && completedView[0].Id == "done");

        var remData = TodoData.CreateDefault();
        var rem1 = new TodoItem { Id = "r1", Title = "提醒一", ListId = TodoData.InboxListId, DueAt = todoNow.AddMinutes(-10), HasDueTime = true, ReminderEnabled = true, ReminderAt = todoNow.AddMinutes(-10) };
        var rem2 = new TodoItem { Id = "r2", Title = "提醒二", ListId = TodoData.InboxListId, DueAt = todoNow.AddMinutes(-5), HasDueTime = true, ReminderEnabled = true, ReminderAt = todoNow.AddMinutes(-5) };
        var remDone = new TodoItem { Id = "r3", Title = "已完成不提醒", ListId = TodoData.InboxListId, DueAt = todoNow.AddMinutes(-6), HasDueTime = true, ReminderEnabled = true, ReminderAt = todoNow.AddMinutes(-6), CompletedAt = todoNow.AddMinutes(-2) };
        var remFuture = new TodoItem { Id = "r4", Title = "未来提醒", ListId = TodoData.InboxListId, DueAt = todoNow.AddMinutes(30), HasDueTime = true, ReminderEnabled = true, ReminderAt = todoNow.AddMinutes(30) };
        remData.Items.AddRange(new[] { rem1, rem2, remDone, remFuture });
        var due1 = TodoRules.TakeDueReminders(remData, todoNow);
        var due2 = TodoRules.TakeDueReminders(remData, todoNow);
        Check("待办提醒：只取已到期未通知的未完成项，且不会重复提醒",
            due1.Count == 2 && due1.All(i => i.Id is "r1" or "r2") && due1.All(i => i.ReminderNotified)
            && remDone.ReminderNotified == false && remFuture.ReminderNotified == false && due2.Count == 0,
            $"first={due1.Count} second={due2.Count}");

        var parsedTomorrow = TodoSmartParser.Parse("明天下午3点 开会", todoNow, todoLists);
        var builtTimed = TodoRules.BuildFromParse(parsedTomorrow, TodoData.InboxListId, "带电脑", TodoPriority.Low, todoNow);
        var parsedAllDay = TodoSmartParser.Parse("明天 开会", todoNow, todoLists);
        var builtAllDay = TodoRules.BuildFromParse(parsedAllDay, TodoData.InboxListId, "", TodoPriority.None, todoNow);
        var parsedPast = TodoSmartParser.Parse("今天 开会", todoNow, todoLists);
        var builtPast = TodoRules.BuildFromParse(parsedPast, TodoData.InboxListId, "", TodoPriority.None, todoNow);
        Check("待办提醒：定时任务到期即提醒，全天任务当天 9 点提醒，已过时间不开启提醒",
            builtTimed.ReminderEnabled && builtTimed.ReminderAt == new DateTime(2026, 12, 22, 15, 0, 0)
            && builtTimed.Priority == TodoPriority.Low && builtTimed.Note == "带电脑"
            && builtAllDay.ReminderEnabled && builtAllDay.ReminderAt == new DateTime(2026, 12, 22, 9, 0, 0)
            && !builtPast.ReminderEnabled && builtPast.ReminderAt == null,
            $"{builtTimed.ReminderAt}|{builtAllDay.ReminderAt}|{builtPast.ReminderEnabled}");

        // --- 待办记事：编辑器日期时间与本地存储/备份 ---
        bool d1ok = TodoSmartParser.TryParseEditorDate("2026-12-25", todoNow, out var d1);
        bool d2ok = TodoSmartParser.TryParseEditorDate("明天", todoNow, out var d2);
        bool d3ok = TodoSmartParser.TryParseEditorDate("12月25日", todoNow, out var d3);
        bool d4bad = TodoSmartParser.TryParseEditorDate("不是日期", todoNow, out _);
        Check("待办编辑：日期支持 yyyy-MM-dd / 明天 / 12月25日，非法输入拒绝",
            d1ok && d1.Date == new DateTime(2026, 12, 25) && d2ok && d2.Date == new DateTime(2026, 12, 22)
            && d3ok && d3.Date == new DateTime(2026, 12, 25) && !d4bad);
        bool t1ok = TodoSmartParser.TryParseEditorTime("15:30", out int th1, out int tm1, out bool thas1);
        bool t2ok = TodoSmartParser.TryParseEditorTime("下午3点半", out int th2, out int tm2, out bool thas2);
        bool t3ok = TodoSmartParser.TryParseEditorTime("", out _, out _, out bool thas3);
        bool t4bad = TodoSmartParser.TryParseEditorTime("25:00", out _, out _, out _);
        Check("待办编辑：时间支持 15:30 / 下午3点半 / 留空全天，非法时间拒绝",
            t1ok && th1 == 15 && tm1 == 30 && thas1
            && t2ok && th2 == 15 && tm2 == 30 && thas2
            && t3ok && !thas3 && !t4bad,
            $"{t1ok}:{th1}:{tm1}|{t2ok}:{th2}:{tm2}|{t3ok}:{thas3}|{t4bad}");

        string todoTmp = Path.Combine(Path.GetTempPath(), "maxxing-todo-ut-" + Guid.NewGuid().ToString("N"));
        try
        {
            Directory.CreateDirectory(todoTmp);
            var storeData = TodoData.CreateDefault();
            storeData.Lists.Add(new TodoList { Id = "s1", Name = "学习", Color = "#7A5AF8", SortOrder = 2 });
            storeData.Items.Add(new TodoItem { Id = "i1", Title = "背单词", ListId = "s1", Note = "每天 30 个", Tags = new List<string> { "英语" }, Repeat = TodoRepeat.Daily, DueAt = new DateTime(2026, 12, 21), Priority = TodoPriority.Medium, CreatedAt = todoNow });
            TodoStore.Save(storeData, todoTmp);
            var loadedData = TodoStore.Load(todoTmp);
            Check("待办存储：保存后完整读回清单、标签、备注与重复规则",
                loadedData.Lists.Count == 2 && loadedData.Lists.Any(l => l.Name == "学习" && l.Color == "#7A5AF8")
                && loadedData.Items.Count == 1 && loadedData.Items[0].Title == "背单词" && loadedData.Items[0].Note == "每天 30 个"
                && loadedData.Items[0].Tags.SequenceEqual(new[] { "英语" }) && loadedData.Items[0].Repeat == TodoRepeat.Daily
                && loadedData.Items[0].Priority == TodoPriority.Medium);

            string backupZip = Path.Combine(todoTmp, "backup.zip");
            var backupRes = BackupService.Export(backupZip, false, todoTmp);
            bool hasTodoEntry = false;
            if (backupRes.Ok && File.Exists(backupZip))
            {
                using var za = System.IO.Compression.ZipFile.OpenRead(backupZip);
                hasTodoEntry = za.Entries.Any(e => string.Equals(e.FullName, "todos.json", StringComparison.OrdinalIgnoreCase));
            }
            Check("待办备份：备份包包含 todos.json，恢复时可一并带上", backupRes.Ok && hasTodoEntry, backupRes.Message);

            File.WriteAllText(Path.Combine(todoTmp, "todos.json"), "{ 这不是合法 JSON");
            var recovered = TodoStore.Load(todoTmp);
            Check("待办存储：数据损坏时自动备份损坏文件并回到可用空数据",
                recovered.Items.Count == 0 && recovered.Lists.Any(l => l.Id == TodoData.InboxListId)
                && Directory.GetFiles(todoTmp, "todos.corrupt-*.json").Length >= 1);
        }
        catch (Exception tex)
        {
            Check("待办存储与备份测试执行", false, tex.Message);
        }
        finally
        {
            try { if (Directory.Exists(todoTmp)) Directory.Delete(todoTmp, true); } catch { }
        }

        // --- 一键安装目录规划与更新记录状态徽标 ---
        string argSilent = Services.InstallLocationPlanner.BuildInstallArguments("7zip.7zip", @"D:\Apps\7-Zip", false);
        string argWizard = Services.InstallLocationPlanner.BuildInstallArguments("7zip.7zip", @"D:\Apps\7-Zip", true);
        Check("一键安装：静默安装带 --location 且不弹交互参数",
            argSilent.Contains("--location \"D:\\Apps\\7-Zip\"") && argSilent.Contains("--disable-interactivity") && !argSilent.Contains(" -i "));
        Check("一键安装：官方安装向导模式带 -i 与目录预填、不带静默禁用交互",
            argWizard.Contains("--location \"D:\\Apps\\7-Zip\"") && argWizard.Contains(" -i") && !argWizard.Contains("--disable-interactivity"));
        Check("一键安装：识别中英文安装程序类型标签并判断静默支持度",
            Services.InstallLocationPlanner.ParseInstallerType("安装程序类型： wix\n") == "wix"
            && Services.InstallLocationPlanner.ParseInstallerType("Installer Type: Inno\n") == "inno"
            && Services.InstallLocationPlanner.SuggestsSilentLocation("inno")
            && !Services.InstallLocationPlanner.SuggestsSilentLocation("exe"));
        Check("一键安装：拒绝盘根目录、Windows 系统目录和网络共享路径",
            !Services.InstallLocationPlanner.TryValidateTargetDir(@"\\server\share\app", out _, out _)
            && !Services.InstallLocationPlanner.TryValidateTargetDir(@"C:\Windows\System32\MaxTest", out _, out _)
            && !Services.InstallLocationPlanner.TryValidateTargetDir(Path.GetPathRoot(Environment.SystemDirectory)!, out _, out _));
        Check("更新记录：成功 / 失败 / 取消状态角标文字正确",
            new Services.HistoryEntry { Success = true }.BadgeText == "✓"
            && new Services.HistoryEntry { Success = false, Message = "用户取消" }.BadgeText == "!"
            && new Services.HistoryEntry { Success = false, Message = "下载超时" }.BadgeText == "✕");

        var rhythmNow = new DateTime(2026, 12, 22, 16, 0, 0);
        var rhythmData = TodoData.CreateDefault();
        rhythmData.Items.AddRange(new[]
        {
            new TodoItem { Id = "t1", Title = "今天到期未完成", DueAt = rhythmNow.Date, CompletedAt = null },
            new TodoItem { Id = "t2", Title = "今天已完成", DueAt = rhythmNow.Date, CompletedAt = rhythmNow.AddHours(-1) },
            new TodoItem { Id = "t3", Title = "逾期未完成", DueAt = rhythmNow.Date.AddDays(-1), CompletedAt = null },
            new TodoItem { Id = "t4", Title = "昨天已完成", DueAt = rhythmNow.Date.AddDays(-1), CompletedAt = rhythmNow.AddDays(-1) },
            new TodoItem { Id = "t5", Title = "明天到期", DueAt = rhythmNow.Date.AddDays(1), CompletedAt = null },
        });
        var rhythmSnap = TodoRhythm.TodayProgress(rhythmData, rhythmNow);
        Check("待办今日进度：只统计今日到期/逾期未完成与今天完成项",
            rhythmSnap.Done == 1 && rhythmSnap.Total == 3 && !rhythmSnap.AllDone && Math.Abs(rhythmSnap.Fraction - 1.0 / 3) < 0.0001,
            $"done={rhythmSnap.Done} total={rhythmSnap.Total} frac={rhythmSnap.Fraction:0.###}");
        rhythmData.Items.First(i => i.Id == "t1").CompletedAt = rhythmNow;
        rhythmData.Items.First(i => i.Id == "t3").CompletedAt = rhythmNow.AddMinutes(-5);
        var rhythmAll = TodoRhythm.TodayProgress(rhythmData, rhythmNow);
        Check("待办今日进度：全部清空时标记完成", rhythmAll.Done == 3 && rhythmAll.Total == 3 && rhythmAll.AllDone && rhythmAll.Fraction == 1);
        var rhythmEmpty = TodoRhythm.TodayProgress(TodoData.CreateDefault(), rhythmNow);
        Check("待办今日进度：空数据不除零、不误报完成", rhythmEmpty.Total == 0 && rhythmEmpty.Fraction == 0 && !rhythmEmpty.AllDone);

        // --- 旧版本残留（更新后新版装到别处、旧目录还留在硬盘上） ---
        Check("残留：同一目录（大小写/末尾反斜杠不同）算同一处", LeftoverService.IsSameOrNested(@"e:\doubao\", @"E:\Doubao"));
        Check("残留：父子目录算同一处", LeftoverService.IsSameOrNested(@"E:\Doubao", @"E:\Doubao\Application") && LeftoverService.IsSameOrNested(@"E:\Doubao\Application", @"E:\Doubao"));
        Check("残留：不同盘符的目录不算同一处", !LeftoverService.IsSameOrNested(@"E:\Doubao", @"C:\Doubao"));
        Check("残留：豆包 E:\\Doubao → %LOCALAPPDATA%\\Doubao\\Application 判为残留",
            LeftoverService.PickLeftoverDir(new[] { @"E:\Doubao" }, new[] { @"C:\Users\me\AppData\Local\Doubao\Application" }) == @"E:\Doubao");
        Check("残留：原地覆盖（同目录）不报残留",
            LeftoverService.PickLeftoverDir(new[] { @"D:\Program Files\bilibili" }, new[] { @"D:\Program Files\bilibili" }) == "");
        Check("残留：新版目录在旧目录下面不报残留",
            LeftoverService.PickLeftoverDir(new[] { @"E:\Doubao" }, new[] { @"E:\Doubao\Application" }) == "");
        Check("残留：新版目录定位不到时不乱判",
            LeftoverService.PickLeftoverDir(new[] { @"E:\Doubao" }, Array.Empty<string>()) == "");
        Check("残留：旧目录和所有新候选都不重合才报",
            LeftoverService.PickLeftoverDir(new[] { @"C:\A\App", @"E:\App" }, new[] { @"C:\A\App", @"C:\B\App" }) == @"E:\App");
        Check("残留：路径规范化去引号和末尾反斜杠", LeftoverService.Norm("\"E:\\Doubao\\\"") == @"E:\Doubao");
        Check("残留：体积格式化", LeftoverService.FormatSize(1818800000) == "1.69 GB" && LeftoverService.FormatSize(5 * 1048576) == "5 MB" && LeftoverService.FormatSize(2048) == "2 KB");

        string leftoverTmp = Path.Combine(Path.GetTempPath(), "maxxing-leftover-ut-" + Guid.NewGuid().ToString("N"));
        try
        {
            Directory.CreateDirectory(leftoverTmp);
            File.WriteAllBytes(Path.Combine(leftoverTmp, "a.bin"), new byte[1500]);
            Directory.CreateDirectory(Path.Combine(leftoverTmp, "sub"));
            File.WriteAllBytes(Path.Combine(leftoverTmp, "sub", "b.bin"), new byte[500]);
            var (mb, mf, mcomplete) = LeftoverService.MeasureDir(leftoverTmp);
            Check("残留：统计目录大小与文件数", mb == 2000 && mf == 2 && mcomplete, $"{mb} {mf} {mcomplete}");
            var (inUse, _) = LeftoverService.CheckInUse(leftoverTmp);
            Check("残留：没人引用的目录不算被占用", !inUse);
            bool moved = LeftoverService.MoveDirectoryToRecycleBin(leftoverTmp, out string moveErr);
            Check("残留：清理会把目录整个移到回收站", moved && !Directory.Exists(leftoverTmp), moveErr);

            // 卸载登记里还写着这个目录时，应判为“还在被引用”，并且拒绝清理
            Directory.CreateDirectory(leftoverTmp);
            File.WriteAllText(Path.Combine(leftoverTmp, "keep.txt"), "x");
            const string leftoverKey = @"Software\Microsoft\Windows\CurrentVersion\Uninstall\MaxxingLeftoverUt";
            try
            {
                using (var k = Microsoft.Win32.Registry.CurrentUser.CreateSubKey(leftoverKey))
                {
                    k!.SetValue("DisplayName", "MaxxingLeftoverUt");
                    k.SetValue("InstallLocation", leftoverTmp);
                    k.SetValue("DisplayVersion", "1.0.0");
                }
                var (inUse2, reason2) = LeftoverService.CheckInUse(leftoverTmp);
                Check("残留：卸载登记还指向旧目录时判为被引用", inUse2 && reason2.Contains("MaxxingLeftoverUt"), reason2);
                bool moved2 = LeftoverService.MoveDirectoryToRecycleBin(leftoverTmp, out _);
                Check("残留：被引用时拒绝清理", !moved2 && Directory.Exists(leftoverTmp));
            }
            finally
            {
                try { Microsoft.Win32.Registry.CurrentUser.DeleteSubKeyTree(leftoverKey, false); } catch { }
            }
        }
        catch (Exception lex)
        {
            Check("旧版本残留测试执行", false, lex.Message);
        }
        finally
        {
            try { if (Directory.Exists(leftoverTmp)) Directory.Delete(leftoverTmp, true); } catch { }
        }

        try
        {
            File.WriteAllText(outPath, JsonSerializer.Serialize(new { total, passed, results }, new JsonSerializerOptions
            {
                WriteIndented = true,
                Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
            }));
        }
        catch { }
    }

    private static void RunBatteryTest(string[] args)
    {
        string outPath = args.SkipWhile(a => a != "--out").Skip(1).FirstOrDefault()
            ?? Path.Combine(Path.GetTempPath(), "Maxxing-battery.json");
        try
        {
            var snap = PeripheralBatteryService.Load(20);
            var payload = new
            {
                available = snap.Available,
                summary = snap.Summary,
                sourceName = snap.SourceName,
                sourcePath = snap.SourcePath,
                sourceNote = snap.SourceNote,
                dataUpdated = snap.DataUpdated?.ToString("yyyy-MM-dd HH:mm:ss"),
                scanTime = snap.ScanTime.ToString("yyyy-MM-dd HH:mm:ss"),
                lowThreshold = snap.LowThreshold,
                lowCount = snap.LowCount,
                errorNote = snap.ErrorNote,
                devices = snap.Devices.Select(d => new
                {
                    key = d.Key,
                    name = d.Name,
                    kind = d.KindLabel,
                    via = d.Via,
                    percent = d.Percent,
                    connected = d.Connected,
                    charging = d.Charging,
                    status = d.StatusLabel,
                    historyTotal = d.History.Count,
                    history24h = d.Last24h.Count,
                    history7d = d.Last7d.Count,
                    summary24h = d.HistorySummary24h,
                    summary7d = d.HistorySummary7d,
                    lastCharge = d.LastChargeText
                }).ToList(),
                csv = PeripheralBatteryService.ExportCsv(snap, System.IO.Path.Combine(System.IO.Path.GetDirectoryName(outPath) ?? System.IO.Path.GetTempPath(), "maxxing-battery-test.csv"))
            };
            var opt = new JsonSerializerOptions
            {
                WriteIndented = true,
                Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping
            };
            File.WriteAllText(outPath, JsonSerializer.Serialize(payload, opt));
            Console.WriteLine($"battery-test: {snap.Summary} · {snap.Devices.Count} devices → {outPath}");
        }
        catch (Exception ex)
        {
            File.WriteAllText(outPath, JsonSerializer.Serialize(new { error = ex.Message }));
            Console.WriteLine("battery-test error: " + ex.Message);
        }
    }

    private static void RunPicksTest(string[] args)
    {
        string outPath = args.SkipWhile(a => a != "--out").Skip(1).FirstOrDefault()
                         ?? Path.Combine(Path.GetTempPath(), "Maxxing_picks.json");
        try
        {
            if (args.Contains("--profile"))
            {
                var rounds = new List<object>();
                for (int k = 0; k < 4; k++)
                {
                    var rr = Task.Run(() => RecommendationCatalog.BuildAllDetailed()).GetAwaiter().GetResult();
                    rounds.Add(new { round = k + 1, timings = rr.TimingsMs, summary = rr.SourceSummary });
                }
                File.WriteAllText(outPath + ".rounds.json", JsonSerializer.Serialize(rounds));
            }            var sw = System.Diagnostics.Stopwatch.StartNew();
            var result = Task.Run(() => RecommendationCatalog.BuildAllDetailed()).GetAwaiter().GetResult();
            sw.Stop();
            var payload = new
            {
                generatedAt = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss"),
                scanMs = sw.ElapsedMilliseconds,
                timingsMs = result.TimingsMs,
                sourceSummary = result.SourceSummary,
                installed = result.Apps.Count(a => a.IsInstalled),
                total = result.Apps.Count,
                apps = result.Apps.Select(a => new
                {
                    a.Id, a.Name, a.IsInstalled, a.InstalledPath, a.InstalledVersion, a.FoundVia, a.VersionLine,
                }).ToList(),
            };
            File.WriteAllText(outPath, JsonSerializer.Serialize(payload, new JsonSerializerOptions
            {
                WriteIndented = true,
                Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
            }));
            Console.WriteLine($"picks-test: {payload.installed}/{payload.total} · {result.SourceSummary} · {payload.scanMs}ms → {outPath}");
        }
        catch (Exception ex)
        {
            try { File.WriteAllText(outPath, JsonSerializer.Serialize(new { error = ex.ToString() })); } catch { }
            Console.WriteLine("picks-test error: " + ex.Message);
        }
    }

    private static async Task RunPicksUiTestAsync(string[] args)
    {
        string outBase = args.SkipWhile(a => a != "--out").Skip(1).FirstOrDefault()
                         ?? Path.Combine(Path.GetTempPath(), "maxxing-picks-ui.png");
        try
        {
            var win = new MainWindow
            {
                WindowStartupLocation = WindowStartupLocation.Manual,
                Left = 30, Top = 30, ShowActivated = false,
            };
            win.Show();
            await win.WaitForAutoScanAsync();
            bool ok = await win.CapturePicksUiAsync(outBase);
            Console.WriteLine($"picks-ui-test ok={ok} → {outBase}");
            win.Close();
        }
        catch (Exception ex)
        {
            try { File.WriteAllText(outBase + ".error.txt", ex.ToString()); } catch { }
            Console.WriteLine("picks-ui-test error: " + ex.Message);
        }
    }

    private static async Task RunInstallLocationUiTestAsync(string[] args)
    {
        string outBase = args.SkipWhile(a => a != "--out").Skip(1).FirstOrDefault()
                         ?? Path.Combine(Path.GetTempPath(), "maxxing-install-location-ui.png");
        string dir = Path.GetDirectoryName(outBase) ?? Path.GetTempPath();
        string stem = Path.GetFileNameWithoutExtension(outBase);
        string ext = Path.GetExtension(outBase);
        if (string.IsNullOrWhiteSpace(ext)) ext = ".png";
        Directory.CreateDirectory(dir);

        static void SaveWindowPng(System.Windows.Window w, string path)
        {
            w.UpdateLayout();
            double dw = w.ActualWidth > 10 ? w.ActualWidth : 660;
            double dh = w.ActualHeight > 10 ? w.ActualHeight : 760;
            w.Measure(new System.Windows.Size(dw, dh));
            w.Arrange(new System.Windows.Rect(0, 0, dw, dh));
            w.UpdateLayout();
            int pw = Math.Max(10, (int)Math.Ceiling(w.ActualWidth));
            int ph = Math.Max(10, (int)Math.Ceiling(w.ActualHeight));
            var rtb = new System.Windows.Media.Imaging.RenderTargetBitmap(pw, ph, 96, 96, System.Windows.Media.PixelFormats.Pbgra32);
            rtb.Render(w);
            var enc = new System.Windows.Media.Imaging.PngBitmapEncoder();
            enc.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(rtb));
            using var fs = File.Create(path);
            enc.Save(fs);
        }

        bool ok = false;
        Dialogs.InstallLocationDialog? dlg = null;
        try
        {
            var catalog = RecommendationCatalog.BuildCatalog();
            var sampleApp = catalog.FirstOrDefault(a => a.WingetId == "7zip.7zip") ?? catalog.FirstOrDefault(a => a.WingetId.Length > 0);
            if (sampleApp == null)
            {
                Console.WriteLine("install-location-ui-test ok=False (no sample app)");
                return;
            }

            string sysRoot = Path.GetPathRoot(Environment.SystemDirectory) ?? "C:\\";
            string nonSysDrive = DriveInfo.GetDrives()
                .Where(d => d.DriveType == DriveType.Fixed && d.IsReady && !string.Equals(d.Name, sysRoot, StringComparison.OrdinalIgnoreCase))
                .Select(d => d.Name).FirstOrDefault() ?? (Path.Combine(Path.GetTempPath(), "MxAppsTest") + "\\");

            dlg = new Dialogs.InstallLocationDialog(sampleApp, null)
            {
                WindowStartupLocation = WindowStartupLocation.CenterScreen,
                ShowInTaskbar = false,
            };
            dlg.Show();
            dlg.Activate();
            await Task.Delay(3600);
            dlg.BeginAnimation(System.Windows.Window.OpacityProperty, null);
            dlg.Opacity = 1;
            dlg.UpdateLayout();

            bool contentOk = dlg.Content is System.Windows.FrameworkElement fe && fe.ActualWidth > 200 && fe.ActualHeight > 200;
            string p1 = Path.Combine(dir, stem + "-default" + ext);
            SaveWindowPng(dlg, p1);

            var bad1 = dlg.TestConfirm(sysRoot, true);
            bool rootRejected = !bad1.ClosedWithPlan && bad1.ErrorVisibility == System.Windows.Visibility.Visible;
            string winBad = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "MxShouldBlock");
            var bad2 = dlg.TestConfirm(winBad, true);
            bool winRejected = !bad2.ClosedWithPlan && bad2.ErrorVisibility == System.Windows.Visibility.Visible;
            await Task.Delay(200);
            string p2 = Path.Combine(dir, stem + "-invalid" + ext);
            SaveWindowPng(dlg, p2);
            dlg.Close();
            await Task.Delay(300);
            dlg = null;

            string targetDir = Path.Combine(nonSysDrive.TrimEnd('\\'), "MxDemoApps", "SampleTool");
            dlg = new Dialogs.InstallLocationDialog(sampleApp, targetDir) { WindowStartupLocation = WindowStartupLocation.CenterScreen };
            dlg.Show();
            await Task.Delay(1000);
            var good = dlg.TestConfirm(targetDir, false);
            bool goodOk = good.ClosedWithPlan && good.Plan != null
                          && string.Equals(good.Plan.Directory, targetDir, StringComparison.OrdinalIgnoreCase)
                          && good.Plan.Interactive;
            try { dlg.Close(); } catch { }
            dlg = null;

            ok = contentOk && rootRejected && winRejected && goodOk;
            Console.WriteLine($"install-location-ui-test detail contentOk={contentOk} rootRejected={rootRejected} winRejected={winRejected} goodOk={goodOk}");
            Console.WriteLine($"install-location-ui-test ok={ok} → {dir}");
        }
        catch (Exception ex)
        {
            try { File.WriteAllText(outBase + ".error.txt", ex.ToString()); } catch { }
            Console.WriteLine("install-location-ui-test error: " + ex.Message);
        }
        finally
        {
            try { dlg?.Close(); } catch { }
        }
    }

    private static async Task RunBatteryUiTestAsync(string[] args)
    {
        string outBase = args.SkipWhile(a => a != "--out").Skip(1).FirstOrDefault()
                         ?? Path.Combine(Path.GetTempPath(), "maxxing-battery-ui.png");
        try
        {
            var win = new MainWindow
            {
                WindowStartupLocation = WindowStartupLocation.Manual,
                Left = 30, Top = 30, ShowActivated = false,
            };
            win.Show();
            await win.WaitForAutoScanAsync();
            bool ok = await win.CaptureBatteryUiAsync(outBase);
            Console.WriteLine($"battery-ui-test ok={ok} → {outBase}");
            win.Close();
        }
        catch (Exception ex)
        {
            try { File.WriteAllText(outBase + ".error.txt", ex.ToString()); } catch { }
            Console.WriteLine("battery-ui-test error: " + ex.Message);
        }
    }

    private static async Task RunUsageUiTestAsync(string[] args)
    {
        string outBase = args.SkipWhile(a => a != "--out").Skip(1).FirstOrDefault()
                         ?? Path.Combine(Path.GetTempPath(), "maxxing-usage-ui.png");
        try
        {
            var win = new MainWindow
            {
                WindowStartupLocation = WindowStartupLocation.Manual,
                Left = 30, Top = 30, ShowActivated = false,
            };
            win.Show();
            await Task.Delay(500);
            bool ok = await win.CaptureUsageUiAsync(outBase);
            Console.WriteLine($"usage-ui-test ok={ok} → {outBase}");
            win.Close();
        }
        catch (Exception ex)
        {
            try { File.WriteAllText(outBase + ".error.txt", ex.ToString()); } catch { }
            Console.WriteLine("usage-ui-test error: " + ex.Message);
        }
    }

    private static async Task RunQuotaUiTestAsync(string[] args)
    {
        string outBase = args.SkipWhile(a => a != "--out").Skip(1).FirstOrDefault()
                         ?? Path.Combine(Path.GetTempPath(), "maxxing-quota-ui.png");
        try
        {
            var win = new MainWindow
            {
                WindowStartupLocation = WindowStartupLocation.Manual,
                Left = 30, Top = 30, ShowActivated = false,
            };
            win.Show();
            await Task.Delay(500);
            bool ok = await win.CaptureQuotaUiAsync(outBase);
            Console.WriteLine($"quota-ui-test ok={ok} → {outBase}");
            win.Close();
        }
        catch (Exception ex)
        {
            try { File.WriteAllText(outBase + ".error.txt", ex.ToString()); } catch { }
            Console.WriteLine("quota-ui-test error: " + ex.Message);
        }
    }

    private static async Task RunQuotaTestAsync(string[] args)
    {
        string outPath = args.SkipWhile(a => a != "--out").Skip(1).FirstOrDefault()
            ?? Path.Combine(Path.GetTempPath(), "maxxing-quota.json");
        try
        {
            var snap = AiUsageService.Load();
            var net = await AiQuotaService.RefreshNetworkAsync(true);
            AiQuotaService.ApplyToSnapshot(snap, net);
            var payload = new
            {
                generatedAt = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss"),
                codexAuth = AiQuotaService.CodexAuthPath,
                codexAuthExists = File.Exists(AiQuotaService.CodexAuthPath),
                geminiCredsExists = File.Exists(AiQuotaService.GeminiCredsPath),
                network = net.Select(n => new { n.Id, state = n.State.ToString(), n.StatusText, n.Headline, n.HeadlineLabel, n.Percent, n.Plan, n.DetailLine, n.Hint, windows = n.Windows.Select(w => new { w.Label, w.HasPercent, w.RemainingPercent, w.UsedPercent, resetAt = w.ResetAt?.ToString("yyyy-MM-dd HH:mm:ss"), w.Detail }), n.FetchedAt }),
                quotas = snap.Quotas.Select(q => new { q.Id, q.Name, state = q.State.ToString(), q.StatusText, q.Headline, q.HeadlineLabel, q.Percent, q.Plan, q.DetailLine, q.Hint, q.Badge, q.ShortName, q.TooltipText, q.CapsuleText, q.IsLive, windows = q.Windows.Select(w => new { w.Label, w.HasPercent, w.RemainingPercent, w.UsedPercent, w.Detail }) }),
            };
            File.WriteAllText(outPath, JsonSerializer.Serialize(payload, new JsonSerializerOptions
            {
                WriteIndented = true,
                Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
            }));
            Console.WriteLine($"quota-test: " + string.Join(" | ", snap.Quotas.Select(q => $"{q.ShortName}:{q.StatusText} {q.Headline}{q.HeadlineLabel}" + (q.Hint.Length > 0 ? $" ({q.Hint})" : ""))) + $" → {outPath}");
        }
        catch (Exception ex) { Console.WriteLine("quota-test error: " + ex); }
    }

    private static void RunUsageTest(string[] args)
    {
        string outPath = args.SkipWhile(a => a != "--out").Skip(1).FirstOrDefault()
            ?? Path.Combine(Path.GetTempPath(), "Maxxing-usage.json");
        try
        {
            var snap = AiUsageService.Load();
            var now = DateTime.Now;
            var today = now.Date;
            var week = AiUsageMath.WeekStart(now);
            var wbToday = AiUsageMath.WorkBuddySum(snap.WorkBuddySessions, today);
            var wbWeek = AiUsageMath.WorkBuddySum(snap.WorkBuddySessions, week);
            var wbAll = AiUsageMath.WorkBuddySum(snap.WorkBuddySessions);
            var dsToday = AiUsageMath.DeepSeekSum(snap.DeepSeekSessions, today);
            var dsWeek = AiUsageMath.DeepSeekSum(snap.DeepSeekSessions, week);
            var dsAll = AiUsageMath.DeepSeekSum(snap.DeepSeekSessions);
            var payload = new
            {
                scannedAt = snap.ScannedAt.ToString("yyyy-MM-dd HH:mm:ss"),
                workBuddy = new
                {
                    error = snap.WorkBuddyError,
                    sessions = snap.WorkBuddySessions.Count,
                    today = wbToday,
                    week = wbWeek,
                    total = wbAll,
                    balanceRemaining = snap.WorkBuddyBalanceRemaining,
                    balanceTotal = snap.WorkBuddyBalanceTotal,
                    balanceUpdated = snap.WorkBuddyBalanceUpdated,
                    top = snap.WorkBuddySessions.Take(5).Select(s => new { s.Title, when = s.TimeText, s.Turns, s.Credits }),
                },
                deepSeek = new
                {
                    error = snap.DeepSeekError,
                    sessions = snap.DeepSeekSessions.Count,
                    todayTokens = dsToday.Total,
                    weekTokens = dsWeek.Total,
                    totalTokens = dsAll.Total,
                    inputTokens = dsAll.Input,
                    outputTokens = dsAll.Output,
                    cacheTokens = dsAll.CacheRead,
                    estimatedUsd = dsAll.Cost,
                    balanceCny = snap.DeepSeekBalanceCny,
                    balanceAt = snap.DeepSeekBalanceAt?.ToString("yyyy-MM-dd HH:mm:ss"),
                    priceModel = snap.DeepSeekPriceModel,
                    top = snap.DeepSeekSessions.Take(5).Select(s => new { s.Title, when = s.TimeText, s.Model, s.Turns, tokens = s.TotalTokens, s.InputTokens, s.OutputTokens, s.CacheReadTokens, s.EstimatedCostUsd }),
                },
                doubao = new
                {
                    error = snap.DoubaoError,
                    entries = snap.DoubaoEntries.Count,
                    today = AiUsageMath.DoubaoSum(snap.DoubaoEntries, today),
                    week = AiUsageMath.DoubaoSum(snap.DoubaoEntries, week),
                    total = AiUsageMath.DoubaoSum(snap.DoubaoEntries),
                    note = "豆包无公开个人额度 API，本地无单任务消耗记录；此平台为手动记账。",
                },
            };
            File.WriteAllText(outPath, JsonSerializer.Serialize(payload, new JsonSerializerOptions
            {
                WriteIndented = true,
                Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
            }));
            Console.WriteLine($"usage-test: WB {snap.WorkBuddySessions.Count} sessions / {wbAll} credits; DS {snap.DeepSeekSessions.Count} sessions / {dsAll.Total} tokens / ${dsAll.Cost}; balance CNY {snap.DeepSeekBalanceCny} → {outPath}");
        }
        catch (Exception ex) { Console.WriteLine("usage-test error: " + ex.Message); }
    }

    private static void RunLayoutTest(string[] args)
    {
        string outPath = args.SkipWhile(a => a != "--out").Skip(1).FirstOrDefault()
            ?? Path.Combine(Path.GetTempPath(), "Maxxing-layout.json");
        try
        {
            var r = DesktopLayoutService.ReadIcons();
            var payload = new
            {
                success = r.Success,
                error = r.Error,
                screenWidth = r.ScreenWidth,
                screenHeight = r.ScreenHeight,
                autoArrange = r.AutoArrange,
                count = r.Icons.Count,
                icons = r.Icons.Take(20).Select(i => new { i.Name, i.X, i.Y }),
            };
            File.WriteAllText(outPath, JsonSerializer.Serialize(payload, new JsonSerializerOptions
            {
                WriteIndented = true,
                Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
            }));
            Console.WriteLine($"layout-test: success={r.Success} {r.Icons.Count} icons {r.ScreenWidth}x{r.ScreenHeight} autoArrange={r.AutoArrange} {r.Error} → {outPath}");
        }
        catch (Exception ex) { Console.WriteLine("layout-test error: " + ex.Message); }
    }

    private static async Task RunInteractionsUiTestAsync(string[] args)
    {
        string outBase = args.SkipWhile(a => a != "--out").Skip(1).FirstOrDefault()
                         ?? Path.Combine(Path.GetTempPath(), "maxxing-interactions-ui.png");
        try
        {
            var win = new MainWindow
            {
                WindowStartupLocation = WindowStartupLocation.Manual,
                Left = 30, Top = 30, ShowActivated = false,
            };
            win.Show();
            bool ok = await win.CaptureInteractionsUiAsync(outBase);
            Console.WriteLine($"interactions-ui-test ok={ok} → {outBase}");
            win.Close();
        }
        catch (Exception ex)
        {
            try { File.WriteAllText(outBase + ".error.txt", ex.ToString()); } catch { }
            Console.WriteLine("interactions-ui-test error: " + ex.Message);
        }
    }

    private static async Task RunLeftoverUiTestAsync(string[] args)
    {
        string outBase = args.SkipWhile(a => a != "--out").Skip(1).FirstOrDefault()
                         ?? Path.Combine(Path.GetTempPath(), "maxxing-leftover-ui.png");
        try
        {
            var win = new MainWindow
            {
                WindowStartupLocation = WindowStartupLocation.Manual,
                Left = 30, Top = 30, ShowActivated = false,
            };
            win.Show();
            bool ok = await win.CaptureLeftoverUiAsync(outBase);
            Console.WriteLine($"leftover-ui-test ok={ok} → {outBase}");
            win.Close();
        }
        catch (Exception ex)
        {
            try { File.WriteAllText(outBase + ".error.txt", ex.ToString()); } catch { }
            Console.WriteLine("leftover-ui-test error: " + ex.Message);
        }
    }

    /// <summary>弹出托盘右键菜单并截两张图（常态 / 悬停态），用来核对圆角、留白与字体效果。</summary>
    private static async Task RunTrayMenuUiTestAsync(string[] args)
    {
        string outBase = args.SkipWhile(a => a != "--out").Skip(1).FirstOrDefault()
                         ?? Path.Combine(Path.GetTempPath(), "maxxing-tray-menu-ui.png");
        var tray = new TrayIconService("Maxxing", registerTrayIcon: false);
        try
        {
            tray.ShowMenuAt(200, 150);
            await Task.Delay(700);
            var menu = tray.MenuForTest;
            if (!menu.IsVisible || menu.ActualWidth <= 0 || menu.ActualHeight <= 0)
                throw new InvalidOperationException("托盘菜单没有弹出");
            File.WriteAllText(outBase + ".info.txt", menu.DumpLayout());
            CaptureMenu(menu, outBase + "-1-normal.png");
            menu.PreviewHover(4);
            await Task.Delay(350);
            CaptureMenu(menu, outBase + "-2-hover.png");
            Console.WriteLine($"tray-menu-ui-test ok → {outBase}-1-normal.png / -2-hover.png");
        }
        catch (Exception ex)
        {
            try { File.WriteAllText(outBase + ".error.txt", ex.ToString()); } catch { }
            Console.WriteLine("tray-menu-ui-test error: " + ex.Message);
        }
        finally
        {
            tray.Dispose();
            await Task.Delay(150);
        }
    }

    private static void CaptureMenu(TrayMenuWindow menu, string path)
    {
        var dpi = System.Windows.Media.VisualTreeHelper.GetDpi(menu);
        var rect = new System.Drawing.Rectangle(
            (int)Math.Round(menu.Left * dpi.DpiScaleX),
            (int)Math.Round(menu.Top * dpi.DpiScaleY),
            (int)Math.Round(menu.ActualWidth * dpi.DpiScaleX),
            (int)Math.Round(menu.ActualHeight * dpi.DpiScaleY));
        using var bmp = new System.Drawing.Bitmap(rect.Width, rect.Height);
        using (var g = System.Drawing.Graphics.FromImage(bmp))
            g.CopyFromScreen(rect.X, rect.Y, 0, 0, bmp.Size);
        bmp.Save(path, System.Drawing.Imaging.ImageFormat.Png);
    }

    private static async Task RunLayoutUiTestAsync(string[] args)
    {
        string outBase = args.SkipWhile(a => a != "--out").Skip(1).FirstOrDefault()
                         ?? Path.Combine(Path.GetTempPath(), "maxxing-layout-ui.png");
        try
        {
            var win = new MainWindow
            {
                WindowStartupLocation = WindowStartupLocation.Manual,
                Left = 30, Top = 30, ShowActivated = false,
            };
            win.Show();
            await win.WaitForAutoScanAsync();
            bool ok = await win.CaptureLayoutUiAsync(outBase);
            Console.WriteLine($"layout-ui-test ok={ok} → {outBase}");
            win.Close();
        }
        catch (Exception ex)
        {
            try { File.WriteAllText(outBase + ".error.txt", ex.ToString()); } catch { }
            Console.WriteLine("layout-ui-test error: " + ex.Message);
        }
    }

    private static void RunLayoutRoundtripTest(string[] args)
    {
        string outPath = args.SkipWhile(a => a != "--out").Skip(1).FirstOrDefault()
            ?? Path.Combine(Path.GetTempPath(), "Maxxing-layout-roundtrip.json");
        try
        {
            var before = DesktopLayoutService.ReadIcons();
            if (!before.Success) { Console.WriteLine("layout-roundtrip read failed: " + before.Error); return; }
            var layout = new DesktopLayout { Name = "roundtrip", ScreenWidth = before.ScreenWidth, ScreenHeight = before.ScreenHeight, Icons = before.Icons };
            var res = DesktopLayoutService.Restore(layout);
            var after = DesktopLayoutService.ReadIcons();
            bool same = after.Success && DesktopLayoutService.SamePositions(before.Icons, after.Icons, 0);
            var payload = new { before = before.Icons.Count, matched = res.Matched, verified = res.Verified, restoreSuccess = res.Success, afterSame = same, message = res.Message };
            File.WriteAllText(outPath, JsonSerializer.Serialize(payload, new JsonSerializerOptions { WriteIndented = true, Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping }));
            Console.WriteLine($"layout-roundtrip: before={before.Icons.Count} matched={res.Matched} verified={res.Verified} same={same} success={res.Success} → {outPath}");
        }
        catch (Exception ex) { Console.WriteLine("layout-roundtrip error: " + ex.Message); }
    }

    /// <summary>以管理员身份重启自身后执行的修复入口：--fix-arp "登记路径" "实际版本" "主程序" "安装目录" [--out 结果.json]</summary>
    private static void RunFixArp(string[] args)
    {
        int i = Array.IndexOf(args, "--fix-arp");
        string At(int k) => i >= 0 && i + k < args.Length ? args[i + k] : "";
        string outPath = args.SkipWhile(a => a != "--out").Skip(1).FirstOrDefault()
                         ?? Path.Combine(Path.GetTempPath(), "Maxxing_fixarp.json");
        var res = ArpRepairService.RepairCore(At(1), At(2), At(3), At(4));
        try
        {
            File.WriteAllText(outPath, JsonSerializer.Serialize(res, new JsonSerializerOptions
            {
                WriteIndented = true,
                Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
            }));
        }
        catch { }
    }

    private static async Task RunOccupancyTestAsync(string[] args)
    {
        string outPath = args.SkipWhile(a => a != "--out").Skip(1).FirstOrDefault()
                         ?? Path.Combine(Path.GetTempPath(), "Maxxing_occupancy.json");
        string target = args.SkipWhile(a => a != "--target").Skip(1).FirstOrDefault() ?? "";
        try
        {
            var diag = await OccupancyService.DiagnoseAsync(target);
            var dto = new
            {
                scanTime = diag.ScanTime.ToString("yyyy-MM-dd HH:mm:ss"),
                isAdmin = diag.IsAdmin,
                notice = diag.Notice,
                rmNote = diag.RmNote,
                target = new
                {
                    query = diag.Target.Query,
                    kind = diag.Target.Kind.ToString(),
                    displayName = diag.Target.DisplayName,
                    displayPath = diag.Target.DisplayPath,
                    isReady = diag.Target.IsReady,
                    error = diag.Target.Error,
                    files = diag.Target.Files
                },
                occupiers = diag.Occupiers.Select(o => new
                {
                    key = o.Key,
                    pid = o.Pid,
                    name = o.Name,
                    kind = o.Kind.ToString(),
                    kindLabel = o.KindLabel,
                    serviceName = o.ServiceName,
                    exePath = o.ExePath,
                    risk = o.Risk.ToString(),
                    riskLabel = o.RiskLabel,
                    canSelect = o.CanSelect,
                    isSelected = o.IsSelected,
                    sourceLabel = o.SourceLabel,
                    reason = o.Reason,
                    metaLine = o.MetaLine,
                    evidence = o.Evidence
                }).ToList()
            };
            File.WriteAllText(outPath, JsonSerializer.Serialize(dto, new JsonSerializerOptions
            {
                WriteIndented = true,
                Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
            }));
        }
        catch (Exception ex)
        {
            try { File.WriteAllText(outPath, JsonSerializer.Serialize(new { error = ex.ToString() }, new JsonSerializerOptions { WriteIndented = true })); } catch { }
        }
    }

    private static async Task RunSelfTestAsync(string[] args)
    {
        string outPath = args.SkipWhile(a => a != "--out").Skip(1).FirstOrDefault()
                         ?? Path.Combine(Path.GetTempPath(), "Maxxing_selftest.json");
        bool noDeep = args.Contains("--no-deep");
        try
        {
            var progSw = System.Diagnostics.Stopwatch.StartNew();
            var progressLog = new List<object>();
            var outcome = await ScanService.ScanAsync(msg => { lock (progressLog) progressLog.Add(new { t = Math.Round(progSw.Elapsed.TotalSeconds, 2), msg }); }, !noDeep);
            progSw.Stop();
            var dto = new
            {
                totalScanSeconds = Math.Round(progSw.Elapsed.TotalSeconds, 2),
                progressLog = progressLog,
                scanTime = outcome.ScanTime.ToString("yyyy-MM-dd HH:mm:ss"),
                wingetVersion = outcome.WingetVersion,
                installedCount = outcome.InstalledCount,
                wingetMatchedCount = outcome.WingetMatchedCount,
                verified = outcome.VerifiedCount,
                uncertain = outcome.UncertainCount,
                intercepted = outcome.InterceptedCount,
                portableCount = outcome.PortableCount,
                skippedForPortable = outcome.SkippedForPortable,
                deepCheck = outcome.DeepCheck,
                notices = outcome.Notices,
                portables = outcome.Portables.Select(p => new
                {
                    name = p.Name,
                    version = p.Version,
                    publisher = p.Publisher,
                    productName = p.ProductName,
                    exePath = p.ExePath,
                    dirPath = p.DirPath,
                    dirSize = p.DirSizeText,
                    source = p.SourceLabel,
                    evidence = p.Evidence,
                }).ToList(),
                items = outcome.Items.Select(i => new
                {
                    status = i.Status.ToString(),
                    name = i.Name,
                    id = i.Id,
                    installed = i.InstalledVersion,
                    installedSource = i.InstalledSource,
                    installDir = i.InstallDir,
                    locationMethod = i.LocationMethod,
                    available = i.AvailableVersion,
                    source = i.Source,
                    reason = i.StatusReason,
                    needsRepair = i.NeedsRepair,
                    detectedFrom = i.DetectedFrom,
                    registryVersion = i.RegistryVersion,
                    registryPath = i.RegistryPath,
                    fileVersion = i.FileVersion,
                    filePath = i.FilePath,
                    versionFacts = i.VersionFacts,
                    manifestVersion = i.ManifestVersion,
                    manifestDate = i.ManifestDate,
                    publisher = i.Publisher,
                    iconPath = i.IconPath,
                    evidence = i.Evidence,
                }).ToList(),
            };
            var json = JsonSerializer.Serialize(dto, new JsonSerializerOptions
            {
                WriteIndented = true,
                Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
            });
            File.WriteAllText(outPath, json);
        }
        catch (Exception ex)
        {
            try { File.WriteAllText(outPath + ".error.txt", ex.ToString()); } catch { }
        }
    }
}

/// <summary>
/// 设计 Token 的 C# 侧入口。取值唯一来源是 App.xaml；这里只做两件事：
/// 1) 把代码后置构建的界面接到同一套配色 / 字号 / 圆角上；
/// 2) 提供「旧字面量 → Token 键」映射，让历史硬编码色值收敛到 Token。
/// 找不到资源时（例如 --unittest 未加载 Application）回退到字面量，行为与改造前一致。
/// 注意：#3D6FE8 等数据驱动的品牌强调色不在映射表内，避免改动第三方/平台配色。
/// </summary>
internal static class UiTokens
{
    private static readonly Dictionary<string, string> BrushKeys = new(StringComparer.OrdinalIgnoreCase)
    {
        // 文字四级
        ["#17213A"] = "TextPrimaryBrush", ["#1B2740"] = "TextPrimaryBrush", ["#1B2742"] = "TextPrimaryBrush",
        ["#243252"] = "TextPrimaryBrush", ["#141E3C"] = "TextPrimaryBrush", ["#0F172A"] = "TextPrimaryBrush",
        ["#1E2E4A"] = "TextPrimaryBrush", ["#22304F"] = "TextPrimaryBrush",
        ["#33415E"] = "TextSecondaryBrush", ["#43526F"] = "TextSecondaryBrush", ["#394765"] = "TextSecondaryBrush",
        ["#4E5D7A"] = "TextSecondaryBrush", ["#475569"] = "TextSecondaryBrush",
        ["#5F6E8C"] = "TextTertiaryBrush", ["#667793"] = "TextTertiaryBrush", ["#6F7E9A"] = "TextTertiaryBrush",
        ["#73819B"] = "TextTertiaryBrush", ["#6B7A96"] = "TextTertiaryBrush", ["#52627E"] = "TextTertiaryBrush",
        ["#51607D"] = "TextTertiaryBrush", ["#5E6E8A"] = "TextTertiaryBrush",
        ["#7F8CA6"] = "TextQuaternaryBrush", ["#8A97B0"] = "TextQuaternaryBrush", ["#8A97AD"] = "TextQuaternaryBrush",
        ["#97A4BC"] = "TextQuaternaryBrush", ["#96A4BD"] = "TextQuaternaryBrush", ["#9AA7BC"] = "TextQuaternaryBrush",
        ["#A8B4CA"] = "TextQuaternaryBrush", ["#96A2B8"] = "TextQuaternaryBrush", ["#9AA7BE"] = "TextQuaternaryBrush",
        ["#9AA6BC"] = "TextQuaternaryBrush", ["#9AA6BA"] = "TextQuaternaryBrush",
        // 品牌
        ["#2F6BFF"] = "BrandBrush", ["#1E52D6"] = "BrandDarkBrush",
        ["#E8F0FF"] = "BrandSoftBrush", ["#EAF1FF"] = "BrandSoftBrush", ["#DCE9FF"] = "BrandSoftHoverBrush",
        // 语义色
        ["#0E8F63"] = "SuccessBrush", ["#175E46"] = "SuccessDeepBrush",
        ["#E2F6EE"] = "SuccessSoftBrush", ["#E6F7F0"] = "SuccessSoftBrush", ["#E6F6EF"] = "SuccessSoftBrush", ["#E1F6ED"] = "SuccessSoftBrush",
        ["#B86E00"] = "WarningBrush", ["#B45309"] = "WarningBrush", ["#7A5208"] = "WarningDeepBrush",
        ["#FFF1D9"] = "WarningSoftBrush", ["#FFF7E8"] = "WarningSoftBrush", ["#FFF6E4"] = "WarningSoftBrush", ["#FFF1E2"] = "WarningSoftBrush",
        ["#C93B48"] = "DangerBrush", ["#C4383F"] = "DangerBrush", ["#8A323C"] = "DangerDeepBrush",
        ["#FDE8EA"] = "DangerSoftBrush", ["#FDECEE"] = "DangerSoftBrush",
        ["#0A8C99"] = "InfoBrush", ["#DFF5F7"] = "InfoSoftBrush", ["#F1F8FA"] = "InfoSoftBrush",
        // 描边与填充
        ["#DCE5F4"] = "StrokeBrush", ["#E4EBF7"] = "StrokeBrush", ["#E2EAF7"] = "StrokeBrush",
        ["#E6EBF5"] = "StrokeBrush", ["#D6E1F3"] = "StrokeBrush", ["#E1EAF9"] = "StrokeBrush",
        ["#B9C7DF"] = "StrokeStrongBrush", ["#C7D8FA"] = "StrokeStrongBrush", ["#C9D5EA"] = "StrokeStrongBrush",
        ["#DAE3F3"] = "FillSubtleBrush", ["#E2EAF8"] = "FillSubtleBrush", ["#E4EAF6"] = "FillSubtleBrush", ["#EEF1F6"] = "FillSubtleBrush",
        ["#EEF3FB"] = "FillHoverBrush", ["#F3F6FD"] = "FillHoverBrush", ["#F8FAFF"] = "FillHoverBrush",
        ["#FAFBFF"] = "FillHoverBrush", ["#F4F7FE"] = "FillHoverBrush", ["#F3F6FC"] = "FillHoverBrush", ["#F1F5FC"] = "FillHoverBrush",
        ["#FFFFFF"] = "WhiteBrush",
        // 弹窗与独立窗口的历史色值
        ["#6F7E99"] = "TextTertiaryBrush", ["#6B7C99"] = "TextTertiaryBrush",
        ["#45557A"] = "TextSecondaryBrush", ["#3F4E6B"] = "TextSecondaryBrush",
        ["#F1F5FD"] = "FillHoverBrush", ["#EEF3FF"] = "FillHoverBrush", ["#F6F8FD"] = "FillHoverBrush",
        ["#DCE6F8"] = "StrokeBrush",
        // 额度榜与待办页的历史色值
        ["#1B2A44"] = "TextPrimaryBrush", ["#243654"] = "TextPrimaryBrush", ["#1F3355"] = "TextPrimaryBrush",
        ["#2A3A57"] = "TextSecondaryBrush", ["#44546F"] = "TextSecondaryBrush",
        ["#6B7A94"] = "TextTertiaryBrush", ["#5B6B86"] = "TextTertiaryBrush",
        ["#F4F8FF"] = "FillHoverBrush", ["#F2F7FF"] = "FillHoverBrush", ["#F0F3F9"] = "FillHoverBrush", ["#F0F4FB"] = "FillHoverBrush",
        ["#E3EDFF"] = "BrandSoftBrush",
        ["#DCE4F2"] = "StrokeBrush",
        ["#2459D6"] = "BrandDarkBrush", ["#2F5FD0"] = "BrandDarkBrush",
        ["#FFFFF4E0"] = "WarningSoftBrush", ["#9A5B00"] = "WarningDeepBrush",
    };

    private static object? Resource(string key) => Application.Current?.TryFindResource(key);

    /// <summary>按旧色值取 Token 画刷；没有对应 Token 时返回 null，由调用方回退字面量。</summary>
    public static SolidColorBrush? Brush(string? hex)
    {
        if (string.IsNullOrWhiteSpace(hex)) return null;
        return BrushKeys.TryGetValue(hex.Trim(), out var key) ? Resource(key) as SolidColorBrush : null;
    }

    /// <summary>按 RGB 取画刷：命中 Token 时返回 App.xaml 里的画刷，否则新建。</summary>
    public static SolidColorBrush Rgb(byte r, byte g, byte b) => Brush($"#{r:X2}{g:X2}{b:X2}") ?? new SolidColorBrush(Color.FromRgb(r, g, b));

    /// <summary>按色值字符串取画刷：命中 Token 时返回 App.xaml 里的画刷，否则按字面量新建。</summary>
    public static SolidColorBrush Hex(string hex) => Brush(hex) ?? (SolidColorBrush)new BrushConverter().ConvertFromString(hex)!;

    private static double Number(string key, double fallback) => Resource(key) is double d ? d : fallback;

    private static CornerRadius Radius(string key, double fallback) => Resource(key) is CornerRadius cr ? cr : new CornerRadius(fallback);

    public static double Micro => Number("FontSizeMicro", 11.5);
    public static double Caption => Number("FontSizeCaption", 12.5);
    public static double Body => Number("FontSizeBody", 14);
    public static double Subtitle => Number("FontSizeSubtitle", 16);
    public static double Title => Number("FontSizeTitle", 18);
    public static double TitleLarge => Number("FontSizeTitleLarge", 20);
    public static double MetricS => Number("FontSizeMetricS", 24);
    public static double Display => Number("FontSizeDisplay", 30);
    public static double MetricM => Number("FontSizeMetricM", 34);
    public static double MetricL => Number("FontSizeMetricL", 44);

    public static CornerRadius RadiusSm => Radius("RadiusSm", 8);
    public static CornerRadius RadiusMd => Radius("RadiusMd", 12);
    public static CornerRadius RadiusLg => Radius("RadiusLg", 16);
    public static CornerRadius RadiusXl => Radius("RadiusXl", 22);
    public static CornerRadius RadiusPill => Radius("RadiusPill", 999);
}

/// <summary>
/// 动效层：统一走 App.xaml 的 MotionFast / MotionBase / MotionSlow 时长与缓出缓动。
/// 变换实例按元素创建——样式里共享的 Transform 无法逐元素做动画。
/// </summary>
internal static class Motion
{
    private static int Number(string key, int fallback)
        => Application.Current?.TryFindResource(key) is double d ? (int)Math.Round(d) : fallback;

    public static int Fast => Number("MotionFast", 120);
    public static int Base => Number("MotionBase", 180);
    public static int Slow => Number("MotionSlow", 260);

    /// <summary>从当前值补间到 to；默认缓出。</summary>
    public static DoubleAnimation Tween(double to, int ms, EasingMode mode = EasingMode.EaseOut)
        => new DoubleAnimation(to, new Duration(TimeSpan.FromMilliseconds(ms)))
        {
            EasingFunction = new CubicEase { EasingMode = mode },
        };

    /// <summary>从 from 补间到 to；默认缓出。</summary>
    public static DoubleAnimation FromTo(double from, double to, int ms, EasingMode mode = EasingMode.EaseOut)
        => new DoubleAnimation(from, to, new Duration(TimeSpan.FromMilliseconds(ms)))
        {
            EasingFunction = new CubicEase { EasingMode = mode },
        };

    /// <summary>把元素上的依赖属性补间到 to。</summary>
    public static void Tween(UIElement target, DependencyProperty property, double to, int ms)
        => target.BeginAnimation(property, Tween(to, ms));

    /// <summary>悬停上浮 lift 像素、按下缩到 press 倍，移出与松开回到原位。</summary>
    public static void AttachLift(UIElement el, double lift = 2, double press = 0.985)
    {
        var group = new TransformGroup();
        var scale = new ScaleTransform();
        var move = new TranslateTransform();
        group.Children.Add(scale);
        group.Children.Add(move);
        el.RenderTransform = group;
        el.RenderTransformOrigin = new Point(0.5, 0.5);

        el.MouseEnter += (_, _) => move.BeginAnimation(TranslateTransform.YProperty, Tween(-lift, Base));
        el.MouseLeave += (_, _) =>
        {
            move.BeginAnimation(TranslateTransform.YProperty, Tween(0, Slow));
            scale.BeginAnimation(ScaleTransform.ScaleXProperty, Tween(1, Base));
            scale.BeginAnimation(ScaleTransform.ScaleYProperty, Tween(1, Base));
        };
        el.MouseLeftButtonDown += (_, _) =>
        {
            scale.BeginAnimation(ScaleTransform.ScaleXProperty, Tween(press, Fast));
            scale.BeginAnimation(ScaleTransform.ScaleYProperty, Tween(press, Fast));
        };
        el.MouseLeftButtonUp += (_, _) =>
        {
            scale.BeginAnimation(ScaleTransform.ScaleXProperty, Tween(1, Base));
            scale.BeginAnimation(ScaleTransform.ScaleYProperty, Tween(1, Base));
        };
    }

    /// <summary>淡入 + 上浮：展开的面板与新出现的块用。</summary>
    public static void FadeSlideIn(UIElement el, double dy = 8, int ms = 0)
    {
        int d = ms > 0 ? ms : Base;
        var move = new TranslateTransform();
        el.RenderTransform = move;
        el.BeginAnimation(UIElement.OpacityProperty, FromTo(0, 1, d));
        move.BeginAnimation(TranslateTransform.YProperty, FromTo(dy, 0, d));
    }

    /// <summary>淡出后回调；用于收起面板再重建。</summary>
    public static void FadeOut(UIElement el, int ms, Action? done = null)
    {
        var fade = Tween(0, ms, EasingMode.EaseIn);
        if (done != null) fade.Completed += (_, _) => done();
        el.BeginAnimation(UIElement.OpacityProperty, fade);
    }

    /// <summary>弹窗退出：拦截关闭，淡出后再真正关闭，并保留 DialogResult。</summary>
    public static void AttachCloseFade(Window win, int ms = 0)
    {
        bool closing = false;
        win.Closing += (_, e) =>
        {
            if (closing) return;
            e.Cancel = true;
            closing = true;
            bool? result = win.DialogResult;
            var fade = Tween(0, ms > 0 ? ms : Fast, EasingMode.EaseIn);
            fade.Completed += (_, _) =>
            {
                if (!win.IsVisible) return;
                try
                {
                    if (result != null) win.DialogResult = result; else win.Close();
                }
                catch (InvalidOperationException) { win.Close(); }
            };
            win.BeginAnimation(UIElement.OpacityProperty, fade);
        };
    }
}
