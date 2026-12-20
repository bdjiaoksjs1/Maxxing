using System.Runtime.InteropServices;
using System.Text;

namespace ClearLens.Services.Battery;

// Sony INZONE 耳机驱动，按设备协议实现。
// 全部使用 Sony HCI 命令层：
//   H9 II（054C:0FA8）、H5（054C:0EBF）、INZONE Buds 接收器（054C:0EC2）：走 HID，报告 02（64 字节），
//     集合 usage page FF04。
//   第一代 H9 / H7（054C:0E53）：走接收器串口 460800 8N1；INZONE Hub 运行时占用该端口，
//     只有在 Hub 关闭时才能读到；期间上一次读数保留在界面上并置灰，最长一小时。
// 电量 = 事件 04，type 01（GET）发给耳机（地址 0x41）。
//   耳机：应答负载 [charging][percent]，percent FF = 耳机关机。
//   分体：应答负载 [status][percent]，依次为左耳、右耳、充电盒；percent FF = 耳机在盒内。
//     两只都在盒内时接收器不应答。无充电标志。
// 协议来源：公开资料）、
// INZONE Hub 1.0.20（第一代接收器串口传输）；分体应答布局与左先顺序来自
// 公开资料。

public static class Driver_SonyInzone
{
    private const ushort kVid = 0x054C;

    // HCI 协议常量。
    private const byte kBatteryInfo = 0x04;
    private const byte kGet = 0x01;
    private const byte kRet = 0x10;
    private const byte kNotifyActive = 0xA0;

    private readonly record struct Model(ushort Pid, string Name, bool Buds, int MinPayload);

    private static readonly Model[] kModels =
    {
        new(0x0FA8, "Sony INZONE H9 II", false, 2),
        new(0x0EBF, "Sony INZONE H5", false, 2),
        new(0x0EC2, "Sony INZONE Buds", true, 6),
    };

    private sealed class HciEvent
    {
        public byte Id;
        public byte Type;
        public ushort Tid;
        public byte[] Payload = Array.Empty<byte>();
    }

    private static ushort _tid = 1;

    private static ushort NextTid()
    {
        _tid++;
        if (_tid <= 1) _tid = 2;  // tid 1 留给接收器自己的通知
        return _tid;
    }

    // 12 字节电量 GET 命令（无负载），PC → 耳机。
    private static byte[] BatteryGet(ushort tid)
    {
        byte[] p = { 0x01, 0x00, 0xFC, 8, 0x96, 0xC3, 0x41, kBatteryInfo, kGet,
                     (byte)tid, (byte)(tid >> 8), 0 };
        int sum = 0;
        for (int i = 4; i < p.Length - 1; i++) sum += p[i];
        p[^1] = (byte)sum;
        return p;
    }

    // 一个 n 字节的事件包，从包类型（04）起。只接受发给 PC 且校验和有效的包。
    private static bool ParsePacket(IReadOnlyList<byte> f, int off, int n, HciEvent e)
    {
        if (n < 12) return false;
        if (f[off + 0] != 0x04 || f[off + 1] != 0xFF || f[off + 3] != 0x00 ||
            f[off + 4] != 0x96 || f[off + 5] != 0xC3) return false;
        if ((f[off + 6] >> 4) != 0x1) return false;  // 必须发给 PC
        int sum = 0;
        for (int i = 3; i < n - 1; i++) sum += f[off + i];
        if ((byte)sum != f[off + n - 1]) return false;
        e.Id = f[off + 7];
        e.Type = f[off + 8];
        e.Tid = (ushort)(f[off + 9] | (f[off + 10] << 8));
        int pStart = off + 11, pEnd = off + n - 1;
        e.Payload = new byte[pEnd - pStart];
        for (int i = pStart; i < pEnd; i++) e.Payload[i - pStart] = f[i];
        return true;
    }

    // HID 输入报告：[02][包长度][包]。
    private static bool ParseInputReport(byte[] b, HciEvent e)
    {
        if (b.Length < 15 || b[0] != 0x02) return false;
        int len = b[1];
        if (len < 12 || len > 62 || b.Length < len + 2) return false;
        return ParsePacket(b, 2, len, e);
    }

    private static bool IsBatteryReply(HciEvent e, ushort tid, int minPayload)
    {
        if (e.Id != kBatteryInfo || e.Tid != tid || e.Payload.Length < minPayload) return false;
        return e.Type == kRet || e.Type == kNotifyActive;  // RET 或活动通知
    }

    private enum Reply { Ok, NoReply, Failed }

    // 耳机上 NoReply / Failed 等价；分体上 NoReply 可能表示两只都在盒内。
    private static Reply GetBattery(HidDev d, int minPayload, out byte[] payload)
    {
        payload = Array.Empty<byte>();
        ushort tid = NextTid();
        byte[] req = new byte[64];
        byte[] packet = BatteryGet(tid);
        req[0] = 0x02;
        req[1] = (byte)packet.Length;
        Array.Copy(packet, 0, req, 2, packet.Length);
        d.Flush();
        if (!d.Write(req)) return Reply.Failed;

        long end = Environment.TickCount64 + 1500;
        while (end - Environment.TickCount64 > 0)
        {
            int left = (int)(end - Environment.TickCount64);
            byte[]? r = d.Read(left);
            if (r == null || r.Length < 15) return Reply.NoReply;
            var e = new HciEvent();
            if (!ParseInputReport(r, e) || !IsBatteryReply(e, tid, minPayload)) continue;
            payload = e.Payload;
            return Reply.Ok;
        }
        return Reply.NoReply;
    }

