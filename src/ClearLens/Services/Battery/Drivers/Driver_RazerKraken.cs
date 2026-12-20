using System.Runtime.InteropServices;
using System.Text;

namespace ClearLens.Services.Battery;

// Razer Kraken V3 Pro 耳机，经 HyperSpeed 接收器（1532:052C）。
//
// 不走 Razer HID 协议：接收器 HID 接口只有媒体键；设置通道是 USB CDC 串口
// （接口 4，"USB Serial Device (COMn)"）。协议出处：
// razer-peripherals-protocol (公开资料 razer-kraken-v3-pro.md,
// Synapse USB 抓取，Windows 收件箱 usbser 驱动观察) 与 OmaKraken (MIT, 公开资料)。
// 9600 8N1，HCI 风格帧：
//
//   请求  01 F3 FF 18 02 20 24 00 ... 00            28 字节：厂商命令 FFF3，读 (20)，命令 24
//   应答  04 0E 1C 01 F3 FF 00 02 20 24 V0 V1 V2 V3  31 字节；V0 bit 2 = 充电，V3 = 电量 %（10% 一档）
//   事件  04 FF 01 E8 / E9                          耳机链路建立 / 断开
//
// 耳机关机完全不应答。只发这一条读请求。串口只能有一个持有者，
// 因此 Razer Synapse 运行时不打开端口（否则会夺走耳机）。本机未验证。
public static partial class Driver_Razer
{
    private sealed class Driver_RazerKraken
    {
        private const ushort kVid = 0x1532, kPid = 0x052C;

        private const uint DIGCF_PRESENT = 0x02;
        private const uint DICS_FLAG_GLOBAL = 0x00000001;
        private const uint DIREG_DEV = 0x00000001;
        private const uint KEY_READ = 0x20019;
        private const uint GENERIC_READ = 0x80000000;
        private const uint GENERIC_WRITE = 0x40000000;
        private const uint OPEN_EXISTING = 3;
        private const uint CBR_9600 = 9600;
        private const byte NOPARITY = 0;
        private const byte ONESTOPBIT = 0;
        private const uint PURGE_RXCLEAR = 0x0008;
        private const uint PURGE_TXCLEAR = 0x0004;
        private const uint TH32CS_SNAPPROCESS = 0x00000002;
        private static readonly IntPtr InvalidHandle = new(-1);

        // GUID_DEVCLASS_PORTS {4D36E978-E325-11CE-BFC1-08002BE10318}
        private static readonly Guid ClassGuidPorts =
            new(0x4D36E978, 0xE325, 0x11CE, 0xBF, 0xC1, 0x08, 0x00, 0x2B, 0xE1, 0x03, 0x18);

