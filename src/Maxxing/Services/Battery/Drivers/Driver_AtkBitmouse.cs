namespace Maxxing.Services.Battery;

// ATK / VXE NearLink 与 Holtek 8K 鼠标（373B 系列）。
// 参考 （协议来自 公开资料 PR #350、
// qwr79/mouse-battery 与 ATK HUB 3.2.33）。
//   * 373B:1216（NK mouse NANO dongle）/ 373B:124C（VXE R1 NK 有线）：FF05:0001，64 字节报告 08。
//     [08][sum][72][02][00][target][cmd][01]...；cmd 07 电量，cmd 0F 充电标记。
//   * 373B:1154 / 124F / 1155（ATK Zero）：同一帧格式，校验固定 0x7D，target 0 为有线 / 1 为接收器。
//   * 373B:1178（ATK 8K Nano Dongle，Holtek）：FF10:0001，特性报告 0 发 82，输入应答 [0]=82，
//     r[8] 低 7 位电量、最高位充电，r[8]/r[9]==0 表示鼠标休眠或未配对。

public static class Driver_AtkBitmouse
{
    private const ushort kVid = 0x373B;
    private const ushort kNanoDongle = 0x1216;
    private const ushort kNkCable = 0x124C;
    private const ushort kNano8kDongle = 0x1178;
    private const ushort kZeroCable = 0x1154;

    private enum BitmouseLink { NearLink, ZeroCable, ZeroReceiver }

    private static int Query(HidDev d, byte cmd, BitmouseLink link = BitmouseLink.NearLink)
    {
        bool zero = link != BitmouseLink.NearLink;
        var req = new byte[64];
        req[0] = 0x08; req[2] = 0x72; req[3] = 0x02;
        req[5] = (byte)(link == BitmouseLink.ZeroCable ? 0x00 : 0x01);
        req[6] = cmd; req[7] = 0x01;
        int sum = 0;
        for (int i = 2; i < req.Length; i++) sum += req[i];
        req[1] = zero ? (byte)0x7D : (byte)(sum & 0xFF);
        d.Flush();
        long end = Environment.TickCount64 + (zero ? 500 : 700);
        if (!d.Write(req)) return -1;
        while (Environment.TickCount64 < end)
        {
            var r = d.Read((int)Math.Max(1, end - Environment.TickCount64));
            if (r == null) return -1;
            if (r.Length < 8 || r[0] != 0x08 || r[1] != 0x72) continue;
            if (r[5] != cmd || (zero && r[6] != 0x01)) continue;
            if (zero ? r[2] != 0x00 : r[2] == 0xFF) return -1;
            return r[7];
        }
        return -1;
    }

    private static bool QueryNano8kConfig(HidDev d, out byte[] reply)
    {
        reply = Array.Empty<byte>();
        d.Flush();
        if (!d.SetFeature(new byte[] { 0x00, 0x82 })) return false;
        long end = Environment.TickCount64 + 700;
        while (Environment.TickCount64 < end)
        {
            var r = d.Read((int)Math.Max(1, end - Environment.TickCount64));
            if (r == null || r.Length < 10) return false;
            if (r[0] == 0x82) { reply = r; return true; }
        }
        return false;
    }

    public static void Poll(PollContext ctx)
    {
        try { PollZero(ctx); } catch { }
        try { PollNano8k(ctx); } catch { }
        try { PollNk(ctx); } catch { }
    }

    private static void PollZero(PollContext ctx)
    {
        bool reported = false;
        foreach (ushort pid in new ushort[] { kZeroCable, 0x124F, 0x1155 })
        {
            if (ctx.IsClaimed(kVid, pid)) continue;
            foreach (var c in ctx.Find(kVid, pid, c => c.UsagePage == 0xFF05 && c.Usage == 0x0001 && c.OutLen == 64 && c.InLen == 64))
            {
                ctx.Claim(kVid, pid);
                if (reported) break;
                using var d = HidDev.Open(c);
                if (d == null) continue;
                bool wired = pid == kZeroCable;
                var link = wired ? BitmouseLink.ZeroCable : BitmouseLink.ZeroReceiver;
                int level = Query(d, 0x07, link);
                if (level < 0 || level > 100) continue;
                ctx.Add(new DeviceStatus
                {
                    Key = $"atkzero:{BatteryUtil.Hex4(kZeroCable)}",
                    Name = "ATK Zero", Kind = DeviceKind.Mouse,
                    Via = wired ? "USB cable" : "2.4 GHz receiver",
                    GraceSec = 1800, Percent = level,
                    Charging = wired && Query(d, 0x08, link) == 0x02,
                }, kVid, pid);
                reported = true;
                break;
            }
        }
    }

    private static void PollNano8k(PollContext ctx)
    {
        if (ctx.IsClaimed(kVid, kNano8kDongle)) return;
        foreach (var c in ctx.Find(kVid, kNano8kDongle, c => c.UsagePage == 0xFF10 && c.Usage == 0x0001 && c.FeatLen >= 9 && c.InLen >= 11))
        {
            using var d = HidDev.Open(c);
            if (d == null) continue;
            if (!QueryNano8kConfig(d, out var r)) continue;
            ctx.Claim(kVid, kNano8kDongle);  // 已确认是该协议，避免后面的 Kysona/自动探测再发 17 字节帧
            if (r[9] == 0) return;
            int level = r[8] & 0x7F;
            if (level < 1 || level > 100) return;
            ctx.Add(new DeviceStatus
            {
                Key = $"atknano8k:{BatteryUtil.Hex4(kNano8kDongle)}",
                Name = "ATK 8K Nano mouse", Kind = DeviceKind.Mouse, Via = "2.4 GHz receiver",
                GraceSec = 1800, Percent = level, Charging = (r[8] & 0x80) != 0,
            }, kVid, kNano8kDongle);
            return;
        }
    }

    private static void PollNk(PollContext ctx)
    {
        foreach (ushort pid in new ushort[] { kNkCable, kNanoDongle })
        {
            if (ctx.IsClaimed(kVid, pid)) continue;
            bool wired = pid == kNkCable;
            bool added = false;
            foreach (var c in ctx.Find(kVid, pid, c => c.UsagePage == 0xFF05 && c.Usage == 0x0001 && c.OutLen >= 64 && c.InLen >= 8))
            {
                using var d = HidDev.Open(c);
                if (d == null) continue;
                int level = Query(d, 0x07);
                if (level < 1 || level > 100) continue;
                string product = wired ? BatteryUtil.HidProduct(c) : "";
                ctx.Add(new DeviceStatus
                {
                    Key = $"atknk:{BatteryUtil.Hex4(kNanoDongle)}",
                    Name = product.Length > 0 ? product : "ATK / VXE NK mouse",
                    Kind = DeviceKind.Mouse, Via = wired ? "USB cable" : "2.4 GHz receiver",
                    GraceSec = 1800, Percent = level,
                    Charging = wired || Query(d, 0x0F) == 1,
                }, kVid, pid);
                added = true;
                break;
            }
            if (added && wired) ctx.Claim(kVid, kNanoDongle);
        }
    }
}