    private static int Level(byte value) => value <= 100 ? value : -1;

    private static string Pct(int value) => value >= 0 ? value + "%" : "-";

    // 耳机电量应答 [charging][percent] → 状态；percent FF = 耳机关机。
    private static void SetHeadsetBattery(DeviceStatus s, byte[] p)
    {
        bool offline = p[1] == 0xFF;
        s.Connected = !offline;
        s.Percent = offline ? -1 : (p[1] <= 100 ? p[1] : -1);
        s.Charging = p[0] != 0;
    }

    public static void Poll(PollContext ctx)
    {
        // minPayload：耳机应答 [charging][percent]；分体应答 3 组 [status][percent]（双耳 + 盒）。
        foreach (var m in kModels)
        {
            if (ctx.IsClaimed(kVid, m.Pid)) continue;

            bool added = false, noReply = false;
            foreach (var c in ctx.Find(kVid, m.Pid, c => c.UsagePage == 0xFF04 && c.OutLen >= 64))
            {
                using var d = HidDev.Open(c);
                if (d == null) continue;

                byte[] p = Array.Empty<byte>();
                Reply reply = GetBattery(d, m.MinPayload, out p);
                if (reply == Reply.NoReply) noReply = true;
                if (reply != Reply.Ok) continue;

                var s = new DeviceStatus
                {
                    Key = "inzone:" + BatteryUtil.Hex4(m.Pid),
                    Name = m.Name,
                    Kind = DeviceKind.Headset,
                    Via = "2.4 GHz receiver",
                };

                if (m.Buds)
                {
                    int left = Level(p[1]);
                    int right = Level(p[3]);
                    int caseLevel = Level(p[5]);
                    s.Percent = left < 0 || right < 0 ? Math.Max(left, right) : Math.Min(left, right);
                    s.Connected = s.Percent >= 0;
                    if (s.Connected)
                    {
                        s.Detail = "L " + Pct(left) + ", R " + Pct(right);
                        if (caseLevel >= 0) s.Detail += ", case " + Pct(caseLevel);
                    }
                }
                else
                {
                    SetHeadsetBattery(s, p);
                }

                ctx.Add(s, kVid, m.Pid);
                added = true;
                break;
            }

            // 分体：接收器收到了请求但没有集合应答，这正是两只都在盒内时的行为。
            // 标记为未连接（隐藏），而不是把接收器当成缺失。
            if (m.Buds && noReply && !added)
            {
                var s = new DeviceStatus
                {
                    Key = "inzone:" + BatteryUtil.Hex4(m.Pid),
                    Name = m.Name,
                    Kind = DeviceKind.Headset,
                    Via = "2.4 GHz receiver",
                    Connected = false,
                };
                ctx.Add(s, kVid, m.Pid);
            }
        }

        // 第一代 H9 / H7（054C:0E53）：相同报文走接收器串口。两台耳机共享接收器 id 和
        // Windows 设备名（"INZONE H9 / INZONE H7"），名称同时覆盖两者。
        if (!ctx.IsClaimed(kVid, 0x0E53))
        {
            foreach (string port in InzoneSerial.FindSerialDongles())
            {
                byte[] p;
                if (!InzoneSerial.GetSerialBattery(port, out p)) continue;  // INZONE Hub 占用端口，或无应答
                var s = new DeviceStatus
                {
                    Key = "inzone:0E53",
                    Name = "Sony INZONE H9 / H7",
                    Kind = DeviceKind.Headset,
                    Via = "2.4 GHz receiver",
                    GraceSec = 3600,
                };
                SetHeadsetBattery(s, p);
                // INZONE Hub 占用端口期间不上报；期间保留上一次读数（置灰）。
                ctx.Add(s, kVid, 0x0E53);
                break;
            }
        }
    }

    // 第一代 H9 / H7 接收器的 USB CDC 串口：SetupDi 枚举 GUID_DEVCLASS_PORTS，读注册表 PortName，
    // CreateFileW + DCB 460800 8N1，PurgeComm 后写电量 GET，读回 HCI 事件流。
    private static class InzoneSerial
    {
        private const uint DIGCF_PRESENT = 0x02;
        private const uint DICS_FLAG_GLOBAL = 0x00000001;
        private const uint DIREG_DEV = 0x00000001;
        private const uint KEY_READ = 0x20019;
        private const uint GENERIC_READ = 0x80000000;
        private const uint GENERIC_WRITE = 0x40000000;
        private const uint OPEN_EXISTING = 3;
        private const uint REG_SZ = 1;
        private const uint ERROR_SUCCESS = 0;
        private const uint PURGE_RXCLEAR = 0x0008;
        private const uint PURGE_TXCLEAR = 0x0004;
        private const byte NOPARITY = 0;
        private const byte ONESTOPBIT = 0;
        private const uint MAXDWORD = 0xFFFFFFFF;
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
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern IntPtr CreateFileW(string lpFileName, uint dwDesiredAccess, uint dwShareMode, IntPtr lpSecurityAttributes, uint dwCreationDisposition, uint dwFlagsAndAttributes, IntPtr hTemplateFile);
        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool CloseHandle(IntPtr hObject);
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

