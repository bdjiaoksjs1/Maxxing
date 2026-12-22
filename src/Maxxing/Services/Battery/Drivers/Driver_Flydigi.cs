using System;
using System.Collections.Generic;

namespace Maxxing.Services.Battery;

/// <summary>
/// Flydigi Vader 5 Pro（37D7:2401）、Apex 5（37D7:2501）、Apex 6 / Apex 6 Pro（37D7:2502），
/// 厂商集合 FFA0:0001。只发架构/信息查询，不做控制器接管或配置写入。
/// 协议出处：SDL SDL_hidapi_flydigi.c；HeyOkay/HaloBattery issue #191（Windows 硬件抓包）。
/// </summary>
public static class Driver_Flydigi
{
    private const ushort kVid = 0x37D7;

    private sealed class Model
    {
        public ushort Pid;
        public byte ReportId;                    // 命令输出报告号（0 = 无编号）
        public byte[] Ids = new byte[6];         // 信息应答 data[5] 接受的型号 ID，0 = 未用
        public string Name = "";
        public int Step = 20;                    // 每档电量百分比
        public int MaxLevel = 5;                 // 最高档位
    }

    // Vader 5 Pro 用无编号输出报告；Apex 5 用报告号 03（SDL FLYDIGI_V2_CMD_REPORT_ID）。
    private static readonly Model[] kModels =
    {
        new() { Pid = 0x2401, ReportId = 0x00, Ids = new byte[] { 130, 0, 0, 0, 0, 0 }, Name = "Flydigi Vader 5 Pro" },
        new() { Pid = 0x2501, ReportId = 0x03, Ids = new byte[] { 128, 129, 133, 134, 135, 0 }, Name = "Flydigi Apex 5" },
        // Apex 6 / Apex 6 Pro（2502；型号 ID 149、150、152 Phantom Blade Zero）：无编号输出报告，
        // 档位 0..10，每档 10%（SDL USB_PRODUCT_FLYDIGI_V2_APEX6）。
        new() { Pid = 0x2502, ReportId = 0x00, Ids = new byte[] { 149, 150, 152, 0, 0, 0 }, Name = "Flydigi Apex 6", Step = 10, MaxLevel = 10 },
    };

    private static bool Reply(HidDev d, byte command, out byte[] reply)
    {
        reply = Array.Empty<byte>();
        long end = Environment.TickCount64 + 800;
        while (Environment.TickCount64 < end)
        {
            int remaining = (int)(end - Environment.TickCount64);
            if (remaining <= 0) return false;
            var r = d.Read(remaining);
            if (r == null) return false;
            reply = r;
            // HidDev 去掉了无编号报告 ID；部分固件仍保留编号输入 ID。
            if (reply.Length >= 4 && reply[0] == 0x04 && reply[1] == 0x5A && reply[2] == 0xA5)
                reply = reply[1..];
            if (reply.Length >= 5 && reply[0] == 0x5A && reply[1] == 0xA5 && reply[2] == command)
                return true;
        }
        return false;
    }

    private static bool KnownId(Model m, byte id)
    {
        foreach (byte k in m.Ids)
            if (k != 0 && k == id) return true;
        return false;
    }

    private static void PollModel(PollContext ctx, Model m)
    {
        if (ctx.IsClaimed(kVid, m.Pid)) return;
        foreach (var c in ctx.Find(kVid, m.Pid, cc =>
                     cc.UsagePage == 0xFFA0 && cc.Usage == 1 && cc.InLen >= 12 && cc.OutLen >= 6))
        {
            using var d = HidDev.Open(c);
            if (d == null) continue;
            d.Flush();
            byte[] r;
            if (!d.Write(new byte[] { m.ReportId, 0x5A, 0xA5, 0x07, 0, 0 })) continue;
            bool modern = Reply(d, 0x07, out r) && r[3] == 1 && r[4] == 0;
            if (!d.Write(new byte[] { m.ReportId, 0x5A, 0xA5, 0x01, 2, 0 }) || !Reply(d, 0x01, out r)) continue;
            if (r.Length < 12 || !KnownId(m, r[5])) continue; // 确认型号身份
            int level = r[11] & 0x0F;
            int state = r[11] >> 4;
            if (state > 2 || level > m.MaxLevel) continue;
            int connection = r[6];
            if (modern ? (connection > 1) : (connection != 1 && connection != 2)) continue;

            var s = new DeviceStatus
            {
                Key = ctx.StableKey("flydigi:" + BatteryUtil.Hex4(m.Pid)),
                Name = m.Pid == 0x2502 && r[5] != 149 ? "Flydigi Apex 6 Pro" : m.Name,
                Kind = DeviceKind.Gamepad,
                Via = connection == (modern ? 1 : 2) ? "2.4 GHz receiver" : "USB cable",
                Percent = state == 2 ? 100 : level * m.Step,
                Full = state == 2,
                Charging = state == 1,
            };
            ctx.Add(s, kVid, m.Pid);
        }
    }

    public static void Poll(PollContext ctx)
    {
        try
        {
            foreach (var m in kModels) PollModel(ctx, m);
        }
        catch
        {
            // 安静失败：设备不应答的命令可能超时，异常不外抛。
        }
    }
}
