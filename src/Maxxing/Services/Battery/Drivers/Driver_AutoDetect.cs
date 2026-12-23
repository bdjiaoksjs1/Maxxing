namespace Maxxing.Services.Battery;

// 通用协议自动探测：厂商私有驱动都没有认领的设备，如果它的 HID 集合布局正好属于某个
// 跨品牌共用协议族，就用该协议族的标准只读查询再试一次。
// 参考 与 family_readers。
// 只在厂商驱动与 Windows 标准电量页之后运行；布局必须逐字节精确匹配，回包必须通过
// 固定头、长度、校验和或状态值校验，绝不向键盘等无关设备发送鼠标控制帧。
//   Compx        FF02:0002 17/17          -> 08 cmd ... 校验和（ATK/VXE/雷蛇代工/Redragon 等鼠标）
//   Raigor       FFB5:0001 8/8            -> B5 05 状态页 / B5 67 心跳（Fantech 等）
//   Nordic 状态  FFA0:0001 仅特性报告    -> 特性 05 命令 15（Sprime/Ninjutso 等）
//   BLK          FF90:0001 64/65 无特性   -> 报告 55 命令 65（耳机）
//   Airoha RACE  FF13:0001 62/62          -> RACE get battery（Audeze/Skullcandy/ENDORFY 等耳机）
//   EVision      FF1C:0092 64/64          -> 报告 04 1A 电量（ATK/VGN/Redragon/Ajazz/AULA 键盘）
//   NuPhy        19F5 + 0001:0000 65/65   -> 未编号报告 55 05 00 21 01 20
//   Launcher     FF0A:0001 65/65          -> 41 00 81 01 / 01 探测（Darmoshark/Keychron 4K）
//   CBMouse      FF02:0000 33/33          -> 30 00 01 或 10（AULA SC580 / AJAZZ AJ179 鼠标）
//   ATK Holtek   FF10:0001 65/65 特性 9   -> 特性报告 0 命令 82
//   ICARUS       FFB2:0001 64/64          -> 输出报告 06 05（ICARUS / AJAZZ NearLink）
//   Sinowealth   FF00:0001 iface1 仅特性8 -> 特性 05 命令 80/90
//   Semico       FF02:0002 iface0 65/65   -> 报告 0 AA 55 CC 33 0E（Attack Shark / AJAZZ）
//   Telink       008C:0001 33/33 特性1001 -> 特性 51 命令 06（Darmoshark/Machenike/Keychron 1K）
//   YJX          FF01:0010 65/65          -> 报告 0 55 30 A5（MCHOSE G3 代工/AJAZZ/VGN）
//   DriverCore   FFFF:0000 仅特性 65      -> 特性 0 命令 83（Lamzu/Glorious/WLMouse 等同方案）
//   XIBERIA      36F9 + FF90/FF82/FF00 64/64 -> 55 65 00 或 55 10 01（耳机）

public static class Driver_AutoDetect
{
    private static string Name(HidCollection c, string fallback)
    {
        string p = BatteryUtil.HidProduct(c);
        return string.IsNullOrWhiteSpace(p) ? fallback : p.Trim();
    }

    private static IEnumerable<(ushort Vid, ushort Pid)> Candidates(PollContext ctx, string family, long now)
    {
        var seen = new HashSet<(ushort, ushort)>();
        foreach (var c in ctx.Colls)
        {
            if (c.Vid == 0 || c.Pid == 0) continue;
            if (ctx.IsClaimed(c.Vid, c.Pid) || ctx.LookedUp.Contains((c.Vid, c.Pid))) continue;
            if (!seen.Add((c.Vid, c.Pid))) continue;
            if (AutoDetectPolicy.NeverProbe(c.Vid, c.Pid)) continue;
            if (IsBootloader(ctx, c.Vid, c.Pid)) continue;
            if (!AutoDetectPolicy.ShouldTry(family, c.Vid, c.Pid, now)) continue;
            yield return (c.Vid, c.Pid);
        }
    }

    private static bool IsBootloader(PollContext ctx, ushort vid, ushort pid)
    {
        foreach (var c in ctx.Colls)
            if (c.Vid == vid && c.Pid == pid && AutoDetectPolicy.LooksLikeBootloader(BatteryUtil.HidProduct(c))) return true;
        return false;
    }

    private static List<HidCollection> Layouts(PollContext ctx, string family, ushort vid, ushort pid, Func<HidCollection, bool> pred)
    {
        var r = new List<HidCollection>();
        foreach (var c in ctx.Colls)
            if (c.Vid == vid && c.Pid == pid && pred(c)) r.Add(c);
        // 只有真正存在该协议族要求的精确 HID 布局，才算“尝试过这个族”；没有匹配布局的产品不消耗退避次数。
        if (r.Count > 0) AutoDetectPolicy.NoteAttempt(family, vid, pid);
        return r;
    }

    // 厂商软件把某些 ID 分配给别的协议（键盘 BY / Compx 之外），自动探测不碰它们。
    private static bool CompxExcluded(ushort vid, ushort pid) =>
        AutoDetectNotCompx.Contains(vid, pid) ||
        (vid == 0x3554 && (pid == 0xFA09 || pid == 0xFA08 || pid == 0xFB40)) ||
        vid == 0x35BB ||
        (vid == 0x379A && pid != 0x3328 && pid != 0x0CEC && pid != 0x3319);

    private static byte Sum(byte[] b, int from, int to)
    {
        int s = 0;
        for (int i = from; i < to && i < b.Length; i++) s += b[i];
        return (byte)(s & 0xFF);
    }

