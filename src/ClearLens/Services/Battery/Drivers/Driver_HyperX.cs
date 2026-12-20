using System.Threading;

namespace ClearLens.Services.Battery;

// HyperX 无线耳机与 Pulsefire Haste 2 / Dart 鼠标（HP VID 03F0，旧 Kingston VID 0951）。
// 按设备协议实现：
//   - Cloud III Wireless / Cloud II Core Wireless：报告 0x66 <cmd>
//   - Cloud II Wireless（HP / Kingston）、Cloud Flight S、Cloud Stinger 2：报告 0x06 FF BB <cmd>
//   - Cloud II Wireless（Kingston 0951:1718）：62 字节定长帧，应答 0B 00 BB <cmd>
//   - Cloud Alpha Wireless：21 BB <cmd>；Cloud Alpha 2 Wireless：[cmd][sub] 应答 [cmd+1][sub]
//   - Pulsefire Haste Wireless（一代）：无编号报告 0x00 0x51
//   - Pulsefire Haste 2 系列 / Saga Pro：52 01 / 50 02 NGENUITY 通用查询
//   - Pulsefire Dart：0x00 0x51 心跳帧
//   - Cloud Flight：21 FF 05 电压帧；Cloud III S / Stinger 3：报告 0x0C
//   - Cloud Stinger Core：特征报告 FF 帧；Cloud Stinger 2 由限频门控控制查询节奏

/// <summary>HyperX 耳机 / 鼠标电量驱动。</summary>
public static class Driver_HyperX
{
    private const ushort kHaste2Dongle = 0x0F98;
    private const ushort kHaste2Cable = 0x0D97;

    private const ushort kStinger2Vid = 0x03F0;
    private const ushort kStinger2Pid = 0x0D93;

    // 一代 Haste 无线链接状态的静态计时（对应 C++ 函数内 static）。
    private static ulong _hasteLinkUpAt;
    private static bool _hastePolled;

    // Stinger 2 接收器按 HID 路径记录的状态（重插后重新开始）。
    private static readonly Dictionary<string, Stinger2Receiver> _stinger2Receivers = new();
    private static bool _stinger2Polled;

    private delegate bool PollDelegate(HidCollection c, ref DeviceStatus s);

    private sealed class HyperXModel
    {
        public ushort Vid;
        public ushort[] Pids = Array.Empty<ushort>();
        public Func<HidCollection, bool> Accept = NoAccept;
        public PollDelegate Poll = NoPoll;
    }

    private static bool NoAccept(HidCollection c) => false;
    private static bool NoPoll(HidCollection c, ref DeviceStatus s) => false;

    // ---------- 公共工具 ----------

    private static DeviceStatus Base(ushort pid, string name)
    {
        return new DeviceStatus
        {
            Key = "hyperx:" + BatteryUtil.Hex4(pid),
            Name = name,
            Kind = DeviceKind.Headset,
            Via = "2.4 GHz receiver"
        };
    }

    // 写 req 后在 timeoutMs 内等待第一条被 match 接受的输入报告（对应 C++ Query 模板）。
    private static bool Query(HidDev d, byte[] req, out byte[] resp, int timeoutMs, Func<byte[], bool> match)
    {
        resp = Array.Empty<byte>();
        if (!d.Write(req)) return false;
        long end = Environment.TickCount64 + timeoutMs;
        while (true)
        {
            long left = end - Environment.TickCount64;
            if (left <= 0) return false;
            var r = d.Read((int)left);
            if (r == null) return false;
            if (match(r)) { resp = r; return true; }
        }
    }

    // ---------- Cloud III / Cloud II Core Wireless：0x66 <cmd> ----------

    private static bool Cloud3(HidCollection c, ref DeviceStatus s)
    {
        using var d = HidDev.Open(c);
        if (d == null) return false;
        bool q(byte cmd, out byte[] r) => Query(d, new byte[] { 0x66, cmd }, out r, 800,
            r2 => r2.Length >= 5 && r2[0] == 0x66 && r2[1] == cmd);

        byte[] r;
        if (!q(0x82, out r)) return false;
        bool core = c.Pid == 0x069F || c.Pid == 0x0995 || c.Pid == 0x0795;
        // 0795 是 Cloud II Core Wireless 的第二个 ID（如充电时），两个 ID 归到同一台。
        s = Base(c.Pid == 0x0795 ? (ushort)0x0995 : c.Pid,
            core ? "HyperX Cloud II Core Wireless" : "HyperX Cloud III Wireless");
        s.Connected = r[2] != 0;
        if (s.Connected)
        {
            if (q(0x8A, out r)) s.Charging = r[2] == 1;
            if (q(0x89, out r) && r[4] <= 100)
            {
                s.Percent = r[4];
                s.Millivolts = (r[2] << 8) | r[3];
            }
        }
        return true;
    }

