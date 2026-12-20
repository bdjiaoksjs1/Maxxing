using System.Runtime.InteropServices;

namespace ClearLens.Services.Battery;

/// <summary>一个 HID 顶层集合（对应 Windows 设备接口路径）。</summary>
public sealed class HidCollection
{
    public string Path = "";
    public ushort Vid;
    public ushort Pid;
    public ushort Version;
    public int Iface = -1;
    public ushort UsagePage;
    public ushort Usage;
    public ushort InLen;
    public ushort OutLen;
    public ushort FeatLen;
    public ushort NumberInputValueCaps;
    public ushort NumberFeatureValueCaps;
    public string Product = "";
    public string ContainerId = "";
}

/// <summary>Win32 HID 层：枚举、属性读取，以及 HID 读/写/特性报告封装。</summary>
public static class HidNative
{
    private const uint DIGCF_PRESENT = 0x02;
    private const uint DIGCF_DEVICEINTERFACE = 0x10;
    private const uint GENERIC_READ = 0x80000000;
    private const uint GENERIC_WRITE = 0x40000000;
    private const uint FILE_SHARE_READ = 0x1;
    private const uint FILE_SHARE_WRITE = 0x2;
    private const uint OPEN_EXISTING = 3;
    private const uint FILE_FLAG_OVERLAPPED = 0x40000000;
    private const int ERROR_SHARING_VIOLATION = 32;
    private static readonly IntPtr INVALID_HANDLE_VALUE = new(-1);

