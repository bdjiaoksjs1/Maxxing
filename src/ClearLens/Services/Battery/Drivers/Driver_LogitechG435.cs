using System.Runtime.InteropServices;
using System.Text;

namespace ClearLens.Services.Battery;

// Logitech G435 LIGHTSPEED 耳机的三种 2.4G 接收器路径：
// Driver_LogitechG435 046D:0ADF 新版 dongle：FF00:0001 无报告号 64 字节报告，CRC-16/XMODEM 帧内 "PA" 指令，
// OTA GET_BATTERY 读毫伏（每次轮询都读，不打断音频）。
// Driver_LogitechG435Acb 046D:0ACB 老版 dongle：FFC0:0001 报告 6 进入 bootloader 桥，PA 指令经 GET_FEATURE 6 取回；
// 读取会中断音频约 0.6 s，故 15 分钟一问、失败 5 分钟重试、播放/录音中等待。
// Driver_LogitechG435Jieli 4C4A:4155 Jieli 接收器：自身不可读电量，用蓝牙 HFP 电量校准 + 使用时长估算（"~XX%"）；
// 不用蓝牙时按 G435 USB 音频端点是否有信号/活动会话判断"在用"。

/// <summary>Logitech G435（046D:0ADF 新版接收器）。</summary>
public static class Driver_LogitechG435
{
    private const ushort kVid = 0x046D, kPid = 0x0ADF;
    private const byte kCatOta = 0x06, kCatWireless = 0x0E;
    private const byte kGetMode = 0xE0, kSetMode = 0xE1;

    // 抓包得到的会话初始化（OTA_CMD_IOCTL_READ_MAX_LEN，内嵌序号 1）。
    private static readonly byte[] kSessionInit =
    {
        0x50, 0x41, 0x06, 0x01, 0x0D, 0x00, 0x25, 0x34, 0x12, 0x5A,
        0x5A, 0x01, 0x00, 0x00, 0x00, 0xF0, 0x00, 0x00, 0x00,
    };

    private static int s_dummyMv;

    public static void Poll(PollContext ctx)
    {
        try { PollCore(ctx); } catch { }
    }

    private static ushort Crc16(byte[] data)
    {
        ushort crc = 0;
        foreach (byte b in data)
        {
            crc ^= (ushort)(b << 8);
            for (int bit = 0; bit < 8; bit++) crc = (crc & 0x8000) != 0 ? (ushort)((crc << 1) ^ 0x1021) : (ushort)(crc << 1);
        }
        return crc;
    }

    // 64 字节帧：<cmd> <body 长度> <crc lo> <crc hi> <body...>，零填充；CRC 覆盖整帧且 CRC 字段先置零。
    private static byte[] Frame(byte cmd, byte[] body)
    {
        byte[] f = new byte[64];
        f[0] = cmd;
        f[1] = (byte)body.Length;
        for (int i = 0; i < body.Length && i + 4 < f.Length; i++) f[4 + i] = body[i];
        ushort crc = Crc16(f);
        f[2] = (byte)(crc & 0xFF);
        f[3] = (byte)(crc >> 8);
        return f;
    }

    // 给耳机射频 SoC 的 "PA" 指令：50 41 <category> <seq> <length field> <payload...>。
    private static byte[] Pa(byte category, byte seq, byte len, byte[] payload)
    {
        byte[] cmd = new byte[5 + payload.Length];
        cmd[0] = 0x50; cmd[1] = 0x41; cmd[2] = category; cmd[3] = seq; cmd[4] = len;
        Array.Copy(payload, 0, cmd, 5, payload.Length);
        return cmd;
    }

    // GET_BATTERY 回包里的电压（模式 00 07 00 06 <seq> 00 <mV lo> <mV hi>，与 portyporty 匹配）：
    // 找不到或不是合理 Li-Po 电压返回 -1。
    private static int ParseMillivolts(byte[] data)
    {
        for (int i = 0; i + 8 <= data.Length; i++)
        {
            if (data[i] == 0x00 && data[i + 1] == 0x07 && data[i + 2] == 0x00 && data[i + 3] == 0x06 && data[i + 5] == 0x00)
            {
                int mv = data[i + 6] | (data[i + 7] << 8);
                if (mv >= 2500 && mv <= 4500) return mv;
            }
        }
        return -1;
    }

    // G435 Li-Po 电芯电压 -> %（portyporty 曲线），分段线性（带四舍五入）。
    internal static int Percent(int mv)
    {
        int[] v = { 4200, 4150, 4100, 4050, 4000, 3950, 3900, 3850, 3800, 3750, 3700, 3650, 3600, 3550, 3500, 3400 };
        int[] p = { 100, 95, 90, 85, 80, 75, 70, 62, 55, 45, 35, 25, 15, 10, 5, 0 };
        if (mv >= v[0]) return 100;
        for (int i = 1; i < 16; i++)
            if (mv >= v[i]) return p[i] + ((p[i - 1] - p[i]) * (mv - v[i]) + (v[i - 1] - v[i]) / 2) / (v[i - 1] - v[i]);
        return 0;
    }

    // 发一帧（报告号 0 前缀）并收 waitMs 内到达的输入报告；带 mv 时一看到电池回包就返回。
    private static bool Transact(HidDev d, byte cmd, byte[] body, int waitMs)
    {
        return Transact(d, cmd, body, waitMs, ref s_dummyMv, false);
    }

