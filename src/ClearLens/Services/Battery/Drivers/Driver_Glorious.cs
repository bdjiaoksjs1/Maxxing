using ClearLens.Services.Battery;

namespace ClearLens.Services.Battery;

// Glorious / Hitscan / G-Wolves / WLMouse 共用同一供应商协议（G-Wolves 称 "XVI"；其它型号走 Kysona 协议）：
//   请求：64 字节特性报告(id 0)，字节 [3]=02 [4]=02 [6]=83。
//   应答：[1]=状态，[4]=02，[6]=83，[7]=充电(1)，[8]=百分比。
//   状态 A1=唤醒，A4=休眠，A0=正在唤醒，其它=不可达。
// 协议出处：github.com/ikajdan/glorious-indicator、github.com/louis4craft/glorious-ctl、
// Hitscan 网页配置器(control.hitscan.com)、G-Wolves(mouse.xyz, Config/env-models.json)、WLMouse YING 配置。
// 另含 Glorious Model I 2 Wireless（093A:821D 接收器）：只监听推送帧，不发查询；
// 有线(093A:821A) 不发帧，靠其存在判定充电。蓝牙布局不同，不在此处理。

public static class Driver_Glorious
{
    // ---- Glorious / Hitscan / G-Wolves / WLMouse ----

    private sealed class Vendor
    {
        public ushort Vid;
        public string KeyPrefix = "";
        public int ReplyDelayMs;
        public Func<ushort, string?> Name = _ => null;
        public Func<ushort, bool> IsCable = _ => false;
        public Func<HidCollection, bool>? Matches;
    }

    // G-Wolves 型号名与有线产品 ID，出自 G-Wolves 设备列表(mouse.xyz/Config/env-models.json)。
    // 33E4:3854 是多型号共用接收器，故无具体型号名。
    private static string GWolvesModelName(ushort pid) => pid switch
    {
        0x3808 or 0x3817 => "G-Wolves HTM Plus",
        0x6808 or 0x6817 => "G-Wolves HSK Pro 2.0",
        0x5608 or 0x5617 or 0x5618 or 0x5619 => "G-Wolves HTXU",
        0x3608 or 0x3617 or 0x3619 => "G-Wolves Fenrir Pro",
        0x3908 or 0x3917 => "G-Wolves VUK",
        0x7904 or 0x7913 => "G-Wolves HT-S2",
        0x3708 or 0x3717 => "G-Wolves Fenrir Max",
        0x5308 or 0x5317 => "G-Wolves HTS Ultra",
        0x7704 or 0x7713 => "G-Wolves HTR",
        0x3508 or 0x3517 => "G-Wolves Fenrir",
        0x7908 or 0x7917 => "G-Wolves HT-S2 Pro",
        0x5808 or 0x5817 => "G-Wolves HSK Pro",
        0x2708 or 0x2717 or 0x2719 => "G-Wolves HTX Mini",
        0x5408 or 0x5417 or 0x5418 or 0x5419 => "G-Wolves HTS Plus",
        0x5708 or 0x5717 => "G-Wolves HTX",
        0x5908 or 0x5917 => "G-Wolves HSK Plus",
        0x7204 or 0x7203 => "G-Wolves HSK Lite",
        0x7708 or 0x7717 => "G-Wolves HTR Pro",
        0x5804 or 0x5803 => "G-Wolves HSK Pro ACE",
        0x5404 or 0x5403 => "G-Wolves HTS Plus ACE",
        0x5704 or 0x5703 => "G-Wolves HTX ACE",
        0x5904 or 0x5903 => "G-Wolves HSK Plus ACE",
        0x4718 or 0x4719 => "G-Wolves Lycan",
        0x4219 => "G-Wolves WARG",
        0x5219 => "G-Wolves HTS Plus Pro",
        0x3519 => "G-Wolves Fenrir Asym",
        0x2619 => "G-Wolves HTX Mini Asym",
        0x1619 => "G-Wolves Fenrir Max Asym",
        0x2119 => "G-Wolves VUK Mini",
        _ => "G-Wolves wireless mouse",
    };

    private static readonly HashSet<ushort> kGWolvesWired = new()
    {
        0x1619, 0x2119, 0x2619, 0x2708, 0x2719, 0x3508, 0x3519, 0x3608, 0x3619, 0x3708,
        0x3808, 0x3908, 0x4219, 0x4718, 0x4719, 0x5219, 0x5308, 0x5404, 0x5408, 0x5418,
        0x5419, 0x5608, 0x5618, 0x5619, 0x5704, 0x5708, 0x5804, 0x5808, 0x5904, 0x5908,
        0x6808, 0x7204, 0x7704, 0x7708, 0x7904, 0x7908,
    };

