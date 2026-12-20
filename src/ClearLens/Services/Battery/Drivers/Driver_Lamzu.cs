namespace ClearLens.Services.Battery;

// LAMZU 无线鼠标（自有 VID 373E / 37B0）：Maya X、Maya、Tachi、Inca、Paro、Thorn、
// Atlantis Mini/OG Champion、Orcus 等。Compx 3554 上的 Atlantis 走 Kysona 驱动，不在此处。
// 协议来自 LAMZU Aurora 网页驱动（lamzu.net，"IsNewProtocol" 型号）：
//   SET_FEATURE 报告 0，64 字节：[00][00][02][02][00][83][00..]
//   ~100ms 后 GET_FEATURE 报告 0：[A1]..[02]..[83][充电][百分比]（网页驱动接受带不带报告号
//   两种应答，这里也照做）。charging 1 = 插线；百分比 0 = 鼠标未链接到接收器。
// 型号 id 来自 lamzu.net/Config/env-models.json；多个新型号共用一个接收器 id，这类接收器用通用名。

public static class Driver_Lamzu
{
    private readonly record struct Model(ushort Vid, ushort P1, ushort P2, ushort P3, string Name);

    private static readonly Model[] kModels =
    {
        new(0x373E, 0x001C, 0x001D, 0x001E, "LAMZU Maya X"),
        new(0x373E, 0x0016, 0, 0, "LAMZU Maya X V2"),
        new(0x37B0, 0x001F, 0, 0, "LAMZU Maya X V2"),
        new(0x37B0, 0x0005, 0x000B, 0x000C, "LAMZU Tachi"),
        new(0x37B0, 0x001C, 0x001E, 0, "LAMZU Tachi Lite"),
        new(0x37B0, 0x0009, 0x000F, 0x0010, "LAMZU Inca"),
        new(0x37B0, 0x0011, 0x0013, 0x0015, "LAMZU Maya"),
        new(0x37B0, 0x0007, 0x000D, 0x000E, "LAMZU Paro"),
        new(0x37B0, 0x0017, 0x0019, 0x001B, "LAMZU Thorn"),
        new(0x37B0, 0x0021, 0x0003, 0x0023, "LAMZU Thorn V2"),
        new(0x37B0, 0x0030, 0x0032, 0x0040, "LAMZU Thorn V2"),
        new(0x37B0, 0x0025, 0x0027, 0, "LAMZU Atlantis OG Champion"),
        new(0x37B0, 0x0028, 0x002B, 0x002A, "LAMZU Atlantis Mini"),
        new(0x37B0, 0x003E, 0x003F, 0, "LAMZU Atlantis Mini"),
        new(0x37B0, 0x002C, 0x0052, 0, "LAMZU Maya M"),
        new(0x37B0, 0x003A, 0x003B, 0x0044, "LAMZU Maya X"),
        new(0x37B0, 0x003C, 0x0050, 0, "LAMZU Maya"),
        new(0x37B0, 0x0042, 0x0056, 0, "LAMZU Orcus"),
        new(0x37B0, 0x0046, 0x0054, 0, "LAMZU Mini"),
    };

    private static string? ModelName(ushort vid, ushort pid)
    {
        foreach (var m in kModels)
        {
            if (m.Vid != vid) continue;
            if (m.P1 != 0 && m.P1 == pid) return m.Name;
            if (m.P2 != 0 && m.P2 == pid) return m.Name;
            if (m.P3 != 0 && m.P3 == pid) return m.Name;
        }
        return null;
    }

    // 有线产品 id：鼠标本体插在 USB 线上。
    private static bool IsCable(ushort vid, ushort pid)
    {
        if (vid == 0x373E) return pid == 0x001C;
        switch (pid)
        {
            case 0x0005: case 0x0007: case 0x0009: case 0x0011: case 0x0017: case 0x001C: case 0x001F: case 0x0021:
            case 0x0025: case 0x0028: case 0x002C: case 0x0030: case 0x0034: case 0x0038: case 0x003A: case 0x003C:
            case 0x003E: case 0x0040: case 0x0042: case 0x0044: case 0x0046: case 0x0050: case 0x0052: case 0x0056:
                return true;
            default:
                return false;
        }
    }

    private static bool DriverCoreRead(HidDev d, ref int percent, ref bool charging)
    {
        byte[] req = new byte[65];  // [0] = 报告号 0
        req[3] = 0x02;
        req[4] = 0x02;
        req[6] = 0x83;
        if (!d.SetFeature(req)) return false;
        Thread.Sleep(100);
        byte[]? r = d.GetFeature(0x00);
        if (r == null || r.Length < 10) return false;
        int chg, pct;
        if (r[1] == 0xA1 && r[4] == 0x02 && r[6] == 0x83) { chg = r[7]; pct = r[8]; }
        else if (r[0] == 0xA1 && r[3] == 0x02 && r[5] == 0x83) { chg = r[6]; pct = r[7]; }
        else return false;
        if (pct > 100) return false;
        percent = pct;
        charging = chg == 1;
        return true;
    }

    public static void Poll(PollContext ctx)
    {
        foreach (ushort vendor in new[] { (ushort)0x373E, (ushort)0x37B0 })
        {
            foreach (var (vid, pid) in ctx.Products(vendor))
            {
                foreach (var c in ctx.Find(vid, pid, c => c.FeatLen == 65))
                {
                    using var d = HidDev.OpenFeatureOnly(c);
                    if (d == null) continue;
                    int pct = 0;
                    bool charging = false;
                    if (!DriverCoreRead(d, ref pct, ref charging)) continue;
                    var s = new DeviceStatus
                    {
                        Key = "lamzu:" + BatteryUtil.Hex4(vid) + ":" + BatteryUtil.Hex4(pid),
                        Name = ModelName(vid, pid) ?? "LAMZU wireless mouse",
                        Kind = DeviceKind.Mouse,
                        Via = IsCable(vid, pid) ? "USB cable" : "2.4 GHz receiver",
                    };
                    s.Connected = pct > 0 || IsCable(vid, pid);  // 接收器报 0 = 鼠标关机或超出范围
                    if (pct > 0) s.Percent = pct;
                    s.Charging = charging;
                    ctx.Add(s, vid, pid);
                    break;
                }
            }
        }
    }
}
