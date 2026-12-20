namespace ClearLens.Services.Battery;

// SteelSeries 无线耳机与鼠标（VID 1038）。
// 耳机协议参考 公开资料，鼠标协议参考 公开资料
// （Aerox 3 Wireless Gen 2 见 公开资料 issue #276 的 device_aerox3_wireless_gen2 分支，并与
// 公开资料 交叉核对）。
// 覆盖：Arctis 1/1 Xbox/7X、Arctis 7/7 2019/Pro 2019、Arctis 9、Arctis Pro Wireless、
// Arctis Nova Pro Wireless、Nova 7/7+/7X/7P/Nova 3P/Nova 5/GameBuds 系列、Aerox 3/5/9、
// Prime/Prime Mini Wireless、Rival 3/650/Rival Pro。

/// <summary>SteelSeries 耳机 / 鼠标轮询驱动。</summary>
public static class Driver_SteelSeries
{
    private const ushort kVid = 0x1038;

    private static bool In(ushort pid, ushort[] list)
    {
        foreach (ushort p in list) if (p == pid) return true;
        return false;
    }

    // 先挂起读队列，再写请求并等一帧输入报告；写失败或超时返回 false。
    private static bool WriteRead(HidDev d, byte[] req, out byte[] resp, int timeoutMs = 1000)
    {
        d.Flush();
        byte[]? r = d.Write(req) ? d.Read(timeoutMs) : null;
        resp = r ?? Array.Empty<byte>();
        return r != null;
    }

    private static DeviceStatus Headset(ushort pid, string name)
    {
        return new DeviceStatus
        {
            Key = "steelseries:" + BatteryUtil.Hex4(pid),
            Name = name,
            Kind = DeviceKind.Headset,
            Via = "2.4 GHz receiver",
        };
    }

    private static DeviceStatus Mouse(ushort pid, string name, bool wired)
    {
        return new DeviceStatus
        {
            Key = "steelseries:" + BatteryUtil.Hex4(pid),
            Name = name,
            Kind = DeviceKind.Mouse,
            Via = wired ? "USB cable" : "2.4 GHz receiver",
        };
    }

    // ---- 耳机 -----------------------------------------------------------------------------------

    // Arctis 1 / 1 Xbox / 7X: 06 12 -> [2]==01 离线，[3] 电量。
    private static bool Arctis1(HidDev d, ushort pid, DeviceStatus s)
    {
        if (!WriteRead(d, new byte[] { 0x06, 0x12 }, out byte[] r) || r.Length < 4) return false;
        s = Headset(pid, "SteelSeries Arctis 1 Wireless");
        s.Connected = r[2] != 0x01;
        if (s.Connected) s.Percent = BatteryUtil.Clamp100(r[3]);
        return true;
    }

    // Arctis 7 / 7 2019 / Pro 2019: 06 18 -> [2] 电量。
    private static bool Arctis7(HidDev d, ushort pid, DeviceStatus s)
    {
        if (!WriteRead(d, new byte[] { 0x06, 0x18 }, out byte[] r) || r.Length < 3) return false;
        s = Headset(pid, pid == 0x1252 ? "SteelSeries Arctis Pro" : "SteelSeries Arctis 7");
        s.Percent = BatteryUtil.Clamp100(r[2]);
        s.Connected = r[2] != 0;
        return true;
    }

    // Arctis 9: 00 20 -> [3] 原始值（0x64..0x9A），[4]==01 充电中。
    private static bool Arctis9(HidDev d, ushort pid, DeviceStatus s)
    {
        if (!WriteRead(d, new byte[] { 0x00, 0x20 }, out byte[] r) || r.Length < 5) return false;
        s = Headset(pid, "SteelSeries Arctis 9");
        s.Percent = BatteryUtil.MapTo100(r[3], 0x64, 0x9A);
        s.Charging = r[4] == 0x01;
        return true;
    }

    // Arctis Pro Wireless: 41 AA -> [0]==02 离线（04 在线）；40 AA -> [0] 档位 0..4。
    // 公开资料 经 hidapi 写 41 AA，首字节被当作报告号；这在 Linux 才能到达基站。接口 0
    // 的报告不带编号（33 字节输出报告 = ID 0 + 32 字节），所以 Windows 上命令必须走 0 报告号前缀，
    // 否则根本到不了基站。
    private static bool ArctisProCmd(HidDev d, byte cmd, out byte[] r)
    {
        if (WriteRead(d, new byte[] { 0x00, cmd, 0xAA }, out r) && r.Length > 0) return true;
        return WriteRead(d, new byte[] { cmd, 0xAA }, out r) && r.Length > 0;  // 个别固件给报告编号
    }