    public static void Poll(PollContext ctx)
    {
        long now = AutoDetectPolicy.NowSeconds();
        AutoDetectPolicy.BeginPoll();
        // 顺序：先窄后宽，共用同一布局的协议用 VID/PID 门隔开。
        // 每个协议族单独结算：成功写确认记忆、答而不给电量则钉住该族、没应答按 阶梯退避。
        RunFamily(ctx, "compx", PollCompx, now);
        RunFamily(ctx, "holtek", PollHoltek, now);
        RunFamily(ctx, "semico", PollSemico, now);
        RunFamily(ctx, "telink", PollTelink, now);
        RunFamily(ctx, "sinowealth", PollSinowealth, now);
        RunFamily(ctx, "evision", PollEvision, now);
        RunFamily(ctx, "nuphy", PollNuphy, now);
        RunFamily(ctx, "launcher", PollLauncher, now);
        RunFamily(ctx, "icarus", PollIcarus, now);
        RunFamily(ctx, "cbmouse", PollCbmouse, now);
        RunFamily(ctx, "blk", PollBlk, now);
        RunFamily(ctx, "xiberia", PollXiberia, now);
        RunFamily(ctx, "race", PollRace, now);
        RunFamily(ctx, "raigor", PollRaigor, now);
        RunFamily(ctx, "drivercore", PollDriverCore, now);
        RunFamily(ctx, "nordic", PollNordic, now);
        RunFamily(ctx, "yjx", PollYjx, now);
    }

    private static void RunFamily(PollContext ctx, string family, Action<PollContext> poll, long now)
    {
        int before = ctx.Out.Count;
        try
        {
            poll(ctx);
            AutoDetectPolicy.CommitFamily(ctx, family, before, now);
        }
        catch
        {
            // 某个协议族抛异常时不结算，等下一轮重新尝试；绝不能让异常中断其它族的探测。
            AutoDetectPolicy.DropPending();
        }
    }

    // ---------- Compx 17 字节校验和帧 ----------
    private static bool CompxQuery(HidDev d, byte cmd, out byte[] reply)
    {
        reply = Array.Empty<byte>();
        var req = new byte[17];
        req[0] = 0x08; req[1] = cmd;
        req[16] = (byte)(0x55 - Sum(req, 0, 16));
        d.Flush();
        if (!d.Write(req)) return false;
        long end = Environment.TickCount64 + 500;
        while (Environment.TickCount64 < end)
        {
            var r = d.Read((int)Math.Max(1, end - Environment.TickCount64));
            if (r == null) return false;
            if (r.Length < 17 || r[0] != 0x08 || r[1] != cmd) continue;
            if (r[16] != (byte)(0x55 - Sum(r, 0, 16))) continue;
            reply = r;
            return true;
        }
        return false;
    }

    private static void PollCompx(PollContext ctx)
    {
        long now = AutoDetectPolicy.NowSeconds();
        foreach (var (vid, pid) in Candidates(ctx, "compx", now))
        {
            if (CompxExcluded(vid, pid)) continue;
            foreach (var c in Layouts(ctx, "compx", vid, pid, x => x.UsagePage == 0xFF02 && x.Usage == 0x0002 &&
                                                       x.InLen == 17 && x.OutLen == 17))
            {
                using var d = HidDev.Open(c);
                if (d == null) continue;
                bool answered = false, connected = true;
                int percent = -1, mv = 0;
                bool charging = false;
                if (CompxQuery(d, 0x03, out var r3))
                {
                    answered = true;
                    connected = r3[6] != 0;
                }
                bool gotBattery = false;
                if ((!answered || connected) && CompxQuery(d, 0x04, out var r4))
                {
                    answered = true; gotBattery = true; connected = true;
                    if (r4[6] <= 100) percent = r4[6];
                    charging = r4[7] != 0;
                    mv = (r4[8] << 8) | r4[9];
                }
                if (!answered) continue;
                var s = new DeviceStatus
                {
                    Key = ctx.StableKey($"compx:{BatteryUtil.Hex4(vid)}:{BatteryUtil.Hex4(pid)}"),
                    Name = Name(c, "2.4 GHz mouse"), Kind = DeviceKind.Mouse,
                    Via = "2.4 GHz receiver", GraceSec = 1800, Connected = connected,
                };
                if (gotBattery)
                {
                    s.Percent = percent; s.Charging = charging; s.Millivolts = mv;
                }
                else if (connected)
                {
                    s.Asleep = true;  // 接收器说在线，鼠标没有应答：保留上次读数
                }
                ctx.Add(s, vid, pid);
                break;
            }
        }
    }

    // ---------- ATK Holtek FF10:0001，特性 9 字节，特性 0 命令 82 ----------
    private static bool HoltekRead(HidDev d, out byte[] reply)
    {
        reply = Array.Empty<byte>();
        d.Flush();
        if (!d.SetFeature(new byte[] { 0x00, 0x82 })) return false;
        long end = Environment.TickCount64 + 700;
        while (Environment.TickCount64 < end)
        {
            var r = d.Read((int)Math.Max(1, end - Environment.TickCount64));
            if (r == null || r.Length < 10) return false;
            if (r[0] == 0x82) { reply = r; return true; }
        }
        return false;
    }

    private static void PollHoltek(PollContext ctx)
    {
        long now = AutoDetectPolicy.NowSeconds();
        foreach (var (vid, pid) in Candidates(ctx, "holtek", now))
        {
            foreach (var c in Layouts(ctx, "holtek", vid, pid, x => x.UsagePage == 0xFF10 && x.Usage == 0x0001 &&
                                                       x.InLen == 65 && x.OutLen == 65 && x.FeatLen == 9))
            {
                using var d = HidDev.Open(c);
                if (d == null) continue;
                if (!HoltekRead(d, out var r)) continue;
                var s = new DeviceStatus
                {
                    Key = ctx.StableKey($"holtek:{BatteryUtil.Hex4(vid)}:{BatteryUtil.Hex4(pid)}"),
                    Name = Name(c, "2.4 GHz mouse"), Kind = DeviceKind.Mouse, Via = "2.4 GHz receiver",
                    GraceSec = 1800,
                };
                if (r[9] == 0)
                {
                    s.Asleep = true;
                }
                else
                {
                    int level = r[8] & 0x7F;
                    if (level < 1 || level > 100) continue;
                    s.Percent = level;
                    s.Charging = (r[8] & 0x80) != 0;
                }
                ctx.Add(s, vid, pid);
                break;
            }
        }
    }

