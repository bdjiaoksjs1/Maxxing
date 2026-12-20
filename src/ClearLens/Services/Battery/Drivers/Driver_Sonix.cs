namespace ClearLens.Services.Battery;

// SONiX 2.4 GHz 键盘接收器：AJAZZ AK820 MAX/AK980 V2/AK820 Pro、AULA F108 Pro、NuPhy、
// EPOMAKER、Royal Kludge、Redragon、MSI、ATK、Lofree Flow2 等 40 余款键盘共用。
// 参考 （协议来自 公开资料、
// 公开协议资料）。只读查询 20 01 或 AA 10。
//   * FF60:0061，33 字节报告：请求 20 01 00 ... 校验和；应答 20 01 00 <电量>。
//   * 0C45 接收器在电量 0 时再读 GET_DEVICE_INFO（AA 10 24 ... 两段），电量在 data[17]。
//   * 388D:0002 Lofree Flow2 仅 LF2-v1 自定义固件可读；原厂固件无电量，不反复打扰。

public static class Driver_Sonix
{
    private const int kLen = 32;

    private static readonly (ushort Vid, ushort Pid, int Iface)[] kDongles =
    {
        (0x05AC, 0x024F, 3), (0x0C45, 0xFEFE, 3), (0x0C45, 0xFDFD, 3),
        (0x342D, 0xE479, -1), (0x342D, 0xE411, 1), (0x342D, 0xE489, 2), (0x342D, 0xE485, -1),
        (0x342D, 0xE4BC, -1), (0x342D, 0xE4C2, -1), (0x342D, 0xE407, -1), (0x388D, 0x0003, -1),
        (0x0DB0, 0x0CA0, -1), (0x36B0, 0x30BD, -1), (0x342D, 0xE51A, -1), (0x342D, 0xE487, -1),
        (0x342D, 0xE537, -1), (0x19F5, 0x3245, -1), (0x362D, 0xD028, -1), (0x362D, 0xD030, -1),
        (0x362D, 0xD101, -1), (0x342D, 0xE49F, -1), (0x0DB0, 0x8A8F, -1), (0x373B, 0x111F, -1),
        (0x55D4, 0x0664, -1), (0xFFFE, 0x003D, -1), (0xFFFE, 0x0047, -1), (0x373B, 0x1053, -1),
        (0x6D66, 0x8888, -1), (0x373B, 0x1151, -1), (0x373B, 0x1193, -1), (0x373B, 0x11FF, -1),
        (0x6D66, 0x8572, -1), (0x36B0, 0x3122, -1), (0x342D, 0xE4C5, -1), (0x342D, 0xE471, -1),
        (0x19F5, 0x32F5, -1), (0x36B0, 0x3035, -1), (0x36B0, 0x3005, -1), (0x342D, 0xEA80, -1),
        (0x36B0, 0x2003, -1), (0x362D, 0xD107, -1),
    };

    private static readonly HashSet<string> kFlow2Stock = new(StringComparer.OrdinalIgnoreCase);

    private static byte Sum(byte[] b, int from, int n)
    {
        int s = 0;
        for (int i = from; i < from + n; i++) s += b[i];
        return (byte)(s & 0xFF);
    }

    private static int QueryLevel(HidDev d)
    {
        var req = new byte[1 + kLen];
        req[1] = 0x20; req[2] = 0x01;
        req[kLen] = Sum(req, 1, kLen - 1);
        d.Flush();
        if (!d.Write(req)) return -1;
        long end = Environment.TickCount64 + 500;
        while (Environment.TickCount64 < end)
        {
            var r = d.Read((int)Math.Max(1, end - Environment.TickCount64));
            if (r == null) return -1;
            if (r.Length < 4 || r[0] != 0x20 || r[1] != 0x01 || r[2] != 0x00) continue;
            return r[3];
        }
        return -1;
    }

    private static bool ReadInfoPacket(HidDev d, int addr, bool last, byte[] outBuf, int outOff)
    {
        var req = new byte[1 + kLen];
        req[1] = 0xAA; req[2] = 0x10; req[3] = 24;
        req[4] = (byte)(addr & 0xFF); req[5] = (byte)(addr >> 8); req[7] = (byte)(last ? 1 : 0);
        d.Flush();
        if (!d.Write(req)) return false;
        long end = Environment.TickCount64 + 500;
        while (Environment.TickCount64 < end)
        {
            var r = d.Read((int)Math.Max(1, end - Environment.TickCount64));
            if (r == null) return false;
            if (r.Length < 32 || r[0] != 0x55 || r[1] != 0x10 || r[2] != 24 || r[3] != req[4] || r[4] != req[5]) continue;
            Array.Copy(r, 8, outBuf, outOff, 24);
            return true;
        }
        return false;
    }

