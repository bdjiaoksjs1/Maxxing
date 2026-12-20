namespace ClearLens.Services.Battery;

// SteelSeries Arctis Nova Elite（基站 1038:2244），不依赖 SteelSeries GG。交换方式与
//  里的 Nova 7 / Nova Pro 家族不同，因此单列。参考 公开资料
// （公开资料 providers/steelseries_elite.py, MIT；电量与充电状态在
// 真机上对照 SteelSeries GG 确认），以及 elegos/Linux-Arctis-Manager、loteran/Arctis-Sound-Manager
// （nova_elite.yaml，来自 SteelSeries GG 的 USB 抓包）。
//   请求：发往接口 3 厂商集合（FFC0 优先）的 64 字节输出报告 01 B0 00 ...
//   直接应答 01 B0: [6] 耳机档位，[14] 电源（01 耳机关机，02 插着线），[15] 充电（02）
//   或推送帧 07 B7 <档位> <备用> <充电 02> 与 07 B5 <?> <蓝牙> <电源>，任一集合上都可能出现。
// 只发送状态请求。

/// <summary>SteelSeries Nova Elite / Nova Pro Omni 基站驱动。</summary>
public static class Driver_SteelSeriesElite
{
    private const ushort kVid = 0x1038;
    private const ushort kPidElite = 0x2244;

    private static int Rank(HidCollection c)
    {
        if (c.UsagePage == 0xFFC0) return 0;
        if (c.UsagePage >= 0xFF00) return 1;
        return 2;
    }

    private static void PollElite(PollContext ctx)
    {
        if (ctx.IsClaimed(kVid, kPidElite)) return;
        var colls = ctx.Find(kVid, kPidElite, c => c.Iface == 3 && (c.InLen > 0 || c.OutLen > 0));
        if (colls.Count == 0) return;
        // FFC0 优先，再排其它厂商页（基站把接口 3 拆成两个集合）；保持 Find 原顺序的稳定排序。
        for (int i = 1; i < colls.Count; i++)
        {
            int j = i;
            while (j > 0 && Rank(colls[j - 1]) > Rank(colls[j]))
            {
                (colls[j - 1], colls[j]) = (colls[j], colls[j - 1]);
                j--;
            }
        }

        var handles = new List<HidDev>();
        try
        {
            foreach (var c in colls)
            {
                var d = HidDev.Open(c);
                if (d != null)
                {
                    d.Flush();
                    handles.Add(d);
                }
            }

            bool sent = false;
            foreach (var d in handles)
            {
                if (d.Collection != null && d.Collection.UsagePage >= 0xFF00 && d.Collection.OutLen > 0)
                {
                    byte[] req = new byte[64];
                    req[0] = 0x01;
                    req[1] = 0xB0;
                    if (d.Write(req)) { sent = true; break; }  // 没有 01 报告号的集合会拒绝
                }
            }
            if (!sent) return;

            int level = -1, power = -1;
            bool charging = false;
            long end = Environment.TickCount64 + 1000;
            while (end - Environment.TickCount64 > 0 && (level < 0 || power < 0))
            {
                foreach (var d in handles)
                {
                    byte[]? r = d.Read(30);
                    if (r == null || r.Length < 5) continue;
                    if (r[0] == 0x01 && r[1] == 0xB0 && r.Length > 15)  // 直接应答
                    {
                        if (r[6] <= 100) level = r[6];
                        charging = r[15] == 0x02;
                        power = r[14];
                    }
                    else if (r[0] == 0x07 && r[1] == 0xB7 && r[2] <= 100)
                    {
                        level = r[2];
                        charging = r[4] == 0x02;
                    }
                    else if (r[0] == 0x07 && r[1] == 0xB5)
                    {
                        power = r[4];
                    }
                }
                if (power == 0x01) break;  // 耳机关机
            }
            if (power == 0x01 || level < 0) return;

            var s = new DeviceStatus
            {
                Key = "steelseries:2244",
                Name = "SteelSeries Arctis Nova Elite",
                Kind = DeviceKind.Headset,
                Via = "Base station",
                Percent = level,
                Charging = charging || power == 0x02,
            };
            ctx.Add(s, kVid, kPidElite);
        }
        finally
        {
            foreach (var d in handles) d.Dispose();
        }
    }

    // SteelSeries Arctis Nova Pro Omni（基站 1038:2290；2270 与它同列）：同样的 01 B0 状态块，
    // 解读不同：[6] 耳机档位（99 = 满），[14] 08 = 耳机已连接，[15] 01 = 关机，02 = 充电。
    // 来自 Linux-Arctis-Manager。此处未实测。
    private static void PollOmni(PollContext ctx)
    {
        foreach (ushort pid in new ushort[] { 0x2290, 0x2270 })
        {
            if (ctx.IsClaimed(kVid, pid)) continue;
            foreach (var c in ctx.Find(kVid, pid,
                c => c.UsagePage == 0xFFC0 && c.Usage == 0x0001 && c.OutLen > 0))
            {
                using var d = HidDev.Open(c);
                if (d == null) continue;
                d.Flush();
                byte[] req = new byte[64];
                req[0] = 0x01;
                req[1] = 0xB0;
                if (!d.Write(req)) continue;

                bool got = false;
                long end = Environment.TickCount64 + 1000;
                byte[] r = Array.Empty<byte>();
                for (;;)
                {
                    long left = end - Environment.TickCount64;
                    if (left <= 0) break;
                    byte[]? gotR = d.Read((int)left);
                    if (gotR == null) break;
                    r = gotR;
                    if (r.Length >= 17 && r[0] == 0x01 && r[1] == 0xB0) { got = true; break; }
                }
                if (!got) continue;

                var s = new DeviceStatus
                {
                    Key = "steelseries:" + BatteryUtil.Hex4(pid),
                    Name = "SteelSeries Arctis Nova Pro Omni",
                    Kind = DeviceKind.Headset,
                    Via = "Base station",
                    Connected = r[14] == 0x08 && r[15] != 0x01,
                    Charging = r[15] == 0x02,
                };
                if (s.Connected) s.Percent = r[6] >= 99 ? 100 : r[6];
                ctx.Add(s, kVid, pid);
                break;
            }
        }
    }

    /// <summary>轮询入口：先 Nova Elite，再 Nova Pro Omni。</summary>
    public static void Poll(PollContext ctx)
    {
        try { PollElite(ctx); } catch { /* 安静失败 */ }
        try { PollOmni(ctx); } catch { /* 安静失败 */ }
    }
}
