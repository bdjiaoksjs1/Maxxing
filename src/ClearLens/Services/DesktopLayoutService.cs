using System.Runtime.InteropServices;
using System.Text;
using ClearLens.Models;

namespace ClearLens.Services;

public sealed class DesktopReadResult
{
    public bool Success { get; set; }
    public string Error { get; set; } = "";
    public List<DesktopIcon> Icons { get; set; } = new();
    public int ScreenWidth { get; set; }
    public int ScreenHeight { get; set; }
}

public sealed class DesktopRestoreResult
{
    public bool Success { get; set; }
    public int Total { get; set; }
    public int Matched { get; set; }
    public int Verified { get; set; }
    public string Message { get; set; } = "";
}

/// <summary>
/// 读写 Windows 桌面图标布局。原理与 DesktopOK 同类：找到桌面 Shell 的 SysListView32 控件，
/// 用跨进程内存 + LVM_GETITEMPOSITION / LVM_SETITEMPOSITION32 读取和写回每个图标坐标。
/// 只读取当前真实桌面位置，不根据分辨率猜测，也不改动图标名称或删除图标。
/// </summary>
public static class DesktopLayoutService
{
    private const uint LVM_FIRST = 0x1000;
    private const uint LVM_GETITEMCOUNT = LVM_FIRST + 4;
    private const uint LVM_SETITEMPOSITION32 = LVM_FIRST + 49;
    private const uint LVM_GETITEMPOSITION = LVM_FIRST + 16;
    private const uint LVM_GETITEMTEXTW = LVM_FIRST + 115;
    private const uint LVM_REDRAWITEMS = LVM_FIRST + 21;

    private const uint LVIF_TEXT = 0x0001;
    private const uint PROCESS_VM_OPERATION = 0x0008;
    private const uint PROCESS_VM_READ = 0x0010;
    private const uint PROCESS_VM_WRITE = 0x0020;
    private const uint PROCESS_QUERY_INFORMATION = 0x0400;
    private const uint MEM_COMMIT = 0x1000;
    private const uint MEM_RESERVE = 0x2000;
    private const uint MEM_RELEASE = 0x8000;
    private const uint PAGE_READWRITE = 0x04;
    private const uint SMTO_ABORTIFHUNG = 0x0002;
    private const int SM_CXSCREEN = 0;
    private const int SM_CYSCREEN = 1;

    [StructLayout(LayoutKind.Sequential)]
    private struct POINT { public int X; public int Y; }

    [StructLayout(LayoutKind.Sequential)]
    private struct LVITEMW
    {
        public uint mask;
        public int iItem;
        public int iSubItem;
        public uint state;
        public uint stateMask;
        public IntPtr pszText;
        public int cchTextMax;
        public int iImage;
        public IntPtr lParam;
        public int iIndent;
        public int iGroupId;
        public uint cColumns;
        public IntPtr puColumns;
        public IntPtr piColFmt;
        public int iGroup;
    }

    private delegate bool EnumWindowsProc(IntPtr hWnd, IntPtr lParam);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr FindWindow(string? lpClassName, string? lpWindowName);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr FindWindowEx(IntPtr hWndParent, IntPtr hWndChildAfter, string? lpszClass, string? lpszWindow);