    private static bool QueryDeviceInfo(HidDev d, out int level, out bool charging)
    {
        level = -1; charging = false;
        var info = new byte[48];
        if (!ReadInfoPacket(d, 0, false, info, 0) || !ReadInfoPacket(d, 24, true, info, 24)) return false;
        if (info[16] > 3 || info[17] < 1 || info[17] > 100) return false;
        level = info[17];
        charging = info[18] != 0;
        return true;
    }

    private enum Flow2 { Level, NoReading, Stock, Silent }

    private static Flow2 QueryFlow2(HidDev d, out int level)
    {
        level = -1;
        var req = new byte[1 + kLen];
        req[1] = 0x20; req[2] = 0x01;
        req[kLen] = Sum(req, 1, kLen - 1);
        d.Flush();
        if (!d.Write(req)) return Flow2.Silent;
        long end = Environment.TickCount64 + 2000;
        while (Environment.TickCount64 < end)
        {
            var r = d.Read((int)Math.Max(1, end - Environment.TickCount64));
            if (r == null) return Flow2.Silent;
            if (r.Length < 4 || r[0] != 0x20 || r[1] != 0x01 || r[2] != 0x00) continue;
            if (r.Length != kLen || r[5] != 'L' || r[6] != 'F' || r[7] != '2' || r[8] != 1) return Flow2.Stock;
            if (r[31] != Sum(r, 0, 31)) continue;
            if (r[4] == 0 && r[3] == 0xFF) return Flow2.NoReading;
            if (r[4] != 1 || r[3] > 100) continue;
            level = r[3];
            return Flow2.Level;
        }
        return Flow2.Silent;
    }

    public static void Poll(PollContext ctx)
    {
        try { PollFlow2(ctx); } catch { }
        try { PollDongles(ctx); } catch { }
    }

    private static void PollFlow2(PollContext ctx)
    {
        const ushort vid = 0x388D, pid = 0x0002;
        if (ctx.IsClaimed(vid, pid)) return;
        bool receiver = ctx.Find(vid, pid, c => c.Iface == 0 && c.UsagePage == 1 && c.Usage == 0 &&
                                               c.InLen == 64 && c.OutLen == 64 && c.FeatLen == 0).Count > 0;
        if (!receiver)
        {
            kFlow2Stock.Clear();
            return;
        }
        foreach (var c in ctx.Find(vid, pid, c => c.Iface == 2 && c.UsagePage == 0xFF60 && c.Usage == 0x0061 &&
                                                   c.InLen == kLen + 1 && c.OutLen == kLen + 1))
        {
            if (kFlow2Stock.Contains(c.Path)) continue;
            using var d = HidDev.Open(c);
            if (d == null) continue;
            var got = QueryFlow2(d, out int level);
            if (got == Flow2.Silent) got = QueryFlow2(d, out level);
            if (got == Flow2.Stock) { kFlow2Stock.Add(c.Path); continue; }
            if (got == Flow2.Silent) continue;
            ctx.Add(new DeviceStatus
            {
                Key = "sonix:388D:0002", Name = "Lofree Flow 2", Kind = DeviceKind.Keyboard,
                Via = "2.4 GHz receiver", GraceSec = 1800,
                Percent = got == Flow2.Level ? level : -1,
            }, vid, pid);
            break;
        }
    }

    private static void PollDongles(PollContext ctx)
    {
        foreach (var (vid, pid, iface) in kDongles)
        {
            if (ctx.IsClaimed(vid, pid)) continue;
            foreach (var c in ctx.Find(vid, pid, c => (iface < 0 || c.Iface == iface) && c.UsagePage == 0xFF60 &&
                                                       c.Usage == 0x0061 && c.OutLen == 1 + kLen && c.InLen == 1 + kLen))
            {
                using var d = HidDev.Open(c);
                if (d == null) continue;
                int level = QueryLevel(d);
                if (level < 0) level = QueryLevel(d);  // 2.4G 链路唤醒时第一帧可能丢失
                bool charging = false;
                if (vid == 0x0C45 && level <= 0 && QueryDeviceInfo(d, out int infoLevel, out charging)) level = infoLevel;
                if (level < 0) continue;
                string name = BatteryUtil.HidProduct(c);
                if (name.EndsWith(" 2.4G", StringComparison.OrdinalIgnoreCase)) name = name[..^5];
                if (name.Length == 0) name = "Wireless keyboard";
                bool connected = level >= 1 && level <= 100;
                ctx.Add(new DeviceStatus
                {
                    Key = $"sonix:{BatteryUtil.Hex4(vid)}:{BatteryUtil.Hex4(pid)}",
                    Name = name, Kind = DeviceKind.Keyboard, Via = "2.4 GHz receiver",
                    Connected = connected,
                    Percent = connected ? level : -1,
                    Charging = connected && charging,
                    GraceSec = 1800,
                }, vid, pid);
                break;
            }
        }
    }
}