namespace ClearLens.Services.Battery;

// AULA / MCHOSE / Redragon 共用的 BY 2.4 GHz 键盘接收器，以及 AULA HERO 68 Air 的 8K 接收器。
// 按设备协议实现（原协议来自 公开资料 抓包与
// 公开协议资料）。只读查询 0x05（型号）与 0x4A（电量），不改设备设置。
//   * 3554:FA09 / FB40、41E4:2001 / 2004、3554:FA08：FF02/FF04:0002，20 字节报告，13 <cmd> ...
//     应答 13 <cmd> ...，r[5] 电量 1..100，r[6] 高半字节 1 表示插线充电。
//   * 05AC:024F 同时在 SONiX 键盘上出现，只有带 FF04:0002 特性集合时才按 MCHOSE 布局处理。
//   * 372E:106C（AULA HERO 68 Air 8K 接收器）：FF60:0061，20 字节带 ACK 的分帧协议，
//     消息 09 87 00 00 01 00，应答 87 ... level flags（flags & 0x10 = 充电）。

public static class Driver_AulaBy
{
    private static readonly (ushort Vid, ushort Pid)[] kReceivers =
    {
        (0x3554, 0xFA09), (0x3554, 0xFB40), (0x41E4, 0x2001),
        (0x41E4, 0x2004), (0x05AC, 0x024F), (0x3554, 0xFA08),
    };

    private static readonly Dictionary<string, string> kModels = new(StringComparer.OrdinalIgnoreCase)
    {
        ["03000000021C"] = "MCHOSE G87",
        ["030000000077"] = "MCHOSE K99",
        ["0300000001DF"] = "MCHOSE K99 V2",
        ["030000000132"] = "MCHOSE G98",
        ["0300000000D6"] = "MCHOSE X75",
        ["0A0000000003"] = "MCHOSE G98 Pro",
        ["0300000001C6"] = "MCHOSE X75 V2",
        ["030000000115"] = "MCHOSE G75 Pro",
        ["0A0000000018"] = "MCHOSE G98 V2",
        ["0A000000002B"] = "MCHOSE UT98",
        ["0A0000000001"] = "MCHOSE Z75",
        ["0A0000000009"] = "MCHOSE Z75S",
        ["0300000001C7"] = "MCHOSE KX75",
        ["030000000174"] = "MCHOSE GX87",
        ["0300000001ED"] = "MCHOSE GX87 V2",
        ["030000000135"] = "MCHOSE K87",
        ["030000000335"] = "MCHOSE G75 V2",
        ["0A0000000034"] = "MCHOSE G87 V2",
        ["03000000006A"] = "Redragon Horus Pro",
        ["0300000003DA"] = "Redragon Horus Pro V2",
    };

    private static readonly Dictionary<(ushort, ushort), long> kBackoffUntil = new();
    private static readonly Dictionary<(ushort, ushort), (int Misses, long FirstMiss, int Backoffs)> kMissState = new();

    private static bool IsAppleId(ushort vid, ushort pid) => vid == 0x05AC && pid == 0x024F;

    private static bool IsByCollection(HidCollection c)
    {
        if (!IsAppleId(c.Vid, c.Pid))
            return (c.UsagePage == 0xFF02 || c.UsagePage == 0xFF04) && c.Usage == 0x0002 && c.OutLen >= 20 && c.InLen >= 20;
        return c.Iface == 1 && c.UsagePage == 0xFF02 && c.Usage == 0x0002 && c.InLen == 20 && c.OutLen == 20;
    }

    private static bool HasMchoseLayout(PollContext ctx, ushort vid, ushort pid) =>
        ctx.Find(vid, pid, c => c.Iface == 1 && c.UsagePage == 0xFF04 && c.Usage == 0x0002 && c.FeatLen > 0 &&
                                c.InLen == 0 && c.OutLen == 0).Count > 0;

    private static byte Sum(byte[] b, int n)
    {
        int s = 0;
        for (int i = 0; i < n; i++) s += b[i];
        return (byte)(s & 0xFF);
    }

    private static bool SendRequest(HidDev d, byte cmd, byte packets)
    {
        var req = new byte[20];
        req[0] = 0x13;
        req[1] = cmd;
        req[2] = packets;
        req[19] = Sum(req, 19);
        return d.Write(req);
    }

    private static bool Exchange(HidDev d, byte cmd, out byte[] reply, int totalMs)
    {
        reply = Array.Empty<byte>();
        long start = Environment.TickCount64, end = start + totalMs;
        int sent = 0;
        d.Flush();
        while (Environment.TickCount64 < end)
        {
            long now = Environment.TickCount64;
            if (now >= start + (long)sent * 1300)
            {
                if (!SendRequest(d, cmd, (byte)(sent & 1))) return false;
                sent++;
            }
            long nextSend = start + (long)sent * 1300;
            int wait = (int)(Math.Min(nextSend, end) - Environment.TickCount64);
            if (wait < 1) wait = 1;
            var r = d.Read(wait);
            if (r == null || r.Length < 20 || r[0] != 0x13) continue;
            if ((r[1] & 0x7F) != cmd) continue;
            bool echo = true;
            for (int i = 4; i < 19; i++) if (r[i] != 0) { echo = false; break; }
            if (echo) continue;
            bool checksum = r[19] == Sum(r, 19);
            bool mchose = r[19] == 0 && r[2] == 1 && r[3] == 0;
            if (!checksum && !mchose) continue;
            reply = r;
            return true;
        }
        return false;
    }

