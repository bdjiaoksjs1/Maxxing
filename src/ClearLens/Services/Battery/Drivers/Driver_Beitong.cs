using System;
using System.Collections.Generic;

namespace ClearLens.Services.Battery;

/// <summary>
/// BEITONG（北通/ Betop）KP20 / BTP-KP20（20BC:5128）、KP40D / BTP-KP40D（20BC:515C）、
/// KP70A（20BC:5130，明文无加密），2.4 GHz 接收器，XInput 模式。
/// XInput 把接收器上报为有线手柄，电量从厂商集合（page 00FF、usage 0003、64 字节、报告号 02）
/// 读取，与 BEITONG iControl 主页显示电量时发的“获取基础信息”请求一致。
/// KP20/KP40D 双向报文在报告号之后用固定半字节密码加密；KP70 为明文。
/// 协议要点：依据公开协议资料与 BTP-KP20 接收器抓包整理；
/// KP40D 接收器未经真机测试。
/// </summary>
public static class Driver_Beitong
{
    private const ushort kVid = 0x20BC;
    private const byte kReportId = 0x02;
    private const byte kGetBaseInfo = 0x15; // 命令 5（状态），子命令 1（基础信息）

    private static readonly byte[] kNibble = { 0x0, 0xA, 0x6, 0xF, 0x1, 0xC, 0x2, 0x9, 0xE, 0x3, 0x7, 0xD, 0x4, 0xB, 0x5, 0x8 };

    private const ushort kKp20Dongle = 0x5128;
    private const ushort kKp40dDongle = 0x515C;
    private const ushort kKp70Dongle = 0x5130;

    private static byte Enc(byte x) => (byte)((kNibble[x >> 4] << 4) | ((x & 0x0F) ^ 0x08));

    private static byte Dec(byte x)
    {
        byte hi = 0;
        for (byte i = 0; i < 16; i++)
            if (kNibble[i] == (x >> 4)) hi = i;
        return (byte)((hi << 4) | ((x & 0x0F) ^ 0x08));
    }

    private static string? ReceiverName(ushort pid)
    {
        switch (pid)
        {
            case kKp20Dongle: return "BEITONG KP20";
            case kKp40dDongle: return "BEITONG KP40D";
            case kKp70Dongle: return "BEITONG KP70";
            default: return null;
        }
    }

    public static void Poll(PollContext ctx)
    {
        try
        {
            foreach (var (vid, pid) in ctx.Products(kVid))
            {
                string? name = ReceiverName(pid);
                if (name == null) continue;
                foreach (var c in ctx.Find(vid, pid, cc =>
                             cc.UsagePage == 0x00FF && cc.Usage == 0x0003 && cc.OutLen >= 3 && cc.InLen >= 5))
                {
                    using var d = HidDev.Open(c);
                    if (d == null) continue;
                    bool plain = pid == kKp70Dongle;
                    byte Dec_(byte x) => plain ? x : Dec(x);

                    d.Flush();
                    if (!d.Write(new byte[] { kReportId, plain ? kGetBaseInfo : Enc(kGetBaseInfo) })) continue;
                    byte[] r = Array.Empty<byte>();
                    bool found = false;
                    long end = Environment.TickCount64 + 800;
                    while (!found && end - Environment.TickCount64 > 0)
                    {
                        var rr = d.Read(200);
                        if (rr == null || rr.Length < 5) continue;
                        r = rr;
                        bool notEcho = true;
                        if (plain)
                        {
                            notEcho = false;
                            for (int i = 2; i < r.Length; i++)
                                if (r[i] != 0) { notEcho = true; break; }
                        }
                        found = r[0] == kReportId && Dec_(r[1]) == kGetBaseInfo && notEcho;
                    }
                    if (!found) continue;

                    byte level = Dec_(r[2]);
                    if (level > 100) continue;
                    var s = new DeviceStatus
                    {
                        Key = "beitong:" + BatteryUtil.Hex4(pid),
                        Name = name,
                        Kind = DeviceKind.Gamepad,
                        Via = "2.4 GHz receiver",
                        Percent = level,
                    };
                    byte charge = Dec_(r[4]);
                    if (pid == kKp40dDongle || plain) charge &= 0x0F; // kp40d.js 把状态掩码到低半字节
                    s.Charging = charge == 1;
                    ctx.Add(s, vid, pid);
                    break;
                }
            }
        }
        catch
        {
            // 安静失败：设备不应答的命令可能超时，异常不外抛。
        }
    }
}
