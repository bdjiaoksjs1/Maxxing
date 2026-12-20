using ClearLens.Services.Battery;

namespace ClearLens.Services.Battery;

// MOONDROP GM01 Pro 无线耳机（35D8:0133，WalkPlay 芯片）。
// 2.4G 接收器：consumer-control 集合，64 字节输入/输出报告，报告号 4B。
// 命令 [4B][dir][cmd][len][data...]，dir 80=读、01=写；这里只发读。
//   [4B][80][27][00] -> [4B][80][27][06][00][00][00][00][link][percent]
//     [8] link：耳机开机并配对时为 01；[9] percent：与 Moondrop Link 匹配的电量档。
//   [4B][80][31][00] -> [4B][80][31][01][link]：由接收器自身应答；01 已连耳机，00 切到 USB 线。
// USB 线直连：同一 35D8:0133，但接口 3 只有单个 consumer-control 集合、无控制通道，读不到档位；
// 插线即充电，保留上次读数并置灰；此时 2.4G 链路断开。
// 帧格式参考 公开资料。

/// <summary>MOONDROP GM01 Pro（35D8:0133，WalkPlay 2.4G 接收器 / USB 线）。</summary>
public static class Driver_Moondrop
{
    private const ushort KVid = 0x35D8;
    private const ushort KGm01Pro = 0x0133;
    private const byte KReport = 0x4B, KRead = 0x80, KCmdBattery = 0x27, KCmdLink = 0x31;
    private const int KQueryTimeoutMs = 400;

    // 发一条 `cmd` 读请求并等对应应答（[4B][80][cmd][len]...）。
    private static bool Query(HidDev d, byte cmd, byte payloadLen, out byte[] reply)
    {
        d.Flush();
        if (!d.Write(new[] { KReport, KRead, cmd, (byte)0x00 }))
        {
            reply = Array.Empty<byte>();
            return false;
        }
        long end = Environment.TickCount64 + KQueryTimeoutMs;
        while (true)
        {
            long left = end - Environment.TickCount64;
            if (left <= 0)
            {
                reply = Array.Empty<byte>();
                return false;
            }
            var r = d.Read((int)left);
            if (r == null)
            {
                reply = Array.Empty<byte>();
                return false;
            }
            reply = r;
            if (r.Length >= 4 + payloadLen && r[0] == KReport && r[1] == KRead && r[2] == cmd &&
                r[3] >= payloadLen && r.Length >= 4 + r[3])
                return true;
        }
    }

    // 只有当接口存在多个顶层集合时，Windows 才会在路径里加 &colNN。
    private static bool IsSingleCollection(HidCollection c) =>
        !c.Path.Contains("&col", StringComparison.OrdinalIgnoreCase);

    private static bool IsConsumerControl(HidCollection c) => c.UsagePage == 0x000C && c.Usage == 0x0001;

    private static bool CanCarryWalkPlay(HidCollection c) => c.OutLen >= 4 && c.InLen >= 10;

    public static void Poll(PollContext ctx)
    {
        if (ctx.IsClaimed(KVid, KGm01Pro)) return;
        var s = new DeviceStatus
        {
            Key = "moondrop:" + BatteryUtil.Hex4(KGm01Pro),
            Name = "MOONDROP GM01 Pro",
            Kind = DeviceKind.Headset,
            GraceSec = 1800,
        };

        bool found = false;        // 见到 GM01 Pro（接收器或插线）
        bool dongleUnlinked = false;
        bool onCable = false;
        foreach (var c in ctx.Find(KVid, KGm01Pro, IsConsumerControl))
        {
            if (!CanCarryWalkPlay(c))
            {
                onCable |= c.Iface == 3 && IsSingleCollection(c);
                continue;
            }
            found = true;
            using var d = HidDev.Open(c);
            if (d == null) continue;
            if (!d.HasInputOutputReport(KReport)) continue;

            if (Query(d, KCmdLink, 1, out var linkReply) && linkReply[4] == 0)
            {
                dongleUnlinked = true;
                continue;
            }
            if (Query(d, KCmdBattery, 6, out var batteryReply) && batteryReply[8] != 0 && batteryReply[9] <= 100)
            {
                s.Via = "2.4 GHz receiver";
                s.Percent = batteryReply[9];
                ctx.Add(s, KVid, KGm01Pro);
                return;
            }
        }

        if (onCable)
        {
            s.Via = "USB cable";
            s.Charging = true; // 插线读不到档位；应用保留上次读数并置灰
            ctx.Add(s, KVid, KGm01Pro);
        }
        else if (dongleUnlinked)
        {
            s.Via = "2.4 GHz receiver";
            s.Connected = false; // 耳机关机或超出范围
            ctx.Add(s, KVid, KGm01Pro);
        }
        else if (found)
        {
            ctx.Claim(KVid, KGm01Pro); // 无应答：应用保留上次值（graceSec）
        }
    }
}