    private static bool GWolvesIsCable(ushort pid) => kGWolvesWired.Contains(pid);

    private static string? GloriousName(ushort pid) => pid switch
    {
        0x2022 or 0x2011 => "Glorious Model O Wireless",
        0x2023 or 0x2012 => "Glorious Model D Wireless",
        0x2024 or 0x2013 => "Glorious Model O- Wireless",
        0x2025 or 0x2014 => "Glorious Model D- Wireless",
        0x2033 => "Glorious Model O 2 Wireless",
        0x2034 or 0x2036 or 0x201A => "Glorious Model D 2 PRO",
        _ => null, // 同 Sinowealth 芯片的其它品牌（如 Redragon 键盘）
    };

    // 258A 是 Sinowealth 厂商 ID，多品牌共用。未知产品用设备自身名称，
    // 并判断是键盘还是鼠标，而不是默认鼠标。
    private static DeviceKind SinowealthKind(List<HidCollection> all, ushort vid, ushort pid, string name)
    {
        DeviceKind k = BatteryUtil.GuessKind(name);
        if (k != DeviceKind.Other) return k;
        int keyboards = 0;
        foreach (var c in all)
            if (c.Vid == vid && c.Pid == pid && c.UsagePage == 0x01 && c.Usage == 0x06) keyboards++;
        if (keyboards >= 2) return DeviceKind.Keyboard; // 键盘暴露 boot + NKRO 两个键盘集合
        return BatteryUtil.KindFromCollections(all, vid, pid);
    }

    private static bool GloriousCable(ushort pid) =>
        pid == 0x2011 || pid == 0x2012 || pid == 0x2013 || pid == 0x2014 || pid == 0x201A;

    private static string HitscanName(ushort pid) => pid switch
    {
        0x0136 => "Hitscan Hyperlight X",
        0x0194 => "Hitscan Hyperlight N",
        _ => "Hitscan Hyperlight",
    };

    private static bool HitscanCable(ushort pid) => pid == 0x0136 || pid == 0x0194;

    private static readonly Vendor[] kVendors =
    {
        new() { Vid = 0x258A, KeyPrefix = "glorious:", ReplyDelayMs = 50, Name = GloriousName, IsCable = GloriousCable },
        new() { Vid = 0x3770, KeyPrefix = "hitscan:", ReplyDelayMs = 200, Name = HitscanName, IsCable = HitscanCable },
        new() { Vid = 0x33E4, KeyPrefix = "gwolves:", ReplyDelayMs = 100, Name = GWolvesModelName, IsCable = GWolvesIsCable },
        new()
        {
            Vid = 0x36A7, KeyPrefix = "wlmouse:", ReplyDelayMs = 100,
            Name = _ => "WLMouse YING", IsCable = _ => false,
            Matches = c => c.Pid == 0xA874 && c.UsagePage == 0xFFFF && c.Usage == 0,
        },
    };

    private static void PollGlorious(PollContext ctx)
    {
        foreach (var v in kVendors)
        {
            foreach (var (vid, pid) in ctx.Products(v.Vid))
            {
                foreach (var c in ctx.Find(vid, pid, c => c.FeatLen == 65 && (v.Matches == null || v.Matches(c))))
                {
                    using var d = HidDev.OpenFeatureOnly(c);
                    if (d == null) continue;
                    bool ok = false;
                    byte[]? r = null;
                    for (int attempt = 0; attempt < 2; attempt++)
                    {
                        byte[] w = new byte[65];
                        w[3] = 0x02; w[4] = 0x02; w[6] = 0x83;
                        if (!d.SetFeature(w)) break;
                        Thread.Sleep(v.ReplyDelayMs);
                        r = d.GetFeature(0);
                        if (r == null || r.Length < 9) break;
                        if (r[6] != 0x83 || (r[1] & 0xF0) != 0xA0) break; // 不是本协议
                        if (r[1] == 0xA0 && attempt == 0) { Thread.Sleep(400); continue; } // 正在唤醒：再问一次
                        ok = true;
                        break;
                    }
                    if (!ok || r == null) continue;

                    var s = new DeviceStatus
                    {
                        Key = v.KeyPrefix + BatteryUtil.Hex4(pid),
                    };
                    string? known = v.Name(pid);
                    if (known != null)
                    {
                        s.Name = known;
                        s.Kind = DeviceKind.Mouse;
                    }
                    else
                    {
                        s.Name = BatteryUtil.HidProduct(c);
                        if (s.Name.Length == 0) s.Name = "Wireless device";
                        s.Kind = SinowealthKind(ctx.Colls, vid, pid, s.Name);
                    }
                    s.Via = v.IsCable(pid) ? "USB cable" : "2.4 GHz receiver";
                    s.Charging = v.IsCable(pid) || r[7] == 0x01;
                    if (r[1] == 0xA1 && r[8] <= 100) s.Percent = BatteryUtil.Clamp100(r[8] != 0 ? r[8] : 1);
                    else s.Asleep = true;
                    ctx.Add(s, vid, pid);
                    break;
                }
            }
        }
    }

