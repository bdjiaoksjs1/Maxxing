namespace ClearLens.Services.Battery;

// WLMouse（VID 36A7）：Beast X 8K、Beast X Mini / Mini Pro、Beast X Pro、Beast MAX、Sword X 8K、
// Beast G 及其接收器。接收器替鼠标应答；接收器静音表示鼠标休眠或关机。
// 厂商集合（usage page FFFF，65 字节特征报告 0）只读状态查询：
//   SET_FEATURE [00][00][00][02][02][00][83][00..]，然后 GET_FEATURE 报告 0，直到
//   [00][status][00][02][02][00][83][充电][百分比]；status A1/A2=已应答，A0=鼠标休眠。无校验和。
// 未处理：A887 / A888（Beast X 4K / 初代 Beast X），来源对协议说法不一，且有报告它们不应答此查询。

public static class Driver_Wlmouse
{
    private const ushort kVid = 0x36A7;

    private readonly record struct Model(ushort Pid, bool Receiver, string Name, ushort ReceiverPid);

    // 有线排在接收器前：鼠标插线时若接收器也插着，两个 id 都会出现，应答的有线设备 Claim 其接收器，
    // 鼠标只列出一次。
    private static readonly Model[] kModels =
    {
        new(0xA879, false, "WLMouse Sword X 8K", 0xA878),
        new(0xA884, false, "WLMouse Beast X 8K", 0xA883),
        new(0xA861, false, "WLMouse Beast G", 0xA860),
        new(0xA869, false, "WLMouse Beast X Mini Pro", 0xA868),  // 有线 (#342)
        new(0xA866, false, "WLMouse mouse", 0),
        new(0xA867, false, "WLMouse mouse", 0),
        new(0xA871, false, "WLMouse Beast X Pro", 0xA870),  // 有线；在充电的 Beast X Pro 上测过
        new(0xA886, false, "WLMouse Beast X Mini", 0xA885),  // 有线（实测）
        new(0xA856, true, "WLMouse Beast X V2", 0),  // 8K 接收器；见过 Beast X V2 Max
        new(0xA860, true, "WLMouse Beast G", 0),  // 8K 接收器
        new(0xA868, true, "WLMouse Beast X Mini Pro", 0),
        new(0xA870, true, "WLMouse Beast X Pro", 0),
        new(0xA878, true, "WLMouse Sword X 8K", 0),
        new(0xA880, true, "WLMouse Beast MAX", 0),
        new(0xA882, true, "WLMouse mouse", 0),  // 1K 接收器，多型号共用 (#342)
        new(0xA883, true, "WLMouse Beast X 8K", 0),
        new(0xA885, true, "WLMouse Beast X Mini", 0),
    };

    private enum Reply { Battery, Asleep, None }

    private static Reply Query(HidDev d, ref int pct, ref bool charging)
    {
        byte[] req = new byte[65];  // [0] = 报告号 0
        req[3] = 0x02;
        req[4] = 0x02;
        req[6] = 0x83;
        for (int attempt = 0; attempt < 2; ++attempt)
        {
            if (!d.SetFeature(req)) return Reply.None;
            for (int read = 0; read < 6; ++read)
            {
                Thread.Sleep(60);
                byte[]? r = d.GetFeature(0x00);
                if (r == null || r.Length < 9) return Reply.None;
                if (r[3] != 0x02 || r[4] != 0x02 || r[6] != 0x83) continue;  // 还不是应答
                if (r[1] == 0xA0) return Reply.Asleep;
                if (r[1] != 0xA1 && r[1] != 0xA2) continue;  // 仍是我们自己回显的请求
                if (r[8] > 100) return Reply.None;
                pct = r[8];
                charging = r[7] == 0x01;
                return Reply.Battery;
            }
        }
        return Reply.None;
    }

    public static void Poll(PollContext ctx)
    {
        foreach (var m in kModels)
        {
            if (ctx.IsClaimed(kVid, m.Pid)) continue;
            var colls = ctx.Find(kVid, m.Pid, c => c.UsagePage == 0xFFFF && c.FeatLen >= 65);
            // Usage 0 是两个来源里都会应答的集合；优先尝试。
            colls = colls.OrderBy(c => c.Usage == 0 ? 0 : 1).ToList();
            foreach (var c in colls)
            {
                using var d = HidDev.OpenFeatureOnly(c);
                if (d == null) continue;
                int pct = -1;
                bool charging = false;
                Reply rep = Query(d, ref pct, ref charging);
                if (rep == Reply.None) continue;
                var s = new DeviceStatus
                {
                    Key = "wlmouse:" + BatteryUtil.Hex4(m.Pid),
                    Name = m.Name,
                    Kind = DeviceKind.Mouse,
                    Via = m.Receiver ? "2.4 GHz receiver" : "USB cable",
                };
                if (m.Receiver) s.GraceSec = 1800;  // 休眠的鼠标会让接收器静音
                if (rep == Reply.Asleep)
                {
                    s.Asleep = true;  // 保留上次已知读数
                }
                else
                {
                    s.Percent = pct;
                    s.Charging = charging;
                }
                ctx.Add(s, kVid, m.Pid);
                if (m.ReceiverPid != 0) ctx.Claim(kVid, m.ReceiverPid);  // 同一鼠标，已通过有线列出
                break;
            }
        }
    }
}