    // ---------- Cloud II Wireless（HP）：06 FF BB <cmd> ----------

    private static bool Cloud2(HidCollection c, ref DeviceStatus s)
    {
        using var d = HidDev.Open(c);
        if (d == null) return false;
        bool q(byte cmd, out byte[] r) => Query(d, new byte[] { 0x06, 0xFF, 0xBB, cmd }, out r, 1000,
            r2 => r2.Length >= 8 && r2[0] == 0x06 && r2[1] == 0xFF && r2[2] == 0xBB && r2[3] == cmd);

        byte[] r;
        if (!q(0x02, out r) || r[7] > 100) return false;
        s = Base(c.Pid, "HyperX Cloud II Wireless");
        s.Percent = r[7];
        s.Millivolts = (r[5] << 8) | r[6];
        if (q(0x03, out r)) s.Charging = r[4] == 1;
        return true;
    }

    // ---------- Cloud II Wireless（Kingston 1718）/ Cloud Flight S：62 字节定长帧 ----------

    private static bool Cloud2Kingston(HidCollection c, ref DeviceStatus s)
    {
        bool cloud2 = c.Pid == 0x1718;
        using var d = HidDev.Open(c);
        if (d == null) return false;
        bool q(byte cmd, out byte[] r)
        {
            if (cloud2)
            {
                // 先从控制管道读一条报告号 0x06 的输入报告，否则写入会被丢弃。
                d.GetInputReport(0x06);
            }
            byte[] req = { 0x06, 0x00, 0x02, 0x00, 0x9A, 0x00, 0x00, 0x68, 0x4A, 0x8E, 0x0A, 0x00, 0x00, 0x00, 0xBB, cmd, 0x00 };
            return Query(d, req, out r, 1000,
                r2 => r2.Length >= 8 && r2[0] == 0x0B && r2[2] == 0xBB && r2[3] == cmd);
        }

        byte[] r;
        if (!q(0x02, out r) || r[7] > 100) return false;
        s = Base(c.Pid, (c.Pid == 0x16EA || c.Pid == 0x16EB) ? "HyperX Cloud Flight S" : "HyperX Cloud II Wireless");
        s.Percent = r[7];
        if (!cloud2 && q(0x03, out r)) s.Charging = r[4] == 1;
        return true;
    }

    // ---------- Cloud Alpha Wireless：21 BB <cmd> ----------

    private static bool CloudAlpha(HidCollection c, ref DeviceStatus s)
    {
        using var d = HidDev.Open(c);
        if (d == null) return false;
        bool q(byte cmd, out byte[] r) => Query(d, new byte[] { 0x21, 0xBB, cmd }, out r, 1000,
            r2 => r2.Length >= 4 && r2[0] == 0x21 && r2[2] == cmd);

        byte[] r;
        if (!q(0x03, out r)) return false;
        s = Base(c.Pid, "HyperX Cloud Alpha Wireless");
        s.Connected = r[3] != 0x01;
        if (!s.Connected) return true;
        if (q(0x0C, out r)) s.Charging = r[3] == 0x01;
        if (q(0x0B, out r) && r[3] <= 100) s.Percent = r[3];
        return true;
    }

    // ---------- Cloud Alpha 2 Wireless：[cmd][sub]，应答 [cmd+1][sub] ----------

    private static bool CloudAlpha2(HidCollection c, ref DeviceStatus s)
    {
        using var d = HidDev.Open(c);
        if (d == null) return false;
        bool q(byte cmd, byte sub, out byte[] r) => Query(d, new byte[] { cmd, sub }, out r, 1000,
            r2 => r2.Length >= 8 && r2[0] == (byte)(cmd + 1) && r2[1] == sub);

        byte[] r;
        if (!q(0x52, 0x01, out r)) return false;
        s = Base(c.Pid, "HyperX Cloud Alpha 2 Wireless");
        s.Connected = r[2] != 0;
        if (s.Connected && q(0x50, 0x02, out r) && r[2] <= 100)
        {
            s.Percent = r[2];
            s.Charging = r[3] == 0x01;
            s.Millivolts = r[6] | (r[7] << 8);
        }
        return true;
    }