    // ---- Glorious Model I 2 Wireless（仅监听） ----

    private const ushort kI2Vid = 0x093A;
    private const ushort kI2Receiver = 0x821D;
    private const ushort kI2Cable = 0x821A;
    private const long kFrameFreshMs = 90000; // 帧每 20-40 s 一帧；更旧说明鼠标已关机

    private sealed class Listener
    {
        public HidDev? Dev;
        public int Percent = -1;
        public long LastFrameAt;
    }

    private static readonly Dictionary<string, Listener> gListeners = new();

    private static bool IsBatteryCollection(HidCollection c) =>
        c.Iface == 1 && c.UsagePage == 0xFF00 && c.Usage == 0xFF00 && c.InLen == 8;

    // 应答帧：06 FB <percent> <toggle> 00 00 00 00。
    // 字节 3 不是充电标志（Glorious CORE 误当充电标志）；有线不发帧，靠有线存在判定充电。
    private static bool ParseBatteryReport(byte[] report, out int percent)
    {
        percent = -1;
        if (report.Length < 3) return false;
        if (report[0] != 0x06) return false; // 编号输入报告
        if (report[1] != 0xFB) return false; // 电量帧
        if (report[2] > 100) return false;
        percent = report[2];
        return true;
    }

    private static void PollGloriousModelI2(PollContext ctx)
    {
        if (ctx.IsClaimed(kI2Vid, kI2Receiver)) return;
        var present = new HashSet<string>();
        foreach (var c in ctx.Find(kI2Vid, kI2Receiver, IsBatteryCollection))
        {
            present.Add(c.Path);
            if (!gListeners.TryGetValue(c.Path, out var l))
            {
                l = new Listener();
                gListeners[c.Path] = l;
            }
            bool fresh = l.Dev == null;
            if (fresh)
            {
                l.Dev = HidDev.OpenReadOnly(c);
                if (l.Dev == null) { gListeners.Remove(c.Path); continue; }
            }
            HidDev dev = l.Dev!;
            // 排空上一轮以来排队的帧；新监听者首帧最长等 5 s，之后短读即可。
            long until = Environment.TickCount64 + (fresh ? 5000 : 0);
            for (;;)
            {
                long left = until - Environment.TickCount64;
                int wait = fresh ? (int)Math.Max(1, left) : 30;
                if (fresh && left <= 0) break;
                var report = dev.Read(wait);
                if (report == null || report.Length < 3) break;
                if (!ParseBatteryReport(report, out int percent)) continue;
                l.Percent = percent;
                l.LastFrameAt = Environment.TickCount64;
            }
            if (l.Percent < 0) continue;
            bool cable = ctx.Find(kI2Vid, kI2Cable, _ => true).Count > 0;
            if (!cable && Environment.TickCount64 - l.LastFrameAt > kFrameFreshMs) continue; // 关机：宽限期保留值

            var s = new DeviceStatus
            {
                Key = "glorious:model-i-2",
                Name = "Glorious Model I 2 Wireless",
                Kind = DeviceKind.Mouse,
                Via = "2.4 GHz receiver",
                Percent = l.Percent,
                Charging = cable,
                GraceSec = 1800,
            };
            ctx.Add(s, kI2Vid, kI2Receiver);
            break;
        }
        foreach (var k in gListeners.Keys.ToList())
            if (!present.Contains(k)) gListeners.Remove(k);
    }

    public static void Poll(PollContext ctx)
    {
        PollGlorious(ctx);
        PollGloriousModelI2(ctx);
    }
}