    private static bool Transact(HidDev d, byte cmd, byte[] body, int waitMs, ref int mv, bool trackMv)
    {
        byte[] f = Frame(cmd, body);
        byte[] o = new byte[1 + f.Length];
        o[0] = 0x00;
        Array.Copy(f, 0, o, 1, f.Length);
        d.Flush();
        if (!d.Write(o)) return false;
        long end = Environment.TickCount64 + waitMs;
        for (; ; )
        {
            int left = (int)(end - Environment.TickCount64);
            if (left <= 0) return true;
            byte[]? r = d.Read(left);
            if (r == null) continue;
            if (trackMv)
            {
                int v = ParseMillivolts(r);
                if (v >= 0) { mv = v; return true; }
            }
        }
    }

    private static int ReadMillivolts(HidDev d)
    {
        if (!Transact(d, 0x84, new byte[] { 0x01 }, 50)) return -1;
        try
        {
            // 会话一旦打开，无论如何结束都发 85 02 关闭。
            Transact(d, 0x85, new byte[] { 0x01 }, 50);
            Transact(d, 0x80, kSessionInit, 450);
            byte seq = 2;
            byte[] NextPa(byte cat, byte len, byte[] payload)
            {
                byte[] cmd = Pa(cat, seq, len, payload);
                seq = (byte)(seq % 127 + 1);
                return cmd;
            }
            Transact(d, 0x80, NextPa(kCatWireless, 1, new byte[] { kGetMode }), 120);
            Transact(d, 0x80, NextPa(kCatWireless, 2, new byte[] { kSetMode, 0x01 }), 120);
            Transact(d, 0x80, NextPa(kCatWireless, 1, new byte[] { kGetMode }), 120);
            int mv = -1;
            Transact(d, 0x80, NextPa(kCatOta, 1, new byte[] { 0x00, 0x31 }), 250, ref mv, true);
            return mv;
        }
        finally
        {
            Transact(d, 0x85, new byte[] { 0x02 }, 50);
        }
    }

    private static void PollCore(PollContext ctx)
    {
        if (ctx.IsClaimed(kVid, kPid)) return;
        var colls = ctx.Find(kVid, kPid, c => c.UsagePage == 0xFF00 && c.Usage == 0x0001 && c.InLen == 65 && c.OutLen == 65);
        if (colls.Count == 0) return;

        using var d = HidDev.Open(colls[0]);
        if (d == null) return;

        var s = new DeviceStatus
        {
            Key = "g435:" + BatteryUtil.Hex4(kPid),
            Name = "Logitech G435",
            Kind = DeviceKind.Headset,
            Via = "2.4 GHz receiver",
        };

        int mv = ReadMillivolts(d);
        if (mv < 0)
        {
            // 接收器在但没回包：耳机没开或超出范围。
            s.Connected = false;
            ctx.Add(s, kVid, kPid);
            return;
        }
        s.Millivolts = mv;
        s.Percent = Percent(mv);
        ctx.Add(s, kVid, kPid);
    }
}

/// <summary>Logitech G435（046D:0ACB 老版接收器，报告 6 进入 bootloader 桥）。</summary>
public static class Driver_LogitechG435Acb
{
    private const ushort kVid = 0x046D, kPid = 0x0ACB;
    private const long kBusyRecheckMs = 30 * 1000;

    // ---- G435Acb 协议常量 ----
    private const byte kReportId = 0x06;
    private const byte kCatOta = 0x06, kCatWireless = 0x0E;
    private const byte kGetConnect = 0xE3, kSetMode = 0xE1;
    private const long kIntervalMs = 15 * 60 * 1000;  // 正常读取间隔
    private const long kRetryMs = 5 * 60 * 1000;      // 失败后最快重试
    private const long kSettleMs = 15 * 1000;         // 新插入的接收器先不理它

    private enum Result { Ok, Off, Failed }

    private sealed class Gate
    {
        private bool _seen;
        private long _next;

        public void Seen(long now, bool appRunning)
        {
            if (_seen) return;
            _seen = true;
            _next = appRunning ? now + kSettleMs : now;
        }

        public bool Due(long now) => _seen && now >= _next;

        public void Done(long now, bool ok) => _next = now + (ok ? kIntervalMs : kRetryMs);
    }

    // 接收器没有充电信号，按 minchiki 的规则从电压推断：
    // 相邻两次读数（间隔不超过 2 h）上升至少 30 mV 视为开始充电，直到电压跌破峰值 15 mV 以上。
    private sealed class ChargeInference
    {
        private int _lastMv = -1;
        private long _lastAt;
        private bool _charging;
        private int _peakMv;

        public bool Observe(int mv, long nowMs)
        {
            bool neighbour = _lastMv >= 0 && nowMs - _lastAt <= 2L * 60 * 60 * 1000;
            if (!neighbour) _charging = false;
            else if (_charging) _charging = mv >= _peakMv - 15;
            else if (mv - _lastMv >= 30) { _charging = true; _peakMv = mv; }
            if (!_charging) _peakMv = 0;
            else if (mv > _peakMv) _peakMv = mv;
            _lastMv = mv;
            _lastAt = nowMs;
            return _charging;
        }
    }

    private sealed class Dongle
    {
        public readonly Gate Gate = new();
        public readonly ChargeInference Charge = new();
        public DeviceStatus Last = new();
        public bool HaveLast;
        public long BusyUntil;
    }

    private static readonly Dictionary<string, Dongle> s_dongles = new();
    private static bool s_polled;