    // ---------- 一代 Pulsefire Haste Wireless：无编号 0x00 0x51 ----------

    private static bool HasteOriginal(HidCollection c, ref DeviceStatus s)
    {
        using var d = HidDev.Open(c);
        if (d == null) return false;
        byte[] r;
        if (!Query(d, new byte[] { 0x00, 0x51 }, out r, 800, r2 => r2.Length >= 6 && r2[0] == 0x51)) return false;

        s = Base(c.Pid, "HyperX Pulsefire Haste Wireless");
        s.Kind = DeviceKind.Mouse;
        s.Via = c.Pid == 0x028E ? "2.4 GHz receiver" : "USB cable";
        // 0 和 FF 在本协议下表示不可用（尤其有线模式）。
        if (r[4] >= 1 && r[4] <= 100)
        {
            s.Percent = r[4];
            s.Charging = r[5] == 0x01 || r[5] == 0x02;
            s.Full = r[5] == 0x02;
        }
        return true;
    }

    // ---------- Pulsefire Haste 2 系列 / Saga Pro：52 01 / 50 02 ----------

    private static bool HasteWireless(HidCollection c, ref DeviceStatus s)
    {
        bool wired = c.Pid == kHaste2Cable;
        using var d = HidDev.Open(c);
        if (d == null) return false;
        bool q(byte cmd, byte sub, out byte[] r) => Query(d, new byte[] { cmd, sub }, out r, 1000,
            r2 => r2.Length >= 8 && r2[0] == (byte)(cmd + 1) && r2[1] == sub);

        // 唤醒期间接收器先回一条 FF .. 帧，电池查询需最多重试 4 次。
        bool battery(out byte[] r)
        {
            r = Array.Empty<byte>();
            for (int i = 0; i < 4; i++)
            {
                bool waking = false;
                bool got = Query(d, new byte[] { 0x50, 0x02 }, out r, 1000, r2 =>
                {
                    if (r2.Length > 0 && r2[0] == 0xFF) { waking = true; return true; }
                    return r2.Length >= 8 && r2[0] == 0x51 && r2[1] == 0x02;
                });
                if (got && !waking) return r[2] <= 100;
                if (!got) return false;
                Thread.Sleep(30);
            }
            return false;
        }

        byte[] r;
        // 断线回复超时不算错误，由电池查询决定；有线模式鼠标始终在线。
        bool linkKnown = q(0x52, 0x01, out r);
        bool linked = wired || !linkKnown || r[2] != 0;
        bool gotBattery = linked && battery(out r);
        if (!linkKnown && !gotBattery) return false;

        // 开机约 5 秒内鼠标先报 40%，落在稳定窗口内的读数不采信；首帧默认已开机较久。
        const ulong kSettleMs = 6000;
        ulong now = (ulong)Environment.TickCount64;
        if (!linked) _hasteLinkUpAt = 0;
        else if (_hasteLinkUpAt == 0) _hasteLinkUpAt = _hastePolled ? now : now - kSettleMs;
        _hastePolled = true;
        bool settled = now - _hasteLinkUpAt >= kSettleMs;

        // 有线读数沿用接收器的 key，充电时历史连续。
        s = Base(wired ? kHaste2Dongle : c.Pid,
            c.Pid == 0x0AB5 ? "HyperX Pulsefire Haste 2 Core Wireless"
            : c.Pid == 0x0DA0 ? "HyperX Pulsefire Haste 2 Mini"
            : c.Pid == 0x06BF ? "HyperX Pulsefire Saga Pro"
            : "HyperX Pulsefire Haste 2 Wireless");
        s.Kind = DeviceKind.Mouse;
        if (wired) s.Via = "USB cable";
        s.Connected = linked;
        if (gotBattery && settled)
        {
            s.Percent = r[2];
            s.Charging = r[3] == 0x01 || r[3] == 0x02;
            s.Millivolts = r[6] | (r[7] << 8);
        }
        return true;
    }

    // ---------- Pulsefire Dart：0x00 0x51 心跳帧 ----------

