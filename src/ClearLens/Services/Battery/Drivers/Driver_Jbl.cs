namespace ClearLens.Services.Battery;

// JBL Quantum 头戴耳机驱动，按设备协议实现。
//  * HIDV1（0ECB:206B / 205C / 2115 / 2069 / 2088 / 203E）：GET 68（无线链路）+ GET 49（电量百分比），
//    每条仅一个负载字节；先按 2 字节特性报告读，读不到再退回到全长度特性报告（应答首字节必须等于所请求的 id）。
//  * HIDV3（0ECB:2125/2126/213B/213D/2127/2128/213E/2140/218D/218E/21A7/21A9/219A/219B）：
//    usage page FF12，64 字节报告；特性 88 请求，输入 86 应答；电量 = feature 000D 单字节，
//    bit 7 = 充电，bits 0..6 = 0..100 百分比。
// 来源：JBL QuantumENGINE 2.9.4（HIDV3Device / PowerFeature.Battery.HIDV3Left）、
// 公开资料）、
// 真机抓包（Quantum 610 / 810 / 800）。

public static class Driver_Jbl
{
    private const ushort kVid = 0x0ECB;
    private const byte kBatteryFeatureLo = 0x0D;
    private const byte kBatteryFeatureHi = 0x00;

    private readonly record struct Model(ushort Pid, string Name, bool Dongle);

    private static readonly Model[] kModels =
    {
        new(0x2125, "JBL Quantum 650 Wireless", true),  new(0x2126, "JBL Quantum 650 Wireless", false),
        new(0x213B, "JBL Quantum 650X Wireless", true), new(0x213D, "JBL Quantum 650X Wireless", false),
        new(0x2127, "JBL Quantum 950 Wireless", true),  new(0x2128, "JBL Quantum 950 Wireless", false),
        new(0x213E, "JBL Quantum 950X Wireless", true), new(0x2140, "JBL Quantum 950X Wireless", false),
        new(0x218D, "JBL Quantum 520 Wireless", true),  new(0x218E, "JBL Quantum 520 Wireless", false),
        new(0x21A7, "JBL Quantum 520X Wireless", true), new(0x21A9, "JBL Quantum 520X Wireless", false),
        new(0x219A, "JBL Quantum 850 Wireless", true),  new(0x219B, "JBL Quantum 850 Wireless", false),
    };

    // 耳机关机时接收器完全不应答，因此超时即视为“不在线”。
    private static bool GetBattery(HidDev d, out byte info)
    {
        info = 0;
        d.Flush();
        if (!d.SetFeature(new byte[] { 0x88, 0x00, 0xDD, 0x01, 0x00, 0x01, 0x00, 0x02, 0x00,
                                       kBatteryFeatureLo, kBatteryFeatureHi }))
            return false;

        long end = Environment.TickCount64 + 800;
        while (end - Environment.TickCount64 > 0)
        {
            int left = (int)(end - Environment.TickCount64);
            byte[]? r = d.Read(left);
            if (r == null || r.Length < 16) return false;
            // 只接受发给设备自身的“get device info”应答。
            if (r[0] != 0x86 || r[1] != 0x00 || r[2] != 0xDD || r[3] != 0x01 || r[4] != 0x00 || r[5] != 0x01)
                continue;
            if ((r[10] & 0x80) != 0) return false;  // 错误状态（bit 15）
            if (r[11] != kBatteryFeatureLo || r[12] != kBatteryFeatureHi) continue;
            if (r[13] == 0 && r[14] == 0) continue;  // 空 feature 值
            info = r[15];
            return (info & 0x7F) <= 100;
        }
        return false;
    }

    // HIDV1 耳机：GET 68（无线链路）+ GET 49（电量百分比），每条仅一个负载字节。
    private readonly record struct Hidv1Model(ushort Pid, int Iface, ushort Page, string Name);

    private static readonly Hidv1Model[] kHidv1Models =
    {
        new(0x206B, 3, 0x0001, "JBL Quantum 350 Wireless"),
        new(0x205C, 5, 0,      "JBL Quantum 610 Wireless"),
        new(0x2115, 5, 0x0001, "JBL Quantum 360 Wireless"),
        new(0x2069, 5, 0,      "JBL Quantum 810 Wireless"),  // 接口 5 集合为 FF13:0001
        new(0x2088, 5, 0,      "JBL Quantum 910 Wireless"),  // FF13:0001 接口 5，issue #4222 实测
        // Quantum 800 (203E)：QuantumENGINE 的 Q800 HIDV1 在接口 5、FF00:0001 上使用相同的
        // GET 68 / GET 49（用户硬件实测）。无充电状态。
        new(0x203E, 5, 0,      "JBL Quantum 800"),
    };

    private static bool Get(HidDev d, byte id, out byte v)
    {
        v = 0;
        if (d.GetFeatureByte(id, out v)) return true;
        byte[]? r = d.GetFeature(id);
        if (r == null || r.Length < 2 || r[0] != id) return false;
        v = r[1];
        return true;
    }

    private static void PollHidv1(PollContext ctx)
    {
        foreach (var m in kHidv1Models)
        {
            if (ctx.IsClaimed(kVid, m.Pid)) continue;
            foreach (var c in ctx.Find(kVid, m.Pid, c =>
                         c.Iface == m.Iface && c.FeatLen >= 2 &&
                         (m.Page == 0 || (c.UsagePage == m.Page && c.Usage == 0))))
            {
                using var d = HidDev.OpenReadOnly(c);
                if (d == null) continue;
                byte linked = 0, percent = 0;
                // Quantum 800 声明 64 字节特性报告：退回全长度 GET。
                if (!Get(d, 0x68, out linked) || linked != 1 ||
                    !Get(d, 0x49, out percent) || percent > 100)
                    continue;
                var s = new DeviceStatus
                {
                    Key = "jbl:" + BatteryUtil.Hex4(m.Pid),
                    Name = m.Name,
                    Kind = DeviceKind.Headset,
                    Via = "2.4 GHz receiver",
                    Percent = percent,
                };
                ctx.Add(s, kVid, m.Pid);
                break;
            }
        }
    }

    public static void Poll(PollContext ctx)
    {
        PollHidv1(ctx);
        foreach (var m in kModels)
        {
            if (ctx.IsClaimed(kVid, m.Pid)) continue;
            foreach (var c in ctx.Find(kVid, m.Pid, c =>
                         c.UsagePage == 0xFF12 && c.FeatLen >= 11 && c.InLen >= 16))
            {
                using var d = HidDev.Open(c);
                if (d == null) continue;
                byte info = 0;
                if (!GetBattery(d, out info)) continue;
                var s = new DeviceStatus
                {
                    Key = "jbl:" + BatteryUtil.Hex4(m.Pid),
                    Name = m.Name,
                    Kind = DeviceKind.Headset,
                    Via = m.Dongle ? "2.4 GHz receiver" : "USB cable",
                    Percent = info & 0x7F,
                    Charging = (info & 0x80) != 0,
                };
                ctx.Add(s, kVid, m.Pid);
                break;
            }
        }
    }
}
