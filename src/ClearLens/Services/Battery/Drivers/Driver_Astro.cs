namespace ClearLens.Services.Battery;

// Logitech / ASTRO 无线耳机（A50 X、A50 Gen 5、A50 Gen 4、A50 Gen 3、A20 Gen 1/2）。
//
// 1. ASTRO A50 X（046D:0B0B）与 A50 Gen 5（046D:0B1C）：
//    厂商 HID 集合 usage page FF32 / usage 0074（接口 8），64 字节报告，ID 02：
//      请求：[02][0C][03][00][06][0C][00...]
//      应答：[02][0C][len][00][06][handle][percent][...][charging]
//    （协议出自 Sapd/公开资料 logitech_astro_a50.hpp。）
//
// 2. ASTRO A50 Gen 4（"Mimas"）、A50 Gen 3（"Europa"）、A20（"Aquarius"），VID 9886：
//    * Gen 4 基站：002C（PlayStation/PC），002D / 002A（Xbox/PC）
//    * Gen 3 基站：0015、0014、0018、001D、0026
//    * A20 发射器：0037、0038、0039、0043、0044、0045
//    厂商 HID 集合 usage page FF32 或 FF31，usage 0074（接口 6），64 字节报告，报告号 02：
//      请求：[02][cmd]
//      应答：[02][status][len][payload...]（status 02 = OK，00 = 已接受，01 = 错误）
//    cmd 0x54（耳机状态）-> payload[0]：bit0（0x01）= 放入底座，bit1（0x02）= 2.4G 链路在线
//    cmd 0x7C（电量状态）-> payload[0]：bit7（0x80）= 充电，bit0..6 = 电量 %（0..100）
//    （协议出自 tdryer/eh-fifty、nichtlegacy/AstroBar、Sapd/公开资料 logitech_astro_a50_gen4.hpp。）
//
//    A50 Gen 3（9886:0015，底座 TXDP01）应答 0x54 但拒绝 0x7C（status 01，"HID_E..." 文本）。
//    电量改从 "current UI" 读取：请求 [02][72][01][01]，应答是四组 [02][field][value][00]；
//    field-04 组（data[12..15]）bit0..6 为电量 %，bit7 为充电。Gen 4 上 0x72 含义不同，
//    只在 0x7C 失败后使用。（协议出自 BenStein1/OpenAstroCC docs/A50-PROTOCOL.md，9886:0015 实测。）
//
//    与 Astro Command Center（Microsoft Store / UWP）共存：
//    UWP 应用以 ReadWrite 打开 FF32:0074，占用期间对集合持有内核独占锁（ShareMode = 0）。
//    CreateFileW 返回 ERROR_SHARING_VIOLATION 时仍从设备路径恢复 VID/PID，所以 PollAstro
//    保持耳机可见（用上一次缓存读数），关闭 Astro Command Center 后恢复实时轮询。

/// <summary>ASTRO / Logitech 无线耳机（046D、9886）。</summary>
public static class Driver_Astro
{
    private const ushort kVidAstro = 0x9886;
    private const ushort kVidLogitech = 0x046D;

    private readonly record struct LegacyModel(ushort Pid, string Name);

    private static readonly LegacyModel[] kLegacyModels =
    {
        // A50 Gen 4 (Mimas)
        new(0x002C, "ASTRO A50 Gen 4"),
        new(0x002D, "ASTRO A50 Gen 4"),
        new(0x002A, "ASTRO A50 Gen 4"),
        // A50 Gen 3 (Europa)
        new(0x0015, "ASTRO A50 Gen 3"),
        new(0x0014, "ASTRO A50 Gen 3"),
        new(0x0018, "ASTRO A50 Gen 3"),
        new(0x001D, "ASTRO A50 Gen 3"),
        new(0x0026, "ASTRO A50 Gen 3"),
        // A20 Wireless (Aquarius)
        new(0x0037, "ASTRO A20 Wireless"),
        new(0x0038, "ASTRO A20 Wireless"),
        new(0x0039, "ASTRO A20 Wireless"),
        new(0x0043, "ASTRO A20 Wireless"),
        new(0x0044, "ASTRO A20 Wireless"),
        new(0x0045, "ASTRO A20 Wireless"),
    };

    private sealed class CachedState
    {
        public int Percent = -1;
        public bool Charging;
        public bool Docked;
    }

    private static readonly Dictionary<ushort, CachedState> gCache = new();