    private static bool PulsefireDart(HidCollection c, ref DeviceStatus s)
    {
        using var d = HidDev.Open(c);
        if (d == null) return false;
        byte[] r;
        if (!Query(d, new byte[] { 0x00, 0x51 }, out r, 1000, r2 => r2.Length >= 6 && r2[0] == 0x51)) return false;
        s = Base(c.Pid, "HyperX Pulsefire Dart");
        s.Kind = DeviceKind.Mouse;
        if (r[1] != 0x00 || r[2] != 0x00 || r[3] != 0x03 || r[4] > 100)
        {
            s.Asleep = true; // 应答里没有电量（如 51 00 02 EC 05），保留上一次读数
            return true;
        }
        s.Percent = r[4];
        s.Charging = r[5] == 0x01;
        return true;
    }

    // ---------- Cloud Flight：21 FF 05 电压帧 ----------

    private static bool CloudFlight(HidCollection c, ref DeviceStatus s)
    {
        using var d = HidDev.Open(c);
        if (d == null) return false;
        byte[] r;
        if (!Query(d, new byte[] { 0x21, 0xFF, 0x05 }, out r, 1000, r2 => r2.Length >= 5)) return false;
        int mv = (r[3] << 8) | r[4];
        s = Base(c.Pid, "HyperX Cloud Flight");
        s.Millivolts = mv;
        if (mv > 0x100B)
        {
            s.Charging = true;
        }
        else if (mv <= 3648)
        {
            s.Percent = BatteryUtil.Clamp100((int)(0.00125 * mv));
        }
        else if (mv > 3975)
        {
            s.Percent = 100;
        }
        else
        {
            double v = mv;
            double p = 0.00000002547505 * Math.Pow(v, 4) - 0.0003900299 * Math.Pow(v, 3)
                       + 2.238321 * v * v - 5706.256 * v + 5452299.0;
            s.Percent = BatteryUtil.Clamp100((int)Math.Round(p, MidpointRounding.AwayFromZero));
        }
        return true;
    }

    // ---------- Cloud III S / Stinger 3：报告 0x0C ----------

    private static bool Cloud3S(HidCollection c, ref DeviceStatus s)
    {
        using var d = HidDev.Open(c);
        if (d == null) return false;
        bool q(byte cmd, out byte[] r) => Query(d, new byte[] { 0x0C, 0x02, 0x03, 0x01, 0x00, cmd }, out r, 1000,
            r2 => r2.Length >= 7 && r2[0] == 0x0C && r2[5] == cmd && r2[6] != 0xFF);

        byte[] r;
        if (!q(0x02, out r)) return false;
        s = Base(c.Pid, c.Pid == 0x03C6 ? "HyperX Cloud Stinger 3 Wireless" : "HyperX Cloud III S Wireless");
        s.Connected = r[6] == 2;
        if (!s.Connected) return true;
        if (q(0x06, out r) && r[6] <= 100) s.Percent = r[6];
        if (q(0x48, out r)) s.Charging = r[6] == 1 || r[6] == 2;
        return true;
    }

    // ---------- Cloud Stinger Core：特征报告 FF 帧 ----------

    private static readonly byte[] kStingerCoreConnection =
    {
        0xFF, 0x07, 0x00, 0xFD, 0x04, 0x00, 0x00, 0x02, 0x82, 0x03,
        0x05, 0x29, 0x0F, 0x00, 0x00, 0x03, 0x68, 0x10, 0x00, 0x00
    };
    private static readonly byte[] kStingerCoreBattery =
    {
        0xFF, 0x07, 0x00, 0xFD, 0x04, 0x0C, 0xF1, 0x02, 0x01, 0x04, 0xF0, 0x0C
    };
    private static readonly int[] kStingerCorePct = { 100, 90, 80, 70, 60, 50, 40, 30, 20, 10, 0 };
    private static readonly int[] kStingerCoreChargingMv = { 4130, 4090, 4050, 4000, 3967, 3946, 3930, 3916, 3871, 3831, 3400 };
    private static readonly int[] kStingerCoreDischargingMv = { 4121, 4042, 3954, 3905, 3838, 3785, 3763, 3738, 3700, 3651, 3517 };

