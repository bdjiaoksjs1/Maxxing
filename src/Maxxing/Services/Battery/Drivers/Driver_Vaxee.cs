using Maxxing.Services.Battery;

namespace Maxxing.Services.Battery;

// VAXEE 4K / 8K 接收器与 ZYGEN NP-01S V2 USB 有线。协议参考：
// https://github.com/stuffz/mouse-battery-monitor/blob/main/docs/VAXEE.md
// 只发电量(0B) 与充电(10) 读命令，从不写配置。

public static class Driver_Vaxee
{
    private const ushort kVid = 0x3057;
    private const ushort kReceiver = 0x1002;
    private const ushort kReceiver8K = 0x2002;
    private const ushort kCable = 0x1011;

    private static bool Supported(ushort pid) => pid == kReceiver || pid == kReceiver8K || pid == kCable;

    private static bool Query(HidDev d, byte command, out byte value)
    {
        value = 0;
        byte[] request = new byte[64];
        request[0] = 0x0E;
        request[1] = 0xA5;
        request[2] = command;
        request[3] = 0x01; // READ，不是 WRITE(02)
        request[4] = 0x01;
        if (!d.SetFeature(request)) return false;
        Thread.Sleep(100);
        var reply = d.GetFeature(0x0E);
        if (reply == null || reply.Length < 6 ||
            reply[0] != 0x0E || reply[1] != 0xA5 ||
            reply[2] != command || reply[4] != 1) return false;
        value = reply[5];
        return true;
    }

    // 按路径记录上次正常读数；物理 USB 设备消失（含从接收器换到鼠标有线）时立即结束界面的休眠宽限。
    private static readonly Dictionary<string, DeviceStatus> lastGood = new();

    public static void Poll(PollContext ctx)
    {
        foreach (var k in lastGood.Keys.ToList())
        {
            bool present = false;
            foreach (var c in ctx.Colls)
                if (c.Path == k) { present = true; break; }
            if (present) continue;
            var gone = lastGood[k];
            gone.Connected = false;
            gone.Percent = -1;
            gone.Charging = false;
            ctx.Out.Add(gone);
            lastGood.Remove(k);
        }

        foreach (var product in ctx.Products(kVid))
        {
            ushort pid = product.Pid;
            if (!Supported(pid)) continue;
            foreach (var c in ctx.Find(kVid, pid, c =>
                c.UsagePage == 0xFF05 && c.Usage == 1 && c.FeatLen == 64))
            {
                using var d = HidDev.OpenFeatureOnly(c);
                if (d == null) continue;
                byte battery = 0;
                bool valid = false;
                for (int attempt = 0; attempt < 2 && !valid; ++attempt)
                    valid = Query(d, 0x0B, out battery) && battery <= 20;
                if (!valid) continue; // 宽限期内界面保留上次读数并置灰

                var s = new DeviceStatus
                {
                    Key = ctx.StableKey("vaxee:" + BatteryUtil.Hex4(pid)),
                };
                // 同一鼠标旧端口上上面推入的 "gone" 条目被替换，不重复。
                ctx.Out.RemoveAll(o => o.Key == s.Key && !o.Connected);
                s.Name = pid == kCable ? "ZYGEN NP-01S V2 Wireless"
                    : pid == kReceiver8K ? "VAXEE 8K Wireless"
                    : "VAXEE wireless mouse";
                s.Kind = DeviceKind.Mouse;
                s.Via = pid == kCable ? "USB cable" : "2.4 GHz receiver";
                s.Percent = battery * 5;
                s.GraceSec = 1800;
                byte charging = 0;
                if (Query(d, 0x10, out charging)) s.Charging = charging != 0;
                lastGood[c.Path] = s;
                ctx.Add(s, kVid, pid);
                break;
            }
        }
    }
}
