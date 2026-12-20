using System.Text;

namespace ClearLens.Services.Battery;

// Anker Soundcore 蓝牙耳机 / 耳塞（Life Q20/Q30/Q35、Space Q45/One/One Pro/A40、
// Liberty 2/3/4/4 NC/4 Pro/5、Life P3/A3i/Dot/Note、P20i/P30i/P40i/R50i、Sport X10/X20、AeroFit 等）。
//
// 实现说明：本驱动在 C++ 中直接走 Soundcore RFCOMM 控制通道读电量与充电状态（厂商服务
// 0cf12d31-fac3-4553-bd80-d6832e7XXXXX，回退标准 SPP 00001101），设备枚举走 SetupDi 的 BTHENUM
// 节点（PkIsConnected 连接属性 + DEVPKEY_Device_FriendlyName 友好名 + 服务 GUID 列表）。
// 当前 HidCore/BatteryModels 只提供 HID 集合枚举与 HID 读写，未暴露 RFCOMM socket / BTHENUM
// 设备实例枚举 API，故本轮传输层与枚举未接入；协议编解码、会话门控
// 与名称/厂商 UUID 识别逻辑均在本类私有成员中实现，待中心补传输层后即可在
// 查询路径上调用。
//
// 协议与各机型电量刻度对照 OpenSCQ30 (Oppzippy/OpenSCQ30) 与 Life Q30 (A3028, 固件 04.33) 实测抓包。

/// <summary>Anker Soundcore 蓝牙耳机 / 耳塞（Bluetooth RFCOMM，传输层待中心补 API）。</summary>
public static class Driver_Soundcore
{
    // ---- 协议常量 / 结构 ----

    private readonly record struct Command(byte Group, byte Id);

    // 0..maxLevel 之间加偏移后再除；known=true 表示已由机型代码识别出刻度。
    private readonly record struct Scale(int MaxLevel, int LevelOffset, bool Known);

    private sealed class Packet
    {
        public Command Cmd;
        public byte[] Body = Array.Empty<byte>();
    }

    private sealed class BatteryStatus
    {
        public bool Dual;
        public int Percent = -1;   // 单耳档位 0..100，-1 未知
        public int Left = -1;      // TWS 左耳 0..100，-1 断开/未知
        public int Right = -1;     // TWS 右耳 0..100，-1 断开/未知
        public bool Charging;
        public bool LeftCharging;
        public bool RightCharging;
    }

    private sealed class SoundcoreDev
    {
        public string Name = "";
        public string AddrText = "";
        public ulong Addr = 0;
        public List<Guid> Services = new(); // 先厂商 UUID，再标准 SPP
    }

    // 按地址缓存的机型刻度 / 上次读数（只由单轮询询线程触碰）。
    private sealed class CachedModel
    {
        public Scale Scale = default;
        public bool DualHint = false;
        public bool Probed = false;
        public int LastPercent = -1;
        public bool LastCharging = false;
        public bool LastDual = false;
        public int LastLeft = -1;
        public int LastRight = -1;
    }

    private static readonly Command KCmdState = new(0x01, 0x01);
    private static readonly Command KCmdBatteryLevel = new(0x01, 0x03);
    private static readonly Command KCmdBatteryCharging = new(0x01, 0x04);
    private static readonly Command KCmdSerialAndFw = new(0x01, 0x05);

    // 标准串口 SPP：{00001101-0000-1000-8000-00805f9b34fb}
    private static readonly Guid KSppStandard = new("00001101-0000-1000-8000-00805f9b34fb");
    // Google FastPair Message Stream RFCOMM：{df21fe2c-2515-4fdb-8886-f12c4d67927c}
    private static readonly Guid KFastPair = new("df21fe2c-2515-4fdb-8886-f12c4d67927c");

    // ---- 协议解析 ----

    private static byte Checksum(byte[] data, int start, int size)
    {
        byte sum = 0;
        for (int i = 0; i < size; i++) sum = (byte)(sum + data[start + i]);
        return sum;
    }

    // 出站（主机->设备）：08 EE 00 00 00 [cmd0] [cmd1] [lenLo] [lenHi] [body...] [checksum]
    private static byte[] BuildEmptyRequest(Command cmd)
    {
        byte[] pkt = { 0x08, 0xEE, 0x00, 0x00, 0x00, cmd.Group, cmd.Id, 0x0A, 0x00, 0x00 };
        pkt[9] = Checksum(pkt, 0, 9);
        return pkt;
    }