    private static bool ArctisProWireless(HidDev d, ushort pid, DeviceStatus s)
    {
        if (!ArctisProCmd(d, 0x41, out byte[] r)) return false;
        s = Headset(pid, "SteelSeries Arctis Pro Wireless");
        s.Connected = r[0] != 0x02;
        if (s.Connected && ArctisProCmd(d, 0x40, out r) && r[0] <= 4)
            s.Percent = BatteryUtil.MapTo100(r[0], 0, 4);
        return true;
    }

    // Arctis Nova Pro Wireless: 06 B0 -> [15] 状态（01 离线，02 充电），[6] 档位 0..8。
    private static bool NovaProWireless(HidDev d, ushort pid, DeviceStatus s)
    {
        if (!WriteRead(d, new byte[] { 0x06, 0xB0 }, out byte[] r) || r.Length < 16) return false;
        s = Headset(pid, "SteelSeries Arctis Nova Pro Wireless");
        s.Connected = r[15] != 0x01;
        s.Charging = r[15] == 0x02;
        if (s.Connected) s.Percent = BatteryUtil.MapTo100(r[6], 0, 8);
        return true;
    }

    // Nova 家族: 00 B0 -> 状态块；布局随型号而定。
    private static bool NovaFamily(HidDev d, ushort pid, DeviceStatus s)
    {
        if (!WriteRead(d, new byte[] { 0x00, 0xB0 }, out byte[] r) || r.Length < 7) return false;
        if (In(pid, new ushort[] { 0x220E, 0x2212, 0x2216, 0x2236 }))  // Arctis 7+
        {
            s = Headset(pid, "SteelSeries Arctis 7+");
            s.Connected = r[1] != 0x01;
            s.Percent = BatteryUtil.MapTo100(r[2], 0, 4);
            s.Charging = r[3] == 0x01;
        }
        else if (In(pid, new ushort[] { 0x2269, 0x226D, 0x2232, 0x2253 }))  // Nova 3P Wireless, Nova 5
        {
            s = Headset(pid, In(pid, new ushort[] { 0x2232, 0x2253 })
                ? "SteelSeries Arctis Nova 5"
                : "SteelSeries Arctis Nova 3P Wireless");
            s.Connected = r[1] != 0x02;
            s.Percent = BatteryUtil.Clamp100(r[3]);
            s.Charging = r[4] == 0x01;
        }
        else if (pid == 0x230A || pid == 0x2317)  // Arctis GameBuds (X): 取出仓耳机中较低的一档
        {
            // GameBuds X (2317)：同样的 00 B0 应答，记录时两只耳机都在仓外。
            s = Headset(pid, pid == 0x2317 ? "SteelSeries Arctis GameBuds X" : "SteelSeries Arctis GameBuds");
            int lvl = -1;
            if (r[3] == 0x03) lvl = r[5];
            if (r[4] == 0x03) lvl = lvl < 0 ? r[6] : Math.Min(lvl, r[6]);
            s.Connected = lvl >= 0;
            s.Percent = lvl >= 0 ? BatteryUtil.Clamp100(lvl) : -1;
        }
        else  // Arctis Nova 7 / 7X / 7P 及变体
        {
            bool discrete = In(pid, new ushort[] { 0x2202, 0x2206, 0x220A, 0x223A, 0x227A, 0x22A4 });
            s = Headset(pid, "SteelSeries Arctis Nova 7");
            s.Connected = r[3] != 0x00;
            s.Charging = r[3] == 0x01 || r[3] == 0x02;
            s.Percent = discrete ? BatteryUtil.MapTo100(r[2], 0, 4) : BatteryUtil.Clamp100(r[2]);
        }
        if (!s.Connected) s.Percent = -1;
        return true;
    }

    // ---- 鼠标 -----------------------------------------------------------------------------------