    [DllImport("user32.dll")]
    private static extern bool EnumWindows(EnumWindowsProc lpEnumFunc, IntPtr lParam);

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint lpdwProcessId);

    [DllImport("user32.dll")]
    private static extern IntPtr SendMessageTimeout(IntPtr hWnd, uint Msg, IntPtr wParam, IntPtr lParam, uint fuFlags, uint uTimeout, out IntPtr lpdwResult);

    [DllImport("user32.dll")]
    private static extern bool InvalidateRect(IntPtr hWnd, IntPtr lpRect, bool bErase);

    [DllImport("user32.dll")]
    private static extern bool UpdateWindow(IntPtr hWnd);

    [DllImport("user32.dll")]
    private static extern int GetSystemMetrics(int nIndex);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr OpenProcess(uint dwDesiredAccess, bool bInheritHandle, uint dwProcessId);

    [DllImport("kernel32.dll")]
    private static extern bool CloseHandle(IntPtr hObject);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr VirtualAllocEx(IntPtr hProcess, IntPtr lpAddress, UIntPtr dwSize, uint flAllocationType, uint flProtect);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool VirtualFreeEx(IntPtr hProcess, IntPtr lpAddress, UIntPtr dwSize, uint dwFreeType);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool ReadProcessMemory(IntPtr hProcess, IntPtr lpBaseAddress, byte[] lpBuffer, UIntPtr nSize, out UIntPtr lpNumberOfBytesRead);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool WriteProcessMemory(IntPtr hProcess, IntPtr lpBaseAddress, byte[] lpBuffer, UIntPtr nSize, out UIntPtr lpNumberOfBytesWritten);

    private static IntPtr FindDesktopListView()
    {
        IntPtr progman = FindWindow("Progman", null);
        IntPtr defView = FindWindowEx(progman, IntPtr.Zero, "SHELLDLL_DefView", null);
        if (defView == IntPtr.Zero)
        {
            IntPtr found = IntPtr.Zero;
            EnumWindows((hWnd, _) =>
            {
                IntPtr dv = FindWindowEx(hWnd, IntPtr.Zero, "SHELLDLL_DefView", null);
                if (dv != IntPtr.Zero)
                {
                    found = dv;
                    return false;
                }
                return true;
            }, IntPtr.Zero);
            defView = found;
        }
        if (defView == IntPtr.Zero) return IntPtr.Zero;
        return FindWindowEx(defView, IntPtr.Zero, "SysListView32", null);
    }

    private static bool Send(IntPtr hwnd, uint msg, IntPtr wParam, IntPtr lParam, out IntPtr result)
    {
        result = IntPtr.Zero;
        IntPtr ret = SendMessageTimeout(hwnd, msg, wParam, lParam, SMTO_ABORTIFHUNG, 2000, out result);
        return ret != IntPtr.Zero;
    }

    private static byte[] ToBytes<T>(T value) where T : struct
    {
        int size = Marshal.SizeOf<T>();
        byte[] bytes = new byte[size];
        IntPtr ptr = Marshal.AllocHGlobal(size);
        try
        {
            Marshal.StructureToPtr(value, ptr, false);
            Marshal.Copy(ptr, bytes, 0, size);
        }
        finally { Marshal.FreeHGlobal(ptr); }
        return bytes;
    }

    private static T FromBytes<T>(byte[] bytes) where T : struct
    {
        IntPtr ptr = Marshal.AllocHGlobal(bytes.Length);
        try
        {
            Marshal.Copy(bytes, 0, ptr, bytes.Length);
            return Marshal.PtrToStructure<T>(ptr);
        }
        finally { Marshal.FreeHGlobal(ptr); }
    }

    /// <summary>读取当前桌面全部图标名称与坐标（只读，不修改桌面）。</summary>
    public static DesktopReadResult ReadIcons()
    {
        var res = new DesktopReadResult
        {
            ScreenWidth = GetSystemMetrics(SM_CXSCREEN),
            ScreenHeight = GetSystemMetrics(SM_CYSCREEN),
        };
        IntPtr lv = FindDesktopListView();
        if (lv == IntPtr.Zero)
        {
            res.Error = "没有找到桌面图标列表（SysListView32）。请确认资源管理器正在运行。";
            return res;
        }
        GetWindowThreadProcessId(lv, out uint pid);
        IntPtr proc = IntPtr.Zero, mem = IntPtr.Zero;
        try
        {
            proc = OpenProcess(PROCESS_VM_OPERATION | PROCESS_VM_READ | PROCESS_VM_WRITE | PROCESS_QUERY_INFORMATION, false, pid);
            if (proc == IntPtr.Zero)
            {
                res.Error = $"无法打开桌面进程（PID {pid}，Win32 错误 {Marshal.GetLastWin32Error()}）。如桌面以管理员权限启动，请尝试以管理员身份运行迈新。";
                return res;
            }
            if (!Send(lv, LVM_GETITEMCOUNT, IntPtr.Zero, IntPtr.Zero, out IntPtr countPtr))
            {
                res.Error = "读取桌面图标数量超时。";
                return res;
            }
            int count = countPtr.ToInt32();
            if (count <= 0)
            {
                res.Success = true;
                return res;
            }
            mem = VirtualAllocEx(proc, IntPtr.Zero, (UIntPtr)4096, MEM_COMMIT | MEM_RESERVE, PAGE_READWRITE);
            if (mem == IntPtr.Zero)
            {
                res.Error = "无法在桌面进程分配读取缓冲区（Win32 错误 " + Marshal.GetLastWin32Error() + "）。";
                return res;
            }
            IntPtr lvItemRemote = mem;
            IntPtr textRemote = mem + 512;
            IntPtr pointRemote = mem + 2048;

            for (int i = 0; i < count; i++)
            {
                // 1) 读名称
                string name = "";
                var item = new LVITEMW
                {
                    mask = LVIF_TEXT,
                    iItem = i,
                    iSubItem = 0,
                    pszText = textRemote,
                    cchTextMax = 260,
                };
                byte[] itemBytes = ToBytes(item);
                if (WriteProcessMemory(proc, lvItemRemote, itemBytes, (UIntPtr)itemBytes.Length, out _)
                    && Send(lv, LVM_GETITEMTEXTW, (IntPtr)i, lvItemRemote, out IntPtr lenPtr) && lenPtr.ToInt32() > 0)
                {
                    int chars = Math.Min(lenPtr.ToInt32(), 259);
                    byte[] textBytes = new byte[chars * 2 + 2];
                    if (ReadProcessMemory(proc, textRemote, textBytes, (UIntPtr)textBytes.Length, out _))
                        name = Encoding.Unicode.GetString(textBytes).TrimEnd('\0').Trim();
                }

                // 2) 读坐标
                int x = 0, y = 0;
                if (Send(lv, LVM_GETITEMPOSITION, (IntPtr)i, pointRemote, out _))
                {
                    byte[] ptBytes = new byte[8];
                    if (ReadProcessMemory(proc, pointRemote, ptBytes, (UIntPtr)8, out _))
                    {
                        var pt = FromBytes<POINT>(ptBytes);
                        x = pt.X;
                        y = pt.Y;
                    }
                }
                if (name.Length == 0) name = $"（未命名图标 #{i + 1}）";
                res.Icons.Add(new DesktopIcon { Name = name, X = x, Y = y });
            }
            res.Success = true;
            return res;
        }
        catch (Exception ex)
        {
            res.Error = "读取桌面布局失败：" + ex.Message;
            return res;
        }
        finally
        {
            if (mem != IntPtr.Zero && proc != IntPtr.Zero) VirtualFreeEx(proc, mem, UIntPtr.Zero, MEM_RELEASE);
            if (proc != IntPtr.Zero) CloseHandle(proc);
        }
    }

    /// <summary>把保存的布局写回桌面：按图标名称匹配当前桌面项，逐个写回保存的坐标。</summary>
    public static DesktopRestoreResult Restore(DesktopLayout layout)
    {
        var result = new DesktopRestoreResult { Total = layout.Icons.Count };
        IntPtr lv = FindDesktopListView();
        if (lv == IntPtr.Zero)
        {
            result.Message = "没有找到桌面图标列表（SysListView32）。请确认资源管理器正在运行。";
            return result;
        }
        GetWindowThreadProcessId(lv, out uint pid);
        IntPtr proc = IntPtr.Zero, mem = IntPtr.Zero;
        try
        {
            proc = OpenProcess(PROCESS_VM_OPERATION | PROCESS_VM_READ | PROCESS_VM_WRITE | PROCESS_QUERY_INFORMATION, false, pid);
            if (proc == IntPtr.Zero)
            {
                result.Message = $"无法打开桌面进程（Win32 错误 {Marshal.GetLastWin32Error()}），请尝试以管理员身份运行迈新。";
                return result;
            }
            mem = VirtualAllocEx(proc, IntPtr.Zero, (UIntPtr)4096, MEM_COMMIT | MEM_RESERVE, PAGE_READWRITE);
            if (mem == IntPtr.Zero)
            {
                result.Message = "无法在桌面进程分配写入缓冲区（Win32 错误 " + Marshal.GetLastWin32Error() + "）。";
                return result;
            }
            IntPtr pointRemote = mem + 2048;

            // 当前桌面图标：按名称建立索引队列（同名图标按出现顺序匹配）
            var current = ReadIcons();
            if (!current.Success)
            {
                result.Message = current.Error;
                return result;
            }
            var queues = new Dictionary<string, Queue<int>>(StringComparer.OrdinalIgnoreCase);
            for (int i = 0; i < current.Icons.Count; i++)
            {
                string key = current.Icons[i].Name;
                if (!queues.TryGetValue(key, out var q)) queues[key] = q = new Queue<int>();
                q.Enqueue(i);
            }

            int count = current.Icons.Count;
            var written = new Dictionary<int, DesktopIcon>();
            foreach (var saved in layout.Icons)
            {
                if (!queues.TryGetValue(saved.Name, out var q) || q.Count == 0) continue;
                int idx = q.Dequeue();
                byte[] ptBytes = ToBytes(new POINT { X = saved.X, Y = saved.Y });
                if (!WriteProcessMemory(proc, pointRemote, ptBytes, (UIntPtr)8, out _)) continue;
                Send(lv, LVM_SETITEMPOSITION32, (IntPtr)idx, pointRemote, out _);
                written[idx] = saved;
                result.Matched++;
            }
            if (count > 0)
            {
                Send(lv, LVM_REDRAWITEMS, IntPtr.Zero, (IntPtr)(count - 1), out _);
                InvalidateRect(lv, IntPtr.Zero, true);
                UpdateWindow(lv);
            }

            // 重新读取验证（系统开启「自动排列图标」时坐标会被重排，这里会如实反映）
            var after = ReadIcons();
            if (after.Success)
            {
                foreach (var (idx, saved) in written)
                {
                    if (idx >= after.Icons.Count) continue;
                    var a = after.Icons[idx];
                    if (a.X == saved.X && a.Y == saved.Y) result.Verified++;
                }
            }
            result.Success = result.Matched > 0 && result.Verified == result.Matched;
            if (result.Matched == 0)
                result.Message = "当前桌面没有与这份布局同名的图标，未改动任何图标。";
            else if (result.Verified == result.Matched)
                result.Message = $"已按名称匹配并恢复 {result.Matched}/{result.Total} 个图标，重新读取验证 {result.Verified} 个坐标一致。";
            else if (result.Verified < result.Matched)
                result.Message = $"已写入 {result.Matched}/{result.Total} 个图标，但回读验证只有 {result.Verified} 个坐标一致——桌面可能开启了「自动排列图标」，系统会强制重排。";
            else
                result.Message = $"已写入 {result.Matched}/{result.Total} 个图标，但暂时无法回读验证。";
            return result;
        }
        catch (Exception ex)
        {
            result.Message = "恢复桌面布局失败：" + ex.Message;
            return result;
        }
        finally
        {
            if (mem != IntPtr.Zero && proc != IntPtr.Zero) VirtualFreeEx(proc, mem, UIntPtr.Zero, MEM_RELEASE);
            if (proc != IntPtr.Zero) CloseHandle(proc);
        }
    }

    public static bool SamePositions(IReadOnlyList<DesktopIcon> a, IReadOnlyList<DesktopIcon> b, int tolerance = 1)
    {
        if (a.Count != b.Count) return false;
        for (int i = 0; i < a.Count; i++)
        {
            if (!string.Equals(a[i].Name, b[i].Name, StringComparison.Ordinal)) return false;
            if (Math.Abs(a[i].X - b[i].X) > tolerance || Math.Abs(a[i].Y - b[i].Y) > tolerance) return false;
        }
        return true;
    }
}