        // 第一代 H9 / H7 接收器（054C:0E53，接口 06）的串口名。
        public static List<string> FindSerialDongles()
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
                    if (!id.Contains("VID_054C&PID_0E53")) continue;
                    IntPtr k = SetupDiOpenDevRegKey(di, ref dd, DICS_FLAG_GLOBAL, 0, DIREG_DEV, KEY_READ);
                    if (k == InvalidHandle) continue;
                    try
                    {
                        var name = new StringBuilder(32);
                        int sz = 62;
                        uint type = 0;
                        if (RegQueryValueExW(k, "PortName", IntPtr.Zero, ref type, name, ref sz) == ERROR_SUCCESS && type == REG_SZ)
                            outPorts.Add(name.ToString());
                    }
                    finally { RegCloseKey(k); }
                }
            }
            finally { SetupDiDestroyDeviceInfoList(di); }
            return outPorts;
        }

        // 串口上的电量 GET。端口被占用（INZONE Hub 打开）或无应答时返回 false。
        public static bool GetSerialBattery(string port, out byte[] payload)
        {
            payload = Array.Empty<byte>();
            IntPtr h = CreateFileW("\\\\.\\" + port, GENERIC_READ | GENERIC_WRITE, 0, IntPtr.Zero,
                                   OPEN_EXISTING, 0, IntPtr.Zero);
            if (h == InvalidHandle) return false;

            bool ok = false;
            var dcb = new DCB();
            dcb.DCBlength = (uint)Marshal.SizeOf<DCB>();
            var to = new COMMTIMEOUTS
            {
                ReadIntervalTimeout = MAXDWORD,  // 配合下面的倍数：一有字节就返回
                ReadTotalTimeoutMultiplier = MAXDWORD,
                ReadTotalTimeoutConstant = 300,
                WriteTotalTimeoutConstant = 1000,
            };
            if (GetCommState(h, ref dcb))
            {
                dcb.BaudRate = 460800;
                dcb.ByteSize = 8;
                dcb.Parity = NOPARITY;
                dcb.StopBits = ONESTOPBIT;
                // fBinary=TRUE；fOutxCtsFlow/fOutxDsrFlow/fOutX/fInX=FALSE；
                // fDtrControl=DTR_CONTROL_ENABLE；fRtsControl=RTS_CONTROL_ENABLE。
                dcb.Flags = 0x1 | 0x10 | 0x1000;
                ok = SetCommState(h, ref dcb) && SetCommTimeouts(h, ref to);
            }

            ushort tid = NextTid();
            if (ok)
            {
                PurgeComm(h, PURGE_RXCLEAR | PURGE_TXCLEAR);
                byte[] req = BatteryGet(tid);
                ok = WriteFile(h, req, req.Length, out uint n, IntPtr.Zero) && n == req.Length;
            }

            bool found = false;
            var buf = new List<byte>();
            long end = Environment.TickCount64 + 1500;
            while (ok && !found && end - Environment.TickCount64 > 0)
            {
                byte[] chunk = new byte[256];
                if (!ReadFile(h, chunk, chunk.Length, out uint got, IntPtr.Zero)) break;
                if (got > 0) buf.AddRange(chunk[..(int)got]);
                var e = new HciEvent();
                while (!found && NextSerialEvent(buf, e))
                {
                    if (!IsBatteryReply(e, tid, 2)) continue;  // 接收器的其它通知
                    payload = e.Payload;
                    found = true;
                }
            }
            CloseHandle(h);
            return found;
        }

        // 从串口字节流取走下一个有效事件包。缓冲里还没有完整事件时返回 false；
        // 命令包（接收器自身流量）、损坏事件和杂散字节沿路丢弃。
        private static bool NextSerialEvent(List<byte> buf, HciEvent e)
        {
            while (buf.Count > 0)
            {
                int total;
                if (buf[0] == 0x04)
                {
                    if (buf.Count < 3) return false;
                    total = 3 + buf[2];
                }
                else if (buf[0] == 0x01)
                {
                    if (buf.Count < 4) return false;
                    total = 4 + buf[3];
                }
                else
                {
                    buf.RemoveAt(0);
                    continue;
                }
                if (buf.Count < total) return false;
                bool ok = buf[0] == 0x04 && ParsePacket(buf, 0, total, e);
                buf.RemoveRange(0, total);
                if (ok) return true;
            }
            return false;
        }
    }
}

// Sony 蓝牙耳机/分体（WH-1000XM3 / XM4 / XM5、WF-1000XM3 / XM4 / XM5、WH-CH720N、LinkBuds、ULT Wear …）。
// Windows 对多数这类耳机不显示电量，因此通过 Sony Headphones Connect 使用的 RFCOMM 服务询问
// （只读请求）。
//   服务 {96cc203e-5068-46ad-b32d-e316f5e069ba}（多数型号）
//   服务 {956c7b26-d49a-4ba8-b03f-b17d393cb6e2}（较新固件 / 型号）
// 只尝试 Windows 报告为已连接、且蓝牙配置节点带 Sony 厂商标识（BTHENUM ..._VID&0002054C_...）的配对设备；
// 手机 App 占用同一耳机信道时跳过。