    // 在 data[0..size) 里找最后一个匹配 wanted 的有效入站包；校验头 (09 FF 00 00 01)、总长与末尾累加校验。
    private static bool FindInboundPacket(byte[] data, Command wanted, out Packet? output)
    {
        output = null;
        bool found = false;
        if (data == null || data.Length < 10) return false;
        int i = 0;
        while (i + 10 <= data.Length)
        {
            if (data[i] != 0x09 || data[i + 1] != 0xFF || data[i + 2] != 0x00 || data[i + 3] != 0x00 || data[i + 4] != 0x01)
            {
                i++;
                continue;
            }
            int totalLen = data[i + 7] | (data[i + 8] << 8);
            if (totalLen < 10 || totalLen > 1024 || i + totalLen > data.Length)
            {
                i++;
                continue;
            }
            if (Checksum(data, i, totalLen - 1) != data[i + totalLen - 1])
            {
                i += totalLen - 1;
                continue;
            }
            var cmd = new Command(data[i + 5], data[i + 6]);
            if (cmd == wanted)
            {
                int bodyStart = i + 9;
                int bodyLen = totalLen - 1 - 9;
                output = new Packet { Cmd = cmd, Body = data.Skip(bodyStart).Take(bodyLen).ToArray() };
                found = true;
            }
            i += totalLen - 1;
        }
        return found;
    }

    // 4 位机型代码（如 A3028 = "3028"）-> 电量刻度。非常见 0..5 刻度的机型（据 OpenSCQ30 核实）：
    //   3005/3062/3388/3876/3957：0..9 -> 10%..100%
    //   3959 (P30i/R50i NC)：0..10 -> 0%..100%
    //   3954 (Liberty 4 Pro)：0..100 -> 0%..100%
    private static Scale ScaleForModelCode(string code)
    {
        if (code == "3005" || code == "3062" || code == "3388" || code == "3876" || code == "3957")
            return new Scale(10, 1, true);
        if (code == "3959") return new Scale(10, 0, true);
        if (code == "3954") return new Scale(100, 0, true);
        if (code.Length == 4 && code[0] == '3' &&
            code[1] is >= '0' and <= '9' && code[2] is >= '0' and <= '9' && code[3] is >= '0' and <= '9')
            return new Scale(5, 0, true);
        return default;
    }

    // 拿不到序列号/机型代码时，按蓝牙友好名（小写 ASCII）推断已知的非默认刻度。
    private static Scale ScaleFromNameLower(string lowerName)
    {
        if (lowerName.Contains("space one pro", StringComparison.Ordinal) ||
            lowerName.Contains("liberty 5", StringComparison.Ordinal) ||
            lowerName.Contains("aeroclip", StringComparison.Ordinal))
            return new Scale(10, 1, true);
        if (lowerName.Contains("liberty 4 pro", StringComparison.Ordinal))
            return new Scale(100, 0, true);
        if (lowerName.Contains("p30i", StringComparison.Ordinal) ||
            lowerName.Contains("r50i nc", StringComparison.Ordinal))
            return new Scale(10, 0, true);
        return default;
    }

    // 已知 TWS 双电池机型代码（39xx、3031、3330、3388、3876）。
    private static bool IsDualModelCode(string code)
    {
        if (code.Length != 4 || code[0] != '3') return false;
        return code[1] == '9' || code == "3031" || code == "3330" || code == "3388" || code == "3876";
    }

    // 在二进制载荷（01 05 序列号响应或 01 01 状态更新）里找 16 位 ASCII 序列号，
    // 开头为 4 位机型代码（"3xxx" + 12 位大写十六进制/字母数字）。固件版本（"XX.YY"，双固件耳塞为 "XX.YYXX.YY"）
    // 紧挨序列号之前，先在固件串之后检查，避免误匹配尾部固件数字。
    private static string ExtractModelCode(byte[] body)
    {
        bool IsDigit(byte c) => c >= '0' && c <= '9';
        bool IsAlnumUpper(byte c) => (c >= '0' && c <= '9') || (c >= 'A' && c <= 'Z');
        bool IsSerialAt(int pos)
        {
            if (pos + 16 > body.Length) return false;
            if (body[pos] != '3' || !IsDigit(body[pos + 1]) || !IsDigit(body[pos + 2]) || !IsDigit(body[pos + 3])) return false;
            for (int j = 4; j < 16; j++) if (!IsAlnumUpper(body[pos + j])) return false;
            return true;
        }
        bool IsFwAt(int pos) => pos + 5 <= body.Length && IsDigit(body[pos]) && IsDigit(body[pos + 1]) &&
            body[pos + 2] == '.' && IsDigit(body[pos + 3]) && IsDigit(body[pos + 4]);

        for (int i = 0; i + 21 <= body.Length; i++)
        {
            if (!IsFwAt(i)) continue;
            int sn = i + 5;
            if (IsFwAt(sn)) sn += 5; // 双固件："01.2301.23" + 16 位序列号
            if (IsSerialAt(sn)) return Encoding.ASCII.GetString(body, sn, 4);
        }
        for (int i = 0; i + 16 <= body.Length; i++)
        {
            if (i > 0 && (IsDigit(body[i - 1]) || body[i - 1] == '.')) continue;
            if (IsSerialAt(i)) return Encoding.ASCII.GetString(body, i, 4);
        }
        return "";
    }