    // ---------- Semico FF02:0002 iface0 65/65：AA 55 CC 33 0E ----------
    private static void PollSemico(PollContext ctx)
    {
        long now = AutoDetectPolicy.NowSeconds();
        foreach (var (vid, pid) in Candidates(ctx, "semico", now))
        {
            if (CompxExcluded(vid, pid)) continue;
            foreach (var c in Layouts(ctx, "semico", vid, pid, x => x.Iface == 0 && x.UsagePage == 0xFF02 &&
                                                       x.Usage == 0x0002 && x.InLen == 65 && x.OutLen == 65))
            {
                using var d = HidDev.Open(c);
                if (d == null) continue;
                var req = new byte[65];
                req[1] = 0xAA; req[2] = 0x55; req[3] = 0xCC; req[4] = 0x33; req[5] = 0x0E;
                d.Flush();
                if (!d.Write(req, 500)) continue;
                long end = Environment.TickCount64 + 600;
                DeviceStatus? s = null;
                bool answered = false;
                while (Environment.TickCount64 < end)
                {
                    var r = d.Read((int)Math.Max(1, end - Environment.TickCount64));
                    if (r == null) break;
                    if (r.Length < 7 || r[0] != 0xAA || r[1] != 0x55 || r[2] != 0xCC ||
                        r[3] != 0x33 || r[4] != 0x0E) continue;
                    byte state = r[6], pct = r[5];
                    if (state == 0)
                    {
                        answered = true;
                        s = new DeviceStatus
                        {
                            Key = ctx.StableKey($"semico:{BatteryUtil.Hex4(vid)}:{BatteryUtil.Hex4(pid)}"),
                            Name = Name(c, "无线键盘"), Kind = DeviceKind.Keyboard, Via = "2.4 GHz receiver",
                            GraceSec = 1800, Asleep = true,
                        };
                        break;
                    }
                    if (state > 3 || pct > 100) break;
                    answered = true;
                    s = new DeviceStatus
                    {
                        Key = ctx.StableKey($"semico:{BatteryUtil.Hex4(vid)}:{BatteryUtil.Hex4(pid)}"),
                        Name = Name(c, "无线键盘"), Kind = DeviceKind.Keyboard, Via = "2.4 GHz receiver",
                        GraceSec = 1800, Percent = pct,
                    };
                    break;
                }
                if (answered && s != null) { ctx.Add(s, vid, pid); break; }
            }
        }
    }

    // ---------- Telink 008C:0001 33/33 特性 1001：特性 51 命令 06，21 字节请求 ----------
    private static void PollTelink(PollContext ctx)
    {
        long now = AutoDetectPolicy.NowSeconds();
        foreach (var (vid, pid) in Candidates(ctx, "telink", now))
        {
            foreach (var c in Layouts(ctx, "telink", vid, pid, x => x.UsagePage == 0x008C && x.Usage == 0x0001 &&
                                                       x.InLen == 33 && x.OutLen == 33 && x.FeatLen == 1001))
            {
                using var fd = HidDev.OpenFeatureOnly(c);
                if (fd == null) continue;
                var req = new byte[21];
                req[0] = 0x51; req[1] = 0x06;
                if (!fd.SetFeature(req)) continue;
                long end = Environment.TickCount64 + 200;
                bool answered = false;
                bool connected = false, charging = false;
                int percent = -1;
                while (Environment.TickCount64 < end)
                {
                    Thread.Sleep(10);
                    var r = fd.GetFeature(0x51, 21);
                    if (r == null || r.Length < 13 || r[0] != 0x51 || r[1] != 0x06 || r[2] != 0x01) continue;
                    if ((r[4] | (r[5] << 8)) != vid) continue;
                    byte mode = (byte)(r[10] & 7);
                    if (mode > 1) continue;
                    connected = mode == 0 || (r[10] & 8) != 0;
                    if (connected)
                    {
                        if (r[11] > 100 || r[12] > 1) continue;
                        percent = r[11];
                        charging = r[12] == 1;
                    }
                    answered = true;
                    break;
                }
                if (!answered) continue;
                var s = new DeviceStatus
                {
                    Key = ctx.StableKey($"telink:{BatteryUtil.Hex4(vid)}:{BatteryUtil.Hex4(pid)}"),
                    Name = Name(c, "2.4 GHz mouse"), Kind = DeviceKind.Mouse, Via = "2.4 GHz receiver",
                    GraceSec = 1800, Connected = connected,
                };
                if (connected) { s.Percent = percent; s.Charging = charging; }
                ctx.Add(s, vid, pid);
                break;
            }
        }
    }

    // ---------- Sinowealth FF00:0001 iface1 仅特性 8：特性 05 命令 80 链路 + 90 电量 ----------
    private static bool SinowealthQuery(HidDev fd, byte cmd, out byte[] reply)
    {
        reply = Array.Empty<byte>();
        var req = new byte[8];
        req[0] = 5; req[1] = cmd;
        if (!fd.SetFeature(req)) return false;
        Thread.Sleep(100);
        var r = fd.GetFeature(5, 8);
        if (r == null || r.Length != 8 || r[0] != 5 || r[1] != cmd) return false;
        reply = r;
        return true;
    }