public static class Driver_SonyHeadphones
{
    // {96cc203e-5068-46ad-b32d-e316f5e069ba}
    private static readonly Guid kMdrV1 =
        new(0x96CC203E, 0x5068, 0x46AD, 0xB3, 0x2D, 0xE3, 0x16, 0xF5, 0xE0, 0x69, 0xBA);
    // {956c7b26-d49a-4ba8-b03f-b17d393cb6e2}
    private static readonly Guid kMdrV2 =
        new(0x956C7B26, 0xD49A, 0x4BA8, 0xB0, 0x3F, 0xB1, 0x7D, 0x39, 0x3C, 0xB6, 0xE2);

    private static readonly Gate<DeviceStatus> _gate = new();

    public static void Poll(PollContext ctx)
    {
        List<Headphones> list = Rfcomm.FindConnectedSony();
        var connected = new List<ulong>(list.Count);
        foreach (var h in list) connected.Add(h.Addr);
        _gate.Keep(connected);

        if (list.Count == 0 || !Rfcomm.StartWinsock()) return;

        foreach (var h in list)
        {
            long now = Environment.TickCount64;
            if (!_gate.MayOpen(h.Addr, (ulong)now))
            {
                if (_gate.Last(h.Addr) is DeviceStatus last) ctx.Out.Add(last);
                continue;
            }

            var b = new SonyMdr.Battery();
            if (!Rfcomm.ReadBattery(h.Addr, kMdrV1, b) && !Rfcomm.ReadBattery(h.Addr, kMdrV2, b))
            {
                _gate.Failed(h.Addr, (ulong)now);
                continue;
            }

            var s = new DeviceStatus
            {
                Key = "sonymdr:" + h.AddrText,
                Name = h.Name,  // 与蓝牙回退用同一名称，以便跳过这些耳机
                Via = "Bluetooth",
                Kind = DeviceKind.Headset,
                Percent = b.Level,
                Charging = b.Charging,
            };

            if (b.Dual)
            {
                s.Detail = "L " + Pct(b.Left) + ", R " + Pct(b.Right);
                if (b.CaseLevel >= 0) s.Detail += ", case " + Pct(b.CaseLevel);
                if (b.Left >= 0) s.Batteries.Add(new BatteryComponent { Name = "Left", Percent = b.Left, Charging = b.LeftCharging, Full = false });
                if (b.Right >= 0) s.Batteries.Add(new BatteryComponent { Name = "Right", Percent = b.Right, Charging = b.RightCharging, Full = false });
                if (b.CaseLevel >= 0) s.Batteries.Add(new BatteryComponent { Name = "Case", Percent = b.CaseLevel, Charging = false, Full = false });
            }

            s.GraceSec = 180;  // 忙链路（手机上开着 Headphones Connect）不应让读数闪烁
            _gate.Succeeded(h.Addr, (ulong)now, s);
            ctx.Out.Add(s);
        }
    }

    private static string Pct(int v) => v >= 0 ? v + "%" : "-";

    private sealed class Headphones
    {
        public string Name = "";
        public string AddrText = "";
        public ulong Addr;
    }

    // SonyMdr 帧编解码。
    private static class SonyMdr
    {
        public const byte kStart = 0x3E, kEnd = 0x3C, kEscape = 0x3D;
        public const byte kTypeAck = 0x01, kTypeCommand = 0x0C;
        public const byte kBatterySingle = 0x00, kBatteryDual = 0x01, kBatteryCase = 0x0A;
        public const byte kBatteryDualV2 = 0x09;  // 仅 v2（老款 v2 型号）；v2 里 0x01 也是分体
        public const byte kBatteryRequestV1 = 0x10, kBatteryReplyV1 = 0x11;
        public const byte kBatteryRequestV2 = 0x22, kBatteryReplyV2 = 0x23;

        public sealed class Message
        {
            public byte Type;
            public byte Seq;
            public byte[] Payload = Array.Empty<byte>();
        }

        // 帧：3E [type][seq][len: 4 字节大端][payload...][checksum] 3C
        //   checksum = type、seq、len 与 payload 字节之和的低 8 位
        //   帧内 3C / 3D / 3E 转义为 3D 后接 (byte & 0xEF)
        public static byte[] Encode(byte type, byte seq, byte[] payload)
        {
            var raw = new List<byte> { type, seq };
            uint n = (uint)payload.Length;
            raw.Add((byte)(n >> 24));
            raw.Add((byte)(n >> 16));
            raw.Add((byte)(n >> 8));
            raw.Add((byte)n);
            raw.AddRange(payload);
            byte sum = 0;
            foreach (byte b in raw) sum = (byte)(sum + b);
            raw.Add(sum);

            var outBuf = new List<byte> { kStart };
            foreach (byte b in raw)
            {
                if (b == kStart || b == kEnd || b == kEscape)
                {
                    outBuf.Add(kEscape);
                    outBuf.Add((byte)(b & 0xEF));
                }
                else
                {
                    outBuf.Add(b);
                }
            }
            outBuf.Add(kEnd);
            return outBuf.ToArray();
        }