    // 发 `cmd` 并回收到第一条回显它的输入报告。SteelSeries GG 在同一接口上有自己的命令流，
    // 接收器只回答最新一条，单次查询常被丢掉：1 秒截止期内每 100 ms 重发直到回显到达。
    // 不回显 `cmd` 的报告（GG 的应答、确认）跳过；但 40 FF 例外：接收器连不上鼠标时的回答
    // （见过鼠标关机的情况），立刻结束等待。
    private static bool QueryEcho(HidDev d, byte cmd, out byte[] r, int minLen)
    {
        d.Flush();
        long start = Environment.TickCount64;
        long end = start + 1000;
        long resend = start;
        r = Array.Empty<byte>();
        for (;;)
        {
            long now = Environment.TickCount64;
            if (now >= end) return false;
            if (now >= resend)
            {
                if (!d.Write(new byte[] { 0x00, cmd })) return false;
                resend = now + 100;
            }
            int wait = (int)(Math.Min(resend, end) - now);
            byte[]? got = wait <= 0 ? null : d.Read(wait);
            if (got == null) continue;
            r = got;
            if (r.Length >= minLen && r[0] == cmd) return true;
            if (r.Length >= 2 && r[0] == 0x40 && r[1] == 0xFF) return false;
        }
    }

    private sealed class AeroxModel
    {
        public ushort Pid;
        public ushort ReceiverPid;  // 接收器与有线共用的稳定身份
        public string Name = null!;
        public bool Wired;
        public bool Percent;  // Gen 2 布局
    }

    // Aerox / Prime Wireless 家族在接口 3：有线发 92，2.4 GHz 接收器发 D2（给接收器的命令带 0x40 标志）。
    // 应答有两种布局：
    //  * 档位：[1] = (level/5 + 1) | charging<<7，00 表示鼠标关机或休眠。CS2 Dragon Lore 限量版
    //    同样用它，硬件核对：接收器上 D2 0A（45%），有线 92 8B（50%，充电）。
    //  * 百分比（Aerox 3 Wireless Gen 2）：[1] 00 电池供电，01 充电，02 有线仍插着且已充满；
    //    [2] = 0..100，FF 表示尚未测量（刚插/拔线）。接收器回 00 00 视同鼠标关机，与档位布局的 00 一样。
    // 关机/休眠的鼠标（00、00 00 或接收器的 40 FF）不计入结果，托盘按 graceSec 保留上一次档位并置灰，
    // 与其它接收器一致。
    private static readonly AeroxModel[] kAerox =
    {
        new() { Pid = 0x1838, ReceiverPid = 0x1838, Name = "SteelSeries Aerox 3 Wireless", Wired = false, Percent = false },
        new() { Pid = 0x183A, ReceiverPid = 0x1838, Name = "SteelSeries Aerox 3 Wireless", Wired = true, Percent = false },
        new() { Pid = 0x1878, ReceiverPid = 0x1878, Name = "SteelSeries Aerox 3 Wireless CS2 Dragon Lore Edition", Wired = false, Percent = false },
        new() { Pid = 0x187A, ReceiverPid = 0x1878, Name = "SteelSeries Aerox 3 Wireless CS2 Dragon Lore Edition", Wired = true, Percent = false },
        new() { Pid = 0x1890, ReceiverPid = 0x1890, Name = "SteelSeries Aerox 3 Wireless Gen 2", Wired = false, Percent = true },
        new() { Pid = 0x1892, ReceiverPid = 0x1890, Name = "SteelSeries Aerox 3 Wireless Gen 2", Wired = true, Percent = true },
        new() { Pid = 0x1852, ReceiverPid = 0x1852, Name = "SteelSeries Aerox 5 Wireless", Wired = false, Percent = false },
        new() { Pid = 0x1854, ReceiverPid = 0x1852, Name = "SteelSeries Aerox 5 Wireless", Wired = true, Percent = false },
        // Destiny 2 Lightfall 限量版：同样的 Aerox 5 协议，USB ID 不同。
        new() { Pid = 0x185C, ReceiverPid = 0x185C, Name = "SteelSeries Aerox 5 Wireless Destiny 2 Lightfall Edition", Wired = false, Percent = false },
        new() { Pid = 0x185E, ReceiverPid = 0x185C, Name = "SteelSeries Aerox 5 Wireless Destiny 2 Lightfall Edition", Wired = true, Percent = false },
        new() { Pid = 0x1858, ReceiverPid = 0x1858, Name = "SteelSeries Aerox 9 Wireless", Wired = false, Percent = false },
        new() { Pid = 0x185A, ReceiverPid = 0x1858, Name = "SteelSeries Aerox 9 Wireless", Wired = true, Percent = false },
        new() { Pid = 0x1840, ReceiverPid = 0x1840, Name = "SteelSeries Prime Wireless", Wired = false, Percent = false },
        new() { Pid = 0x1842, ReceiverPid = 0x1840, Name = "SteelSeries Prime Wireless", Wired = true, Percent = false },
        new() { Pid = 0x1848, ReceiverPid = 0x1848, Name = "SteelSeries Prime Mini Wireless", Wired = false, Percent = false },  // 接收器见 issue #4180
        new() { Pid = 0x184A, ReceiverPid = 0x1848, Name = "SteelSeries Prime Mini Wireless", Wired = true, Percent = false },   // 有线，未实测
        new() { Pid = 0x1860, ReceiverPid = 0x1860, Name = "SteelSeries Aerox 5 Wireless Diablo IV Edition", Wired = false, Percent = false },  // 硬件未实测
    };

