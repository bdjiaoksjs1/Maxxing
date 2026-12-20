namespace ClearLens.Services.Battery;

// 共享 "Wireless 2.4G Dongle" 36B0:3002 上的键盘，以及 PMO Hub 键盘有线（36B0:3009/3004/302B/3012）。
// 两种固件家族：
//   1. PMO Hub（PMO / WOBKEY Wave 75 RGB、Aurora 80、PMO P75、PMO 80）：AA 10 开会话 / AA 30 读电量 / AA 11 结束，0x55 为成功；
//   2. VIA（URX Core75、EVO80 2.4G）：VIA custom-get 0x08 00 07，电量在回包偏移 3。
// 哪种固件在描述符上看不出来，先按可能的协议试另一种；之后只问应答过的协议，未应答则按退避重试。

/// <summary>36B0:3002 2.4G 接收器上的 PMO Hub / VIA 键盘，及 PMO 有线键盘。</summary>
public static class Driver_ViaDongle
{
    private const ushort kVid = 0x36B0;
    private const ushort kDongle = 0x3002;

    private readonly record struct PmoBoard(ushort Pid, string Name);

    private static readonly PmoBoard[] kPmoBoards =
    {
        new(0x3009, "WAVE 75"),
        new(0x3004, "Aurora 80"),
        new(0x302B, "PMO P75"),
        new(0x3012, "PMO 80"),
    };

    private static string? PmoName(ushort pid)
    {
        foreach (var b in kPmoBoards)
            if (b.Pid == pid) return b.Name;
        return null;
    }

    private static bool IsRawHid(HidCollection c) =>
        c.Iface == 1 && c.UsagePage == 0xFF60 && c.Usage == 0x0061 && c.InLen == c.OutLen &&
        (c.OutLen == 33 || c.OutLen == 65);

    // 发一条请求并等待以 echo 开头的回包；返回去掉报告号的回包负载，超时返回空数组。
    private static byte[] Ask(HidDev d, byte[] req, byte[] echo, int ms)
    {
        d.Flush();
        if (!d.Write(req)) return Array.Empty<byte>();
        long end = Environment.TickCount64 + ms;
        for (;;)
        {
            int left = (int)(end - Environment.TickCount64);
            if (left <= 0) return Array.Empty<byte>();
            var r = d.Read(left);  // 报告号 0 已剥离：r[0] 是第一个负载字节
            if (r == null) return Array.Empty<byte>();
            if (r.Length < echo.Length + 6) continue;
            bool match = true;
            for (int i = 0; i < echo.Length; i++)
                if (r[i] != echo[i]) { match = false; break; }
            if (!match) continue;
            return r;
        }
    }

    // --- PMO Hub --------------------------------------------------------------------------------

    private static byte[] PmoFrame(int payload, byte cmd, byte len)
    {
        byte[] f = new byte[1 + payload];  // [0] = 报告号 0
        f[1] = 0xAA;
        f[2] = cmd;
        f[3] = 0x00;  // 偏移 lo
        f[4] = 0x00;  // 偏移 hi
        f[5] = len;
        return f;
    }

    private static bool PmoOk(byte[] r) => r.Length > 8 && r[7] == 0x55;

    // 返回电量 0..100，-1 表示未应答；paired 带回 START 回包里看到的键盘 pid（接收器场景）。
    private static int PmoQuery(HidDev d, out ushort paired)
    {
        paired = 0;
        int payload = d.Collection!.OutLen - 1;  // 32 或 64
        byte len = (byte)(payload - 8);         // 0x18 或 0x38
        byte[] start = Ask(d, PmoFrame(payload, 0x10, len), new byte[] { 0xAA, 0x10, 0x00, 0x00 }, 600);
        if (start.Length == 0) start = Ask(d, PmoFrame(payload, 0x10, len), new byte[] { 0xAA, 0x10, 0x00, 0x00 }, 600);  // 链路唤醒中
        if (!PmoOk(start))
        {
            // 即使 START 被取到也收尾会话；没有应答就不再等待。
            if (start.Length == 0) d.Write(PmoFrame(payload, 0x11, len));
            else Ask(d, PmoFrame(payload, 0x11, len), new byte[] { 0xAA, 0x11, 0x00, 0x00 }, 300);
            return -1;
        }
        if (start.Length > 12 && (start[9] | (start[10] << 8)) == kVid)
            paired = (ushort)(start[11] | (start[12] << 8));

        byte[] bat = Ask(d, PmoFrame(payload, 0x30, 0x18), new byte[] { 0xAA, 0x30, 0x00, 0x00 }, 600);
        int level = PmoOk(bat) && bat[8] <= 100 ? bat[8] : -1;

        Ask(d, PmoFrame(payload, 0x11, len), new byte[] { 0xAA, 0x11, 0x00, 0x00 }, 600);  // 总是结束会话
        return level;
    }

    // --- VIA -------------------------------------------------------------------------------------

    // 返回档位 1..100，未应答返回 -1。
    private static int ViaQuery(HidDev d)
    {
        byte[] req = new byte[d.Collection!.OutLen];  // [0] = 报告号 0
        req[1] = 0x08;  // VIA id_custom_get_value
        req[2] = 0x00;  // 通道 0（键盘专有值）
        req[3] = 0x07;  // 值 7：电量档位
        for (int attempt = 0; attempt < 2; attempt++)  // 唤醒中第一条可能丢失
        {
            var r = Ask(d, req, new byte[] { 0x08, 0x00, 0x07 }, 600);
            if (r.Length != 0) return r[3] >= 1 && r[3] <= 100 ? r[3] : -1;
        }
        return -1;
    }