        // 从 buf 取出第一个完整且有效的帧（丢弃之前的字节）。缓冲里还没有完整帧时返回 false。
        public static bool TakeMessage(List<byte> buf, Message msg)
        {
            while (true)
            {
                int start = 0;
                while (start < buf.Count && buf[start] != kStart) start++;
                if (start > 0) buf.RemoveRange(0, start);
                if (buf.Count == 0) return false;

                int end = 1;
                while (end < buf.Count && buf[end] != kEnd && buf[end] != kStart) end++;
                if (end >= buf.Count) return false;  // 帧还不完整
                if (buf[end] == kStart)
                {
                    buf.RemoveRange(0, end);  // 截断帧：重同步到下一个起始字节
                    continue;
                }

                var raw = new List<byte>();
                bool bad = false;
                for (int i = 1; i < end; i++)
                {
                    if (buf[i] == kEscape)
                    {
                        if (++i >= end) { bad = true; break; }
                        raw.Add((byte)(buf[i] | 0x10));
                    }
                    else
                    {
                        raw.Add(buf[i]);
                    }
                }
                buf.RemoveRange(0, end + 1);
                if (bad || raw.Count < 7) continue;

                uint n = (uint)((raw[2] << 24) | (raw[3] << 16) | (raw[4] << 8) | raw[5]);
                if (n != (uint)(raw.Count - 7)) continue;
                byte sum = 0;
                for (int i = 0; i + 1 < raw.Count; i++) sum = (byte)(sum + raw[i]);
                if (sum != raw[^1]) continue;

                msg.Type = raw[0];
                msg.Seq = raw[1];
                msg.Payload = raw.GetRange(6, raw.Count - 7).ToArray();
                return true;
            }
        }

        public sealed class Battery
        {
            public int Level = -1;      // 耳机，或较低的一侧
            public int Left = -1, Right = -1, CaseLevel = -1;
            public bool Charging;
            public bool LeftCharging, RightCharging;
            public bool Dual;
        }

        public static int Level(byte v) => v <= 100 ? v : -1;

        // 把电量应答（0x11 起；v2 里为 0x23 / 0x25）应用到 b。其它负载返回 false。
        public static bool ParseBattery(byte[] p, Battery b)
        {
            if (p.Length < 4) return false;
            if (p[0] == kBatteryReplyV2 || p[0] == 0x25)
            {
                if (p[1] == kBatteryDualV2)
                {
                    byte[] q = (byte[])p.Clone();
                    q[0] = kBatteryReplyV1;
                    q[1] = kBatteryDual;
                    return ParseBattery(q, b);
                }
                byte[] q2 = (byte[])p.Clone();
                q2[0] = kBatteryReplyV1;
                return ParseBattery(q2, b);
            }
            if (p[0] != kBatteryReplyV1) return false;
            if (p[1] == kBatterySingle)
            {
                b.Level = Level(p[2]);
                b.Charging = p[3] == 1;
                return b.Level >= 0;
            }
            if (p[1] == kBatteryDual && p.Length >= 6)
            {
                b.Dual = true;
                b.Left = p[2] >= 1 ? Level(p[2]) : -1;
                b.Right = p[4] >= 1 ? Level(p[4]) : -1;
                b.LeftCharging = p[3] == 1;
                b.RightCharging = p[5] == 1;
                b.Charging = b.LeftCharging || b.RightCharging;
                if (b.Left >= 0 && b.Right >= 0) b.Level = Math.Min(b.Left, b.Right);
                else b.Level = b.Left >= 0 ? b.Left : b.Right;
                return b.Level >= 0;
            }
            if (p[1] == kBatteryCase)
            {
                b.CaseLevel = p[2] >= 1 ? Level(p[2]) : -1;
                return true;
            }
            return false;
        }
    }

    // 蓝牙 RFCOMM 会话：BTHENUM 枚举 + winsock2 socket + 会话门控。
    private static class Rfcomm
    {
        private const ushort AF_BTH = 32;
        private const int SOCK_STREAM = 1;
        private const int BTHPROTO_RFCOMM = 3;
        private const uint FIONBIO = 0x8004667C;
        private const int WSAEWOULDBLOCK = 10035;
        private const uint DIGCF_PRESENT = 0x02;
        private const uint DIGCF_ALLCLASSES = 0x04;
        private const uint DEVPROP_TYPE_BOOLEAN = 17;
        private const uint DEVPROP_TYPE_STRING = 18;
        private static readonly IntPtr InvalidSocket = new(-1);

        // DEVPKEY_BluetoothConnected {83DA6326-97A6-4088-9453-A192-3F57-3B29} pid 15
        private static readonly DevPropKey kIsConnected = new()
        {
            fmtid = new Guid(0x83DA6326, 0x97A6, 0x4088, 0x94, 0x53, 0xA1, 0x92, 0x3F, 0x57, 0x3B, 0x29),
            pid = 15,
        };
        // DEVPKEY_Device_FriendlyName {A45C254E-DF1C-4EFD-8020-67D146A850E0} pid 14
        private static readonly DevPropKey kFriendlyName = new()
        {
            fmtid = new Guid(0xA45C254E, 0xDF1C, 0x4EFD, 0x80, 0x20, 0x67, 0xD1, 0x46, 0xA8, 0x50, 0xE0),
            pid = 14,
        };