        [StructLayout(LayoutKind.Sequential)]
        private struct SP_DEVINFO_DATA
        {
            public int cbSize;
            public Guid DeviceClass;
            public IntPtr Reserved;
            public IntPtr DevInst;
        }

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct PROCESSENTRY32W
        {
            public uint dwSize;
            public uint Usage;
            public IntPtr th32ProcessID;
            public IntPtr th32DefaultHeapID;
            public uint th32ModuleID;
            public uint cntThreads;
            public uint th32ParentProcessID;
            public int pcPriClassBase;
            public uint dwFlags;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)] public string szExeFile;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct DCB
        {
            public uint DCBlength;
            public uint BaudRate;
            public uint Flags;
            public ushort wReserved;
            public ushort XonLim;
            public ushort XoffLim;
            public byte ByteSize;
            public byte Parity;
            public byte StopBits;
            public byte wReserved1;
            public ushort XonChar;
            public ushort XoffChar;
            public ushort ErrorChar;
            public ushort EofChar;
            public ushort EvtChar;
            public ushort wReserved2;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct COMMTIMEOUTS
        {
            public uint ReadIntervalTimeout;
            public uint ReadTotalTimeoutMultiplier;
            public uint ReadTotalTimeoutConstant;
            public uint WriteTotalTimeoutMultiplier;
            public uint WriteTotalTimeoutConstant;
        }

        [DllImport("setupapi.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern IntPtr SetupDiGetClassDevsW(ref Guid classGuid, IntPtr enumerator, IntPtr hwndParent, uint flags);
        [DllImport("setupapi.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern bool SetupDiEnumDeviceInfo(IntPtr deviceInfoSet, uint memberIndex, ref SP_DEVINFO_DATA deviceInfoData);
        [DllImport("setupapi.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern bool SetupDiGetDeviceInstanceIdW(IntPtr deviceInfoSet, ref SP_DEVINFO_DATA deviceInfoData, StringBuilder deviceInstanceId, int deviceInstanceIdSize, ref uint requiredSize);
        [DllImport("setupapi.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern IntPtr SetupDiOpenDevRegKey(IntPtr deviceInfoSet, ref SP_DEVINFO_DATA deviceInfoData, uint scope, uint hwProfile, uint keyType, uint samDesired);
        [DllImport("setupapi.dll", SetLastError = true)]
        private static extern bool SetupDiDestroyDeviceInfoList(IntPtr deviceInfoSet);
        [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern uint RegQueryValueExW(IntPtr hKey, string lpValueName, IntPtr lpReserved, ref uint lpType, StringBuilder lpData, ref int lpcbData);
        [DllImport("advapi32.dll")]
        private static extern int RegCloseKey(IntPtr hKey);
        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern IntPtr CreateToolhelp32Snapshot(uint dwFlags, uint th32ProcessID);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern bool Process32FirstW(IntPtr hSnapshot, ref PROCESSENTRY32W lppe);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern bool Process32NextW(IntPtr hSnapshot, ref PROCESSENTRY32W lppe);
        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool CloseHandle(IntPtr hObject);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern IntPtr CreateFileW(string lpFileName, uint dwDesiredAccess, uint dwShareMode, IntPtr lpSecurityAttributes, uint dwCreationDisposition, uint dwFlagsAndAttributes, IntPtr hTemplateFile);
        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool GetCommState(IntPtr hFile, ref DCB lpDCB);
        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool SetCommState(IntPtr hFile, ref DCB lpDCB);
        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool SetCommTimeouts(IntPtr hFile, ref COMMTIMEOUTS lpCommTimeouts);
        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool PurgeComm(IntPtr hFile, uint dwFlags);
        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool WriteFile(IntPtr hFile, byte[] lpBuffer, int nNumberOfBytesToWrite, out uint lpNumberOfBytesWritten, IntPtr lpOverlapped);
        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool ReadFile(IntPtr hFile, byte[] lpBuffer, int nNumberOfBytesToRead, out uint lpNumberOfBytesRead, IntPtr lpOverlapped);

        private static List<string> FindPorts()
        {
            var outPorts = new List<string>();
            Guid portsGuid = ClassGuidPorts;
            IntPtr di = SetupDiGetClassDevsW(ref portsGuid, IntPtr.Zero, IntPtr.Zero, DIGCF_PRESENT);
            if (di == InvalidHandle) return outPorts;
            try
            {
                var dd = new SP_DEVINFO_DATA { cbSize = Marshal.SizeOf<SP_DEVINFO_DATA>() };
                for (uint i = 0; SetupDiEnumDeviceInfo(di, i, ref dd); i++)
                {
                    var inst = new StringBuilder(512);
                    uint required = 0;
                    if (!SetupDiGetDeviceInstanceIdW(di, ref dd, inst, inst.Capacity, ref required)) continue;
                    string id = inst.ToString().ToUpperInvariant();
                    if (!id.Contains("VID_1532&PID_052C")) continue;
                    IntPtr k = SetupDiOpenDevRegKey(di, ref dd, DICS_FLAG_GLOBAL, 0, DIREG_DEV, KEY_READ);
                    if (k == InvalidHandle) continue;
                    try
                    {
                        var name = new StringBuilder(32);
                        int sz = 62;
                        uint type = 0;
                        if (RegQueryValueExW(k, "PortName", IntPtr.Zero, ref type, name, ref sz) == 0 && type == 1)
                            outPorts.Add(name.ToString());
                    }
                    finally { RegCloseKey(k); }
                }
            }
            finally { SetupDiDestroyDeviceInfoList(di); }
            return outPorts;
        }

        private static bool SynapseRunning()
        {
            IntPtr snap = CreateToolhelp32Snapshot(TH32CS_SNAPPROCESS, 0);
            if (snap == InvalidHandle) return true;
            var e = new PROCESSENTRY32W { dwSize = (uint)Marshal.SizeOf<PROCESSENTRY32W>() };
            bool found = false;
            try
            {
                bool more = Process32FirstW(snap, ref e);
                while (more && !found)
                {
                    string n = e.szExeFile.ToLowerInvariant();
                    found = n.StartsWith("razer synapse", StringComparison.Ordinal);
                    more = Process32NextW(snap, ref e);
                }
            }
            finally { CloseHandle(snap); }
            return found;
        }

        // 在字节流中找状态帧；找到时给出 (level, charging)。
        private static bool FindStatus(List<byte> buf, out int level, out bool charging)
        {
            level = -1;
            charging = false;
            int i = 0;
            while (i < buf.Count)
            {
                if (buf[i] != 0x04) { i++; continue; }
                if (i + 2 >= buf.Count) return false;
                int end = i + 3 + buf[i + 2];
                if (end > buf.Count) return false;
                byte[] p = buf.GetRange(i, end - i).ToArray();
                if (end - i >= 14 && p[1] == 0x0E && p[2] == 0x1C && p[3] == 0x01 && p[4] == 0xF3 && p[5] == 0xFF &&
                    p[7] == 0x02 && p[8] == 0x20 && p[9] == 0x24 && p[13] <= 100)
                {
                    level = p[13];
                    charging = (p[10] & 0x04) != 0;
                    return true;
                }
                i = end;
            }
            return false;
        }

        public static void Poll(PollContext ctx)
        {
            // 接收器 HID 接口表明它已插上；只有这时才查串口。
            if (ctx.IsClaimed(kVid, kPid) || ctx.Find(kVid, kPid, _ => true).Count == 0 || SynapseRunning()) return;
            foreach (string port in FindPorts())
            {
                IntPtr h = CreateFileW("\\\\.\\" + port, GENERIC_READ | GENERIC_WRITE, 0, IntPtr.Zero, OPEN_EXISTING, 0, IntPtr.Zero);
                if (h == InvalidHandle) continue;
                try
                {
                    var dcb = new DCB();
                    if (!GetCommState(h, ref dcb)) continue;
                    dcb.BaudRate = CBR_9600;
                    dcb.ByteSize = 8;
                    dcb.Parity = NOPARITY;
                    dcb.StopBits = ONESTOPBIT;
                    dcb.Flags = 1;  // fBinary = TRUE；fOutxCtsFlow/fOutxDsrFlow/fOutX/fInX = FALSE
                    var to = new COMMTIMEOUTS
                    {
                        ReadIntervalTimeout = 50,
                        ReadTotalTimeoutConstant = 200,
                        WriteTotalTimeoutConstant = 300,
                    };
                    byte[] req = new byte[28];
                    req[0] = 0x01; req[1] = 0xF3; req[2] = 0xFF; req[3] = 0x18;
                    req[4] = 0x02; req[5] = 0x20; req[6] = 0x24;

                    bool ok = SetCommState(h, ref dcb) && SetCommTimeouts(h, ref to);
                    if (ok) PurgeComm(h, PURGE_RXCLEAR | PURGE_TXCLEAR);
                    if (!ok || !WriteFile(h, req, req.Length, out uint n, IntPtr.Zero) || n != req.Length) continue;

                    var buf = new List<byte>();
                    int level = -1;
                    bool charging = false, found = false;
                    long end = Environment.TickCount64 + 700;
                    while (!found && end - Environment.TickCount64 > 0 && buf.Count < 4096)
                    {
                        byte[] chunk = new byte[128];
                        if (!ReadFile(h, chunk, chunk.Length, out uint got, IntPtr.Zero)) break;
                        if (got > 0) buf.AddRange(chunk[..(int)got]);
                        found = FindStatus(buf, out level, out charging);
                    }

                    var s = new DeviceStatus
                    {
                        Key = "razer:kraken-v3-pro",
                        Name = "Razer Kraken V3 Pro",
                        Kind = DeviceKind.Headset,
                        Via = "2.4 GHz receiver",
                        GraceSec = 300,
                    };
                    if (found)
                    {
                        s.Percent = level;
                        s.Charging = charging;
                    }
                    else
                    {
                        s.Connected = false;  // 无应答：耳机关机
                    }
                    ctx.Add(s, kVid, kPid);
                    return;
                }
                finally { CloseHandle(h); }
            }
        }
    }
}
