namespace ClearLens.Services.Battery;

/// <summary>
/// Valve Steam Controller 电量输入报告。布局参考 Linux hid-steam 驱动。
/// 覆盖 VID 28DE：
///   1142  2015 接收器（legacy）
///   1302  USB 有线
///   1303  蓝牙
///   1304  2026 转接盒（puck），内部接收器；1305 内部接收器
/// </summary>
public static class Driver_SteamController
{
    private const ushort kVid = 0x28DE;

    private static string? Transport(ushort pid) => pid switch
    {
        0x1142 => "Wireless adapter",  // 2015 receiver
        0x1302 => "USB cable",
        0x1303 => "Bluetooth",
        0x1304 or 0x1305 => "Wireless adapter",  // 2026 puck / internal receiver
        _ => null
    };

    private static bool ReadSteamBattery(HidDev dev, bool legacy, bool puck, DeviceStatus status)
    {
        var report = Array.Empty<byte>();
        // 转接盒即使只接了更少的手柄也暴露四个槽位。
        bool receivedInput = false;
        long deadline = Environment.TickCount64 + 5000;
        while (Environment.TickCount64 < deadline)
        {
            // Windows 把输入报告编号到集合的最大长度。
            var frame = dev.Read(puck && !receivedInput ? 250 : 100);
            int size = frame == null ? -1 : frame.Length;
            if (size < 0 && puck && !receivedInput) return false;
            if (size > 0) receivedInput = true;
            if (size < 15) continue;
            report = frame!;

            if (legacy)
            {
                if (report[0] != 0x01 || report[1] != 0x00 || report[2] != 0x04 ||
                    report[3] != 11 || report[14] > 100)
                    continue;
                status.Percent = report[14];
            }
            else
            {
                if (report[0] != 0x43 || report[2] > 100) continue;
                status.Percent = report[2];
                status.Charging = report[1] == 2;
            }
            return true;
        }
        return false;
    }

    public static void Poll(PollContext ctx)
    {
        foreach (var c in ctx.Colls)
        {
            if (c.Vid != kVid || c.UsagePage != 0xFF00 || c.InLen < 15) continue;
            string? transport = Transport(c.Pid);
            if (transport == null) continue;

            bool puck = c.Pid == 0x1304;
            if (puck && c.Usage != 0x01) continue;  // skip the charging contacts collection

            using var dev = HidDev.Open(c);
            if (dev == null) continue;

            bool legacy = c.Pid == 0x1142;
            var status = new DeviceStatus();
            if (!ReadSteamBattery(dev, legacy, puck, status)) continue;

            uint hash = 2166136261;
            foreach (char ch in c.Path) { hash ^= ch; hash *= 16777619; }

            status.Key = "steam:" + BatteryUtil.Hex4(c.Pid) + ":" + hash;
            status.Name = BatteryUtil.HidProduct(c);
            if (legacy || puck || c.Pid == 0x1305 || status.Name.Length == 0) status.Name = "Steam Controller";
            status.Kind = DeviceKind.Gamepad;
            status.Via = transport;
            ctx.Add(status, c.Vid, c.Pid);
        }
    }
}