    private static void PollSinowealth(PollContext ctx)
    {
        long now = AutoDetectPolicy.NowSeconds();
        foreach (var (vid, pid) in Candidates(ctx, "sinowealth", now))
        {
            foreach (var c in Layouts(ctx, "sinowealth", vid, pid, x => x.Iface == 1 && x.UsagePage == 0xFF00 &&
                                                       x.Usage == 0x0001 && x.FeatLen == 8 &&
                                                       x.InLen == 0 && x.OutLen == 0))
            {
                using var fd = HidDev.OpenFeatureOnly(c);
                if (fd == null) continue;
                if (!SinowealthQuery(fd, 0x80, out var link) || link[2] != 1) continue;
                if (!SinowealthQuery(fd, 0x90, out var battery) || battery[2] != 0x11 || battery[3] > 100) continue;
                ctx.Add(new DeviceStatus
                {
                    Key = ctx.StableKey($"sinowealth:{BatteryUtil.Hex4(vid)}:{BatteryUtil.Hex4(pid)}"),
                    Name = Name(c, "Sinowealth wireless mouse"), Kind = DeviceKind.Mouse,
                    Via = "2.4 GHz receiver", GraceSec = 1800, Percent = battery[3],
                }, vid, pid);
                break;
            }
        }
    }

    // ---------- EVision FF1C:0092 64/64：报告 04 idLo idHi 1A ----------
    private static uint nextEvisionId = (uint)Environment.TickCount;

    private static void PollEvision(PollContext ctx)
    {
        long now = AutoDetectPolicy.NowSeconds();
        foreach (var (vid, pid) in Candidates(ctx, "evision", now))
        {
            if (vid == 0x046A || vid == 0x38EE || (vid == 0x320F && pid == 0x22A0)) continue;
            foreach (var c in Layouts(ctx, "evision", vid, pid, x => x.UsagePage == 0xFF1C && x.Usage == 0x0092 &&
                                                       x.InLen == 64 && x.OutLen == 64))
            {
                using var d = HidDev.Open(c);
                if (d == null) continue;
                int percent = -1; bool charging = false, got = false;
                for (int attempt = 0; attempt < 2 && !got; attempt++)
                {
                    ushort id = (ushort)(++nextEvisionId & 0xFFFF);
                    if (id == 0) id = (ushort)(++nextEvisionId & 0xFFFF);
                    var req = new byte[64];
                    req[0] = 0x04; req[1] = (byte)id; req[2] = (byte)(id >> 8); req[3] = 0x1A;
                    d.Flush();
                    if (!d.Write(req)) continue;
                    long end = Environment.TickCount64 + 500;
                    while (Environment.TickCount64 < end)
                    {
                        var r = d.Read((int)Math.Max(1, end - Environment.TickCount64));
                        if (r == null || r.Length < 10) break;
                        if (r[0] != 0x04 || r[1] != (byte)id || r[2] != (byte)(id >> 8) || r[3] != 0x1A) continue;
                        if (r[4] != 0 || r[5] != 0 || r[6] != 0 || r[7] != 0 || r[8] > 100 || r[9] > 2) continue;
                        percent = r[8]; charging = r[9] != 0; got = true;
                        break;
                    }
                }
                if (!got) continue;
                ctx.Add(new DeviceStatus
                {
                    Key = ctx.StableKey($"evision:{BatteryUtil.Hex4(vid)}:{BatteryUtil.Hex4(pid)}"),
                    Name = Name(c, "无线键盘"), Kind = DeviceKind.Keyboard, Via = "2.4 GHz receiver",
                    GraceSec = 1800, Percent = percent, Charging = charging,
                }, vid, pid);
                break;
            }
        }
    }

    // ---------- NuPhy 19F5 + 0001:0000 65/65：未编号报告 55 05 00 21 01 20 ----------
    private static void PollNuphy(PollContext ctx)
    {
        long now = AutoDetectPolicy.NowSeconds();
        foreach (var (vid, pid) in Candidates(ctx, "nuphy", now))
        {
            if (vid != 0x19F5) continue;
            foreach (var c in Layouts(ctx, "nuphy", vid, pid, x => x.UsagePage == 0x0001 && x.Usage == 0x0000 &&
                                                       x.InLen == 65 && x.OutLen == 65 && x.FeatLen == 0))
            {
                using var d = HidDev.Open(c);
                if (d == null) continue;
                d.Flush();
                if (!d.Write(new byte[] { 0, 0x55, 0x05, 0, 0x21, 1, 0x20, 0, 0 }, 400)) continue;
                long end = Environment.TickCount64 + 400;
                int percent = -1; bool charging = false, got = false;
                while (Environment.TickCount64 < end)
                {
                    var r = d.Read((int)Math.Max(1, end - Environment.TickCount64));
                    if (r == null) break;
                    if (r.Length != 64 || r[0] != 0xAA || r[1] != 0x05 || r[2] != 0 || r[4] != 1 ||
                        r[5] != 0x20 || r[6] != 0 || r[7] != 0) continue;
                    if (Sum(r, 4, 64) != r[3] || (r[8] & 0x7F) > 100) continue;
                    percent = r[8] & 0x7F; charging = (r[8] & 0x80) != 0; got = true;
                    break;
                }
                if (!got) continue;
                ctx.Add(new DeviceStatus
                {
                    Key = ctx.StableKey($"nuphy:{BatteryUtil.Hex4(vid)}:{BatteryUtil.Hex4(pid)}"),
                    Name = Name(c, "NuPhy 无线键盘"), Kind = DeviceKind.Keyboard, Via = "2.4 GHz receiver",
                    GraceSec = 1800, Percent = percent, Charging = charging,
                }, vid, pid);
                break;
            }
        }
    }

