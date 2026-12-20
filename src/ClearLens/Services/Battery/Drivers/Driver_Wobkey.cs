namespace ClearLens.Services.Battery;

// Wobkey Rainy75 V2 键盘：2.4 GHz 接收器 36B0:3071 / USB 有线 36B0:3075。
// 电量为被动推送：发 0x93 "enable" 命令后，键盘约每 5 秒广播一帧 0xBB 报告，携带百分比与充电状态，无需再查询。
// 帧格式（FF60:0061 厂商集合，无编号 256 字节报告，报告号 0，零填充到报告长度）：
//   BE <cmd> <len> <载荷...> ED
//   enable（TX）：BE 93 05 01 ED
//   遥测（RX）：BE BB 06 <percent> <charge> ED（percent=字节 3；charge=0 未充电）
// 协议抓自 WOBHub（wob.mkbms.cn）WebHID 配置器的 "Rainy75 V2 battery query" 流量日志。
// 句柄在轮询之间保留，让系统缓存 60 秒刷新间隔内到达的被动 0xBB 报告。

/// <summary>Wobkey Rainy75 V2 键盘驱动。</summary>
public static class Driver_Wobkey
{
    private const ushort kVid = 0x36B0;
    private const ushort kReceiver = 0x3071;
    private const ushort kCable = 0x3075;
    private const ushort kPage = 0xFF60;
    private const ushort kUsage = 0x0061;
    private const int kPollBudgetMs = 4000;
    private const int kBufferedReadMs = 30;

    private static readonly Dictionary<string, HidDev> gWobkey = new();

    private static bool IsTelemetry(byte[] r) =>
        r.Length >= 6 && r[0] == 0xBE && r[1] == 0xBB && r[2] == 0x06;

    private static int RemainingMs(long deadline)
    {
        long now = Environment.TickCount64;
        return now < deadline ? (int)(deadline - now) : 0;
    }

    // 保留最新一帧；若第一次推送（间隔约 5 秒）错过截止时间，持久句柄让下一轮询取到缓存报告。
    private static bool ReadBattery(HidDev d, long deadline, out int percent, out bool charging)
    {
        int pct = -1;
        bool chg = false;
        bool decode(byte[] r)
        {
            if (!IsTelemetry(r)) return false;
            pct = BatteryUtil.Clamp100(r[3]);
            chg = r[4] != 0;
            return true;
        }

        bool got = false;
        for (int i = 0; i < 64; i++)
        {
            int left = RemainingMs(deadline);
            if (left == 0) { percent = pct; charging = chg; return got; }
            var r = d.Read(Math.Min(kBufferedReadMs, left));
            if (r == null) break;
            if (decode(r)) got = true;
        }
        if (got) { percent = pct; charging = chg; return true; }
        while (RemainingMs(deadline) > 0)
        {
            var r = d.Read(RemainingMs(deadline));
            if (r == null) { percent = pct; charging = chg; return false; }
            if (decode(r)) { percent = pct; charging = chg; return true; }
        }
        percent = pct;
        charging = chg;
        return false;
    }

    public static void Poll(PollContext ctx)
    {
        // 成功返回前先丢掉已断开的句柄。
        foreach (var key in gWobkey.Keys.Where(k => !ctx.Colls.Any(c => c.Path == k)).ToList())
        {
            gWobkey[key].Dispose();
            gWobkey.Remove(key);
        }

        // 两者都接时有线优先（有线给键盘供电、保持唤醒）。
        foreach (ushort pid in new[] { kCable, kReceiver })
        {
            if (ctx.IsClaimed(kVid, pid)) continue;
            foreach (var c in ctx.Find(kVid, pid, c => c.UsagePage == kPage && c.Usage == kUsage &&
                         c.InLen >= 256 && c.OutLen >= 256))
            {
                long deadline = Environment.TickCount64 + kPollBudgetMs;
                if (!gWobkey.TryGetValue(c.Path, out var slot))
                {
                    var device = HidDev.Open(c);
                    if (device == null) continue;
                    int left = RemainingMs(deadline);
                    if (left == 0 || !device.Write(new byte[] { 0x00, 0xBE, 0x93, 0x05, 0x01, 0xED }, Math.Min(500, left)))
                        continue;
                    gWobkey[c.Path] = device;
                    slot = device;
                }
                if (!ReadBattery(slot, deadline, out int percent, out bool charging)) continue; // 休眠/关机：保留上一次读数
                var s = new DeviceStatus
                {
                    Key = "wobkey:rainy75v2",
                    Name = "Rainy75 V2",
                    Kind = DeviceKind.Keyboard,
                    Via = pid == kCable ? "USB cable" : "2.4 GHz receiver",
                    Percent = percent,
                    Charging = charging,
                    GraceSec = 1800, // 键盘休眠时界面保留上一次读数并置灰。
                };
                ctx.Add(s, kVid, pid);
                if (pid == kCable) ctx.Claim(kVid, kReceiver);
                return;
            }
        }
    }
}