    public static void Poll(PollContext ctx)
    {
        try { PollCore(ctx); } catch { }
    }

    internal static bool JieliAudioInUse() => Audio.JieliInUse();

    // ---- 桥消息 ----
    private static byte[] Enter() => new byte[] { kReportId, 0x01, 0x03 };
    private static byte[] Leave() => new byte[] { kReportId, 0x08, 0x03 };

    private static byte[] Pa(byte category, byte seq, byte len, byte[] payload)
    {
        byte[] cmd = new byte[5 + payload.Length];
        cmd[0] = 0x50; cmd[1] = 0x41; cmd[2] = category; cmd[3] = seq; cmd[4] = len;
        Array.Copy(payload, 0, cmd, 5, payload.Length);
        return cmd;
    }

    // 06 04 03 <len lo> <len hi> <PA 指令>：把命令传给 SoC（输出报告格式，16 位长度）。
    private static byte[] Send(byte[] pa)
    {
        byte[] r = new byte[5 + pa.Length];
        r[0] = kReportId; r[1] = 0x04; r[2] = 0x03; r[3] = (byte)(pa.Length & 0xFF); r[4] = (byte)(pa.Length >> 8);
        Array.Copy(pa, 0, r, 5, pa.Length);
        return r;
    }

    private static byte NextSeq(byte seq) => (byte)(seq % 127 + 1);

    // 输入端点上的桥 ACK：06 5A（ok）或 06 FE（已在 bootloader）；其它报告号（音量键）不是 ACK。
    private static int ParseAck(byte[] data) => data.Length >= 2 && data[0] == kReportId ? data[1] : -1;

    // 空的特征报告读取：06 FF FF ...
    private static bool IsEmpty(byte[] data) => data.Length < 2 || data[1] == 0xFF;

    // 无线类 "get" 回包值：02 00 <cmd> <value>；缺失返回 -1。
    private static int ParseRemoteValue(byte[] data, byte cmd)
    {
        for (int i = 0; i + 4 <= data.Length; i++)
            if (data[i] == 0x02 && data[i + 1] == 0x00 && data[i + 2] == cmd) return data[i + 3];
        return -1;
    }

    // GET_BATTERY 回包（不论值）：07 00 06 <seq|80> 00 <mV lo> <mV hi>；缺失返回 -1。
    private static int ParseBatteryRaw(byte[] data)
    {
        for (int i = 0; i + 7 <= data.Length; i++)
            if (data[i] == 0x07 && data[i + 1] == 0x00 && data[i + 2] == kCatOta && (data[i + 3] & 0x80) != 0 && data[i + 4] == 0x00)
                return data[i + 5] | (data[i + 6] << 8);
        return -1;
    }

    // 远端模式 0 下接收器会自己回一个无意义的小值（见过 105、210）。
    private static bool IsBatteryMv(int mv) => mv >= 2500 && mv <= 4600;

    // 等桥 ACK，最多 800 ms，跳过音量键报告。
    private static int WaitAck(HidDev d)
    {
        long end = Environment.TickCount64 + 800;
        for (; ; )
        {
            int left = (int)(end - Environment.TickCount64);
            if (left <= 0) return -1;
            byte[]? r = d.Read((int)Math.Min(left, 100));
            if (r == null) continue;
            int ack = ParseAck(r);
            if (ack >= 0) return ack;
        }
    }

    private static bool Bridge(HidDev d, byte[] msg)
    {
        d.Flush();
        return d.Write(msg) && WaitAck(d) >= 0;
    }

    // 发 PA 指令并最多 1.5 s 轮询 GET_FEATURE 6 直到 parse 认出回包（>= 0）。
    private static int Query(HidDev d, ref byte seq, byte cat, byte len, byte[] payload, Func<byte[], int> parse)
    {
        byte[] pa = Pa(cat, seq, len, payload);
        seq = NextSeq(seq);
        if (!Bridge(d, Send(pa))) return -1;
        long end = Environment.TickCount64 + 1500;
        while (Environment.TickCount64 < end)
        {
            byte[]? r = d.GetFeature(kReportId);
            if (r == null) return -1;
            if (IsEmpty(r))
            {
                Thread.Sleep(30);
                continue;
            }
            int v = parse(r);
            if (v >= 0) return v;
        }
        return -1;
    }

    private static int Battery(HidDev d, ref byte seq)
    {
        return Query(d, ref seq, kCatOta, 1, new byte[] { 0x00, 0x31 }, ParseBatteryRaw);
    }

    private static Result ReadMillivolts(HidDev d, out int mv)
    {
        mv = -1;
        d.Flush();
        if (!d.Write(Enter())) return Result.Failed;
        // 从这里开始无论如何都要发 Leave：否则音频一直被停着。
        try
        {
            if (WaitAck(d) < 0) return Result.Failed;
            for (int i = 0; i < 16; i++)
            {
                byte[]? fr = d.GetFeature(kReportId);
                if (fr == null || IsEmpty(fr)) break;
            }

            byte seq = 1;
            int connected = Query(d, ref seq, kCatWireless, 1, new byte[] { kGetConnect },
                r => ParseRemoteValue(r, kGetConnect));
            if (connected == 0) return Result.Off;

            mv = Battery(d, ref seq);
            if (IsBatteryMv(mv)) return Result.Ok;
            // 远端模式 0：接收器自己答了。把命令路由给耳机再问一次。
            Query(d, ref seq, kCatWireless, 2, new byte[] { kSetMode, 0x01 }, _ => 0);  // 只看状态
            mv = Battery(d, ref seq);
            return IsBatteryMv(mv) ? Result.Ok : Result.Failed;
        }
        finally
        {
            Bridge(d, Leave());
        }
    }