    // ---------- Launcher FF0A:0001 65/65：64 字节帧校验和总和为 0xA1 ----------
    private static bool LauncherQuery(HidDev d, byte command, out byte[] reply)
    {
        reply = Array.Empty<byte>();
        var req = new byte[65];  // [0]=报告号 0，后 64 字节帧
        req[1] = command; req[3] = 0x81; req[4] = 0x01;
        req[64] = (byte)((0xA1 - Sum(req, 1, 64)) & 0xFF);
        d.Flush();
        if (!d.Write(req)) return false;
        long end = Environment.TickCount64 + 600;
        while (Environment.TickCount64 < end)
        {
            var r = d.Read((int)Math.Min(100, Math.Max(1, end - Environment.TickCount64)));
            if (r == null) return false;
            if (r.Length < 64) continue;
            if (r[0] != command || r[2] != 0x81) continue;
            reply = r;
            return true;
        }
        return false;
    }

    private static void PollLauncher(PollContext ctx)
    {
        long now = AutoDetectPolicy.NowSeconds();
        foreach (var (vid, pid) in Candidates(ctx, "launcher", now))
        {
            foreach (var c in Layouts(ctx, "launcher", vid, pid, x => x.UsagePage == 0xFF0A && x.Usage == 0x0001 &&
                                                       x.InLen == 65 && x.OutLen == 65))
            {
                using var d = HidDev.Open(c);
                if (d == null) continue;
                int percent = -1; bool charging = false, got = false;
                if (LauncherQuery(d, 0x41, out var r1) && r1.Length >= 64 &&
                    r1[2] == 0x8C && r1[3] == 0x01 && r1[63] == (byte)((0xA1 - Sum(r1, 0, 63)) & 0xFF) &&
                    r1[6] <= 100)
                {
                    percent = r1[6]; charging = false; got = true;
                }
                else if (LauncherQuery(d, 0x01, out var tagR) && tagR.Length >= 8)
                {
                    ushort tag = (ushort)(tagR[6] | (tagR[7] << 8));
                    if (tag != 0x3434 && tag != 0x362D && LauncherQuery(d, 0x41, out var r2) &&
                        r2.Length >= 64 && r2[6] >= 1 && r2[6] <= 100)
                    {
                        percent = r2[6]; charging = r2[5] != 0; got = true;
                    }
                }
                if (!got) continue;
                ctx.Add(new DeviceStatus
                {
                    Key = ctx.StableKey($"launcher:{BatteryUtil.Hex4(vid)}:{BatteryUtil.Hex4(pid)}"),
                    Name = Name(c, "2.4 GHz mouse"), Kind = DeviceKind.Mouse, Via = "2.4 GHz receiver",
                    GraceSec = 1800, Percent = percent, Charging = charging,
                }, vid, pid);
                break;
            }
        }
    }

    // ---------- ICARUS FFB2:0001 64/64：输出 06 05，应答 06 05 26，电量在 [13] ----------
    private static void PollIcarus(PollContext ctx)
    {
        long now = AutoDetectPolicy.NowSeconds();
        foreach (var (vid, pid) in Candidates(ctx, "icarus", now))
        {
            foreach (var c in Layouts(ctx, "icarus", vid, pid, x => x.UsagePage == 0xFFB2 && x.Usage == 0x0001 &&
                                                       x.InLen == 64 && x.OutLen == 64))
            {
                using var d = HidDev.Open(c);
                if (d == null) continue;
                d.Flush();
                var req = new byte[64];
                req[0] = 0x06; req[1] = 0x05;
                int n = d.SetOutputAndRead(req, out var r, 500);
                if (n < 14 || r.Length < 14 || r[0] != 0x06 || r[1] != 0x05 || r[2] != 0x26 || r[13] > 100) continue;
                ctx.Add(new DeviceStatus
                {
                    Key = ctx.StableKey($"icarus:{BatteryUtil.Hex4(vid)}:{BatteryUtil.Hex4(pid)}"),
                    Name = Name(c, "2.4 GHz mouse"), Kind = DeviceKind.Mouse, Via = "2.4 GHz receiver",
                    GraceSec = 1800, Percent = r[13],
                }, vid, pid);
                break;
            }
        }
    }