    [StructLayout(LayoutKind.Sequential)]
    private struct SP_DEVICE_INTERFACE_DATA
    {
        public int cbSize;
        public Guid InterfaceClassGuid;
        public int Flags;
        public IntPtr Reserved;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct SP_DEVINFO_DATA
    {
        public uint cbSize;
        public Guid ClassGuid;
        public uint DevInst;
        public IntPtr Reserved;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct DEVPROPKEY
    {
        public Guid FmtId;
        public uint Pid;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct HIDD_ATTRIBUTES
    {
        public int Size;
        public ushort VendorID;
        public ushort ProductID;
        public ushort VersionNumber;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct HIDP_CAPS
    {
        public ushort Usage;
        public ushort UsagePage;
        public ushort InputReportByteLength;
        public ushort OutputReportByteLength;
        public ushort FeatureReportByteLength;
        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 17)]
        public ushort[] Reserved;
        public ushort NumberLinkCollectionNodes;
        public ushort NumberInputButtonCaps;
        public ushort NumberInputValueCaps;
        public ushort NumberInputDataIndices;
        public ushort NumberOutputButtonCaps;
        public ushort NumberOutputValueCaps;
        public ushort NumberOutputDataIndices;
        public ushort NumberFeatureButtonCaps;
        public ushort NumberFeatureValueCaps;
        public ushort NumberFeatureDataIndices;
    }

    [DllImport("hid.dll")] private static extern void HidD_GetHidGuid(out Guid hidGuid);
    [DllImport("hid.dll", SetLastError = true)] private static extern bool HidD_GetAttributes(IntPtr h, ref HIDD_ATTRIBUTES attributes);
    [DllImport("hid.dll", SetLastError = true)] internal static extern bool HidD_GetPreparsedData(IntPtr h, out IntPtr preparsed);
    [DllImport("hid.dll")] private static extern int HidP_GetCaps(IntPtr preparsed, out HIDP_CAPS caps);
    [DllImport("hid.dll")] internal static extern bool HidD_FreePreparsedData(IntPtr preparsed);
    [DllImport("hid.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool HidD_GetProductString(IntPtr h, System.Text.StringBuilder buf, int len);
    [DllImport("hid.dll", SetLastError = true)] internal static extern bool HidD_SetFeature(IntPtr h, byte[] data, int len);
    [DllImport("hid.dll", SetLastError = true)] internal static extern bool HidD_GetFeature(IntPtr h, byte[] data, int len);
    [DllImport("hid.dll", SetLastError = true)] internal static extern bool HidD_GetInputReport(IntPtr h, byte[] data, int len);
    [DllImport("hid.dll", SetLastError = true)] internal static extern bool HidD_SetOutputReport(IntPtr h, byte[] data, int len);
    [DllImport("hid.dll", SetLastError = true)] internal static extern bool HidD_FlushQueue(IntPtr h);

    [DllImport("setupapi.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr SetupDiGetClassDevsW(ref Guid classGuid, string? enumerator, IntPtr hwndParent, uint flags);
    [DllImport("setupapi.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool SetupDiEnumDeviceInterfaces(IntPtr set, IntPtr devInfo, ref Guid interfaceClassGuid, uint memberIndex, ref SP_DEVICE_INTERFACE_DATA data);
    [DllImport("setupapi.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool SetupDiGetDeviceInterfaceDetailW(IntPtr set, ref SP_DEVICE_INTERFACE_DATA ifd, IntPtr detail, int detailSize, out int required, IntPtr devInfo);
    [DllImport("setupapi.dll", SetLastError = true)] private static extern bool SetupDiDestroyDeviceInfoList(IntPtr set);
    [DllImport("setupapi.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool SetupDiGetDeviceRegistryPropertyW(IntPtr set, ref SP_DEVINFO_DATA devInfo, uint property,
        out uint regType, byte[]? buffer, int size, out int required);
    [DllImport("setupapi.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool SetupDiGetDevicePropertyW(IntPtr set, ref SP_DEVINFO_DATA devInfo,
        ref DEVPROPKEY propertyKey, out uint propertyType, byte[]? buffer, int size, out int required, uint flags);

    private static readonly DEVPROPKEY kBusReportedDesc = new()
    {
        FmtId = new Guid("540b947e-8b40-45bc-a8a2-6a0b894cbda2"), Pid = 4,
    };
    private static readonly DEVPROPKEY kContainerId = new()
    {
        FmtId = new Guid("8c7ed206-3f8a-4827-b3ab-ae9e1faefc6c"), Pid = 2,
    };

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    internal static extern IntPtr CreateFileW(string path, uint access, uint share, IntPtr sa, uint disposition, uint flags, IntPtr template);
    [DllImport("kernel32.dll", SetLastError = true)] internal static extern bool CloseHandle(IntPtr h);

    public static List<HidCollection> Enumerate()
    {
        var list = new List<HidCollection>();
        HidD_GetHidGuid(out Guid guid);
        IntPtr di = SetupDiGetClassDevsW(ref guid, null, IntPtr.Zero, DIGCF_PRESENT | DIGCF_DEVICEINTERFACE);
        if (di == INVALID_HANDLE_VALUE || di == IntPtr.Zero) return list;
        int devInfoSize = Marshal.SizeOf<SP_DEVINFO_DATA>();
        try
        {
            var ifd = new SP_DEVICE_INTERFACE_DATA { cbSize = Marshal.SizeOf<SP_DEVICE_INTERFACE_DATA>() };
            for (uint i = 0; SetupDiEnumDeviceInterfaces(di, IntPtr.Zero, ref guid, i, ref ifd); i++)
            {
                IntPtr devInfoPtr = Marshal.AllocHGlobal(devInfoSize);
                IntPtr buf = IntPtr.Zero;
                try
                {
                    for (int z = 0; z < devInfoSize; z++) Marshal.WriteByte(devInfoPtr, z, 0);
                    Marshal.WriteInt32(devInfoPtr, devInfoSize); // SP_DEVINFO_DATA.cbSize
                    SetupDiGetDeviceInterfaceDetailW(di, ref ifd, IntPtr.Zero, 0, out int need, devInfoPtr);
                    if (need <= 0) continue;
                    buf = Marshal.AllocHGlobal(need);
                    Marshal.WriteInt32(buf, IntPtr.Size == 8 ? 8 : 6);
                    if (!SetupDiGetDeviceInterfaceDetailW(di, ref ifd, buf, need, out _, devInfoPtr)) continue;
                    string path = Marshal.PtrToStringUni(buf + 4) ?? "";
                    var c = new HidCollection { Path = path };
                    var devInfo = Marshal.PtrToStructure<SP_DEVINFO_DATA>(devInfoPtr);

                    string lower = path.ToLowerInvariant();
                    int v = lower.IndexOf("vid_", StringComparison.Ordinal);
                    int p = lower.IndexOf("pid_", StringComparison.Ordinal);
                    if (v >= 0 && p >= 0)
                    {
                        c.Vid = ParseHex4(lower, v + 4);
                        c.Pid = ParseHex4(lower, p + 4);
                    }

                    IntPtr h = CreateFileW(path, 0, FILE_SHARE_READ | FILE_SHARE_WRITE, IntPtr.Zero, OPEN_EXISTING, 0, IntPtr.Zero);
                    if (h == INVALID_HANDLE_VALUE || h == IntPtr.Zero)
                    {
                        // 被系统或其他驱动独占的集合（输入键盘 / 鼠标的 01:0002 等）也要保留：
                        // 它至少能提供 VID/PID、产品名与容器 ID，用于分组、识别和“已连接但未读到电量”兜底。
                        if (c.Vid == 0 || c.Pid == 0) continue;
                    }
                    else
                    {
                        try
                        {
                            var a = new HIDD_ATTRIBUTES { Size = Marshal.SizeOf<HIDD_ATTRIBUTES>() };
                            if (HidD_GetAttributes(h, ref a))
                            {
                                if (a.VendorID != 0) c.Vid = a.VendorID;
                                if (a.ProductID != 0) c.Pid = a.ProductID;
                                c.Version = a.VersionNumber;
                            }
                            if (HidD_GetPreparsedData(h, out IntPtr pp))
                            {
                                if (HidP_GetCaps(pp, out HIDP_CAPS caps) == 0x00110000)
                                {
                                    c.UsagePage = caps.UsagePage; c.Usage = caps.Usage;
                                    c.InLen = caps.InputReportByteLength; c.OutLen = caps.OutputReportByteLength; c.FeatLen = caps.FeatureReportByteLength;
                                    c.NumberInputValueCaps = caps.NumberInputValueCaps;
                                    c.NumberFeatureValueCaps = caps.NumberFeatureValueCaps;
                                }
                                HidD_FreePreparsedData(pp);
                            }
                            var sb = new System.Text.StringBuilder(128);
                            if (HidD_GetProductString(h, sb, 126)) c.Product = sb.ToString().TrimEnd('\0', ' ', '\r', '\n');
                        }
                        finally { CloseHandle(h); }
                    }

                    if (c.Vid == 0 || c.Pid == 0) continue;
                    // 打不开的集合用总线报告名（USB 产品串）补全；容器 ID 用来把同一台设备的多个集合归成一组。
                    if (string.IsNullOrWhiteSpace(c.Product)) c.Product = QueryBusDesc(di, devInfo);
                    if (string.IsNullOrWhiteSpace(c.Product)) c.Product = QueryRegString(di, devInfo, 0x0C); // SPDRP_FRIENDLYNAME
                    if (string.IsNullOrWhiteSpace(c.Product)) c.Product = QueryRegString(di, devInfo, 0x00); // SPDRP_DEVICEDESC
                    c.ContainerId = QueryContainerId(di, devInfo);

                    int mi = lower.IndexOf("&mi_", StringComparison.Ordinal);
                    if (mi >= 0) c.Iface = ParseHex2(lower, mi + 4);
                    list.Add(c);
                }
                finally
                {
                    if (buf != IntPtr.Zero) Marshal.FreeHGlobal(buf);
                    Marshal.FreeHGlobal(devInfoPtr);
                }
            }
        }
        finally { SetupDiDestroyDeviceInfoList(di); }
        return list;
    }

    private static string QueryRegString(IntPtr set, SP_DEVINFO_DATA devInfo, uint prop)
    {
        try
        {
            var buf = new byte[512];
            if (!SetupDiGetDeviceRegistryPropertyW(set, ref devInfo, prop, out _, buf, buf.Length, out int required) || required <= 2)
                return "";
            int n = Math.Min(required, buf.Length);
            return System.Text.Encoding.Unicode.GetString(buf, 0, Math.Max(0, n - 2)).TrimEnd('\0', ' ');
        }
        catch { return ""; }
    }

    private static string QueryBusDesc(IntPtr set, SP_DEVINFO_DATA devInfo)
    {
        try
        {
            var buf = new byte[512];
            var key = kBusReportedDesc;
            if (!SetupDiGetDevicePropertyW(set, ref devInfo, ref key, out _, buf, buf.Length, out int required, 0) || required <= 2)
                return "";
            int n = Math.Min(required, buf.Length);
            return System.Text.Encoding.Unicode.GetString(buf, 0, Math.Max(0, n - 2)).TrimEnd('\0', ' ');
        }
        catch { return ""; }
    }

    private static string QueryContainerId(IntPtr set, SP_DEVINFO_DATA devInfo)
    {
        try
        {
            var buf = new byte[64];
            var key = kContainerId;
            if (!SetupDiGetDevicePropertyW(set, ref devInfo, ref key, out uint type, buf, buf.Length, out int required, 0) || required < 16)
                return "";
            var bytes = new byte[16];
            Array.Copy(buf, bytes, 16);
            return new Guid(bytes).ToString("N");
        }
        catch { return ""; }
    }

    private static int ParseHex2(string s, int at)
    {
        if (at + 2 > s.Length) return -1;
        try { return int.Parse(s.AsSpan(at, 2), System.Globalization.NumberStyles.HexNumber); } catch { return -1; }
    }

    private static ushort ParseHex4(string s, int at)
    {
        if (at + 4 > s.Length) return 0;
        try { return ushort.Parse(s.AsSpan(at, 4), System.Globalization.NumberStyles.HexNumber); } catch { return 0; }
    }
}

/// <summary>一次打开的 HID 句柄（Write 自动补零到输出报告长度，Read 去掉无编号报告的 0 前缀）。</summary>
public sealed class HidDev : IDisposable
{
    private const int ERROR_IO_PENDING = 997;
    private static readonly IntPtr INVALID = new(-1);

    [StructLayout(LayoutKind.Sequential)]
    private struct NativeOverlapped
    {
        public IntPtr Internal;
        public IntPtr InternalHigh;
        public int Offset;
        public int OffsetHigh;
        public IntPtr hEvent;
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool ReadFile(IntPtr h, IntPtr buf, int n, out int got, IntPtr ov);
    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool WriteFile(IntPtr h, IntPtr buf, int n, out int wrote, IntPtr ov);
    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool GetOverlappedResult(IntPtr h, IntPtr ov, out int transferred, bool wait);
    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool CancelIoEx(IntPtr h, IntPtr ov);
    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern IntPtr CreateEventW(IntPtr sa, bool manual, bool initial, string? name);
    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern uint WaitForSingleObject(IntPtr h, uint ms);

    private IntPtr _h = INVALID;
    private HidCollection? _c;
    private bool _overlapped;

    public bool IsOpen => _h != INVALID && _h != IntPtr.Zero;
    public HidCollection? Collection => _c;

/// <summary>读/写 + OVERLAPPED（支持超时读）。</summary>
    public static HidDev? Open(HidCollection c)
    {
        IntPtr h = HidNative.CreateFileW(c.Path, 0x80000000 | 0x40000000, 0x1 | 0x2, IntPtr.Zero, 3, 0x40000000, IntPtr.Zero);
        if (h == INVALID || h == IntPtr.Zero) return null;
        return new HidDev { _h = h, _c = c, _overlapped = true };
    }

    /// <summary>只读 + OVERLAPPED。</summary>
    public static HidDev? OpenReadOnly(HidCollection c)
    {
        IntPtr h = HidNative.CreateFileW(c.Path, 0x80000000, 0x1 | 0x2, IntPtr.Zero, 3, 0x40000000, IntPtr.Zero);
        if (h == INVALID || h == IntPtr.Zero) return null;
        return new HidDev { _h = h, _c = c, _overlapped = true };
    }

    /// <summary>零权限打开：足够发特性报告，鼠标键盘这类被系统独占的集合也能打开。</summary>
    public static HidDev? OpenFeatureOnly(HidCollection c)
    {
        IntPtr h = HidNative.CreateFileW(c.Path, 0, 0x1 | 0x2, IntPtr.Zero, 3, 0, IntPtr.Zero);
        if (h == INVALID || h == IntPtr.Zero) return null;
        return new HidDev { _h = h, _c = c, _overlapped = false };
    }

    /// <summary>在当前句柄上重新以读/写方式打开（如 OpenFeatureOnly 之后需要 Write/Read）。</summary>
    public bool ReopenReadWrite()
    {
        if (_c == null) return false;
        Close();
        IntPtr h = HidNative.CreateFileW(_c.Path, 0x80000000 | 0x40000000, 0x1 | 0x2, IntPtr.Zero, 3, 0x40000000, IntPtr.Zero);
        if (h == INVALID || h == IntPtr.Zero) return false;
        _h = h; _overlapped = true;
        return true;
    }

    public void Close()
    {
        if (_h != INVALID && _h != IntPtr.Zero) HidNative.CloseHandle(_h);
        _h = INVALID;
    }

    public void Dispose() => Close();

    private IntPtr AllocOverlapped(out IntPtr ev)
    {
        ev = CreateEventW(IntPtr.Zero, true, false, null);
        int size = Marshal.SizeOf<NativeOverlapped>();
        IntPtr ov = Marshal.AllocHGlobal(size);
        for (int i = 0; i < size; i += 8) Marshal.WriteInt64(ov, i, 0);
        // hEvent 的偏移：x64 为 24，x86 为 16
        Marshal.WriteIntPtr(ov, IntPtr.Size == 8 ? 24 : 16, ev);
        return ov;
    }

    public bool Write(byte[] data, int timeoutMs = 500)
    {
        if (!IsOpen || !_overlapped || _c == null || _c.OutLen == 0 || data.Length == 0) return false;
        int len = _c.OutLen;
        IntPtr buf = Marshal.AllocHGlobal(len);
        IntPtr ov = AllocOverlapped(out IntPtr ev);
        try
        {
            for (int i = 0; i < len; i++) Marshal.WriteByte(buf, i, 0);
            Marshal.Copy(data, 0, buf, Math.Min(len, data.Length));
            bool ok = WriteFile(_h, buf, len, out _, ov);
            if (!ok && Marshal.GetLastWin32Error() != ERROR_IO_PENDING) return false;
            bool done = false;
            if (WaitForSingleObject(ev, (uint)Math.Max(1, timeoutMs)) == 0)
                done = GetOverlappedResult(_h, ov, out _, false);
            else
            {
                CancelIoEx(_h, ov);
                done = GetOverlappedResult(_h, ov, out _, true);
            }
            return done;
        }
        finally
        {
            Marshal.FreeHGlobal(buf);
            Marshal.FreeHGlobal(ov);
            HidNative.CloseHandle(ev);
        }
    }

    /// <summary>读一帧输入报告；超时或失败返回 null。返回的字节已去掉首字节为 0 的无编号报告前缀。</summary>
    public byte[]? Read(int timeoutMs)
    {
        if (!IsOpen || !_overlapped || _c == null || _c.InLen == 0) return null;
        int len = _c.InLen;
        IntPtr buf = Marshal.AllocHGlobal(len);
        IntPtr ov = AllocOverlapped(out IntPtr ev);
        try
        {
            bool ok = ReadFile(_h, buf, len, out _, ov);
            if (!ok && Marshal.GetLastWin32Error() != ERROR_IO_PENDING) return null;
            bool done = false;
            int got = 0;
            if (timeoutMs > 0 && WaitForSingleObject(ev, (uint)timeoutMs) == 0)
                done = GetOverlappedResult(_h, ov, out got, false);
            else
            {
                CancelIoEx(_h, ov);
                done = GetOverlappedResult(_h, ov, out got, true);
            }
            if (!done || got <= 0) return null;
            byte[] tmp = new byte[got];
            Marshal.Copy(buf, tmp, 0, got);
            int off = tmp[0] == 0 ? 1 : 0;
            if (off >= tmp.Length) return Array.Empty<byte>();
            return tmp[off..];
        }
        finally
        {
            Marshal.FreeHGlobal(buf);
            Marshal.FreeHGlobal(ov);
            HidNative.CloseHandle(ev);
        }
    }

    public void Flush()
    {
        if (IsOpen) HidNative.HidD_FlushQueue(_h);
    }

    public bool SetFeature(byte[] data)
    {
        if (!IsOpen || _c == null || _c.FeatLen == 0) return false;
        int len = _c.FeatLen;
        byte[] buf = new byte[len];
        Array.Copy(data, buf, Math.Min(len, data.Length));
        return HidNative.HidD_SetFeature(_h, buf, len);
    }

    public byte[]? GetFeature(byte reportId, int len = 0)
    {
        if (!IsOpen || _c == null || _c.FeatLen == 0) return null;
        if (len <= 0) len = _c.FeatLen;
        byte[] buf = new byte[len];
        buf[0] = reportId;
        return HidNative.HidD_GetFeature(_h, buf, len) ? buf : null;
    }

    public byte[]? GetInputReport(byte reportId, int len = 0)
    {
        if (!IsOpen || _c == null || _c.InLen == 0) return null;
        if (len <= 0) len = _c.InLen;
        byte[] buf = new byte[len];
        buf[0] = reportId;
        return HidNative.HidD_GetInputReport(_h, buf, len) ? buf : null;
    }

    /// <summary>写一条报告并等待输入应答（先挂起读再写，Windows 上等价于 hidapi 的 write+read）。返回读到的字节数，-1 表示失败或超时。</summary>
    public int WriteAndRead(byte[] data, out byte[] buf, int timeoutMs, out bool writeSucceeded)
    {
        writeSucceeded = false;
        buf = Array.Empty<byte>();
        if (!IsOpen || !_overlapped || _c == null || _c.InLen == 0 || _c.OutLen == 0 || data.Length == 0 || timeoutMs <= 0) return -1;
        int len = _c.InLen;
        IntPtr rbuf = Marshal.AllocHGlobal(len);
        IntPtr rov = AllocOverlapped(out IntPtr rev);
        try
        {
            bool ok = ReadFile(_h, rbuf, len, out _, rov);
            if (!ok && Marshal.GetLastWin32Error() != ERROR_IO_PENDING) return -1;
            long end = Environment.TickCount64 + timeoutMs;
            if (!Write(data, timeoutMs))
            {
                CancelIoEx(_h, rov);
                GetOverlappedResult(_h, rov, out _, true);
                return -1;
            }
            writeSucceeded = true;
            int left = (int)Math.Max(0, end - Environment.TickCount64);
            int got = 0;
            bool done = left > 0 && WaitForSingleObject(rev, (uint)left) == 0 && GetOverlappedResult(_h, rov, out got, false);
            if (!done)
            {
                CancelIoEx(_h, rov);
                done = GetOverlappedResult(_h, rov, out got, true);
            }
            if (!done || got <= 0) return -1;
            byte[] tmp = new byte[got];
            Marshal.Copy(rbuf, tmp, 0, got);
            int off = tmp[0] == 0 ? 1 : 0;
            if (off >= tmp.Length) return 0;
            buf = tmp[off..];
            return buf.Length;
        }
        finally
        {
            Marshal.FreeHGlobal(rbuf);
            Marshal.FreeHGlobal(rov);
            HidNative.CloseHandle(rev);
        }
    }

    /// <summary>没有中断 OUT 管道时：先挂起读，再用 HidD_SetOutputReport 发数据并等第一条输入报告。</summary>
    public int SetOutputAndRead(byte[] data, out byte[] buf, int timeoutMs)
    {
        buf = Array.Empty<byte>();
        if (!IsOpen || !_overlapped || _c == null || _c.InLen == 0 || _c.OutLen == 0 || data.Length == 0) return -1;
        int len = _c.InLen;
        IntPtr rbuf = Marshal.AllocHGlobal(len);
        IntPtr rov = AllocOverlapped(out IntPtr rev);
        try
        {
            bool ok = ReadFile(_h, rbuf, len, out _, rov);
            if (!ok && Marshal.GetLastWin32Error() != ERROR_IO_PENDING) return -1;
            byte[] outBuf = new byte[_c.OutLen];
            Array.Copy(data, outBuf, Math.Min(outBuf.Length, data.Length));
            bool sent = HidNative.HidD_SetOutputReport(_h, outBuf, outBuf.Length);
            bool done = false;
            int got = 0;
            if (sent && timeoutMs > 0 && WaitForSingleObject(rev, (uint)timeoutMs) == 0)
                done = GetOverlappedResult(_h, rov, out got, false);
            else
            {
                CancelIoEx(_h, rov);
                done = GetOverlappedResult(_h, rov, out got, true) && sent;
            }
            if (!done || got <= 0) return -1;
            byte[] tmp = new byte[got];
            Marshal.Copy(rbuf, tmp, 0, got);
            int off = tmp[0] == 0 ? 1 : 0;
            if (off >= tmp.Length) return 0;
            buf = tmp[off..];
            return buf.Length;
        }
        finally
        {
            Marshal.FreeHGlobal(rbuf);
            Marshal.FreeHGlobal(rov);
            HidNative.CloseHandle(rev);
        }
    }

    /// <summary>用 2 字节缓冲读一个特性报告（要求句柄以 Open 打开且 featLen ≥ 2）。</summary>
    public bool GetFeatureByte(byte reportId, out byte value)
    {
        value = 0;
        if (!IsOpen || _c == null || !_overlapped || reportId == 0 || _c.FeatLen < 2) return false;
        byte[] report = { reportId, 0xff };
        bool done = DeviceIoControl(_h, 0x000B0192 /* IOCTL_HID_GET_FEATURE */, report, 2, report, 2, out uint received, IntPtr.Zero);
        if (!done || received != 2 || report[0] != reportId) return false;
        value = report[1];
        return true;
    }

    /// <summary>报告描述符里是否存在指定编号的输入和输出报告（不向设备发任何数据）。</summary>
    public bool HasInputOutputReport(byte reportId)
    {
        if (!IsOpen || _c == null || _c.InLen == 0 || _c.OutLen == 0) return false;
        if (!HidNative.HidD_GetPreparsedData(_h, out IntPtr pp)) return false;
        try
        {
            byte[] rep = new byte[Math.Max(_c.InLen, _c.OutLen)];
            bool okIn = HidP_InitializeReportForID(0, reportId, pp, rep, _c.InLen) == 0x00110000;
            bool okOut = HidP_InitializeReportForID(1, reportId, pp, rep, _c.OutLen) == 0x00110000;
            return okIn && okOut;
        }
        finally { HidNative.HidD_FreePreparsedData(pp); }
    }

    [DllImport("hid.dll")] private static extern int HidP_InitializeReportForID(int reportType, byte reportId, IntPtr preparsed, byte[] report, int reportLength);
    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool DeviceIoControl(IntPtr h, uint code, byte[] inBuf, int inLen, byte[] outBuf, int outLen, out uint returned, IntPtr ov);
}