    private static string? IdentifyModel(HidDev d)
    {
        if (!Exchange(d, 0x05, out var r, 1300)) return null;
        foreach (int off in new[] { 5, 4 })
        {
            if (off + 6 > r.Length) continue;
            string hex = Convert.ToHexString(r, off, 6);
            if (kModels.TryGetValue(hex, out var name)) return name;
        }
        return null;
    }

    public static void Poll(PollContext ctx)
    {
        try { PollReceivers(ctx); } catch { }
        try { PollHero68Air(ctx); } catch { }
    }

    private static void PollReceivers(PollContext ctx)
    {
        foreach (var (vid, pid) in kReceivers)
        {
            var present = ctx.Find(vid, pid);
            if (present.Count == 0)
            {
                kBackoffUntil.Remove((vid, pid));
                kMissState.Remove((vid, pid));
                continue;
            }
            if (ctx.IsClaimed(vid, pid)) continue;
            var id = (vid, pid);
            long now = Environment.TickCount64;
            if (kBackoffUntil.TryGetValue(id, out long until) && now < until) continue;
            if (IsAppleId(vid, pid) && !HasMchoseLayout(ctx, vid, pid)) continue;

            bool tried = false, answered = false;
            foreach (var c in ctx.Find(vid, pid, IsByCollection))
            {
                using var d = HidDev.Open(c);
                if (d == null) continue;
                string product = BatteryUtil.HidProduct(c);
                bool generic = product.Contains("2.4G Wireless Receiver", StringComparison.OrdinalIgnoreCase) ||
                               product.Contains("MCHOSE 2.4G Wireless", StringComparison.OrdinalIgnoreCase);
                string? model = generic || IsAppleId(vid, pid) ? IdentifyModel(d) : null;
                bool mchose = vid == 0x41E4 || IsAppleId(vid, pid) || model != null;
                tried = true;
                if (!Exchange(d, 0x4A, out var r, 4000)) continue;
                int level = r[5];
                if (level < 1 || level > 100) continue;
                bool charging = (r[6] >> 4) == 1;
                answered = true;
                var s = new DeviceStatus
                {
                    Key = $"aula:{BatteryUtil.Hex4(vid)}:{BatteryUtil.Hex4(pid)}",
                    Name = model ?? (IsAppleId(vid, pid) && !generic && product.Length > 0
                        ? product
                        : mchose ? "MCHOSE wireless keyboard" : "AULA wireless keyboard"),
                    Kind = DeviceKind.Keyboard,
                    Via = "2.4 GHz receiver",
                    Charging = charging,
                    // 插线时电量可能停在充电开始时的值，除非 100% 否则不显示，胶囊保留上次读数与充电标记。
                    Percent = !charging || level == 100 ? level : -1,
                    GraceSec = 1800,
                };
                ctx.Add(s, vid, pid);
                break;
            }

            if (answered)
            {
                kBackoffUntil.Remove(id);
                kMissState.Remove(id);
            }
            else if (tried && !ctx.SeenBefore($"aula:{BatteryUtil.Hex4(vid)}:{BatteryUtil.Hex4(pid)}"))
            {
                kMissState.TryGetValue(id, out var st);
                st.Misses++;
                if (st.Misses == 1) st.FirstMiss = now;
                if (st.Misses >= 3 && now - st.FirstMiss >= 5 * 60 * 1000)
                {
                    int shift = Math.Min(st.Backoffs, 4);
                    st.Backoffs++;
                    kBackoffUntil[id] = now + Math.Min(5L * 60 * 1000 << shift, 60L * 60 * 1000);
                }
                kMissState[id] = st;
            }
        }
    }

