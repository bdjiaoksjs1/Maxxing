using System;
using System.Collections.Generic;

namespace Maxxing.Services.Battery;

/// <summary>
/// GameSir 手柄（VID 3537）：
/// · Nova Lite / Nova 2 / Nova 2 Lite / Nova Vision / T3XS（FF7A 厂商集合，"01 01" 设备信息查询）；
/// · Cyclone 3 / N3S（FF7A，BaseInfo 查询 00 20 00 04 24）；
/// · Cyclone 2 / G7 Pro 8K（FFF0:0040，输出 0F 03 / 0F F2，输入报告 12）；
/// · Tarantula Pro / NovaPro（Super Nova / T4NPro，SAPJoy "device info" 帧，FFA0，输出 07 / 输入 06）。
/// 协议出处：WWWyyy452/GamesirBatteryTray；AJAY0406/Gamesir-Nova-2-Lite-Battery-Detection；
/// vdemonchy/cyclone2-linux docs/protocol.md；GameSir 客户端抓包与 main.js 解码。
/// </summary>
public static class Driver_GameSir
{
    private const ushort kVid = 0x3537;

    // ---- Cyclone 3 / N3S SAPJoy 之外的私有协议常量 ----

    private static bool IsNova(ushort pid) => pid == 0x1098 || pid == 0x100F || pid == 0x1040;
    // NOVA VISION 与 T3XS：电量字节 bit7 为充电标志（issue #2787）。
    private static bool IsNovaBit7(ushort pid) => pid == 0x1141 || pid == 0x10BD || pid == 0x105A || pid == 0x10BE;
    private static bool IsCyclone2(ushort pid) => pid == 0x100B;
    private static bool IsCyclone3(ushort pid) => pid == 0x10ED || pid == 0x10EF || pid == 0x10E8 || pid == 0x10E9;
    private static bool IsG7Pro8k(ushort pid) => pid == 0x10C5 || pid == 0x10C6;
    private static bool IsNovaCable(ushort pid) => pid == 0x100F || pid == 0x1141 || pid == 0x105A;

    private static string NovaName(ushort pid)
    {
        if (pid == 0x1141 || pid == 0x10BD) return "GameSir Nova Vision";
        if (pid == 0x105A || pid == 0x10BE) return "GameSir T3XS";
        return "GameSir Nova";
    }

    private static void PollNova(PollContext ctx)
    {
        foreach (var (vid, pid) in ctx.Products(kVid))
        {
            bool bit7 = IsNovaBit7(pid);
            if (!IsNova(pid) && !bit7) continue;
            foreach (var c in ctx.Find(vid, pid, cc => cc.UsagePage == 0xFF7A && cc.OutLen >= 3))
            {
                using var d = HidDev.Open(c);
                if (d == null) continue;
                d.Flush();
                if (!d.Write(new byte[] { 0x00, 0x01, 0x01 })) continue;
                byte[] r = Array.Empty<byte>();
                bool found = false;
                long end = Environment.TickCount64 + 800;
                while (!found && end - Environment.TickCount64 > 0)
                {
                    var rr = d.Read(200);
                    if (rr == null || rr.Length < 19) continue;
                    if (rr[0] != 0x01) continue; // 状态帧（F4 00 ...）或其他
                    r = rr;
                    found = true;
                }
                if (!found) continue;

                byte level = bit7 ? (byte)(r[18] & 0x7F) : r[18];
                if (level > 100 && (bit7 || level != 0xFF)) continue;

                var s = new DeviceStatus
                {
                    Key = "gamesir:" + BatteryUtil.Hex4(pid),
                    Name = NovaName(pid),
                    Kind = DeviceKind.Gamepad,
                    Via = IsNovaCable(pid) ? "USB cable" : "2.4 GHz receiver",
                };
                if (bit7)
                {
                    s.Percent = level;
                    s.Charging = (r[18] & 0x80) != 0;
                }
                else if (level == 0xFF)
                {
                    s.Charging = true; // 百分比保持 -1：保留上一次读数
                }
                else
                {
                    s.Percent = level;
                }
                ctx.Add(s, vid, pid);
                break;
            }
        }
    }