    private static bool StingerCore(HidCollection c, ref DeviceStatus s)
    {
        using var d = HidDev.Open(c);
        if (d == null) return false;
        bool exchange(byte[] cmd, out byte[] r, Func<byte[], bool> good)
        {
            r = Array.Empty<byte>();
            if (!d.SetFeature(cmd)) { return false; }
            for (int i = 0; i < 10; i++)
            {
                Thread.Sleep(20);
                r = d.GetFeature(0xFF) ?? Array.Empty<byte>();
                if (r.Length < 13) return false;
                if (good(r)) return true;
            }
            return false;
        }
        bool Fresh(byte[] r2) => !(r2[1] == 0x01 && r2[2] == 0x00) && !(r2[1] == 0x12 && r2[2] == 0x05);
        bool BatteryFrame(byte[] r2) => r2[0] == 0xFF && r2[1] == 0x12 && r2[2] == 0x05;

        byte[] r;
        // 部分接收器连接读只回 FF 01 00，重试 10 次后保留最后一条。
        if (!exchange(kStingerCoreConnection, out r, Fresh) && !(r.Length >= 13 && r[1] == 0x01 && r[2] == 0x00)) return false;
        s = Base(c.Pid, c.Pid == 0x173F ? "HyperX Cloud Core Wireless"
            : c.Pid == 0x0A8E ? "HyperX Cloud Stinger Core Wireless DTS"
            : "HyperX Cloud Stinger Core Wireless");
        s.Connected = r[11] == 0x01;
        if (!s.Connected || !exchange(kStingerCoreBattery, out r, BatteryFrame)) return true;
        byte code = r[9];
        if (code != 0x03 && code != 0x05 && code != 0x06) return true;
        s.Millivolts = r[11] | (r[12] << 8);
        s.Charging = code == 0x05;
        s.Percent = code == 0x06
            ? 100
            : BatteryUtil.Interpolate(s.Millivolts, code == 0x05 ? kStingerCoreChargingMv : kStingerCoreDischargingMv, kStingerCorePct);
        return true;
    }

    // ---------- Cloud Stinger 2 Wireless：06 FF BB <cmd>（门控限频） ----------

    private static bool QueryStinger2(HidCollection c, ref DeviceStatus s)
    {
        using var d = HidDev.Open(c);
        if (d == null) return false;
        bool q(byte cmd, out byte[] r) => Query(d, new byte[] { 0x06, 0xFF, 0xBB, cmd }, out r, 1000,
            r2 => r2.Length >= 8 && r2[0] == 0x06 && r2[1] == 0xFF && r2[2] == 0xBB && r2[3] == cmd);

        byte[] r;
        if (!q(0x01, out r)) return false;
        s = Base(c.Pid, "HyperX Cloud Stinger 2 Wireless");
        s.Connected = r[4] == 0x01;
        if (!s.Connected) return true;
        if (q(0x02, out r) && r[7] <= 100) s.Percent = r[7];
        if (s.Percent >= 0 && q(0x03, out r))
        {
            s.Charging = r[4] == 0x01 || r[4] == 0x02;
            s.Full = r[4] == 0x02;
        }
        return true;
    }

    // ---------- Stinger 2 查询门控 ----------

    private sealed class Stinger2Gate
    {
        private const ulong kMinGapMs = 60 * 1000;            // 每轮查询至少间隔一分钟
        private const ulong kSettleMs = 15 * 1000;            // 刚插上的接收器先静置 15 秒
        private const ulong kBackoffBaseMs = 2 * 60 * 1000;   // 失败后退避 2、4、8、16、30 分钟
        private const ulong kBackoffMaxMs = 30 * 60 * 1000;

        private bool _seen, _queried;
        private ulong _notBefore, _lastQuery, _retryAt;
        private int _failures;

        public void Seen(ulong now, bool appRunning)
        {
            if (_seen) return;
            _seen = true;
            _notBefore = appRunning ? now + kSettleMs : now;
        }

        public bool MayQuery(ulong now) =>
            _seen && now >= _notBefore && now >= _retryAt && (!_queried || now - _lastQuery >= kMinGapMs);

        public bool BackingOff(ulong now) => _failures > 0 && now < _retryAt;

        public void Begin(ulong now) { _queried = true; _lastQuery = now; }

        public void Succeeded() { _failures = 0; _retryAt = 0; }

        public void Failed(ulong now)
        {
            int shift = Math.Min(_failures, 4);
            ++_failures;
            _retryAt = now + Math.Min(kBackoffBaseMs << shift, kBackoffMaxMs);
        }
    }

