namespace ClearLens.Services.Battery;

// ROCCAT Syn Max Air 耳机（1E7D:3A3F）2.4 GHz 接收器，是 Turtle Beach "Stellar Wireless" 平台
// 以 ROCCAT 品牌销售（Stealth 600 / 700 Gen 2 系列用同一接收器布局）。协议由 USBPcap 抓 ROCCAT Swarm
// （固件 1.08）得到。
//   接收器厂商集合 FF00:0001（接口 0），64 字节无编号输入/输出报告，把请求转发给耳机，与 Swarm 每 6 s 发的相同：
//     请求  8A 07 06 01
//     应答  8A 83 06 02 LL 00 V1 V1 V2 V2 CC
//              LL     粗档位 0..5（Swarm 显示值；充电时为 6）
//              V1 V1 电芯电压 mV，小端，20 mV 分辨率（50 0F = 3920 mV）
//              V2 V2 第二路（滤波后）电压
//              CC     01 = 充电 / 在充电座上
//   字节 0 是耳机回显的标签，借此把应答与耳机在同一集合主动推送的 E0..E6 事件报告（麦臂、滚轮）区分开。
//   1.5 s 内无应答：耳机关机或休眠，接收器仍枚举在线。
// 百分比来自单机满放电（典型负载：音频 + RGB）测得的电压曲线：4080 mV 到 3660 mV 用 14.5 h，总计约 16 h，
// 与厂商标称一致。充电时端电压几分钟内跳 200-300 mV，参考意义不大，所以充电时只显示设备自身档位。
// 不改动耳机任何状态；请求只读。

/// <summary>ROCCAT 耳机 / 鼠标驱动（1E7D：Syn Max Air 3A3F、Kone Pro Air 2C8E/2C92、Kone XP Air 2CB2/2CB6）。</summary>
public static class Driver_Roccat
{
    private const ushort kVid = 0x1E7D;
    private const ushort kSynMaxAir = 0x3A3F;

    // 负载下放电：电压 mV -> 百分比，真机测得。
    private readonly record struct Point(int Mv, int Pct);

    private static readonly Point[] kDischarge =
    {
        new(4080, 100), new(4040, 97), new(4000, 92), new(3960, 86), new(3920, 78), new(3900, 74),
        new(3880, 70),  new(3840, 66), new(3820, 63), new(3800, 60), new(3780, 53), new(3760, 45),
        new(3740, 34),  new(3720, 26), new(3700, 20), new(3680, 15), new(3660, 11), new(3640, 7),
        new(3600, 3),   new(3500, 0),
    };

    // Kone XP Air 协议常量：30 字节特征报告 06，FF03:FF00（接口 2）。
    private const byte kXpReportId = 0x06;
    private const byte kXpCmdBattery = 0x44;
    private const byte kXpOpRead = 0x07;
    private const byte kXpStatusOk = 0x08;

    private static int RoccatSynPercentFromMillivolts(int mv)
    {
        int n = kDischarge.Length;
        if (mv >= kDischarge[0].Mv) return kDischarge[0].Pct;
        if (mv <= kDischarge[n - 1].Mv) return kDischarge[n - 1].Pct;
        for (int i = 0; i + 1 < n; i++)
        {
            Point a = kDischarge[i];
            Point b = kDischarge[i + 1];
            if (mv <= a.Mv && mv >= b.Mv)
                return b.Pct + (mv - b.Mv) * (a.Pct - b.Pct) / (a.Mv - b.Mv);
        }
        return 0;
    }

    // 解码 8A 83 06 02 ... 状态应答（hidapi 风格缓冲，r[0] == 0x8A）。不是该应答时返回 false。
    private static bool RoccatSynDecode(byte[] r, DeviceStatus s)
    {
        if (r.Length < 10 || r[0] != 0x8A || r[1] != 0x83 || r[2] != 0x06) return false;
        int level = r[4];
        int mv = r[6] | (r[7] << 8);
        bool charging = r.Length > 10 && r[10] == 0x01;
        s.Kind = DeviceKind.Headset;
        s.Millivolts = mv;
        s.Charging = charging;
        s.Connected = true;
        string detail = mv + " mV, level " + (level < 5 ? level : 5) + "/5";
        if (charging)
        {
            // 充电时端电压参考意义有限：显示设备自身粗档位。
            s.Percent = -1;
            s.Full = mv >= 4180;
            s.LevelText = s.Full ? "Full" : "Charging";
            s.Detail = detail;
        }
        else
        {
            s.Percent = RoccatSynPercentFromMillivolts(mv);
            s.Detail = detail;
        }
        return true;
    }