    // Gen 4 基站声明报告号 02，帧 [02][cmd] 直接写出。部分 Gen 3 固件（9886:0015，TXDP01）
    // 不声明报告号：Windows 拒绝以 02 开头的缓冲，同一帧要放到 00 报告号字节后面。按 PID 记住哪种可行。
    private enum Framing { Unknown, ReportId02, NoReportId }
    private static readonly Dictionary<ushort, Framing> gFraming = new();

    private enum QResult { Ok, Error, NoReply, WriteFailed }

    private static byte[] LegacyFrame(Framing f, byte cmd, byte[] payload)
    {
        var v = new List<byte>();
        if (f == Framing.NoReportId) v.Add(0x00);
        v.Add(0x02);
        v.Add(cmd);
        if (payload.Length > 0)
        {
            v.Add((byte)payload.Length);
            v.AddRange(payload);
        }
        return v.ToArray();
    }

    // 应答：整帧，从 [02][status][len]... 开始。
    private static QResult QueryOnce(HidDev d, Framing f, byte cmd, byte[] payload, out byte[] reply)
    {
        d.Flush();
        if (!d.Write(LegacyFrame(f, cmd, payload))) { reply = Array.Empty<byte>(); return QResult.WriteFailed; }
        long end = Environment.TickCount64 + 500;
        while (end - Environment.TickCount64 > 0)
        {
            int left = (int)(end - Environment.TickCount64);
            var r = d.Read(left);
            if (r == null || r.Length < 4) break;
            if (r[0] != 0x02) continue;
            if (r[1] == 0x01) { reply = Array.Empty<byte>(); return QResult.Error; } // 已理解但拒绝（未知命令 / 未连链路）
            if (r[1] == 0x02) { reply = r; return QResult.Ok; }
        }
        reply = Array.Empty<byte>();
        return QResult.NoReply;
    }

    private static QResult QueryLegacy(HidDev d, ushort pid, byte cmd, byte[] payload, out byte[] reply)
    {
        Framing known = gFraming.TryGetValue(pid, out var k) ? k : Framing.Unknown;
        Framing[] order = { Framing.ReportId02, Framing.NoReportId };
        if (known == Framing.NoReportId) (order[0], order[1]) = (order[1], order[0]);
        QResult last = QResult.NoReply;
        foreach (Framing f in order)
        {
            last = QueryOnce(d, f, cmd, payload, out reply);
            if (last == QResult.Ok || last == QResult.Error) { gFraming[pid] = f; return last; }
            if (known != Framing.Unknown) break; // 帧格式已证实：没应答就是真没应答
        }
        reply = Array.Empty<byte>();
        return last;
    }

    private static QResult QueryLegacy(HidDev d, ushort pid, byte cmd, out byte value)
    {
        QResult res = QueryLegacy(d, pid, cmd, Array.Empty<byte>(), out var r);
        if (res == QResult.Ok) value = r[3];
        else value = 0;
        return res;
    }

    // Gen 3 电量走 0x72 "current UI" 读取：data[12..15] = [02][04][battery][00]。
    private static bool QueryGen3Battery(HidDev d, ushort pid, out byte value)
    {
        if (QueryLegacy(d, pid, 0x72, new byte[] { 0x01 }, out var r) != QResult.Ok) { value = 0; return false; }
        if ((r[2] & 0x3F) < 16 || r.Length < 3 + 16) { value = 0; return false; }
        byte[] data = r[3..];
        if (data[12] != 0x02 || data[13] != 0x04 || (data[14] & 0x7F) > 100) { value = 0; return false; }
        value = data[14];
        return true;
    }