    // ---------- CBMouse FF02:0000 33/33：SC580 30 00 01，失败再试 AJAZZ 10 ----------
    private static void PollCbmouse(PollContext ctx)
    {
        long now = AutoDetectPolicy.NowSeconds();
        foreach (var (vid, pid) in Candidates(ctx, "cbmouse", now))
        {
            foreach (var c in Layouts(ctx, "cbmouse", vid, pid, x => x.UsagePage == 0xFF02 && x.Usage == 0x0000 &&
                                                       x.InLen == 33 && x.OutLen == 33))
            {
                using var d = HidDev.Open(c);
                if (d == null) continue;
                // SC580 命令 30：33 字节，[0]=报告号 0，[1]=0x30，[3]=0x01
                var req = new byte[33];
                req[1] = 0x30; req[3] = 0x01;
                d.Flush();
                if (!d.Write(req)) continue;
                long end = Environment.TickCount64 + 1000;
                bool scFailed = false, added = false;
                while (Environment.TickCount64 < end)
                {
                    var r = d.Read((int)Math.Max(1, end - Environment.TickCount64));
                    if (r == null) { scFailed = true; break; }
                    if (r.Length < 32 || r[0] != 0x30) continue;
                    if (r[1] == 2)  // offline：接收器有应答但鼠标休眠/离线
                    {
                        ctx.Add(new DeviceStatus
                        {
                            Key = ctx.StableKey($"cbmouse:{BatteryUtil.Hex4(vid)}:{BatteryUtil.Hex4(pid)}"),
                            Name = Name(c, "2.4 GHz mouse"), Kind = DeviceKind.Mouse, Via = "2.4 GHz receiver",
                            GraceSec = 1800, Asleep = true,
                        }, vid, pid);
                        added = true; break;
                    }
                    if (r[1] != 0 || r[31] != Sum(r, 4, 31)) { scFailed = true; break; }
                    bool any = false;
                    for (int i = 4; i < 31; i++) any |= r[i] != 0;
                    if (!any) continue;
                    if (r[14] == 0) continue;  // payload[10] 在线标记
                    if (r[13] > 100) { scFailed = true; break; }
                    bool chg = r[12] == 1;
                    ctx.Add(new DeviceStatus
                    {
                        Key = ctx.StableKey($"cbmouse:{BatteryUtil.Hex4(vid)}:{BatteryUtil.Hex4(pid)}"),
                        Name = Name(c, "2.4 GHz mouse"), Kind = DeviceKind.Mouse, Via = "2.4 GHz receiver",
                        GraceSec = 1800, Percent = chg ? -1 : r[13], Charging = chg,
                    }, vid, pid);
                    added = true; break;
                }
                if (added) break;
                if (!scFailed) continue;  // SC580 有应答但不是可用读数：不再发 AJAZZ 命令

                // AJAZZ AJ179 命令 10：33 字节，报告号 0，命令 10，空载荷校验和为 0
                d.Flush();
                if (!d.Write(new byte[] { 0x00, 0x10 })) continue;
                end = Environment.TickCount64 + 1500;
                bool got = false;
                while (Environment.TickCount64 < end)
                {
                    var r = d.Read((int)Math.Max(1, end - Environment.TickCount64));
                    if (r == null) break;
                    if (r.Length < 32 || r[0] != 0x10 || r[1] != 0) continue;
                    if (r[31] != Sum(r, 4, 31)) continue;
                    bool any = false;
                    for (int i = 4; i < 31; i++) any |= r[i] != 0;
                    if (!any || r[14] == 0 || r[13] > 100) break;
                    ctx.Add(new DeviceStatus
                    {
                        Key = ctx.StableKey($"cbmouse:{BatteryUtil.Hex4(vid)}:{BatteryUtil.Hex4(pid)}"),
                        Name = Name(c, "2.4 GHz mouse"), Kind = DeviceKind.Mouse, Via = "2.4 GHz receiver",
                        GraceSec = 1800, Percent = r[13], Charging = r[12] != 0,
                    }, vid, pid);
                    got = true; break;
                }
                if (got) break;
            }
        }
    }

    // ---------- BLK 耳机 FF90:0001 64/65 无特性：报告 55 命令 65 ----------
    private static bool BlkParse(byte[] r, out int percent, out bool charging, out bool full, out bool off)
    {
        percent = -1; charging = false; full = false; off = false;
        if (r.Length < 2 || r[0] != 0x55) return false;
        if (r[1] == 0x0A) { off = true; return true; }
        if (r.Length < 4 || r[1] != 0x65) return false;
        byte state = r[3];
        if (state == 26) { off = true; return true; }
        if (state != 2 && state != 3 && state != 4) return false;
        if (r[2] > 100) return false;
        percent = r[2]; charging = state == 3; full = state == 4;
        return true;
    }

    private static void PollBlk(PollContext ctx)
    {
        long now = AutoDetectPolicy.NowSeconds();
        foreach (var (vid, pid) in Candidates(ctx, "blk", now))
        {
            if (vid == 0x36F9) continue;
            if (vid == 0x10D6 && (pid == 0x4801 || pid == 0x4802 || pid == 0x0016 || pid == 0xB011)) continue;
            foreach (var c in Layouts(ctx, "blk", vid, pid, x => x.UsagePage == 0xFF90 && x.Usage == 0x0001 &&
                                                       x.InLen == x.OutLen && (x.InLen == 64 || x.InLen == 65) &&
                                                       x.FeatLen == 0))
            {
                using var d = HidDev.Open(c);
                if (d == null) continue;
                bool answered = false, off = false, charging = false, full = false;
                int percent = -1;
                for (int attempt = 0; attempt < 2 && !answered; attempt++)
                {
                    d.Flush();
                    if (!d.Write(new byte[] { 0x55, 0x65, 0x01 })) break;
                    long end = Environment.TickCount64 + 1000;
                    while (Environment.TickCount64 < end)
                    {
                        var r = d.Read((int)Math.Max(1, end - Environment.TickCount64));
                        if (r == null) break;
                        if (!BlkParse(r, out int p, out bool ch, out bool fu, out bool of)) continue;
                        percent = p; charging = ch; full = fu; off = of; answered = true;
                        break;
                    }
                }
                if (!answered) continue;
                var s = new DeviceStatus
                {
                    Key = ctx.StableKey($"blk:{BatteryUtil.Hex4(vid)}:{BatteryUtil.Hex4(pid)}"),
                    Name = Name(c, "2.4 GHz 无线耳机"), Kind = DeviceKind.Headset, Via = "2.4 GHz receiver",
                    GraceSec = 1800,
                };
                if (off) s.Asleep = true;
                else { s.Percent = percent; s.Charging = charging; s.Full = full; }
                ctx.Add(s, vid, pid);
                break;
            }
        }
    }