    private static void PollCore(PollContext ctx)
    {
        bool appRunning = s_polled;
        s_polled = true;

        if (ctx.IsClaimed(kVid, kPid)) return;
        bool present = false;
        foreach (var c in ctx.Colls) present |= c.Vid == kVid && c.Pid == kPid;
        var colls = ctx.Find(kVid, kPid, c => c.UsagePage == 0xFFC0 && c.Usage == 0x0001 && c.FeatLen == 64 && c.OutLen >= 64);
        // 拔掉/换口的旧接收器状态清掉。
        var stale = new List<string>();
        foreach (var key in s_dongles.Keys)
        {
            bool still = false;
            foreach (var c in colls) still |= c.Path == key;
            if (!still) stale.Add(key);
        }
        foreach (var key in stale) s_dongles.Remove(key);
        if (!present) return;
        ctx.Claim(kVid, kPid);
        if (colls.Count == 0) return;

        HidCollection first = colls[0];
        if (!s_dongles.TryGetValue(first.Path, out Dongle? dg))
        {
            dg = new Dongle();
            s_dongles[first.Path] = dg;
        }
        long now = Environment.TickCount64;
        dg.Gate.Seen(now, appRunning);

        var s = new DeviceStatus
        {
            Key = "g435:" + BatteryUtil.Hex4(kPid),
            Name = "Logitech G435",
            Kind = DeviceKind.Headset,
            Via = "2.4 GHz receiver",
        };
        void ReportLast(string? noteWithoutReading)
        {
            if (dg.HaveLast)
            {
                ctx.Add(dg.Last, kVid, kPid);
            }
            else if (noteWithoutReading != null)
            {
                s.Note = noteWithoutReading;
                ctx.Add(s, kVid, kPid);
            }
        }

        if (!dg.Gate.Due(now) || now < dg.BusyUntil)
        {
            ReportLast(null);
            return;
        }
        if (Audio.AcbInUse())
        {
            dg.BusyUntil = now + kBusyRecheckMs;
            ReportLast("Waiting for a pause in the audio to read the battery");
            return;
        }

        int mv = -1;
        Result res;
        using (HidDev? d = HidDev.Open(first))
        {
            res = d != null ? ReadMillivolts(d, out mv) : Result.Failed;
        }
        dg.Gate.Done(Environment.TickCount64, res != Result.Failed);
        if (res == Result.Failed)
        {
            ReportLast(null);
            return;
        }
        if (res == Result.Off)
        {
            s.Connected = false;  // 接收器在，耳机没开或超出范围
        }
        else
        {
            s.Millivolts = mv;
            s.Percent = Driver_LogitechG435.Percent(mv);
            s.Charging = dg.Charge.Observe(mv, now);
            if (s.Charging) s.Detail = "Charging inferred from a rising battery voltage";
        }
        dg.Last = s;
        dg.HaveLast = true;
        ctx.Add(s, kVid, kPid);
    }

    // 音频端点检测：G435 播放/录音时用峰值（0ACB）或峰值/活动会话（Jieli）做门控。
    private static class Audio
    {
        private const uint CLSCTX_INPROC_SERVER = 1;
        private const uint STGM_READ = 0;
        private const int eAll = 0;
        private const uint DEVICE_STATE_ACTIVE = 1;
        private const ushort VT_LPWSTR = 31;

        private static readonly Guid kClsidEnumerator = new("BCDE0395-E52F-467C-8E3D-C4579291692E");
        private static readonly Guid kIidEnumerator = new("A95664D2-9614-4F35-A746-DE8DB63617E6");
        private static readonly Guid kIidAudioMeter = new("C02216F6-8C67-4B5B-9D00-D008E73E0064");
        private static readonly Guid kIidSessionManager2 = new("77AA99A0-1BD6-484F-8BC7-2C654C9A9B6F");
        private static readonly PropertyKey kFriendlyName = new() { fmtid = new Guid("A45C254E-DF1C-4EFD-8020-67D146A850E0"), pid = 14 };

        [StructLayout(LayoutKind.Sequential)]
        private struct PropertyKey
        {
            public Guid fmtid;
            public uint pid;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct PropVariant
        {
            public ushort vt;
            public ushort r1;
            public ushort r2;
            public ushort r3;
            public IntPtr ptr;
            public IntPtr ptr2;
        }