    private static bool PollLegacyCollection(HidCollection c, string name, DeviceStatus s)
    {
        s.Key = "astro:" + BatteryUtil.Hex4(c.Pid);
        s.Name = name;
        s.Kind = DeviceKind.Headset;
        s.Via = "USB base station";
        s.GraceSec = 1800;

        using var d = HidDev.Open(c);
        if (d != null)
        {
            // 0x54（底座 / 链路状态）可选：部分 Gen 3 固件可能不应答。
            byte st = 0;
            bool haveStatus = QueryLegacy(d, c.Pid, 0x54, out st) == QResult.Ok;
            bool docked = haveStatus && (st & 0x01) != 0;
            if (haveStatus)
            {
                s.Connected = docked || (st & 0x02) != 0;
                if (!s.Connected) return true;
            }

            byte bat = 0;
            QResult rb = QueryLegacy(d, c.Pid, 0x7C, out bat);
            if (rb == QResult.Error && haveStatus && QueryGen3Battery(d, c.Pid, out bat)) rb = QResult.Ok; // A50 Gen 3
            if (rb == QResult.Ok && (bat & 0x7F) <= 100)
            {
                int pct = bat & 0x7F;
                s.Connected = true;
                s.Percent = pct;
                s.Charging = (bat & 0x80) != 0 || (docked && pct < 100);
                if (docked) s.Detail = "docked";
                gCache[c.Pid] = new CachedState { Percent = s.Percent, Charging = s.Charging, Docked = docked };
                return true;
            }
            if (rb == QResult.Error && !haveStatus) // 基站应答了：耳机关机或超出范围
            {
                s.Connected = false;
                return true;
            }
            return haveStatus;
        }

        // Astro Command Center（UWP）持有独占锁：用缓存读数保持耳机可见。
        s.Connected = true;
        if (gCache.TryGetValue(c.Pid, out var it) && it.Percent >= 0)
        {
            s.Percent = it.Percent;
            s.Charging = it.Charging;
            s.Detail = it.Docked ? "docked, Astro Command Center" : "Astro Command Center";
        }
        else
        {
            s.Detail = "Astro Command Center";
        }
        return true;
    }

    private static bool IsLegacyVendorColl(HidCollection c) =>
        (c.UsagePage == 0xFF32 || c.UsagePage == 0xFF31 || c.UsagePage == 0xFF00) && c.InLen >= 64 && c.OutLen >= 64;

    public static void Poll(PollContext ctx)
    {
        // 1. ASTRO A50 X（046D:0B0B）与 A50 Gen 5（046D:0B1C）
        foreach (var c in ctx.Colls)
        {
            if (c.Vid != kVidLogitech || (c.Pid != 0x0B0B && c.Pid != 0x0B1C) ||
                ctx.IsClaimed(c.Vid, c.Pid) || c.UsagePage != 0xFF32 || c.Usage != 0x0074 ||
                c.InLen != 64 || c.OutLen != 64) continue;
            using var d = HidDev.Open(c);
            if (d == null) continue;
            d.Flush();
            // 无载荷：只读电量，绝不改动音频或耳机设置。
            byte[] request = new byte[64];
            request[0] = 0x02;
            request[1] = 0x0C;
            request[2] = 3;
            request[4] = 0x06;
            request[5] = 0x0C;
            if (!d.Write(request)) continue;
            long deadline = Environment.TickCount64 + 1000;
            for (int attempt = 0; attempt < 8; attempt++)
            {
                long now = Environment.TickCount64;
                if (now >= deadline) break;
                var reply = d.Read((int)(deadline - now));
                if (reply == null) break;
                // 忽略主动上报的音量/混音事件以及畸形或截断帧。
                if (reply.Length < 9 || reply[0] != 0x02 || reply[1] != 0x0C ||
                    reply[2] < 6 || (uint)reply[2] + 3 > reply.Length || (int)reply[2] + 3 > reply.Length ||
                    reply[3] != 0 || reply[4] != 0x06 ||
                    (reply[5] != 0 && reply[5] != 0x0C) || reply[6] > 100) continue;
                var s = new DeviceStatus();
                s.Key = ctx.StableKey("astro:" + BatteryUtil.Hex4(c.Pid));
                s.Name = c.Pid == 0x0B0B ? "ASTRO A50 X" : "ASTRO A50 Gen 5";
                s.Kind = DeviceKind.Headset;
                s.Via = "USB base station";
                s.Percent = reply[6];
                s.Charging = reply[8] != 0;
                ctx.Add(s, c.Vid, c.Pid);
                break;
            }
        }

        // 2. ASTRO A50 Gen 4 / Gen 3 与 A20 Wireless（VID 9886）
        foreach (var m in kLegacyModels)
        {
            if (ctx.IsClaimed(kVidAstro, m.Pid)) continue;
            foreach (var c in ctx.Find(kVidAstro, m.Pid, c =>
            {
                bool validPage = IsLegacyVendorColl(c);
                bool lockedVendorIf = c.UsagePage == 0 && (c.Iface == 6 || c.Iface == -1);
                return validPage || lockedVendorIf;
            }))
            {
                var s = new DeviceStatus();
                if (PollLegacyCollection(c, m.Name, s)) { ctx.Add(s, kVidAstro, m.Pid); break; }
            }
        }
    }
}
