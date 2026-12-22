using Maxxing.Services.Battery;

namespace Maxxing.Services.Battery;

// Ninjutso 鼠标：
//  * Sora V2：1K 接收器(1915:AE1C) 或 USB 有线(1915:AE11)。NinjaForce 前端
//    createSorav2.readState()。特性报告 05，命令 15：[9] 电量(0 即 100%)，[10] 充电，[12] 在线。
//    下标含报告号（同 WebHID 返回的 DataView）。有线同查询应答 [12]=0（Sora V2 实测），
//    故有线也视为已连接；有线同样套用 "0 即 100%" 规则，有线满电尚未抓到样本。
//  * Ten / Ten Air：(093A:EB01 接收器, 093A:E020 USB 有线)。NinjaForce 与
//    github.com/DrStopor/ninjutso-battery-tray。FF01:0001 上特性报告 06（16 字节）：
//    命令 0x13(在线)、0x12(电量%)、0x11(充电)，值在字节 8。Ten Air(093A:EB01 / 093A:E020) 实测通过。

public static class Driver_Ninjutso
{
    private static bool QueryTen(HidDev d, byte cmd, out byte value)
    {
        value = 0;
        byte[] q = new byte[16];
        q[0] = 0x06;
        q[1] = cmd;
        q[4] = 1;
        if (!d.SetFeature(q)) return false;
        for (int attempt = 0; attempt < 3; ++attempt)
        {
            Thread.Sleep(30);
            var r = d.GetFeature(0x06);
            if (r != null && r.Length == 16 && r[0] == 0x06 && r[1] == cmd)
            {
                value = r[8];
                return true;
            }
        }
        return false;
    }

    private static void PollTen(PollContext ctx)
    {
        foreach (var (vid, pid) in ctx.Products(0x093A))
        {
            if (pid != 0xEB01 && pid != 0xE020) continue;
            foreach (var c in ctx.Find(vid, pid, c =>
                c.UsagePage == 0xFF01 && c.Usage == 1 && c.FeatLen == 16))
            {
                using var d = HidDev.OpenFeatureOnly(c);
                if (d == null) continue;
                byte online = 0, percent = 0, charging = 0;
                if (!QueryTen(d, 0x13, out online) || online != 1 ||
                    !QueryTen(d, 0x12, out percent) || percent > 100 ||
                    !QueryTen(d, 0x11, out charging))
                    continue;

                var s = new DeviceStatus
                {
                    Key = "ninjutso-ten:" + BatteryUtil.Hex4(pid),
                    Name = BatteryUtil.HidProduct(c),
                    Kind = DeviceKind.Mouse,
                    Via = pid == 0xE020 ? "USB cable" : "2.4 GHz receiver",
                    Percent = percent,
                    Charging = charging != 0,
                };
                if (s.Name.Length == 0) s.Name = "Ninjutso Ten / Ten Air";
                ctx.Add(s, vid, pid);
                break;
            }
        }
    }

    public static void Poll(PollContext ctx)
    {
        const ushort vid = 0x1915, receiverPid = 0xAE1C, cablePid = 0xAE11;
        foreach (ushort pid in new[] { receiverPid, cablePid })
        {
            if (ctx.IsClaimed(vid, pid)) continue;
            bool cable = pid == cablePid;
            foreach (var c in ctx.Find(vid, pid, c =>
                c.UsagePage == 0xFFA0 && c.Usage == 1 && c.FeatLen >= 32))
            {
                using var d = HidDev.OpenFeatureOnly(c);
                if (d == null) continue;
                byte[] req = new byte[32];
                req[0] = 0x05;
                req[1] = 0x15;
                req[4] = 1;
                var s = new DeviceStatus();
                bool answered = false;
                for (int attempt = 0; attempt < 4; ++attempt)
                {
                    if (attempt != 0) Thread.Sleep(90);
                    if (!d.SetFeature(req)) break;
                    Thread.Sleep(15);
                    var r = d.GetFeature(0x05);
                    if (r == null || r.Length < 13 || r[0] != 0x05 || r[1] != 0x15 || r[9] > 100) continue;
                    answered = true;
                    s.Connected = cable || r[12] != 0;
                    s.Percent = s.Connected ? (r[9] == 0 ? 100 : r[9]) : -1;
                    s.Charging = s.Connected && r[10] != 0;
                    if (s.Connected) break;
                }
                if (!answered) continue;
                s.Key = "ninjutso:" + BatteryUtil.Hex4(vid) + ":" + BatteryUtil.Hex4(pid);
                s.Name = "Ninjutso Sora V2";
                s.Kind = DeviceKind.Mouse;
                s.Via = cable ? "USB cable" : "2.4 GHz receiver";
                ctx.Add(s, vid, pid);
                break;
            }
        }
        PollTen(ctx);
    }
}