        [StructLayout(LayoutKind.Sequential)]
        private struct SpDevInfoData
        {
            public int cbSize;
            public Guid ClassGuid;
            public uint DevInst;
            public IntPtr Reserved;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct DevPropKey
        {
            public Guid fmtid;
            public uint pid;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct SockAddrBth
        {
            public ushort addressFamily;
            public ulong btAddr;
            public Guid serviceClassId;
            public uint port;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct Timeval
        {
            public long tv_sec;
            public long tv_usec;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct FdSet
        {
            public uint fd_count;
            [MarshalAs(UnmanagedType.ByValArray, SizeConst = 64)] public IntPtr[] fd_array;
        }

        [DllImport("setupapi.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern IntPtr SetupDiGetClassDevsW(IntPtr classGuid, string? enumerator, IntPtr hwndParent, uint flags);
        [DllImport("setupapi.dll", SetLastError = true)]
        private static extern bool SetupDiEnumDeviceInfo(IntPtr deviceInfoSet, uint memberIndex, ref SpDevInfoData deviceInfoData);
        [DllImport("setupapi.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern bool SetupDiGetDeviceInstanceIdW(IntPtr deviceInfoSet, ref SpDevInfoData deviceInfoData, StringBuilder deviceInstanceId, int deviceInstanceIdSize, out int requiredSize);
        [DllImport("setupapi.dll", SetLastError = true)]
        private static extern bool SetupDiGetDevicePropertyW(IntPtr deviceInfoSet, ref SpDevInfoData deviceInfoData, ref DevPropKey propertyKey, out uint propertyType, byte[]? propertyBuffer, uint propertyBufferSize, out uint requiredSize, uint flags);
        [DllImport("setupapi.dll", SetLastError = true)]
        private static extern bool SetupDiDestroyDeviceInfoList(IntPtr deviceInfoSet);

        [DllImport("ws2_32.dll")]
        private static extern int WSAStartup(ushort wVersionRequested, IntPtr lpWSAData);
        [DllImport("ws2_32.dll")]
        private static extern int WSAGetLastError();
        [DllImport("ws2_32.dll")]
        private static extern IntPtr socket(int af, int type, int protocol);
        [DllImport("ws2_32.dll")]
        private static extern int closesocket(IntPtr s);
        [DllImport("ws2_32.dll")]
        private static extern int connect(IntPtr s, ref SockAddrBth name, int namelen);
        [DllImport("ws2_32.dll")]
        private static extern int select(int nfds, IntPtr readfds, IntPtr writefds, IntPtr exceptfds, ref Timeval timeout);
        [DllImport("ws2_32.dll")]
        private static extern int send(IntPtr s, byte[] buf, int len, int flags);
        [DllImport("ws2_32.dll")]
        private static extern int recv(IntPtr s, byte[] buf, int len, int flags);
        [DllImport("ws2_32.dll")]
        private static extern int ioctlsocket(IntPtr s, uint cmd, ref uint arg);

        private static bool _wsaOk;
        private static bool _wsaTried;

        public static bool StartWinsock()
        {
            if (_wsaTried) return _wsaOk;
            _wsaTried = true;
            IntPtr buf = Marshal.AllocHGlobal(512);
            try
            {
                _wsaOk = WSAStartup(0x0202, buf) == 0;  // MAKEWORD(2, 2)
            }
            finally { Marshal.FreeHGlobal(buf); }
            return _wsaOk;
        }

        // 等待 s 可读（read）或已连接（write）。超时或错误返回 false。
        private static bool WaitSocket(IntPtr s, bool forWrite, int timeoutMs)
        {
            var set = new FdSet { fd_count = 0, fd_array = new IntPtr[64] };
            var err = new FdSet { fd_count = 0, fd_array = new IntPtr[64] };
            set.fd_array[set.fd_count++] = s;
            err.fd_array[err.fd_count++] = s;

            var tv = new Timeval { tv_sec = timeoutMs / 1000, tv_usec = (timeoutMs % 1000) * 1000 };
            GCHandle hs = default, he = default;
            try
            {
                hs = GCHandle.Alloc(set, GCHandleType.Pinned);
                he = GCHandle.Alloc(err, GCHandleType.Pinned);
                IntPtr rSet = IntPtr.Zero, wSet = IntPtr.Zero, eSet = he.AddrOfPinnedObject();
                if (forWrite) wSet = hs.AddrOfPinnedObject();
                else rSet = hs.AddrOfPinnedObject();

                int r = select(0, rSet, wSet, eSet, ref tv);
                if (r <= 0) return false;
                return IsSet(s, set) && !IsSet(s, err);
            }
            finally
            {
                if (hs.IsAllocated) hs.Free();
                if (he.IsAllocated) he.Free();
            }
        }

        private static bool IsSet(IntPtr s, FdSet f)
        {
            for (uint i = 0; i < f.fd_count; i++)
                if (f.fd_array[i] == s) return true;
            return false;
        }

        private static bool SendAll(IntPtr s, byte[] data)
        {
            int off = 0;
            while (off < data.Length)
            {
                if (!WaitSocket(s, true, 1000)) return false;
                int n = send(s, data, data.Length - off, 0);
                if (n <= 0) return false;
                off += n;
            }
            return true;
        }

        // 枚举已连接且带 Sony 厂商标识的 BTHENUM 节点。
        public static List<Headphones> FindConnectedSony()
        {
            var outList = new List<Headphones>();
            IntPtr di = SetupDiGetClassDevsW(IntPtr.Zero, "BTHENUM", IntPtr.Zero, DIGCF_ALLCLASSES | DIGCF_PRESENT);
            if (di == InvalidSocket) return outList;

            // 配置节点形如 BTHENUM\{uuid}_VID&0002054C_PID&0D58\...&88C9E8390284_C00000000：
            // 收集每个带 Sony 蓝牙 SIG 厂商标识（0x054C，source 2；部分机型为 source 1）的节点地址。
            var sony = new HashSet<string>(StringComparer.Ordinal);
            var dd = new SpDevInfoData { cbSize = Marshal.SizeOf<SpDevInfoData>() };
            var inst = new StringBuilder(512);
            try
            {
                for (uint i = 0; SetupDiEnumDeviceInfo(di, i, ref dd); i++)
                {
                    if (!SetupDiGetDeviceInstanceIdW(di, ref dd, inst, 512, out _)) continue;
                    string id = inst.ToString().ToUpperInvariant();
                    if (!id.Contains("_VID&0002054C_") && !id.Contains("_VID&0001054C_")) continue;
                    int tail = id.LastIndexOf("_C00000000", StringComparison.Ordinal);
                    if (tail < 12) continue;
                    sony.Add(id.Substring(tail - 12, 12));
                }

                for (uint i = 0; SetupDiEnumDeviceInfo(di, i, ref dd); i++)
                {
                    if (!SetupDiGetDeviceInstanceIdW(di, ref dd, inst, 512, out _)) continue;
                    // 设备节点本身：BTHENUM\DEV_<12 位十六进制地址>\...
                    string node = inst.ToString();
                    if (!node.StartsWith("BTHENUM\\DEV_", StringComparison.OrdinalIgnoreCase)) continue;
                    string hex = node.Substring(12, Math.Min(12, node.Length - 12)).ToUpperInvariant();
                    if (hex.Length != 12 || !sony.Contains(hex)) continue;

                    ulong addr;
                    try { addr = Convert.ToUInt64(hex, 16); } catch { continue; }
                    if (addr == 0) continue;

                    byte[] connBuf = new byte[1];
                    DevPropKey keyConn = kIsConnected;
                    if (!SetupDiGetDevicePropertyW(di, ref dd, ref keyConn, out uint t, connBuf, 1, out _, 0) ||
                        t != DEVPROP_TYPE_BOOLEAN || connBuf[0] == 0)
                        continue;  // 未连接的设备不要去翻（只会超时）

                    byte[] nameBuf = new byte[512];
                    DevPropKey keyName = kFriendlyName;
                    if (!SetupDiGetDevicePropertyW(di, ref dd, ref keyName, out t, nameBuf, (uint)nameBuf.Length, out _, 0) ||
                        t != DEVPROP_TYPE_STRING)
                        continue;
                    string name = Encoding.Unicode.GetString(nameBuf);
                    int z = name.IndexOf('\0');
                    if (z >= 0) name = name.Substring(0, z);

                    outList.Add(new Headphones { Name = name, AddrText = hex, Addr = addr });
                }
            }
            finally { SetupDiDestroyDeviceInfoList(di); }
            return outList;
        }

        // 在 RFCOMM 会话上询问协议信息与电量。
        public static bool ReadBattery(ulong addr, Guid service, SonyMdr.Battery b)
        {
            IntPtr s = socket(AF_BTH, SOCK_STREAM, BTHPROTO_RFCOMM);
            if (s == InvalidSocket) return false;

            uint nonBlocking = 1;
            ioctlsocket(s, FIONBIO, ref nonBlocking);

            var sa = new SockAddrBth
            {
                addressFamily = AF_BTH,
                btAddr = addr,
                serviceClassId = service,  // Windows 经 SDP 查 RFCOMM 通道
                port = 0,
            };

            bool ok = false;
            if (connect(s, ref sa, Marshal.SizeOf<SockAddrBth>()) == 0 ||
                (WSAGetLastError() == WSAEWOULDBLOCK && WaitSocket(s, true, 4000)))
            {
                var ses = new Session(s);
                SonyMdr.Message m;

                // 协议信息：4 字节应答 = 协议 v1，8 字节 = v2（WF-C510、XM4/XM5、LinkBuds …），
                // v2 用 22 / 23 而非 10 / 11 询问电量。
                bool v2 = ses.Ask(new byte[] { 0x00, 0x00 }, 0x01, 1200, out m) && m.Payload.Length >= 8;
                byte req = v2 ? SonyMdr.kBatteryRequestV2 : SonyMdr.kBatteryRequestV1;
                byte rep = v2 ? SonyMdr.kBatteryReplyV2 : SonyMdr.kBatteryReplyV1;

                bool Dual(byte type)
                {
                    if (!ses.Ask(new[] { req, type }, rep, 1200, out var md) ||
                        !SonyMdr.ParseBattery(md.Payload, b) || !b.Dual) return false;
                    if (ses.Ask(new[] { req, SonyMdr.kBatteryCase }, rep, 800, out var mc))
                        SonyMdr.ParseBattery(mc.Payload, b);
                    return b.Level >= 0;
                }

                if (v2)
                {
                    // 先问分体：v2 分体也可能应答单电量，只有一个值。
                    ok = Dual(SonyMdr.kBatteryDual) || Dual(SonyMdr.kBatteryDualV2) ||
                         (ses.Ask(new[] { req, SonyMdr.kBatterySingle }, rep, 1200, out var ms) &&
                          SonyMdr.ParseBattery(ms.Payload, b));
                }
                else if (ses.Ask(new[] { req, SonyMdr.kBatterySingle }, rep, 1200, out var ms) &&
                         SonyMdr.ParseBattery(ms.Payload, b) && !b.Dual)
                {
                    ok = true;
                }
                else
                {
                    ok = Dual(SonyMdr.kBatteryDual);
                }
            }
            closesocket(s);
            return ok;
        }

        private sealed class Session
        {
            private readonly IntPtr _s;
            private readonly long _deadline;
            private byte _seq;
            private readonly List<byte> _buf = new();

            public Session(IntPtr s)
            {
                _s = s;
                _deadline = Environment.TickCount64 + 4000;
            }

            // 发命令并等待首字节为 replyId 的应答（或时间上限）。
            public bool Ask(byte[] payload, byte replyId, int timeoutMs, out SonyMdr.Message reply)
            {
                reply = new SonyMdr.Message();
                if (!SendAll(_s, SonyMdr.Encode(SonyMdr.kTypeCommand, _seq, payload))) return false;

                long until = Environment.TickCount64 + timeoutMs;
                if (until > _deadline) until = _deadline;

                var m = new SonyMdr.Message();
                while (Next(m, until))
                {
                    if (m.Type == SonyMdr.kTypeAck)
                    {
                        _seq = m.Seq;  // 下一条命令用耳机期望的序号
                        continue;
                    }
                    if (m.Type != SonyMdr.kTypeCommand) continue;
                    SendAll(_s, SonyMdr.Encode(SonyMdr.kTypeAck, (byte)(1 - m.Seq), Array.Empty<byte>()));
                    if (m.Payload.Length != 0 && m.Payload[0] == replyId)
                    {
                        reply = m;
                        return true;
                    }
                }
                return false;
            }

            private bool Next(SonyMdr.Message m, long until)
            {
                while (true)
                {
                    if (SonyMdr.TakeMessage(_buf, m)) return true;
                    long now = Environment.TickCount64;
                    if (now >= until || _buf.Count > 8192 || !WaitSocket(_s, false, (int)(until - now)))
                        return false;
                    byte[] chunk = new byte[512];
                    int n = recv(_s, chunk, chunk.Length, 0);
                    if (n <= 0) return false;
                    _buf.AddRange(chunk[..n]);
                }
            }
        }
    }

    // 会话频率门控：每台设备最多一次会话 / kMinGapMs，间隔内复用上次读数；
    // 不应答的设备按 5、10、20、然后 30 分钟退避。断开的设备遗忘，重连后再问。
    private sealed class Gate<TStatus>
    {
        private const ulong kMinGapMs = 5 * 60 * 1000;
        private const ulong kBackoffBaseMs = 5 * 60 * 1000;
        private const ulong kBackoffMaxMs = 30 * 60 * 1000;

        private sealed class Entry
        {
            public ulong Next;
            public int Failures;
            public bool Have;
            public TStatus Last = default!;
        }

        private readonly Dictionary<ulong, Entry> _devices = new();

        public bool MayOpen(ulong addr, ulong now) =>
            !_devices.TryGetValue(addr, out var e) || now >= e.Next;

        public void Succeeded(ulong addr, ulong now, TStatus s)
        {
            Entry e = _devices.TryGetValue(addr, out var ex) ? ex : new Entry();
            e.Failures = 0;
            e.Next = now + kMinGapMs;
            e.Have = true;
            e.Last = s;
            _devices[addr] = e;
        }

        public void Failed(ulong addr, ulong now)
        {
            Entry e = _devices.TryGetValue(addr, out var ex) ? ex : new Entry();
            int shift = Math.Min(e.Failures, 3);
            e.Failures++;
            e.Next = now + Math.Min(kBackoffBaseMs << shift, kBackoffMaxMs);
            e.Have = false;
            _devices[addr] = e;
        }

        public TStatus? Last(ulong addr) =>
            _devices.TryGetValue(addr, out var e) && e.Have ? e.Last : default;

        public void Keep(List<ulong> connected)
        {
            foreach (var key in _devices.Keys.ToList())
                if (!connected.Contains(key)) _devices.Remove(key);
        }
    }
}