    private static void PollCyclone3(PollContext ctx, ushort vid, ushort pid)
    {
        foreach (var c in ctx.Find(vid, pid, cc => cc.UsagePage == 0xFF7A && cc.OutLen >= 6 && cc.InLen >= 36))
        {
            using var d = HidDev.Open(c);
            if (d == null) continue;
            d.Flush();
            if (!d.Write(new byte[] { 0x00, 0x20, 0x00, 0x04, 0x24 })) continue;
            byte[] r = Array.Empty<byte>();
            bool found = false;
            long end = Environment.TickCount64 + 800;
            while (!found && end - Environment.TickCount64 > 0)
            {
                var rr = d.Read(200);
                if (rr == null || rr.Length < 35) continue;
                found = rr[0] == 0x20 && rr[1] == 0x00 && rr[2] == 0x23 && rr[21] <= 100;
                if (found) r = rr;
            }
            if (!found) continue;
            var s = new DeviceStatus
            {
                Key = "gamesir:" + BatteryUtil.Hex4(pid),
                Name = (pid == 0x10E8 || pid == 0x10E9) ? "GameSir N3S" : "GameSir Cyclone 3",
                Kind = DeviceKind.Gamepad,
                Via = "2.4 GHz receiver or USB",
                Percent = r[21],
                Charging = r[22] == 1,
            };
            ctx.Add(s, vid, pid);
            break;
        }
    }

    private static void PollCyclone(PollContext ctx)
    {
        foreach (var (vid, pid) in ctx.Products(kVid))
        {
            if (IsCyclone3(pid))
            {
                PollCyclone3(ctx, vid, pid);
                continue;
            }
            bool g7 = IsG7Pro8k(pid);
            if (!IsCyclone2(pid) && !g7) continue;
            foreach (var c in ctx.Find(vid, pid, cc =>
                         cc.UsagePage == 0xFFF0 && cc.Usage == 0x0040 && cc.OutLen >= 3 && cc.InLen >= 37))
            {
                using var d = HidDev.Open(c);
                if (d == null) continue;
                d.Flush();
                if (!d.Write(new byte[] { 0x0F, (byte)(g7 ? 0xF2 : 0x03) })) continue;
                byte[] r = Array.Empty<byte>();
                bool found = false;
                long end = Environment.TickCount64 + 1500;
                while (!found && end - Environment.TickCount64 > 0)
                {
                    var rr = d.Read(200);
                    if (rr == null || rr.Length < 37) continue;
                    found = rr[0] == 0x12 && rr[36] <= 100; // 0x10 事件报告不带电量
                    if (found && g7)
                    {
                        bool any = false;
                        for (int i = 1; i < rr.Length; i++)
                            if (rr[i] != 0) { any = true; break; }
                        found = any;
                    }
                    if (found) r = rr;
                }
                if (!found) continue;
                var s = new DeviceStatus
                {
                    Key = "gamesir:" + BatteryUtil.Hex4(pid),
                    Name = g7 ? "GameSir G7 Pro 8K" : "GameSir Cyclone 2",
                    Kind = DeviceKind.Gamepad,
                    Via = g7 ? (pid == 0x10C5 ? "USB cable" : "2.4 GHz receiver") : "2.4 GHz receiver or USB",
                    Percent = r[36],
                    Charging = g7 ? (r[35] & 1) != 0 : r[35] == 1,
                };
                ctx.Add(s, vid, pid);
                break;
            }
        }
    }

    public static void Poll(PollContext ctx)
    {
        try
        {
            PollNova(ctx);
            PollCyclone(ctx);
        }
        catch
        {
            // 安静失败：设备不应答的命令可能超时，异常不外抛。
        }
    }
}

/// <summary>
/// GameSir SAPJoy "device info" 帧（page 0xFFA0，输出报告 07 / 32 字节，输入报告 06 / 64 字节，无特性通道）。
/// 请求：07 03 0A 01，补零到 32 字节；应答：[0]=06 [1]=len [2]=0A [3]=01 [4]=id [5..6]=固件 [7..12]=MAC，
/// [13]=电量（0..100，FF = 充电），[14]=类型。只做只读查询，不写闪存/配置/灯效。
/// </summary>
public static class Driver_GameSirSapJoy
{
    private const ushort kVid = 0x3537;

    private const byte kOutputReportId = 0x07;
    private const byte kInputReportId = 0x06;
    private const byte kCmdDeviceInfo = 0x0A;
    private const byte kSubDeviceInfo = 0x01;
    private const int kOutputReportLen = 32;
    private const int kInputReportLen = 64;

    private sealed class Reading
    {
        public byte[] Address = new byte[6];
        public bool Answered;
        public int Percent = -1; // -1 = 应答无可用电量（充电或越界）
        public bool Charging;
        public byte DeviceId;
        public byte DeviceType;
    }