    private sealed class Stinger2Receiver
    {
        public Stinger2Gate Gate = new();
        public DeviceStatus Last = new();
        public bool HaveLast;
    }

    private static void PollStinger2(PollContext ctx)
    {
        bool appRunning = _stinger2Polled;
        _stinger2Polled = true;
        if (ctx.IsClaimed(kStinger2Vid, kStinger2Pid)) return;

        bool present = false;
        foreach (var col in ctx.Colls)
            if (col.Vid == kStinger2Vid && col.Pid == kStinger2Pid) present = true;

        var colls = ctx.Find(kStinger2Vid, kStinger2Pid, c => c.UsagePage == 0xFF90 && c.Usage == 0x0303);

        var alive = new HashSet<string>();
        foreach (var col in colls) alive.Add(col.Path);
        foreach (var key in _stinger2Receivers.Keys.Where(k => !alive.Contains(k)).ToList())
            _stinger2Receivers.Remove(key);

        if (!present) return;
        ctx.Claim(kStinger2Vid, kStinger2Pid);
        if (colls.Count == 0) return;

        var c = colls[0];
        if (!_stinger2Receivers.TryGetValue(c.Path, out var rx))
        {
            rx = new Stinger2Receiver();
            _stinger2Receivers[c.Path] = rx;
        }

        ulong now = (ulong)Environment.TickCount64;
        rx.Gate.Seen(now, appRunning);

        void ReportLast(bool stale)
        {
            if (!rx.HaveLast) return;
            var s = rx.Last;
            if (stale && s.Connected) { s.Asleep = true; s.Percent = -1; }
            ctx.Add(s, kStinger2Vid, kStinger2Pid);
        }

        if (!rx.Gate.MayQuery(now))
        {
            ReportLast(rx.Gate.BackingOff(now));
            return;
        }

        rx.Gate.Begin(now);
        var s = new DeviceStatus();
        bool answered = QueryStinger2(c, ref s);
        if (answered && (!s.Connected || s.Percent >= 0))
        {
            rx.Gate.Succeeded();
            rx.Last = s;
            rx.HaveLast = true;
            ctx.Add(s, kStinger2Vid, kStinger2Pid);
            return;
        }
        rx.Gate.Failed(now);
        if (answered) ctx.Add(s, kStinger2Vid, kStinger2Pid);
        else ReportLast(true);
    }

    // ---------- 型号表 ----------

