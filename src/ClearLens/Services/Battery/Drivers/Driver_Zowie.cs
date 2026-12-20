namespace ClearLens.Services.Battery;

// BenQ ZOWIE 无线鼠标（VID 04A5）。Zowie 不带软件，以下厂商命令依据社区公开协议资料整理。
// 只发只读电量命令（其它 EC-CW 命令会重启接收器并解除配对）。
//  * EC-CW 系（EC1/EC2/EC3-CW）：接收器 8006，有线 8005。无编号 64 字节输出报告 [A5 03]；
//    应答 [mV 低][mV 高][百分比]... 未连链路时 mV = 0。Enhanced Receiver 在 usage page 00FF 而非 FFxx 上声明此集合。
//    出自 公开资料。
//  * DW 系（U2-DW、S2-DW …）：接收器 800A。输出报告 08 [B4 15]，usage page FF03；
//    应答输入报告 09，usage page FF04：mV = ([1] * 256 + [2]) * 10，[4] == C8。
//    出自 公开资料 (MIT)。
//  * U2：接收器 8008（产品串 "BenQ ZOWIE Gaming Mouse"），FF03 / FF04 布局与命令同 DW 系。
// 充电座上鼠标靠触点充电，USB 上看不到新东西；无线只拿到电压。充电状态按电压走势推断
// （规则同 zowie-battery-tray）：比最低读数高 50 mV 视为放上充电座，比最高读数低 20 mV 视为取下。
// 接收器只在鼠标发来新电压时转发，读数是阶梯变化的。

/// <summary>ZOWIE 无线鼠标（04A5）。</summary>
public static class Driver_Zowie
{
    // 电压 -> 百分比，锚定鼠标自身 LED 阈值（10 / 25 / 50 %）。
    private static int ZowiePercent(int mv)
    {
        int[] v = { 4200, 4000, 3890, 3760, 3680, 3500 };
        int[] p = { 100, 75, 50, 25, 10, 0 };
        return BatteryUtil.Interpolate(mv, v, p);
    }

    // 按一个接收器的电压走势猜充电状态。只由轮询线程触碰。
    private sealed class ChargeTrend
    {
        private bool _has;
        private bool _charging;
        private int _peak;
        private int _trough;

        public bool Update(int mv)
        {
            if (!_has)
            {
                _has = true;
                _charging = mv >= 4250; // 静置锂电池不会长期高于约 4.2 V
                _peak = _trough = mv;
            }
            else if (_charging)
            {
                _peak = Math.Max(_peak, mv);
                if (mv <= _peak - 20) { _charging = false; _trough = mv; }
            }
            else
            {
                _trough = Math.Min(_trough, mv);
                if (mv >= _trough + 50) { _charging = true; _peak = mv; }
            }
            return _charging;
        }
    }

    private static readonly Dictionary<ushort, ChargeTrend> gTrend = new();

    private static ChargeTrend Trend(ushort pid)
    {
        if (!gTrend.TryGetValue(pid, out var t)) { t = new ChargeTrend(); gTrend[pid] = t; }
        return t;
    }

    private static bool PollCw(PollContext ctx, ushort pid)
    {
        foreach (var c in ctx.Find(0x04A5, pid, c =>
            (c.UsagePage >= 0xFF00 || c.UsagePage == 0x00FF) && c.OutLen == 65))
        {
            using var d = HidDev.Open(c);
            if (d == null) continue;
            d.Flush();
            if (!d.Write(new byte[] { 0x00, 0xA5, 0x03 })) continue;
            var r = d.Read(1000);
            if (r == null || r.Length < 3) continue;
            int mv = r[0] | (r[1] << 8);
            if (mv != 0 && (mv < 3000 || mv > 4500)) continue; // 不是电量应答
            var s = new DeviceStatus();
            s.Key = "zowie:" + BatteryUtil.Hex4(pid);
            s.Name = "ZOWIE EC-CW";
            s.Kind = DeviceKind.Mouse;
            s.Via = pid == 0x8005 ? "USB cable" : "2.4 GHz receiver";
            s.Charging = pid == 0x8005;
            if (mv == 0)
            {
                s.Connected = false;
            }
            else
            {
                s.Millivolts = mv;
                s.Percent = (r[2] >= 1 && r[2] <= 100) ? r[2] : ZowiePercent(mv);
            }
            ctx.Add(s, 0x04A5, pid);
            return true;
        }
        return false;
    }

    private static bool PollDw(PollContext ctx, ushort pid)
    {
        var cmd = ctx.Find(0x04A5, pid, c => c.UsagePage == 0xFF03 && c.OutLen == 16);
        var rep = ctx.Find(0x04A5, pid, c => c.UsagePage == 0xFF04 && c.InLen == 16);
        if (cmd.Count == 0 || rep.Count == 0) return false;
        using var inDev = HidDev.Open(rep[0]); // 先开应答通道
        using var outDev = HidDev.Open(cmd[0]);
        if (inDev == null || outDev == null) return false;
        inDev.Flush();
        if (!outDev.Write(new byte[] { 0x08, 0xB4, 0x15 })) return false;
        long end = Environment.TickCount64 + 1500;
        byte[] r = Array.Empty<byte>();
        bool ok = false;
        while (end - Environment.TickCount64 > 0)
        {
            int left = (int)(end - Environment.TickCount64);
            var rr = inDev.Read(left);
            if (rr == null || rr.Length < 5) break;
            r = rr;
            if (r[0] == 0x09) { ok = true; break; }
        }
        if (!ok || r[1] == 0xE6 || r[4] != 0xC8) return false;
        int mv = (r[1] * 256 + r[2]) * 10;
        bool cable = pid != 0x800A && pid != 0x8008; // 800A: DW 接收器，8008: U2 接收器
        var s = new DeviceStatus();
        s.Key = "zowie:" + BatteryUtil.Hex4(pid);
        s.Name = BatteryUtil.HidProduct(cmd[0]);
        if (pid == 0x8008) s.Name = "ZOWIE U2"; // 它的接收器只报 "BenQ ZOWIE Gaming Mouse"
        else if (s.Name.Length == 0 || s.Name.Contains("Receiver", StringComparison.Ordinal)) s.Name = "ZOWIE DW mouse";
        s.Kind = DeviceKind.Mouse;
        s.Via = cable ? "USB cable" : "2.4 GHz receiver";
        if (mv == 0)
        {
            s.Connected = false;
        }
        else
        {
            s.Millivolts = mv;
            s.Percent = ZowiePercent(mv);
            s.Charging = cable || Trend(pid).Update(mv);
        }
        ctx.Add(s, 0x04A5, pid);
        return true;
    }

    public static void Poll(PollContext ctx)
    {
        foreach (var (vid, pid) in ctx.Products(0x04A5))
        {
            if (pid == 0x8005 || pid == 0x8006) PollCw(ctx, pid);
            else PollDw(ctx, pid); // 只有存在 DW 命令/应答集合的设备才会动作
        }
    }
}