    // 发状态请求并等待带本标签的应答，跳过耳机事件报告。
    private static bool Query(HidDev d, ref byte[]? reply)
    {
        d.Flush();
        if (!d.Write(new byte[] { 0x00, 0x8A, 0x07, 0x06, 0x01 })) return false;
        long deadline = Environment.TickCount64 + 1500;
        for (;;)
        {
            long now = Environment.TickCount64;
            if (now >= deadline) return false;
            var r = d.Read((int)(deadline - now));
            if (r == null || r.Length <= 0) return false;
            if (r[0] == 0x8A) { reply = r; return true; }
        }
    }

    // ROCCAT Kone Pro Air：2.4 GHz 接收器（2C8E，厂商页 FF00）与鼠标数据线（2C92，接口 1 FF13），
    // 64 字节无编号帧。请求 90 0A；应答 90 0A 04 00 00 LL（档位 %），90 0A 03 .. = 休眠。
    // 请求出自 eruption（roccat_kone_pro_air.rs）与 OpenMouse mouse-protocol（docs/roccat-kone-pro-air-testing.md，
    // 抓包字节 5 与 Swarm 电量日志吻合）。未在本机验证。
    private static void PollKoneProAir(PollContext ctx)
    {
        (ushort Pid, ushort Page, int Iface, bool Cable)[] links =
        {
            (0x2C8E, 0xFF00, -1, false),
            (0x2C92, 0xFF13, 1, true),
        };
        foreach (var l in links)
        {
            if (ctx.IsClaimed(kVid, l.Pid)) continue;
            var colls = ctx.Find(kVid, l.Pid, c =>
                c.UsagePage == l.Page && (l.Iface < 0 || c.Iface == l.Iface) && c.InLen == 65 && c.OutLen == 65);
            if (colls.Count == 0) continue;
            using var d = HidDev.Open(colls[0]);
            if (d == null) continue;
            var s = new DeviceStatus
            {
                Key = "roccat:kone-pro-air",
                Name = "ROCCAT Kone Pro Air",
                Kind = DeviceKind.Mouse,
                Via = l.Cable ? "USB cable" : "2.4 GHz receiver",
                GraceSec = 1800,
                Connected = false,
            };
            d.Flush();
            if (d.Write(new byte[] { 0x00, 0x90, 0x0A }))
            {
                long end = Environment.TickCount64 + 600;
                for (;;)
                {
                    long left = end - Environment.TickCount64;
                    if (left <= 0) break;
                    var r = d.Read((int)left);
                    if (r == null) break;
                    if (r.Length >= 6 && r[0] == 0x90 && r[1] == 0x0A && r[2] == 0x04 && r[5] >= 1 && r[5] <= 100)
                    {
                        s.Percent = r[5];
                        s.Connected = true;
                        s.Charging = l.Cable;
                        break;
                    }
                }
            }
            if (!s.Connected && l.Cable) continue;
            // 数据线鼠标与旁边的接收器是一条目，显示为充电中。
            bool merged = false;
            for (int i = 0; i < ctx.Out.Count; i++)
            {
                var o = ctx.Out[i];
                if (o.Key == s.Key)
                {
                    if (s.Connected) ctx.Out[i] = s;
                    merged = true;
                }
            }
            if (merged) ctx.Claim(kVid, l.Pid);
            else ctx.Add(s, kVid, l.Pid);
        }
    }

    // Kone XP Air：数据线 1E7D:2CB2（target 0）与接收器 1E7D:2CB6（target 1），30 字节特征报告 06，
    // FF03:FF00（接口 2）。协议出自 konexp docs/PROTOCOL-XP-AIR.md，真机确认。接收器在 Swarm 链路检查跑过之前
    // 对每个请求都答 0c；Swarm 之后还会写 4e（"software active"），本驱动不发，因为它不是读操作。
    private static bool XpAirRead(HidDev d, byte target, byte cmd, byte op, ref byte[]? reply)
    {
        byte[] req = new byte[30];
        req[0] = kXpReportId;
        req[1] = target;
        req[2] = cmd;
        req[3] = op;
        req[4] = 0;  // 无请求载荷
        d.Flush();
        if (!d.SetFeature(req)) return false;
        Thread.Sleep(90);
        reply = d.GetFeature(kXpReportId);
        return reply != null && reply.Length >= 5 && reply[0] == kXpReportId;
    }