    // 原始电量字节 -> 0..100%；0xFF（耳塞断开）/ 非法返回 -1。
    private static int RawToPercent(byte raw, Scale scale)
    {
        if (raw == 0xFF) return -1;
        if (scale.Known)
        {
            int val = raw + scale.LevelOffset;
            if (val < 0 || scale.MaxLevel <= 0) return -1;
            return Math.Clamp(val * 100 / scale.MaxLevel, 0, 100);
        }
        // 未知机型回退：按原始值是否超出常见 0..5 范围自动适配。
        if (raw <= 5) return raw * 20;
        if (raw <= 10) return raw * 10;
        if (raw <= 100) return raw;
        return -1;
    }

    // 解析 01 03（RequestBatteryLevel）响应体。
    private static bool ParseBatteryLevelBody(byte[] body, Scale scale, BatteryStatus output)
    {
        if (body.Length == 0) return false;
        if (body.Length == 1)
        {
            int pct = RawToPercent(body[0], scale);
            if (pct < 0) return false;
            output.Dual = false;
            output.Percent = pct;
            return true;
        }
        // 2 字节：[左, 右]；4 字节：[左, 右, 新左, 新右]
        int left = RawToPercent(body[0], scale);
        int right = RawToPercent(body[1], scale);
        if (left < 0 && right < 0) return false;
        output.Dual = true;
        output.Left = left;
        output.Right = right;
        if (left >= 0 && right >= 0) output.Percent = Math.Min(left, right);
        else output.Percent = left >= 0 ? left : right;
        return true;
    }

    // 把 01 04（RequestBatteryCharging）响应体应用到 output。
    private static bool ApplyBatteryChargingBody(byte[] body, BatteryStatus output)
    {
        if (body.Length == 0) return false;
        if (body.Length == 1)
        {
            output.Charging = body[0] == 1;
            return true;
        }
        output.LeftCharging = body[0] == 1;
        output.RightCharging = body[1] == 1;
        output.Charging = (output.Left >= 0 && output.LeftCharging) || (output.Right >= 0 && output.RightCharging);
        return true;
    }

    // 01 03 不应答时的回退解析：01 01（RequestState）响应体。
    // 单耳耳机以 [level, isCharging] 开头；TWS 耳塞以 [twsConnected, hostDevice, leftLevel, rightLevel, leftCharging, rightCharging] 开头。
    private static bool ParseStateUpdateBody(byte[] body, Scale scale, bool isDual, BatteryStatus output)
    {
        if (isDual)
        {
            if (body.Length < 6) return false;
            int left = RawToPercent(body[2], scale);
            int right = RawToPercent(body[3], scale);
            if (left < 0 && right < 0) return false;
            output.Dual = true;
            output.Left = left;
            output.Right = right;
            output.Percent = (left >= 0 && right >= 0) ? Math.Min(left, right) : (left >= 0 ? left : right);
            output.LeftCharging = body[4] == 1;
            output.RightCharging = body[5] == 1;
            output.Charging = (left >= 0 && output.LeftCharging) || (right >= 0 && output.RightCharging);
            return true;
        }
        if (body.Length < 2) return false;
        int pct = RawToPercent(body[0], scale);
        if (pct < 0) return false;
        output.Dual = false;
        output.Percent = pct;
        output.Charging = body[1] == 1;
        return true;
    }

    // 解析 Google FastPair Message Stream（组 0x03、码 0x03：Battery Updated）。
    // 负载 1 字节（单耳）或 >=2 字节（TWS 左、右、盒）。bit7 充电，bits0..6 档位（0..100，0x7F=断开）。
    private static bool ParseFastPairStream(byte[] data, BatteryStatus output)
    {
        int i = 0;
        bool found = false;
        while (i + 4 <= data.Length)
        {
            byte grp = data[i];
            byte code = data[i + 1];
            int len = (data[i + 2] << 8) | data[i + 3];
            if (i + 4 + len > data.Length) break;
            int payload = i + 4;
            if (grp == 0x03 && code == 0x03)
            {
                if (len == 1)
                {
                    byte b = data[payload];
                    output.Charging = (b & 0x80) != 0;
                    int val = b & 0x7F;
                    if (val <= 100) { output.Percent = val; output.Dual = false; found = true; }
                }
                else if (len >= 2)
                {
                    output.Dual = true;
                    byte bL = data[payload];
                    byte bR = data[payload + 1];
                    int pL = (bL & 0x7F) <= 100 ? bL & 0x7F : -1;
                    int pR = (bR & 0x7F) <= 100 ? bR & 0x7F : -1;
                    output.Left = pL;
                    output.LeftCharging = (bL & 0x80) != 0;
                    output.Right = pR;
                    output.RightCharging = (bR & 0x80) != 0;
                    if (pL >= 0 && pR >= 0) output.Percent = Math.Min(pL, pR);
                    else if (pL >= 0) output.Percent = pL;
                    else if (pR >= 0) output.Percent = pR;
                    output.Charging = (pL >= 0 && output.LeftCharging) || (pR >= 0 && output.RightCharging);
                    found = output.Percent >= 0;
                }
            }
            i += 4 + len;
        }
        return found;
    }