    // ---------- XIBERIA 耳机 36F9 + FF90/FF82/FF00 64/64 ----------
    private static void PollXiberia(PollContext ctx)
    {
        long now = AutoDetectPolicy.NowSeconds();
        foreach (var (vid, pid) in Candidates(ctx, "xiberia", now))
        {
            if (vid != 0x36F9) continue;
            foreach (var c in Layouts(ctx, "xiberia", vid, pid, x => (x.UsagePage == 0xFF90 || x.UsagePage == 0xFF82 ||
                                                       x.UsagePage == 0xFF00) && x.Usage == 0x0001 &&
                                                       x.InLen == 64 && x.OutLen == 64))
            {
                using var d = HidDev.Open(c);
                if (d == null) continue;
                int percent = -1; bool got = false;
                d.Flush();
                if (d.Write(new byte[] { 0x55, 0x65, 0x00, 0x00 }, 200))
                {
                    long end = Environment.TickCount64 + 500;
                    while (Environment.TickCount64 < end)
                    {
                        var r = d.Read((int)Math.Max(1, end - Environment.TickCount64));
                        if (r == null) break;
                        if (r.Length != 64 || r[0] != 0x55 || r[1] != 0x65 || r[2] != 0x00) continue;
                        if (r[3] < 1 || r[3] > 100) continue;
                        percent = r[3]; got = true; break;
                    }
                }
                if (!got)
                {
                    d.Flush();
                    if (d.Write(new byte[] { 0x55, 0x10, 0x01 }, 200))
                    {
                        long end = Environment.TickCount64 + 500;
                        while (Environment.TickCount64 < end)
                        {
                            var r = d.Read((int)Math.Max(1, end - Environment.TickCount64));
                            if (r == null) break;
                            if (r.Length != 64 || r[0] != 0x55 || r[1] != 0x10 || r[2] != 0x01) continue;
                            if (r[4] != 1) continue;
                            int level = r[7] & 0x7F;
                            if (level > 100) continue;
                            percent = level; got = true; break;
                        }
                    }
                }
                if (!got) continue;
                ctx.Add(new DeviceStatus
                {
                    Key = ctx.StableKey($"xiberia:{BatteryUtil.Hex4(vid)}:{BatteryUtil.Hex4(pid)}"),
                    Name = Name(c, "XIBERIA 无线耳机"), Kind = DeviceKind.Headset, Via = "2.4 GHz receiver",
                    GraceSec = 1800, Percent = percent,
                }, vid, pid);
                break;
            }
        }
    }

    // ---------- Airoha RACE FF13:0001 62/62 ----------
    private static int RaceReadLevel(HidCollection c)
    {
        using var d = HidDev.Open(c);
        if (d == null) return -1;
        var before = d.GetInputReport(0x07);
        var req = new byte[62];
        byte[] ask = { 0x06, 0x07, 0x80, 0x05, 0x5A, 0x03, 0x00, 0xD6, 0x0C, 0x00 };
        Array.Copy(ask, req, ask.Length);
        if (!d.Write(req)) return -1;
        for (int i = 0; i < 12; i++)
        {
            Thread.Sleep(60);
            var r = d.GetInputReport(0x07);
            if (r == null) continue;
            if (before != null && before.Length == r.Length && before.AsSpan().SequenceEqual(r) && i + 1 < 12) continue;
            if (r.Length < 9 || r[0] != 0x07) continue;
            int idx = 3;
            while (idx + 6 <= r.Length)
            {
                if (r[idx] != 0x05) { idx++; continue; }
                int len = r[idx + 2] | (r[idx + 3] << 8);
                if (len < 2 || idx + 4 + len > r.Length) break;
                int op = r[idx + 4] | (r[idx + 5] << 8);
                if (r[idx + 1] == 0x5D && op == 0x0CD6 && len >= 5 && r[idx + 6] == 0 && r[idx + 8] <= 100)
                    return r[idx + 8];
                idx += 4 + len;
            }
        }
        return -1;
    }

    private static void PollRace(PollContext ctx)
    {
        long now = AutoDetectPolicy.NowSeconds();
        foreach (var (vid, pid) in Candidates(ctx, "race", now))
        {
            if (vid == 0x413C || vid == 0x03F0 || vid == 0x0951) continue;
            foreach (var c in Layouts(ctx, "race", vid, pid, x => x.UsagePage == 0xFF13 && x.Usage == 0x0001 &&
                                                       x.InLen == 62 && x.OutLen == 62))
            {
                int level = RaceReadLevel(c);
                if (level < 0) continue;
                ctx.Add(new DeviceStatus
                {
                    Key = ctx.StableKey($"race:{BatteryUtil.Hex4(vid)}:{BatteryUtil.Hex4(pid)}"),
                    Name = Name(c, "2.4 GHz 无线耳机"), Kind = DeviceKind.Headset, Via = "2.4 GHz receiver",
                    GraceSec = 1800, Percent = level,
                }, vid, pid);
                break;
            }
        }
    }

    // ---------- Raigor FFB5:0001 8/8 ----------
    private static void PollRaigor(PollContext ctx)
    {
        long now = AutoDetectPolicy.NowSeconds();
        foreach (var (vid, pid) in Candidates(ctx, "raigor", now))
        {
            foreach (var c in Layouts(ctx, "raigor", vid, pid, x => x.UsagePage == 0xFFB5 && x.Usage == 0x0001 &&
                                                       x.InLen == 8 && x.OutLen == 8))
            {
                using var d = HidDev.Open(c);
                if (d == null) continue;
                d.Flush();
                if (!d.Write(new byte[] { 0xB5, 0x05, 0, 0, 0, 0, 0, 0 })) continue;
                long end = Environment.TickCount64 + 1200;
                int percent = -1; bool got = false;
                while (Environment.TickCount64 < end)
                {
                    var r = d.Read((int)Math.Max(1, end - Environment.TickCount64));
                    if (r == null) break;
                    if (r.Length != 8 || r[0] != 0xB5) continue;
                    if (r[1] == 0x05 && r[2] == 0x94 && r[3] == 0x04 && r[6] <= 100) { percent = r[6]; got = true; break; }
                    if (r[1] == 0x67 && r[7] <= 100) { percent = r[7]; got = true; break; }
                }
                if (!got) continue;
                ctx.Add(new DeviceStatus
                {
                    Key = ctx.StableKey($"raigor:{BatteryUtil.Hex4(vid)}:{BatteryUtil.Hex4(pid)}"),
                    Name = Name(c, "2.4 GHz mouse"), Kind = DeviceKind.Mouse, Via = "2.4 GHz receiver",
                    GraceSec = 1800, Percent = percent,
                }, vid, pid);
                break;
            }
        }
    }