        [ComImport, Guid("A95664D2-9614-4F35-A746-DE8DB63617E6"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IMMDeviceEnumerator
        {
            [PreserveSig] int EnumAudioEndpoints(int dataFlow, uint dwStateMask, out IMMDeviceCollection ppDevices);
            [PreserveSig] int GetDefaultAudioEndpoint(int dataFlow, int role, out IntPtr ppEndpoint);
            [PreserveSig] int GetDevice(string pwstrId, out IntPtr ppDevice);
            [PreserveSig] int RegisterEndpointNotificationCallback(IntPtr pClient);
            [PreserveSig] int UnregisterEndpointNotificationCallback(IntPtr pClient);
        }

        [ComImport, Guid("0BD7A1BE-7A1A-44DB-8397-CC5392387B5E"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IMMDeviceCollection
        {
            [PreserveSig] int GetCount(out uint pcDevices);
            [PreserveSig] int Item(uint nDevice, out IMMDevice ppDevice);
        }

        [ComImport, Guid("D666063F-1587-4E43-81F1-B948E807363F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IMMDevice
        {
            [PreserveSig] int Activate(ref Guid iid, uint dwClsCtx, IntPtr pActivationParams, out IntPtr ppInterface);
            [PreserveSig] int OpenPropertyStore(uint stgmAccess, out IPropertyStore ppProperties);
            [PreserveSig] int GetId(out IntPtr ppstrId);
            [PreserveSig] int GetState(out uint pdwState);
        }

        [ComImport, Guid("886D8EEB-8CF2-4446-8D02-CDBA1DBDCF99"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IPropertyStore
        {
            [PreserveSig] int GetCount(out uint cProps);
            [PreserveSig] int GetAt(uint iProp, out PropertyKey pkey, out PropVariant pv);
            [PreserveSig] int GetValue(ref PropertyKey key, out PropVariant pv);
            [PreserveSig] int SetValue(ref PropertyKey key, ref PropVariant pv);
            [PreserveSig] int Commit();
        }

        [ComImport, Guid("C02216F6-8C67-4B5B-9D00-D008E73E0064"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IAudioMeterInformation
        {
            [PreserveSig] int GetPeakValue(out float pfPeak);
            [PreserveSig] int GetMeteringChannelCount(out uint pnChannelCount);
            [PreserveSig] int GetChannelsPeakValues(uint u32ChannelCount, IntPtr afPeakValues);
            [PreserveSig] int QueryHardwareSupport(out uint pdwHardwareSupportMask);
            [PreserveSig] int GetMeteringDataSourcePosition(out uint pdwPosition);
        }

        [ComImport, Guid("77AA99A0-1BD6-484F-8BC7-2C654C9A9B6F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IAudioSessionManager2
        {
            [PreserveSig] int GetAudioSessionControl(IntPtr audioSessionGuid, uint streamFlags, out IntPtr sessionControl);
            [PreserveSig] int GetSimpleAudioVolume(IntPtr audioSessionGuid, uint streamFlags, out IntPtr audioVolume);
            [PreserveSig] int GetSessionEnumerator(out IAudioSessionEnumerator sessionEnum);
            [PreserveSig] int RegisterSessionNotification(IntPtr sessionNotification);
            [PreserveSig] int UnregisterSessionNotification(IntPtr sessionNotification);
            [PreserveSig] int RegisterDuckNotification(string sessionId, IntPtr duckNotification);
            [PreserveSig] int UnregisterDuckNotification(IntPtr duckNotification);
        }

        [ComImport, Guid("E2F5BB11-0570-40CA-ACDD-3AA01277DEE8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IAudioSessionEnumerator
        {
            [PreserveSig] int GetCount(out int sessionCount);
            [PreserveSig] int GetSession(int sessionCount, out IAudioSessionControl sessionControl);
        }

        [ComImport, Guid("F4B1A599-7266-4319-A8CA-E70ACB11E8CD"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IAudioSessionControl
        {
            [PreserveSig] int GetState(out int pRetVal);
            [PreserveSig] int GetDisplayName(out IntPtr pRetVal);
            [PreserveSig] int SetDisplayName(string value, ref Guid eventContext);
            [PreserveSig] int GetIconPath(out IntPtr pRetVal);
            [PreserveSig] int SetIconPath(string value, ref Guid eventContext);
            [PreserveSig] int GetGroupingParam(out Guid pRetVal);
            [PreserveSig] int SetGroupingParam(ref Guid groupingParam, ref Guid eventContext);
            [PreserveSig] int RegisterAudioSessionNotification(IntPtr newNotifications);
            [PreserveSig] int UnregisterAudioSessionNotification(IntPtr newNotifications);
        }

        [DllImport("ole32.dll")] private static extern int CoInitializeEx(IntPtr pvReserved, uint dwCoInit);
        [DllImport("ole32.dll")] private static extern void CoUninitialize();
        [DllImport("ole32.dll")] private static extern int CoCreateInstance(ref Guid rclsid, IntPtr pUnkOuter, uint dwClsContext, ref Guid riid, out IntPtr ppv);
        [DllImport("ole32.dll")] private static extern int PropVariantClear(ref PropVariant pvar);

        private static string FriendlyName(IMMDevice dev)
        {
            string name = "";
            if (dev.OpenPropertyStore(STGM_READ, out IPropertyStore props) >= 0 && props != null)
            {
                try
                {
                    var pv = new PropVariant();
                    PropertyKey key = kFriendlyName;
                    if (props.GetValue(ref key, out pv) >= 0 && pv.vt == VT_LPWSTR && pv.ptr != IntPtr.Zero)
                        name = Marshal.PtrToStringUni(pv.ptr) ?? "";
                    PropVariantClear(ref pv);
                }
                finally { Marshal.ReleaseComObject(props); }
            }
            return name;
        }

        // 遍历所有活动音频端点，回调 name + dev。
        private static void ForEachEndpoint(Action<string, IMMDevice> visit)
        {
            int init = CoInitializeEx(IntPtr.Zero, 0 /*COINIT_MULTITHREADED*/);
            IntPtr enPtr;
            Guid clsid = kClsidEnumerator, iid = kIidEnumerator;
            if (CoCreateInstance(ref clsid, IntPtr.Zero, CLSCTX_INPROC_SERVER, ref iid, out enPtr) >= 0 && enPtr != IntPtr.Zero)
            {
                var en = (IMMDeviceEnumerator)Marshal.GetObjectForIUnknown(enPtr);
                Marshal.Release(enPtr);
                try
                {
                    if (en.EnumAudioEndpoints(eAll, DEVICE_STATE_ACTIVE, out IMMDeviceCollection list) >= 0 && list != null)
                    {
                        try
                        {
                            list.GetCount(out uint count);
                            for (uint i = 0; i < count; i++)
                            {
                                if (list.Item(i, out IMMDevice dev) < 0 || dev == null) continue;
                                try { visit(FriendlyName(dev), dev); }
                                finally { Marshal.ReleaseComObject(dev); }
                            }
                        }
                        finally { Marshal.ReleaseComObject(list); }
                    }
                }
                finally { Marshal.ReleaseComObject(en); }
            }
            if (init >= 0) CoUninitialize();
        }

        private static IAudioMeterInformation? ActivateMeter(IMMDevice dev)
        {
            Guid iid = kIidAudioMeter;
            if (dev.Activate(ref iid, CLSCTX_INPROC_SERVER, IntPtr.Zero, out IntPtr pm) < 0 || pm == IntPtr.Zero) return null;
            var meter = (IAudioMeterInformation)Marshal.GetObjectForIUnknown(pm);
            Marshal.Release(pm);
            return meter;
        }

        private static bool IsBluetoothName(string name)
        {
            string low = name.ToLowerInvariant();
            return low.Contains("hands-free", StringComparison.Ordinal) || low.Contains("bluetooth", StringComparison.Ordinal);
        }

        // "g435" 整词匹配，排除蓝牙端点名。
        private static bool IsG435UsbEndpoint(string name) => Driver_LogitechG435Jieli.IsG435Name(name) && !IsBluetoothName(name);

        // 0ACB：G435 播放或录音端点有信号（~200 ms 采几次），峰值 > 0.001。
        public static bool AcbInUse()
        {
            var meters = new List<IAudioMeterInformation>();
            ForEachEndpoint((name, dev) =>
            {
                if (!IsG435UsbEndpoint(name)) return;
                IAudioMeterInformation? meter = ActivateMeter(dev);
                if (meter != null) meters.Add(meter);
            });
            bool inUse = false;
            for (int sample = 0; sample < 5 && !inUse && meters.Count > 0; sample++)
            {
                if (sample > 0) Thread.Sleep(50);
                foreach (var m in meters)
                    if (m.GetPeakValue(out float peak) >= 0 && peak > 0.001f) inUse = true;
            }
            foreach (var m in meters) Marshal.ReleaseComObject(m);
            return inUse;
        }

        // Jieli：G435 的 USB 音频端点峰值 > 0.0001 或存在 Active 音频会话。
        public static bool JieliInUse()
        {
            bool inUse = false;
            ForEachEndpoint((name, dev) =>
            {
                if (inUse) return;
                if (!IsG435UsbEndpoint(name)) return;
                IAudioMeterInformation? meter = ActivateMeter(dev);
                if (meter != null)
                {
                    try
                    {
                        if (meter.GetPeakValue(out float peak) >= 0 && peak > 0.0001f) inUse = true;
                    }
                    finally { Marshal.ReleaseComObject(meter); }
                }
                if (inUse) return;
                Guid iidMgr = kIidSessionManager2;
                if (dev.Activate(ref iidMgr, CLSCTX_INPROC_SERVER, IntPtr.Zero, out IntPtr pmgr) < 0 || pmgr == IntPtr.Zero) return;
                var mgr = (IAudioSessionManager2)Marshal.GetObjectForIUnknown(pmgr);
                Marshal.Release(pmgr);
                try
                {
                    if (mgr.GetSessionEnumerator(out IAudioSessionEnumerator sessions) >= 0 && sessions != null)
                    {
                        try
                        {
                            sessions.GetCount(out int n);
                            for (int k = 0; k < n && !inUse; k++)
                            {
                                if (sessions.GetSession(k, out IAudioSessionControl ctl) < 0 || ctl == null) continue;
                                try
                                {
                                    if (ctl.GetState(out int state) >= 0 && state == 1 /*AudioSessionStateActive*/) inUse = true;
                                }
                                finally { Marshal.ReleaseComObject(ctl); }
                            }
                        }
                        finally { Marshal.ReleaseComObject(sessions); }
                    }
                }
                finally { Marshal.ReleaseComObject(mgr); }
            });
            return inUse;
        }
    }
}

/// <summary>Logitech G435（4C4A:4155 Jieli LIGHTSPEED 接收器）：蓝牙电量校准 + 使用时长估算。</summary>
public static class Driver_LogitechG435Jieli
{
    private const ushort kVid = 0x4C4A, kPid = 0x4155;
    private const string kRegKey = "Software\\Maxxing\\G435";
    private const ulong kMaxStepSec = 300;             // 两次轮询间隔超过它不算使用
    private const ulong kMinLearnSec = 30 * 60;        // 两次蓝牙读数之间的使用时长达到它才学习速率
    private const int kMinRateMilli = 1000, kMaxRateMilli = 50000;  // 1..50 %/h（千分之一单位）

    private static readonly IntPtr Hkcu = new(unchecked((int)0x80000001));

    private sealed class State
    {
        public int LastReal = -1;        // 最近一次蓝牙读数 0..100（-1：从未校准）
        public ulong UsageSec;           // 自那次读数以来在接收器上使用的时间
        public ulong LastTick;           // 秒；上次累计使用的时间戳
        public int RateMilli;            // 学到的耗电率（千分之一 %/小时，0：尚未学到）
    }

    private struct Bluetooth
    {
        public bool Connected;
        public int Percent;
    }

    private sealed class Container
    {
        public bool G435;
        public bool Connected;
        public int Hfp = -1;
        public int Other = -1;
    }

    public static void Poll(PollContext ctx)
    {
        try { PollCore(ctx); } catch { }
    }

    // "g435" 整词，避免把别的设备当成耳机。
    internal static bool IsG435Name(string name)
    {
        string low = name.ToLowerInvariant();
        for (int pos = 0; (pos = low.IndexOf("g435", pos, StringComparison.Ordinal)) >= 0; pos += 4)
        {
            bool left = pos == 0 || !char.IsLetterOrDigit(low[pos - 1]);
            bool right = pos + 4 >= low.Length || !char.IsLetterOrDigit(low[pos + 4]);
            if (left && right) return true;
        }
        return false;
    }

    // ----
    private static bool RecordReading(State st, int pct)
    {
        if (pct < 0 || pct > 100 || pct == st.LastReal) return false;
        if (st.LastReal >= 0 && pct < st.LastReal && st.UsageSec >= kMinLearnSec)
        {
            int rate = (int)((st.LastReal - pct) * 1000.0 * 3600.0 / (double)st.UsageSec);
            rate = Math.Clamp(rate, kMinRateMilli, kMaxRateMilli);
            st.RateMilli = st.RateMilli != 0 ? (st.RateMilli * 7 + rate * 3) / 10 : rate;  // 多次读数平滑
        }
        st.LastReal = pct;
        st.UsageSec = 0;
        return true;
    }

    private static bool Accumulate(State st, bool inUse, ulong nowSec)
    {
        bool changed = false;
        if (inUse && st.LastTick != 0 && nowSec > st.LastTick)
        {
            st.UsageSec += Math.Min(nowSec - st.LastTick, kMaxStepSec);
            changed = true;
        }
        if (st.LastTick != nowSec)
        {
            st.LastTick = nowSec;
            changed = true;
        }
        return changed;
    }

    private static int Estimate(State st)
    {
        if (st.LastReal < 0) return -1;
        if (st.RateMilli == 0) return st.LastReal;  // 只有一次读数：直接显示参考值
        int drop = (int)((double)st.UsageSec / 3600.0 * st.RateMilli / 1000.0);
        return Math.Clamp(st.LastReal - drop, 1, 100);
    }

    // ---- 注册表 HKCU\Software\Maxxing\G435（G435 电量标定状态） ----
    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern int RegGetValueW(IntPtr hkey, string? lpSubKey, string? lpValue, uint dwFlags, out uint pdwType, out uint pvData, ref uint pcbData);
    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern int RegSetKeyValueW(IntPtr hkey, string? lpSubKey, string? lpValueName, uint dwType, ref uint lpData, uint cbData);

    private const uint RRF_RT_REG_DWORD = 0x10;
    private const uint REG_DWORD = 4;

    private static State Load()
    {
        var st = new State();
        uint sz = 4;
        if (RegGetValueW(Hkcu, kRegKey, "LastReal", RRF_RT_REG_DWORD, out _, out uint v, ref sz) == 0 && v <= 100)
            st.LastReal = (int)v;
        sz = 4;
        if (RegGetValueW(Hkcu, kRegKey, "UsageSec", RRF_RT_REG_DWORD, out _, out v, ref sz) == 0)
            st.UsageSec = v;
        sz = 4;
        if (RegGetValueW(Hkcu, kRegKey, "RateMilli", RRF_RT_REG_DWORD, out _, out v, ref sz) == 0 &&
            v >= (uint)kMinRateMilli && v <= (uint)kMaxRateMilli)
            st.RateMilli = (int)v;
        return st;
    }

    private static void Save(State st)
    {
        uint real = st.LastReal < 0 ? 0xFFFFFFFF : (uint)st.LastReal;
        uint usage = (uint)Math.Min(st.UsageSec, 0xFFFFFFFFUL);
        uint rate = (uint)st.RateMilli;
        RegSetKeyValueW(Hkcu, kRegKey, "LastReal", REG_DWORD, ref real, 4);
        RegSetKeyValueW(Hkcu, kRegKey, "UsageSec", REG_DWORD, ref usage, 4);
        RegSetKeyValueW(Hkcu, kRegKey, "RateMilli", REG_DWORD, ref rate, 4);
    }

    // ---- 配对 G435 的蓝牙状态（BTHENUM 节点的设备属性） ----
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

    private static readonly DevPropKey kDevPkeyContainerId = new() { fmtid = new Guid("8C7ED206-3F8A-4827-B3AB-AE9E1FAEFC25"), pid = 2 };
    private static readonly DevPropKey kDevPkeyFriendlyName = new() { fmtid = new Guid("A45C254E-DF1C-4EFD-8020-67D146A850E0"), pid = 14 };
    private static readonly DevPropKey kDevPkeyIsConnected = new() { fmtid = new Guid("83DA6326-97A6-4088-9453-A1923F573B29"), pid = 15 };
    private static readonly DevPropKey kDevPkeyBatteryLevel = new() { fmtid = new Guid("104EA319-6EE2-4701-BD47-8DDBF425BBE5"), pid = 2 };

    private const uint DIGCF_PRESENT = 0x02, DIGCF_ALLCLASSES = 0x04;
    private const uint DEVPROP_TYPE_BYTE = 3, DEVPROP_TYPE_GUID = 13, DEVPROP_TYPE_BOOLEAN = 17, DEVPROP_TYPE_STRING = 18;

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

    private static Bluetooth QueryBluetooth()
    {
        var output = new Bluetooth { Connected = false, Percent = -1 };
        IntPtr di = SetupDiGetClassDevsW(IntPtr.Zero, "BTHENUM", IntPtr.Zero, DIGCF_ALLCLASSES | DIGCF_PRESENT);
        if (di == new IntPtr(-1) || di == IntPtr.Zero) return output;
        var containers = new Dictionary<string, Container>(StringComparer.Ordinal);
        try
        {
            var dd = new SpDevInfoData { cbSize = Marshal.SizeOf<SpDevInfoData>() };
            for (uint i = 0; SetupDiEnumDeviceInfo(di, i, ref dd); i++)
            {
                var inst = new StringBuilder(512);
                if (!SetupDiGetDeviceInstanceIdW(di, ref dd, inst, 512, out _)) continue;
                byte[] gbuf = new byte[16];
                DevPropKey keyCid = kDevPkeyContainerId;
                if (!SetupDiGetDevicePropertyW(di, ref dd, ref keyCid, out uint t, gbuf, 16, out _, 0) || t != DEVPROP_TYPE_GUID) continue;
                var guid = new Guid(gbuf);
                string cid = guid.ToString("B").ToUpperInvariant();
                if (!containers.TryGetValue(cid, out Container? c)) { c = new Container(); containers[cid] = c; }
                byte[] nbuf = new byte[512];
                DevPropKey keyName = kDevPkeyFriendlyName;
                if (SetupDiGetDevicePropertyW(di, ref dd, ref keyName, out t, nbuf, (uint)nbuf.Length, out _, 0) && t == DEVPROP_TYPE_STRING)
                {
                    string nm = Encoding.Unicode.GetString(nbuf);
                    int z = nm.IndexOf('\0');
                    if (z >= 0) nm = nm.Substring(0, z);
                    if (IsG435Name(nm)) c.G435 = true;
                }
                string low = inst.ToString().ToLowerInvariant();
                if (low.StartsWith("bthenum\\dev_", StringComparison.Ordinal))
                {
                    byte[] bbuf = new byte[1];
                    DevPropKey keyConn = kDevPkeyIsConnected;
                    if (SetupDiGetDevicePropertyW(di, ref dd, ref keyConn, out t, bbuf, 1, out _, 0) && t == DEVPROP_TYPE_BOOLEAN)
                        c.Connected = bbuf[0] != 0;
                }
                byte[] pbuf = new byte[1];
                DevPropKey keyBat = kDevPkeyBatteryLevel;
                if (SetupDiGetDevicePropertyW(di, ref dd, ref keyBat, out t, pbuf, 1, out _, 0) && t == DEVPROP_TYPE_BYTE && pbuf[0] <= 100)
                {
                    // Hands-Free Audio Gateway 节点（{0000111E-...}）携带耳机自己的电量回报。
                    if (low.Contains("{0000111e-0000-1000-8000-00805f9b34fb}", StringComparison.Ordinal)) c.Hfp = pbuf[0];
                    else if (c.Other < 0) c.Other = pbuf[0];
                }
            }
        }
        finally
        {
            SetupDiDestroyDeviceInfoList(di);
        }
        foreach (var kv in containers)
        {
            Container c = kv.Value;
            if (!c.G435) continue;
            var b = new Bluetooth { Connected = c.Connected, Percent = c.Hfp >= 0 ? c.Hfp : c.Other };
            if (b.Connected || output.Percent < 0) output = b;
            if (b.Connected) break;
        }
        return output;
    }

    private static void PollCore(PollContext ctx)
    {
        if (ctx.IsClaimed(kVid, kPid)) return;
        bool present = false;
        foreach (var c in ctx.Colls) present |= c.Vid == kVid && c.Pid == kPid;
        if (!present) return;
        ctx.Claim(kVid, kPid);

        State st = Load();
        bool dirty = false;
        Bluetooth bt = QueryBluetooth();
        if (bt.Percent >= 0) dirty |= RecordReading(st, bt.Percent);
        ulong now = (ulong)DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        bool inUse = !bt.Connected && Driver_LogitechG435Acb.JieliAudioInUse();
        dirty |= Accumulate(st, inUse, now);
        if (dirty) Save(st);
        if (bt.Connected || !inUse) return;  // 在蓝牙上（由蓝牙驱动报），或接收器后面关机/闲置

        var s = new DeviceStatus
        {
            Key = "g435:jieli",
            Name = "Logitech G435",
            Kind = DeviceKind.Headset,
            Via = "LIGHTSPEED",
            Vid = 0x046D,
        };
        int pct = Estimate(st);
        if (pct >= 0)
        {
            // 估算值而非实测：显示成 "~XX%"，不写历史也不触发低电量提醒。
            s.LevelText = "~" + pct + "%";
            s.Detail = st.RateMilli != 0
                ? "Estimated from use since the last Bluetooth reading (" + st.LastReal + "%)"
                : "Last Bluetooth reading";
        }
        else
        {
            s.Note = "Connect the headset over Bluetooth once to calibrate the estimate";
        }
        s.Driver = ctx.CurrentDriver;
        ctx.Out.Add(s);  // 直接加入集合（已手动 Claim）
    }
}