    private static readonly List<HyperXModel> _kModels = new()
    {
        new HyperXModel
        {
            Vid = 0x03F0, Pids = new[] { (ushort)0x0FCC, (ushort)0x05B7, (ushort)0x0C9D },
            Accept = c => c.OutLen == 62 && c.InLen == 62, Poll = Cloud3
        },
        // Cloud II Core Wireless：与 Cloud III 同一 66 <cmd> 协议，64 字节报告。
        new HyperXModel
        {
            Vid = 0x03F0, Pids = new[] { (ushort)0x069F, (ushort)0x0995, (ushort)0x0795 },
            Accept = c => c.UsagePage >= 0xFF00 && c.OutLen >= 62 && c.InLen >= 62, Poll = Cloud3
        },
        // Cloud III S / Stinger 3：0x0C 报告在 64/64 字节集合上（Windows 页 01C0）。
        new HyperXModel
        {
            Vid = 0x03F0, Pids = new[] { (ushort)0x06BE, (ushort)0x02CC, (ushort)0x03C6 },
            Accept = c => c.OutLen == 64 && c.InLen == 64, Poll = Cloud3S
        },
        // 0D93 不在此表：PollStinger2 对它限频。
        new HyperXModel
        {
            Vid = 0x03F0, Pids = new[] { (ushort)0x0696, (ushort)0x018B, (ushort)0x0C8C },
            Accept = c => c.UsagePage == 0xFF90 && c.Usage == 0x0303, Poll = Cloud2
        },
        new HyperXModel
        {
            Vid = 0x0951, Pids = new[] { (ushort)0x1718 },
            Accept = c => c.OutLen == 62, Poll = Cloud2Kingston
        },
        // Cloud Flight S 共享 Cloud II 只读协议（FF13:0001，62 字节）。
        new HyperXModel
        {
            Vid = 0x0951, Pids = new[] { (ushort)0x16EA, (ushort)0x16EB },
            Accept = c => c.UsagePage == 0xFF13 && c.Usage == 0x0001 && c.InLen == 62 && c.OutLen == 62,
            Poll = Cloud2Kingston
        },
        new HyperXModel
        {
            Vid = 0x03F0, Pids = new[] { (ushort)0x098D },
            Accept = c => c.UsagePage >= 0xFF00 && c.OutLen >= 3, Poll = CloudAlpha
        },
        new HyperXModel
        {
            Vid = 0x03F0, Pids = new[] { (ushort)0x08BE },
            Accept = c => c.UsagePage == 0xFF13 && c.Usage == 0xFF00, Poll = CloudAlpha2
        },
        // 一代 Pulsefire Haste：2.4G 接收器与 USB 线，64 字节无编号供应商报告。
        new HyperXModel
        {
            Vid = 0x03F0, Pids = new[] { (ushort)0x028E, (ushort)0x048E },
            Accept = c => c.UsagePage == 0xFF00 && c.Usage == 0x0001 && c.InLen >= 65 && c.OutLen >= 65,
            Poll = HasteOriginal
        },
        // Haste 2 接收器 0F98、有线 0D97（排在前面，同时存在时有线优先）、Core 0AB5、Mini 0DA0、Saga Pro 06BF。
        new HyperXModel
        {
            Vid = 0x03F0, Pids = new[] { (ushort)0x0AB5, kHaste2Cable, kHaste2Dongle, (ushort)0x0DA0, (ushort)0x06BF },
            Accept = c => c.UsagePage >= 0xFF00 && c.OutLen >= 2 && c.InLen >= 8, Poll = HasteWireless
        },
        // Pulsefire Dart 接收器：FF00:0001，MI_02。
        new HyperXModel
        {
            Vid = 0x0951, Pids = new[] { (ushort)0x16E1 },
            Accept = c => c.UsagePage == 0xFF00 && c.OutLen >= 2 && c.InLen >= 6, Poll = PulsefireDart
        },
        new HyperXModel
        {
            Vid = 0x0951, Pids = new[] { (ushort)0x16C4, (ushort)0x1723, (ushort)0x1749 },
            Accept = c => c.UsagePage >= 0xFF00 && c.OutLen >= 3, Poll = CloudFlight
        },
        new HyperXModel
        {
            Vid = 0x03F0, Pids = new[] { (ushort)0x0E90 },
            Accept = c => c.UsagePage >= 0xFF00 && c.OutLen >= 3, Poll = CloudFlight
        },
        // Stinger Core：PS 接收器（HP 0A93、Kingston 1713）、HP DTS 0A8E、原 Kingston 接收器、Cloud Core DTS 173F。
        new HyperXModel
        {
            Vid = 0x03F0, Pids = new[] { (ushort)0x0A93, (ushort)0x0A8E, (ushort)0x0B93 },
            Accept = c => c.UsagePage == 0xFF00 && c.Usage == 0x0001 && c.FeatLen >= 32, Poll = StingerCore
        },
        new HyperXModel
        {
            Vid = 0x0951, Pids = new[] { (ushort)0x170B, (ushort)0x1713, (ushort)0x173F },
            Accept = c => c.UsagePage == 0xFF00 && c.Usage == 0x0001 && c.FeatLen >= 32, Poll = StingerCore
        }
    };

    // ---------- 入口 ----------

    /// <summary>轮询所有 HyperX 设备。</summary>
    public static void Poll(PollContext ctx)
    {
        PollStinger2(ctx);
        foreach (var m in _kModels)
        {
            foreach (ushort pid in m.Pids)
            {
                if (ctx.IsClaimed(m.Vid, pid)) continue;
                foreach (var c in ctx.Find(m.Vid, pid, m.Accept))
                {
                    var s = new DeviceStatus();
                    bool answered;
                    try
                    {
                        answered = m.Poll(c, ref s);
                    }
                    catch
                    {
                        answered = false;
                    }
                    if (answered)
                    {
                        ctx.Add(s, m.Vid, pid);
                        // 鼠标走有线时，接收器只会再列一遍（已关机），归到同一 key，顺手 Claim 接收器。
                        if (m.Vid == 0x03F0 && pid == kHaste2Cable) ctx.Claim(0x03F0, kHaste2Dongle);
                        break;
                    }
                }
            }
        }
    }
}