    // ---- 蓝牙会话门控 ----
    // 每设备至多一次会话（KMinGapMs），间隔内复用上次读数；不应答的设备退避 5/10/20 再到 30 分钟。
    // 断开的设备被 Forget（Keep），重连后立即再问。
    private const long KMinGapMs = 5 * 60 * 1000;
    private const long KBackoffBaseMs = 5 * 60 * 1000;
    private const long KBackoffMaxMs = 30 * 60 * 1000;

    private sealed class Gate
    {
        private sealed class Entry
        {
            public long Next;
            public int Failures;
            public bool Have;
            public object? Last;
        }

        private readonly Dictionary<ulong, Entry> _devices = new();

        public bool MayOpen(ulong addr, long now) =>
            !_devices.TryGetValue(addr, out var e) || now >= e.Next;

        public void Succeeded(ulong addr, long now, object status)
        {
            var e = Ensure(addr);
            e.Failures = 0;
            e.Next = now + KMinGapMs;
            e.Have = true;
            e.Last = status;
        }

        public void Failed(ulong addr, long now)
        {
            var e = Ensure(addr);
            int shift = Math.Min(e.Failures, 3);
            e.Failures++;
            e.Next = now + Math.Min(KBackoffBaseMs << shift, KBackoffMaxMs);
            e.Have = false;
        }

        public object? Last(ulong addr) =>
            _devices.TryGetValue(addr, out var e) && e.Have ? e.Last : null;

        public void Keep(List<ulong> connected)
        {
            foreach (var k in _devices.Keys.ToList())
                if (!connected.Contains(k)) _devices.Remove(k);
        }

        private Entry Ensure(ulong addr)
        {
            if (!_devices.TryGetValue(addr, out var e)) { e = new Entry(); _devices[addr] = e; }
            return e;
        }
    }

    // ---- 设备识别纯逻辑（待传输层接入后使用）----

    // Soundcore 厂商 RFCOMM UUID 前缀：0cf12d31-fac3-4553-bd80-d6832e7XXXXX
    private static bool IsSoundcoreVendorUuid(Guid g)
    {
        byte[] d = g.ToByteArray();
        uint data1 = BitConverter.ToUInt32(d, 0);
        ushort data2 = BitConverter.ToUInt16(d, 4);
        ushort data3 = BitConverter.ToUInt16(d, 6);
        return data1 == 0x0CF12D31 && data2 == 0xFAC3 && data3 == 0x4553 &&
            d[8] == 0xBD && d[9] == 0x80 && d[10] == 0xD6 && d[11] == 0x83 &&
            d[12] == 0x2E && (d[13] & 0xF0) == 0x70;
    }

    private static string LowerAscii(string s)
    {
        var sb = new StringBuilder(s.Length);
        foreach (char ch in s) sb.Append(ch < 128 ? char.ToLowerInvariant(ch) : '?');
        return sb.ToString();
    }

    private static bool LooksLikeSoundcore(string name)
    {
        string n = LowerAscii(name);
        string[] hints =
        {
            "soundcore", "anker",
            "life q20", "life q30", "life q35", "life tune", "life p3", "life a3", "life dot", "life note",
            "space q45", "space one", "space a40",
            "liberty ", "sport x10", "sport x20", "aerofit", "aeroclip", "vr p10", "sleep a10", "sleep a20",
        };
        foreach (string h in hints) if (n.Contains(h, StringComparison.Ordinal)) return true;
        return false;
    }

    private static string Pct(int v) => v >= 0 ? v + "%" : "-";

    // RFCOMM 传输层（socket / connect / select / recv / send）与 BTHENUM 已连接设备枚举
    // 待中心 HidCore 补 API；见类上方实现说明。
    public static void Poll(PollContext ctx)
    {
        // 传输层与枚举接入前保持安静失败。
    }
}