    // ---------- DriverCore FFFF:0000 仅特性 65：特性 0 命令 83 ----------
    private static void PollDriverCore(PollContext ctx)
    {
        long now = AutoDetectPolicy.NowSeconds();
        foreach (var (vid, pid) in Candidates(ctx, "drivercore", now))
        {
            foreach (var c in Layouts(ctx, "drivercore", vid, pid, x => x.UsagePage == 0xFFFF && x.Usage == 0x0000 &&
                                                       x.InLen == 0 && x.OutLen == 0 && x.FeatLen == 65))
            {
                using var d = HidDev.OpenFeatureOnly(c);
                if (d == null) continue;
                var req = new byte[65];
                req[3] = 0x02; req[4] = 0x02; req[6] = 0x83;
                if (!d.SetFeature(req)) continue;
                Thread.Sleep(100);
                var r = d.GetFeature(0x00, 65);
                if (r == null || r.Length < 10) continue;
                int pct, chg;
                if (r[1] == 0xA1 && r[4] == 0x02 && r[6] == 0x83) { chg = r[7]; pct = r[8]; }
                else if (r[0] == 0xA1 && r[3] == 0x02 && r[5] == 0x83) { chg = r[6]; pct = r[7]; }
                else continue;
                if (pct > 100) continue;
                var s = new DeviceStatus
                {
                    Key = ctx.StableKey($"drivercore:{BatteryUtil.Hex4(vid)}:{BatteryUtil.Hex4(pid)}"),
                    Name = Name(c, "2.4 GHz mouse"), Kind = DeviceKind.Mouse, Via = "2.4 GHz receiver",
                    GraceSec = 1800, Connected = pct > 0, Charging = chg == 1,
                };
                if (pct > 0) s.Percent = pct;  // 0 表示接收器在但鼠标未连接
                ctx.Add(s, vid, pid);
                break;
            }
        }
    }

    // ---------- Nordic 状态 FFA0:0001 仅特性（>=32）：特性 05 命令 15 ----------
    private static void PollNordic(PollContext ctx)
    {
        long now = AutoDetectPolicy.NowSeconds();
        foreach (var (vid, pid) in Candidates(ctx, "nordic", now))
        {
            foreach (var c in Layouts(ctx, "nordic", vid, pid, x => x.UsagePage == 0xFFA0 && x.Usage == 0x0001 &&
                                                       x.FeatLen >= 32 && x.InLen == 0 && x.OutLen == 0))
            {
                using var d = HidDev.OpenFeatureOnly(c);
                if (d == null) continue;
                var req = new byte[32];
                req[0] = 0x05; req[1] = 0x15; req[4] = 0x01;
                bool connected = false, charging = false, full = false, got = false;
                int percent = -1;
                for (int attempt = 0; attempt < 4 && !got; attempt++)
                {
                    if (attempt > 0) Thread.Sleep(90);
                    if (!d.SetFeature(req)) break;
                    Thread.Sleep(15);
                    var r = d.GetFeature(0x05, 32);
                    if (r == null || r.Length < 13 || r[0] != 0x05 || r[1] != 0x15 || r[9] > 100) continue;
                    got = true;
                    full = r[11] != 0;
                    connected = r[12] != 0;
                    percent = !connected ? -1 : full ? 100 : r[9];
                    charging = connected && r[10] != 0 && !full;
                }
                if (!got) continue;
                ctx.Add(new DeviceStatus
                {
                    Key = ctx.StableKey($"nordic:{BatteryUtil.Hex4(vid)}:{BatteryUtil.Hex4(pid)}"),
                    Name = Name(c, "2.4 GHz mouse"), Kind = DeviceKind.Mouse, Via = "2.4 GHz receiver",
                    GraceSec = 1800, Connected = connected, Percent = percent, Charging = charging, Full = connected && full,
                }, vid, pid);
                break;
            }
        }
    }

    // ---------- YJX FF01:0010 65/65：报告 0 55 30 A5，应答 AA 30 ----------
    private static void PollYjx(PollContext ctx)
    {
        long now = AutoDetectPolicy.NowSeconds();
        foreach (var (vid, pid) in Candidates(ctx, "yjx", now))
        {
            foreach (var c in Layouts(ctx, "yjx", vid, pid, x => x.UsagePage == 0xFF01 && x.Usage == 0x0010 &&
                                                       x.InLen == 65 && x.OutLen == 65))
            {
                using var d = HidDev.Open(c);
                if (d == null) continue;
                d.Flush();
                if (!d.Write(new byte[] { 0x00, 0x55, 0x30, 0xA5, 0x0B, 0x2E, 0x01, 0x01, 0x01, 0x00, 0x00 })) continue;
                long end = Environment.TickCount64 + 1000;
                int percent = -1; bool charging = false, got = false;
                while (Environment.TickCount64 < end)
                {
                    var r = d.Read((int)Math.Max(1, end - Environment.TickCount64));
                    if (r == null) break;
                    if (r.Length < 10 || r[0] != 0xAA || r[1] != 0x30) continue;
                    if (r[8] < 1 || r[8] > 100) break;
                    percent = r[8]; charging = r[9] == 1; got = true; break;
                }
                if (!got) continue;
                ctx.Add(new DeviceStatus
                {
                    Key = ctx.StableKey($"yjx:{BatteryUtil.Hex4(vid)}:{BatteryUtil.Hex4(pid)}"),
                    Name = Name(c, "2.4 GHz mouse"), Kind = DeviceKind.Mouse, Via = "2.4 GHz receiver",
                    GraceSec = 1800, Percent = percent, Charging = charging,
                }, vid, pid);
                break;
            }
        }
    }
}