    private static ushort[] AeroxPids()
    {
        var pids = new ushort[kAerox.Length];
        for (int i = 0; i < kAerox.Length; i++) pids[i] = kAerox[i].Pid;
        return pids;
    }

    private static bool Aerox(HidDev d, ushort pid, DeviceStatus s)
    {
        AeroxModel? m = null;
        foreach (var a in kAerox)
        {
            if (a.Pid == pid) { m = a; break; }
        }
        if (m == null) return false;
        byte cmd = m.Wired ? (byte)0x92 : (byte)0xD2;
        if (!QueryEcho(d, cmd, out byte[] r, m.Percent ? 3 : 2)) return false;
        if (m.Percent && r[1] > 0x02) return false;  // 不是 Gen 2 状态字节
        bool off = m.Percent
            ? (!m.Wired && r[1] == 0x00 && r[2] == 0x00)
            : (r[1] & 0x7F) == 0;
        if (off) return false;  // 不计入：托盘按 graceSec 保留上一次档位
        s = Mouse(pid, m.Name, m.Wired);
        s.Key = "steelseries:" + BatteryUtil.Hex4(m.ReceiverPid);
        s.GraceSec = 1800;
        if (m.Percent)
        {
            s.Charging = r[1] != 0x00;
            if (r[2] <= 100) s.Percent = r[2];  // FF（尚未测量）与非法档位保持未知
        }
        else if ((r[1] & 0x7F) <= 21)  // 只有档位 1..21 表示 0..100%；非法档位保持未知
        {
            s.Percent = ((r[1] & 0x7F) - 1) * 5;
            s.Charging = (r[1] & 0x80) != 0;
        }
        return true;
    }

    // Rival 3 Wireless (+ Gen 2), Rival 650: AA 01 -> [0] 电量，[2] 充电。
    private static bool Rival(HidDev d, ushort pid, DeviceStatus s)
    {
        if (!WriteRead(d, new byte[] { 0x00, 0xAA, 0x01 }, out byte[] r, 300) || r.Length < 3) return false;
        bool rival650 = pid == 0x172B || pid == 0x1726;
        s = Mouse(pid,
            rival650 ? "SteelSeries Rival 650 Wireless"
            : pid == 0x1872 ? "SteelSeries Rival 3 Wireless Gen 2"
            : "SteelSeries Rival 3 Wireless",
            pid == 0x172B);
        if (rival650) s.Key = "steelseries:172B";  // 无论在有线还是接收器上应答，都只有一条
        s.Percent = BatteryUtil.Clamp100(r[0]);
        s.Charging = r[2] != 0;
        return true;
    }

    // Rival Pro（UWB，可换电池）: 92 -> 92 00 <鼠标 %> <标志> <备用电池 %>。
    // 来自 公开资料 的 Rival Pro 支持 PR（公开资料）。
    private static bool RivalPro(HidDev d, ushort pid, DeviceStatus s)
    {
        d.Flush();
        if (!d.Write(new byte[] { 0x00, 0x92 })) return false;
        long end = Environment.TickCount64 + 500;
        byte[] r;
        for (;;)
        {
            long left = end - Environment.TickCount64;
            if (left <= 0) return false;
            byte[]? got = d.Read((int)left);
            if (got == null || got.Length < 3) return false;
            r = got;
            if (r[0] == 0x92 && r[1] == 0x00) break;
        }
        if (r[2] > 100) return false;
        s = Mouse(pid, "SteelSeries Rival Pro", false);
        s.Via = "UWB base station";
        s.Percent = r[2];
        return true;
    }

