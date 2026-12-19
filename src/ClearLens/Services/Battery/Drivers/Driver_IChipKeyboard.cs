namespace ClearLens.Services.Battery;

// I-CHIP 键盘接收器（056D:C077），协议与 Yunzii B87 / MageGee Light87 接收器同源。
// 出处：BatteryHub ichip_keyboard.cpp；参考 github.com/jordan-lee-code/yunzii-applet battery_reader.py。
// 接收器缓存键盘最后上报的电量：请求报告号 0x0A / 命令 0x05，64 字节帧，电量在偏移 14，电压在偏移 15（×100 mV）。

/// <summary>I-CHIP 2.4 GHz 键盘接收器（056D:C077）。来源：BatteryHub ichip_keyboard.cpp。</summary>
public static class Driver_IChipKeyboard
{
    private const ushort kVid = 0x056D;
    private const ushort kPid = 0xC077;
    private const byte kReportId = 0x0A;
    private const byte kBatteryCommand = 0x05;
    private const int kReportLength = 64;
    private const int kBatteryOffset = 14;
    private const int kVoltageOffset = 15;
    private const int kReplyTimeoutMs = 500;

    private static string DisplayName(HidCollection c)
    {
        string name = BatteryUtil.HidProduct(c);
        string lower = name.ToLowerInvariant();
        if (name.Length == 0 || lower.Contains("receiver", StringComparison.Ordinal))
            return "I-CHIP wireless keyboard";
        return name;
    }

    private static bool ReadBattery(HidCollection c, out int percent, out int millivolts)
    {
        percent = -1;
        millivolts = 0;
        using var d = HidDev.Open(c);
        if (d == null) return false;
        d.Flush();

        byte[] request = new byte[kReportLength];
        request[0] = kReportId;
        request[1] = kBatteryCommand;
        if (!d.Write(request)) return false;

        long deadline = Environment.TickCount64 + kReplyTimeoutMs;
        while (deadline - Environment.TickCount64 > 0)
        {
            int remaining = (int)(deadline - Environment.TickCount64);
            var reply = d.Read(remaining);
            if (reply == null) return false;
            if (reply.Length <= kVoltageOffset || reply[0] != kReportId || reply[1] != kBatteryCommand)
                continue;
            if (reply[kBatteryOffset] < 1 || reply[kBatteryOffset] > 100)
                continue;

            percent = reply[kBatteryOffset];
            millivolts = reply[kVoltageOffset] * 100;
            return true;
        }
        return false;
    }

    public static void Poll(PollContext ctx)
    {
        if (ctx.IsClaimed(kVid, kPid)) return;
        foreach (var c in ctx.Find(kVid, kPid, c => c.Iface == 1 && c.UsagePage == 0xFF00 && c.Usage == 0x0001 &&
            c.InLen == kReportLength && c.OutLen == kReportLength && c.FeatLen == 0))
        {
            if (!ReadBattery(c, out int percent, out int millivolts)) continue;
            var s = new DeviceStatus
            {
                Key = "ichip:056D:C077",
                Name = DisplayName(c),
                Kind = DeviceKind.Keyboard,
                Via = "2.4 GHz receiver",
                Percent = percent,
                Millivolts = millivolts,
            };
            ctx.Add(s, kVid, kPid);
            break;
        }
    }
}
