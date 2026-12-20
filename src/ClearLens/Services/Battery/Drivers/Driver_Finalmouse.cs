using ClearLens.Services.Battery;

namespace ClearLens.Services.Battery;

// Finalmouse UltralightX (ULX) / Starlight X (SLX) 的 2.4 GHz 接收器（VID 361D）。
// 协议出处：xpanel（Finalmouse 网页配置器），经 OpenMouse mouse-protocol 与
// 公开资料 实现；帧走厂商集合 FF00，按报告长度补零：
//   [报告号][内层长度=2+n][0x80|命令][n][n 字节载荷]
// 空载荷写为 GET，应答以输入报告原样命令号返回。仅发 GET：先读 xpanel 起始命令
// （ULX lift-off 21 / SLX 配置名册 57），再 wake/all(96) 触发接收器推送状态 burst。
// burst 中：5=电压 mV u16 LE（按 xpanel 校准曲线换算）；38=电量 [百分比][mV u16 LE]（优先）；
// 37=充电状态(1=充电)；36=链路状态(0=未连鼠标)。鼠标直连线（361D:0102/0310/0311）报告号未知，不覆盖。

public static class Driver_Finalmouse
{
    private const ushort kVid = 0x361D;
    private const byte kVoltage = 5, kLink = 36, kCharging = 37, kStateOfCharge = 38, kWakeAll = 96;

    private readonly record struct Model(ushort Pid, string Name, bool Slx, byte OutId, byte InId, byte FirstGet);

    private static readonly Model[] kModels =
    {
        new(0x0100, "Finalmouse UltralightX", false, 0x04, 0x05, 21),
        new(0x0300, "Finalmouse Starlight X", true, 0x01, 0x02, 57),
        new(0x0301, "Finalmouse Starlight X", true, 0x01, 0x02, 57),
    };

    private sealed class Status
    {
        public int Soc = -1;   // 电量百分比，-1 未上报
        public int Mv;         // 电池电压
        public int Charging = -1; // -1 = 未上报
        public int Link = -1;
    }

    // xpanel 电压曲线：校准点之间线性，四舍五入到最近百分比。
    private static int PercentFromMillivolts(int mv)
    {
        int[] kMv = { 3000, 3620, 3660, 3740, 3880, 4170, 4380 };
        double[] kPct = { 0.2, 5, 10, 25, 50, 75, 100 };
        if (mv <= kMv[0]) return 0;
        for (int i = 1; i < kMv.Length; ++i)
        {
            if (mv > kMv[i]) continue;
            double f = (double)(mv - kMv[i - 1]) / (kMv[i] - kMv[i - 1]);
            return (int)Math.Floor(kPct[i - 1] + (kPct[i] - kPct[i - 1]) * f + 0.5);
        }
        return 100;
    }

    private static bool ValidMillivolts(int mv) => mv > 0 && mv < 5000;

    private static void Decode(byte[] r, byte inId, Status st)
    {
        if (r.Length < 4 || r[0] != inId) return;
        int inner = Math.Min(r[1], r.Length - 2);
        if (inner < 2) return;
        int n = Math.Min(r[3], inner - 2);
        switch (r[2])
        {
            case kVoltage:
                if (n >= 2 && ValidMillivolts(r[4] | r[5] << 8)) st.Mv = r[4] | r[5] << 8;
                break;
            case kStateOfCharge:
                if (n >= 3 && r[4] <= 100)
                {
                    st.Soc = r[4];
                    if (ValidMillivolts(r[5] | r[6] << 8)) st.Mv = r[5] | r[6] << 8;
                }
                break;
            case kCharging:
                if (n >= 1) st.Charging = r[4];
                break;
            case kLink:
                if (n >= 1) st.Link = r[4];
                break;
        }
    }

    private static bool Get(HidDev d, byte reportId, byte command) =>
        d.Write(new byte[] { reportId, 2, (byte)(0x80 | command), 0 });

    private static bool Query(HidDev d, Model m, Status st)
    {
        if (!Get(d, m.OutId, m.FirstGet) || !Get(d, m.OutId, kWakeAll)) return false;
        // xpanel 最长等 1 s 等 burst；电量进来后充电状态通常同 burst 随后到达，故只再短等。
        // SLX 自身百分比(38)优先于电压，这里继续等它。
        long end = Environment.TickCount64 + 1000;
        bool shortened = false;
        for (;;)
        {
            bool level = st.Soc >= 0 || (!m.Slx && st.Mv > 0);
            if (level && st.Charging >= 0) break;
            if (level && !shortened)
            {
                end = Math.Min(end, Environment.TickCount64 + 150);
                shortened = true;
            }
            long left = end - Environment.TickCount64;
            if (left <= 0) break;
            var r = d.Read((int)left);
            if (r == null) break;
            Decode(r, m.InId, st);
        }
        return true;
    }

    public static void Poll(PollContext ctx)
    {
        foreach (var m in kModels)
        {
            if (ctx.IsClaimed(kVid, m.Pid)) continue;
            var colls = ctx.Find(kVid, m.Pid, c =>
                c.UsagePage == 0xFF00 && (m.Slx || c.Usage == 1) && c.InLen >= 4 && c.OutLen >= 4);
            // SLX 厂商 usage 未知；先试 usage 1（ULX 的那个）。
            colls = colls.OrderByDescending(c => c.Usage == 1).ToList();
            foreach (var c in colls)
            {
                using var d = HidDev.Open(c);
                if (d == null) continue;
                var st = new Status();
                if (!Query(d, m, st)) continue;

                var s = new DeviceStatus();
                if (st.Soc >= 0) s.Percent = st.Soc;
                else if (st.Mv > 0) s.Percent = PercentFromMillivolts(st.Mv);
                else if (st.Link == 0) s.Asleep = true; // 接收器有应答，鼠标休眠/关机：保留上次值
                else continue; // 无应答：宽限期内界面保留上次读数并置灰

                s.Millivolts = st.Mv;
                s.Charging = st.Charging == 1;
                s.Key = "finalmouse:" + BatteryUtil.Hex4(m.Pid);
                s.Name = m.Name;
                s.Kind = DeviceKind.Mouse;
                s.Via = "2.4 GHz receiver";
                s.GraceSec = 1800;
                ctx.Add(s, kVid, m.Pid);
                break;
            }
        }
    }
}