    // ---- 型号表 ---------------------------------------------------------------------------------

    private sealed class Model
    {
        public ushort[] Pids = null!;
        public Func<HidCollection, bool> Accept = null!;
        public Func<HidDev, ushort, DeviceStatus, bool> Poll = null!;
    }

    private static bool PageFF43(HidCollection c) => c.UsagePage == 0xFF43 && c.Usage == 0x0202;
    private static bool PageFFC0(HidCollection c) => c.UsagePage == 0xFFC0 && c.Usage == 0x0001;
    private static bool Iface0(HidCollection c) => c.Iface == 0 && c.OutLen > 0;
    private static bool Iface2(HidCollection c) => c.Iface == 2 && c.OutLen > 0;
    private static bool Iface3(HidCollection c) => c.Iface == 3 && c.OutLen > 0;
    private static bool Iface4(HidCollection c) => c.Iface == 4 && c.OutLen > 0;

    private static readonly Model[] kModels =
    {
        new() { Pids = new ushort[] { 0x12B3, 0x12B6, 0x12D7 }, Accept = PageFF43, Poll = Arctis1 },
        new() { Pids = new ushort[] { 0x1260, 0x12AD, 0x1252 }, Accept = PageFF43, Poll = Arctis7 },
        new() { Pids = new ushort[] { 0x12C2 }, Accept = Iface0, Poll = Arctis9 },
        new() { Pids = new ushort[] { 0x1290 }, Accept = Iface0, Poll = ArctisProWireless },
        // 12E5：另一个 Nova Pro Wireless 基站 ID（与 12E0 同列），未实测。
        new() { Pids = new ushort[] { 0x12E0, 0x12E5, 0x225D }, Accept = Iface4, Poll = NovaProWireless },
        new()
        {
            Pids = new ushort[]
            {
                0x220E, 0x2212, 0x2216, 0x2236, 0x2269, 0x226D, 0x2232, 0x2253, 0x230A, 0x2317,
                0x2202, 0x22A1, 0x227E, 0x2206, 0x2258, 0x229E, 0x22AD, 0x223A, 0x22A9, 0x227A,
                0x22A4, 0x22A5, 0x220A, 0x22A7,
            },
            Accept = PageFFC0, Poll = NovaFamily,
        },
        new() { Pids = AeroxPids(), Accept = Iface3, Poll = Aerox },
        new() { Pids = new ushort[] { 0x1830, 0x1872 }, Accept = Iface3, Poll = Rival },
        new() { Pids = new ushort[] { 0x172B, 0x1726 }, Accept = Iface0, Poll = Rival },  // Rival 650：有线、2.4 GHz 接收器
        new() { Pids = new ushort[] { 0x1880 }, Accept = Iface2, Poll = RivalPro },
    };

    /// <summary>轮询入口。</summary>
    public static void Poll(PollContext ctx)
    {
        foreach (var (vid, pid) in ctx.Products(kVid))
        {
            try
            {
                foreach (var m in kModels)
                {
                    if (!In(pid, m.Pids)) continue;
                    foreach (var c in ctx.Find(vid, pid, m.Accept))
                    {
                        using var d = HidDev.Open(c);
                        if (d == null) continue;
                        var s = new DeviceStatus();
                        if (!m.Poll(d, pid, s)) continue;
                        // Aerox/Prime 与 Rival 650 可能在两个产品上都应答：只保留一条，优先有线。
                        int dup = ctx.Out.FindIndex(o => o.Key == s.Key);
                        if (dup < 0)
                        {
                            ctx.Add(s, vid, pid);
                        }
                        else
                        {
                            if (s.Via == "USB cable") { ctx.Out[dup] = s; s.Vid = vid; }
                            ctx.Claim(vid, pid);
                        }
                        break;
                    }
                    break;
                }
            }
            catch
            {
                // 设备不该答的命令可能超时/失败：安静失败，不抛到 Poll 外。
            }
        }
    }
}