    // 链路检查：Swarm 打开序列的只读半边。target 0，命令 0，op 先 04 后 05，各自轮询到状态离开 00。
    // op 05 状态 08 且字节 13 = 01 表示鼠标已链接。
    private static bool XpAirLink(HidDev d)
    {
        bool linked = false;
        byte[]? reply = null;
        foreach (byte op in new[] { (byte)0x04, (byte)0x05 })
        {
            bool answered = false;
            for (int attempt = 0; attempt < 20; attempt++)
            {
                if (!XpAirRead(d, 0, 0x00, op, ref reply)) return false;
                if (reply![3] != 0) { answered = true; break; }
                Thread.Sleep(50);
            }
            if (!answered || reply![3] != kXpStatusOk) return false;
            if (op == 0x05) linked = reply.Length > 13 && reply[13] == 0x01;
        }
        return linked;
    }

    // 有效 0x44 电量应答时返回 true 并填档位。
    private static bool ParseXpAirBatteryReply(byte[]? reply, ref int percent, ref bool charging)
    {
        if (reply == null || reply.Length < 8) return false;
        if (reply[0] != kXpReportId) return false;
        if (reply[2] != kXpCmdBattery) return false;
        if (reply[3] != kXpStatusOk) return false;  // 00 忙，其余为错误
        byte wired = reply[6];
        byte level = reply[7];
        if (wired > 1) return false;
        if (level > 100) return false;
        percent = level;
        charging = wired == 0;
        return true;
    }

    private static void PollKoneXpAir(PollContext ctx)
    {
        (ushort Pid, byte Target, bool Cable)[] links =
        {
            (0x2CB2, 0, true),
            (0x2CB6, 1, false),
        };
        foreach (var l in links)
        {
            if (ctx.IsClaimed(kVid, l.Pid)) continue;
            var colls = ctx.Find(kVid, l.Pid, c =>
                c.Iface == 2 && c.UsagePage == 0xFF03 && c.Usage == 0xFF00 && c.FeatLen == 30);
            if (colls.Count == 0) continue;
            // 被系统独占的集合可回退到零权限打开（对应 C++ d.Open / OpenFeatureOnly 两次尝试）。
            HidDev? d = HidDev.Open(colls[0]);
            if (d == null) d = HidDev.OpenFeatureOnly(colls[0]);
            if (d == null) continue;
            using (d)
            {
                if (!l.Cable && !XpAirLink(d)) continue;  // 未链接的接收器：每个应答都是状态 0c
                byte[]? reply = null;
                if (!XpAirRead(d, l.Target, kXpCmdBattery, kXpOpRead, ref reply)) continue;
                int percent = -1;
                bool charging = false;
                if (!ParseXpAirBatteryReply(reply, ref percent, ref charging)) continue;
                var s = new DeviceStatus
                {
                    Key = "roccat:kone-xp-air",
                    Name = "ROCCAT Kone XP Air",
                    Kind = DeviceKind.Mouse,
                    Via = l.Cable ? "USB cable" : "2.4 GHz receiver",
                    Percent = percent,
                    Charging = charging || l.Cable,
                    GraceSec = 1800,
                };
                // 数据线鼠标与旁边的接收器是一条目，显示为充电中。
                bool merged = false;
                for (int i = 0; i < ctx.Out.Count; i++)
                {
                    var o = ctx.Out[i];
                    if (o.Key == s.Key)
                    {
                        if (l.Cable || !o.Charging) ctx.Out[i] = s;
                        merged = true;
                    }
                }
                if (merged) ctx.Claim(kVid, l.Pid);
                else ctx.Add(s, kVid, l.Pid);
            }
        }
    }

    public static void Poll(PollContext ctx)
    {
        PollKoneProAir(ctx);
        PollKoneXpAir(ctx);

        if (ctx.IsClaimed(kVid, kSynMaxAir)) return;
        var colls = ctx.Find(kVid, kSynMaxAir, c =>
            c.UsagePage == 0xFF00 && c.Usage == 0x0001 && c.InLen >= 64 && c.OutLen >= 64);
        if (colls.Count == 0) return;
        var s = new DeviceStatus
        {
            Key = "roccat:" + BatteryUtil.Hex4(kSynMaxAir),
            Name = "ROCCAT Syn Max Air",
            Kind = DeviceKind.Headset,
            Via = "2.4 GHz receiver",
            GraceSec = 60,
        };
        using var d = HidDev.Open(colls[0]);
        byte[]? reply = null;
        if (d != null && Query(d, ref reply) && reply != null && RoccatSynDecode(reply, s))
        {
            ctx.Add(s, kVid, kSynMaxAir);
            return;
        }
        // 接收器在，但耳机关机或休眠（或被 Swarm 占用集合）：未应答前隐藏。
        s.Connected = false;
        ctx.Add(s, kVid, kSynMaxAir);
    }
}