    // "EVO80 2.4G" -> "EVO80"，"URX Core75 Wireless" -> "URX Core75"；通用接收器名回退。
    private static string ViaName(HidCollection c)
    {
        string name = BatteryUtil.HidProduct(c);
        if (name.Contains("Dongle", StringComparison.Ordinal)) return "Wireless keyboard";
        foreach (string suffix in new[] { " 2.4G", " Wireless" })
        {
            if (name.Length > suffix.Length && name.EndsWith(suffix, StringComparison.Ordinal))
                name = name[..^suffix.Length];
        }
        return name.Length == 0 ? "Wireless keyboard" : name;
    }

    // --- 跨轮询状态 ------------------------------------------------------------------------------

    private enum Proto { Unknown, Pmo, Via }

    private sealed class State
    {
        public Proto Proto = Proto.Unknown;
        public int Misses;        // 连续未应答的轮询次数
        public long NextTry;      // 在此之前跳过轮询
        public ushort Paired;     // 接收器后看到的 PMO 键盘 pid
    }

    private static readonly Dictionary<ushort, State> gState = new();

    private static void Missed(State st)
    {
        st.Misses++;
        // 已知协议突然不应答，多半是键盘休眠（或切到有线），较快重试；多次未应答后遗忘，以便换配别的键盘。
        if (st.Misses >= 6) st.Proto = Proto.Unknown;
        int sec = st.Proto != Proto.Unknown ? 20 : Math.Min(300, 30 << Math.Min(st.Misses - 1, 4));
        st.NextTry = Environment.TickCount64 + sec * 1000L;
    }

    private static void Answered(State st, Proto p)
    {
        st.Proto = p;
        st.Misses = 0;
        st.NextTry = 0;
    }

    private static DeviceStatus Make(ushort keyPid, string name, string via, int level)
    {
        var s = new DeviceStatus
        {
            Key = "via:" + BatteryUtil.Hex4(kVid) + ":" + BatteryUtil.Hex4(keyPid),
            Name = name,
            Kind = DeviceKind.Keyboard,
            Via = via,
            Percent = level,
            GraceSec = 1800,  // 休眠键盘不再应答时保留上一次读数
        };
        return s;
    }

    // PMO Hub 键盘有线。返回是否应答。
    private static bool PollCable(PollContext ctx, ushort pid)
    {
        if (ctx.IsClaimed(kVid, pid)) return false;
        var colls = ctx.Find(kVid, pid, IsRawHid);
        if (colls.Count == 0)
        {
            gState.Remove(pid);  // 拔出：插回时重新开始
            return false;
        }
        if (!gState.TryGetValue(pid, out var st))
        {
            st = new State();
            gState[pid] = st;
        }
        if (Environment.TickCount64 < st.NextTry) return false;
        foreach (var c in colls)
        {
            using var d = HidDev.Open(c);
            if (d == null) continue;
            int level = PmoQuery(d, out _);
            if (level < 0) continue;
            Answered(st, Proto.Pmo);
            ctx.Add(Make(pid, PmoName(pid) ?? "Wireless keyboard", "USB cable", level), kVid, pid);
            return true;
        }
        Missed(st);
        return false;
    }

    private static void PollDongle(PollContext ctx, bool cableAnswered)
    {
        if (ctx.IsClaimed(kVid, kDongle)) return;
        var colls = ctx.Find(kVid, kDongle, c => IsRawHid(c) && c.OutLen == 33);
        if (colls.Count == 0)
        {
            gState.Remove(kDongle);
            return;
        }
        if (!gState.TryGetValue(kDongle, out var st))
        {
            st = new State();
            gState[kDongle] = st;
        }
        // PMO 键盘有线时接收器不应答（START_COMM 超时），跳过它。
        if (cableAnswered && st.Proto != Proto.Via)
        {
            ctx.Claim(kVid, kDongle);
            return;
        }
        if (Environment.TickCount64 < st.NextTry) return;
        var c = colls[0];
        using var d = HidDev.Open(c);
        if (d == null) return;

        Proto[] order = { Proto.Pmo, Proto.Via };
        if (st.Proto == Proto.Via || (st.Proto == Proto.Unknown && BatteryUtil.HidProduct(c).Contains("URX", StringComparison.Ordinal)))
            (order[0], order[1]) = (order[1], order[0]);
        int tries = st.Proto == Proto.Unknown ? 2 : 1;  // 已知后只问应答过的协议

        for (int i = 0; i < tries; i++)
        {
            if (order[i] == Proto.Pmo)
            {
                int level = PmoQuery(d, out ushort paired);
                if (level < 0) continue;
                if (paired != 0) st.Paired = paired;
                Answered(st, Proto.Pmo);
                ushort keyPid = st.Paired != 0 ? st.Paired : kDongle;
                string name = PmoName(keyPid) ?? "Wireless keyboard";
                ctx.Add(Make(keyPid, name, "2.4 GHz receiver", level), kVid, kDongle);
                return;
            }
            int viaLevel = ViaQuery(d);
            if (viaLevel < 0) continue;
            Answered(st, Proto.Via);
            ctx.Add(Make(kDongle, ViaName(c), "2.4 GHz receiver", viaLevel), kVid, kDongle);
            return;
        }
        Missed(st);
    }

    public static void Poll(PollContext ctx)
    {
        bool cable = false;
        foreach (var b in kPmoBoards)
            cable |= PollCable(ctx, b.Pid);
        PollDongle(ctx, cable);
    }
}
