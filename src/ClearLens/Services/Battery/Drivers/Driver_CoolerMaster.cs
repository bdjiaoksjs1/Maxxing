namespace ClearLens.Services.Battery;

// Cooler Master 无线鼠标（VID 2516）：MM712（有线 0169）和 MM731（有线 0167），共用同一个
// "Cooler Master Mice Dongle"（01B7）。厂商接口 3，usage page FF0A，无报告号；
// 接收器上 32 字节报告，有线 64 字节报告。
//   请求：[46][81][00] -> 状态应答 [47][81][model] ... [10] 百分比，[11] 充电（0 = 否），
//          [12] 链路（0 有线，1 接收器）。电量变化时鼠标也会主动上报。
//   [2] 在共用接收器上区分型号：50 = MM712；70 见于 MM731 状态应答。
//   休眠或关机的鼠标不应答；保留上一次读数（graceSec）。
// MM712 已在硬件上验证（2516:01B7）。MM731 同协议族（见 MM731-Controller），电量字节与型号字节未验证。
// 协议：github.com/syntactic-spice/coolermaster-usb-protocol (docs/PROTOCOL.md) 与
// github.com/riVFerd/MM731-Controller。

/// <summary>Cooler Master 无线鼠标（2516）。来源：BatteryHub coolermaster.cpp。</summary>
public static class Driver_CoolerMaster
{
    private const ushort kDongle = 0x01B7;
    private const ushort kMM712Cable = 0x0169;
    private const ushort kMM731Cable = 0x0167;

    private static string ModelName(ushort pid, byte model)
    {
        if (pid == kMM712Cable || (pid == kDongle && model == 0x50)) return "Cooler Master MM712";
        if (pid == kMM731Cable || (pid == kDongle && model == 0x70)) return "Cooler Master MM731";
        return "Cooler Master wireless mouse";
    }

    // 发状态请求并等待 47 81 应答。
    private static bool QueryStatus(HidDev d, out byte[] r)
    {
        d.Flush();
        if (!d.Write(new byte[] { 0x00, 0x46, 0x81, 0x00 })) { r = Array.Empty<byte>(); return false; }
        long end = Environment.TickCount64 + 500;
        while (true)
        {
            long left = end - Environment.TickCount64;
            var rr = d.Read((int)left);
            if (left <= 0 || rr == null || rr.Length < 13) { r = Array.Empty<byte>(); return false; }
            r = rr;
            if (r[0] == 0x47 && r[1] == 0x81) return true;
        }
    }

    public static void Poll(PollContext ctx)
    {
        foreach (var (vid, pid) in ctx.Products(0x2516)) // 已排序：有线 ID 在接收器之前
        {
            if (pid != kDongle && pid != kMM712Cable && pid != kMM731Cable) continue;
            foreach (var c in ctx.Find(vid, pid, c => c.Iface == 3 && c.UsagePage == 0xFF0A))
            {
                using var d = HidDev.Open(c);
                if (d == null || !QueryStatus(d, out var r)) continue;
                var s = new DeviceStatus();
                s.Key = "coolermaster:" + BatteryUtil.Hex4(pid);
                s.Name = ModelName(pid, r[2]);
                s.Kind = DeviceKind.Mouse;
                s.Via = r[12] == 0 ? "USB cable" : "2.4 GHz receiver";
                if (r[10] >= 1 && r[10] <= 100) s.Percent = r[10];
                s.Charging = r[11] != 0;
                s.GraceSec = 1800;
                // 有线和接收器同时插着时鼠标出现两次；只保留一条。
                bool dup = false;
                foreach (var o in ctx.Out)
                {
                    if (o.Name != s.Name) continue;
                    dup = true;
                    o.Charging |= s.Charging;
                }
                if (dup) ctx.Claim(vid, pid);
                else ctx.Add(s, vid, pid);
                break;
            }
        }
    }
}