    private sealed class HeroLink
    {
        private readonly HidDev _d;
        private readonly long _end;
        private int _level = -1, _flags = -1;
        private bool _inReply, _replyDone;
        public int Level => _level;
        public bool Charging => _flags >= 0 && (_flags & 0x10) != 0;
        private int Remaining => (int)Math.Max(0, _end - Environment.TickCount64);
        private static byte SumRange(byte[] b, int from, int to)
        {
            int s = 0;
            for (int i = from; i < to; i++) s += b[i];
            return (byte)(s & 0xFF);
        }
        private static byte[] Header(int counter, byte index, byte type)
        {
            var f = new byte[20];
            f[0] = 0x09; f[1] = 0x66;
            f[2] = (byte)(0x05 | ((counter & 4) != 0 ? 0x80 : 0));
            f[3] = (byte)(index | ((counter & 2) != 0 ? 0x80 : 0));
            f[4] = (byte)(type | ((counter & 1) != 0 ? 0x80 : 0));
            return f;
        }
        private static byte[] DataFrame(int counter, byte index, byte[] msg)
        {
            var f = Header(counter, index, 0x0E);
            for (int i = 0; i < 14; i++) f[5 + i] = msg[(index - 1) * 14 + i];
            f[19] = SumRange(f, 1, 19);
            return f;
        }
        private static byte[] Trailer(int counter, byte[] msg)
        {
            var f = Header(counter, 5, 0x08);
            f[12] = (byte)(0xFF - SumRange(msg, 0, msg.Length));
            f[13] = SumRange(f, 1, 13);
            return f;
        }
        private static byte[] Ack(byte[] r)
        {
            var f = new byte[20];
            f[0] = 0x09; f[1] = 0x66; f[2] = r[2]; f[3] = r[3]; f[4] = (byte)(r[4] & 0x80);
            f[5] = SumRange(f, 1, 5);
            return f;
        }
        private static bool IsAckFor(byte[] r, byte[] f) =>
            (r[4] & 0x7F) == 0 && r[2] == f[2] && r[3] == f[3] && (r[4] & 0x80) == (f[4] & 0x80) &&
            r[5] == SumRange(r, 1, 5);

        public HeroLink(HidDev d) { _d = d; _end = Environment.TickCount64 + 1000; }

        public bool SendMessage(byte[] msg)
        {
            int counter = 1;
            for (byte i = 1; i <= 4; i++, counter = (counter + 1) & 7)
                if (!SendFrame(DataFrame(counter, i, msg))) return false;
            return SendFrame(Trailer(counter, msg));
        }

        private bool SendFrame(byte[] f)
        {
            while (Remaining > 0)
            {
                if (!_d.Write(f)) return false;
                long resendAt = Environment.TickCount64 + 150;
                for (;;)
                {
                    int wait = (int)Math.Min(resendAt - Environment.TickCount64, Remaining);
                    if (wait <= 0) break;
                    if (!ReadFrame(wait)) break;
                    if (IsAckFor(_last, f)) return true;
                }
            }
            return false;
        }

        private byte[] _last = Array.Empty<byte>();
        private bool ReadFrame(int waitMs)
        {
            long deadline = Environment.TickCount64 + waitMs;
            while (Environment.TickCount64 < deadline)
            {
                var r = _d.Read((int)Math.Max(1, deadline - Environment.TickCount64));
                if (r == null) return false;
                if (r.Length < 20 || r[0] != 0x09 || r[1] != 0x66) continue;
                _last = r;
                byte type = (byte)(r[4] & 0x7F);
                if (type == 0x0E)
                {
                    if (r[19] != SumRange(r, 1, 19)) continue;
                    _d.Write(Ack(r));
                    if ((r[3] & 0x7F) == 1) Inspect(r);
                }
                else if (type == 0x07)
                {
                    _d.Write(Ack(r));
                    if (_inReply) _replyDone = true;
                    _inReply = false;
                }
                return true;
            }
            return false;
        }

        private void Inspect(byte[] r)
        {
            _inReply = false;
            if (r[5] == 0x87 && r[11] >= 1 && r[11] <= 100)
            {
                _level = r[11]; _flags = r[12]; _inReply = true;
            }
            else if (r[5] == 0xFE && r[6] == 0x05 && r[7] >= 1 && r[7] <= 100 && _level < 0)
            {
                _level = r[7]; _flags = r[8];
            }
        }

        public bool WaitForBattery()
        {
            while (!(_level >= 0 && _replyDone))
                if (!ReadFrame(Math.Max(1, Remaining))) break;
            return _level >= 0;
        }
    }

    private static void PollHero68Air(PollContext ctx)
    {
        if (ctx.IsClaimed(0x372E, 0x106C)) return;
        foreach (var c in ctx.Find(0x372E, 0x106C, c => c.UsagePage == 0xFF60 && c.Usage == 0x0061 && c.OutLen >= 20 && c.InLen >= 20))
        {
            using var d = HidDev.Open(c);
            if (d == null) continue;
            var msg = new byte[56];
            msg[0] = 0x09; msg[1] = 0x87; msg[4] = 0x01;
            d.Flush();
            var link = new HeroLink(d);
            if (!link.SendMessage(msg) || !link.WaitForBattery()) continue;
            var s = new DeviceStatus
            {
                Key = "aula:372E:106C",
                Name = "AULA HERO 68 Air",
                Kind = DeviceKind.Keyboard,
                Via = "8K wireless receiver",
                Percent = link.Level,
                Charging = link.Charging,
                GraceSec = 1800,
            };
            ctx.Add(s, 0x372E, 0x106C);
            break;
        }
    }
}