    private static byte[] BuildDeviceInfoRequest()
    {
        var req = new byte[kOutputReportLen];
        req[0] = kOutputReportId;
        req[1] = 0x03; // len：不含报告号，计 [1]..[3]
        req[2] = kCmdDeviceInfo; // GetDeviceInfo
        req[3] = kSubDeviceInfo; // 子命令 0x01
        return req;
    }

    private static Reading DecodeDeviceInfo(byte[] reply, int size)
    {
        var r = new Reading();
        // 同一集合上手柄还会流式发送其他报告（状态帧），因此按头字段全部过滤，而不仅看报告号。
        // [14] 是我们读取的最后一个字节，更短的缓冲不是 GetDeviceInfo 应答。
        if (size < 15) return r;
        if (reply[0] != kInputReportId) return r;
        if (reply[2] != kCmdDeviceInfo || reply[3] != kSubDeviceInfo) return r;
        if (reply[1] < 14 || reply[1] + 1 > size) return r;
        for (int i = 0; i < r.Address.Length; i++) r.Address[i] = reply[7 + i];
        r.Answered = true;
        r.DeviceId = reply[4];
        r.DeviceType = reply[14];
        byte battery = reply[13];
        if (battery == 0xFF)
        {
            r.Charging = true; // 充电时无百分比，调用方保留上一次值
            return r;
        }
        r.Percent = battery > 100 ? 100 : battery; // 厂商 App 把 >100 钳到 100
        return r;
    }

    private static string Identity(Reading r, ushort pid)
    {
        bool zero = true, erased = true;
        foreach (byte b in r.Address)
        {
            if (b != 0) zero = false;
            if (b != 0xFF) erased = false;
        }
        if (zero || erased) return "gamesir:" + BatteryUtil.Hex4(pid);
        // 只有同一具体地址才去重链接，不用共享型号 ID。
        string key = "gamesir:sapjoy:";
        foreach (byte b in r.Address) key += BatteryUtil.Hex4(b).Substring(2);
        return key;
    }

    private static void PollSapjoy(PollContext ctx)
    {
        int first = ctx.Out.Count;
        const ushort vid = kVid;
        foreach (ushort pid in new ushort[] { 0x100E, 0x103E, 0x1050 })
        {
            if (ctx.IsClaimed(vid, pid)) continue;
            // 0xFFA0 是厂商库硬校验的页面；键盘/手柄页面要么超时要么拒绝写入。
            foreach (var c in ctx.Find(vid, pid, cc =>
                         cc.UsagePage == 0xFFA0 && cc.OutLen == 32 && cc.InLen == 64 && cc.FeatLen == 0))
            {
                using var d = HidDev.Open(c);
                if (d == null) continue;
                d.Flush();

                if (!d.Write(BuildDeviceInfoRequest())) continue;

                var reading = new Reading();
                long end = Environment.TickCount64 + 900;
                for (;;)
                {
                    long left = end - Environment.TickCount64;
                    if (left <= 0) break;
                    var rr = d.Read((int)Math.Min(left, 200));
                    if (rr == null) break;
                    if (rr.Length < 15) continue; // 状态帧更短或用其他头
                    reading = DecodeDeviceInfo(rr, rr.Length);
                    if (reading.Answered) break;
                }
                if (!reading.Answered) continue;

                var s = new DeviceStatus
                {
                    Key = Identity(reading, pid),
                    Kind = DeviceKind.Gamepad,
                    // 同一地址两条链路都应答时，优先采用有效线材读数。
                    Via = pid == 0x100E ? "USB cable" : "2.4 GHz receiver",
                    Charging = reading.Charging,
                };
                string product = BatteryUtil.HidProduct(c);
                s.Name = !string.IsNullOrEmpty(product) ? product : "GameSir controller";
                if (!reading.Charging && reading.Percent >= 0) s.Percent = reading.Percent;

                bool duplicate = false;
                for (int i = first; i < ctx.Out.Count; i++)
                    if (ctx.Out[i].Key == s.Key) { duplicate = true; break; }
                if (!duplicate) ctx.Add(s, vid, pid);
                else ctx.Claim(vid, pid);
                break;
            }
        }
    }

    public static void Poll(PollContext ctx)
    {
        try
        {
            PollSapjoy(ctx);
        }
        catch
        {
            // 安静失败：设备不应答的命令可能超时，异常不外抛。
        }
    }
}
