namespace Maxxing.Services.Battery;

// MCHOSE（迈从）全系驱动，按设备协议实现：
//   Driver_Mchose          3837 Realtek ODM 接收器 / 5253 接收器与有线（A7 V2 Pro 等，特征报告 0x12/0x11）
//   Driver_MchoseHeadset   3837:6011 V9 Pro 2（FF07:0222，报告 0x55 "MC" 帧）
//   Driver_MchoseV9Pro     291D:385D 一代 V9 / V9 PRO / S9 PRO / G9 PRO（FF90:0001 "BLK" 帧）
//   Driver_MchoseV9Turbo   3837:600A / 6009 / 600D V9 Turbo 系列（FF90 / FF82 "bare" 帧）
//   Driver_MchoseModern    3837:1014/1018/1016/102C/102D/4028 新鼠标与 1015 K87 V3 键盘（报告 0x4D 0x0900 设备信息）
//   Driver_MchoseG3        3837:418C / 4245 G3 V2（FF01:0010 无报告号帧）
//   Driver_MchoseA5        2023:F013…F019 一代 A5 Pro / A5 Pro Max（FFFF 页，特征报告 0）
//   Driver_MchoseKeyboard  3837:3033 / 300D 键盘（GLW 帧，10 分钟一问）

/// <summary>MCHOSE 鼠标（5253 / 3837 Realtek ODM / 0BDA A5 Ultra）。</summary>
public static class Driver_Mchose
{
    private const ushort kVid = 0x5253;
    private const ushort kVidRealtek = 0x3837;
    private static readonly ushort[] kRealtekPids = { 0x100C, 0x100B, 0x100A, 0x1001, 0x1012 };
    private const byte kCmdStatus = 0x06;
    private static readonly byte[] kReports = { 0x12, 0x11 };
    private const ushort kA5UltraVid = 0x0BDA, kA5UltraPid = 0x4762;

    private static bool IsA5Ultra(ushort vid, ushort pid) => vid == kA5UltraVid && pid == kA5UltraPid;

    // 电量按固件原始 1% 读数显示，不套用 MCHOSE HUB 官方的 10% 档位取整。

    private static int ParseStatus(byte[] r, byte report, ushort vid, ushort pid, ref int level, ref int charging, ref int flags)
    {
        if (r.Length < 13 || r[0] != report || r[1] != (kCmdStatus ^ 0xFF)) return -1;
        byte[] p = new byte[11];
        for (int i = 0; i < 11; i++) p[i] = (byte)(r[2 + i] ^ 0xFF);
        bool allZero = true;
        foreach (byte b in p) if (b != 0) allZero = false;
        if (allZero) return 0;
        ushort pairedVid = (ushort)(p[0] | (p[1] << 8));
        ushort model = (ushort)(p[2] | (p[3] << 8));
        if (IsA5Ultra(vid, pid))
        {
            if ((pairedVid != 0x0001 && pairedVid != 0x0BDA) || model != kA5UltraPid || p[9] > 100) return -1;
            if (p[9] == 0) return 0;
        }
        else
        {
            bool l7UltraPlus = vid == kVid && pid == 0x1020 && pairedVid == kVidRealtek && model == 0x4016;
            if (pairedVid != vid && !(vid == kVidRealtek && pairedVid == 0x41E4) && !l7UltraPlus) return -1;
        }
        level = p[9];
        charging = p[10];
        flags = p[8];
        return level <= 100 ? 1 : -1;
    }

    private static void PollProduct(PollContext ctx, ushort vid, ushort pid)
    {
        foreach (var c in ctx.Find(vid, pid, c => c.UsagePage == 0xFF01 && c.Usage == 0x0001 && c.FeatLen >= 65))
        {
            using var d = HidDev.OpenFeatureOnly(c);
            if (d == null) continue;
            int state = -1, level = 0, charging = 0, flags = 0;
            foreach (byte report in kReports)
            {
                if (IsA5Ultra(vid, pid) && report != 0x11) continue;
                byte[] req = new byte[c.FeatLen];
                Array.Fill(req, (byte)0xFF);
                req[0] = report;
                req[1] = kCmdStatus ^ 0xFF;
                for (int attempt = 0; attempt < 5 && state != 1; attempt++)
                {
                    if (attempt > 0) Thread.Sleep(100);
                    if (!d.SetFeature(req)) break;
                    Thread.Sleep(120);
                    var r = d.GetFeature(report);
                    if (r == null) continue;
                    int st = ParseStatus(r, report, vid, pid, ref level, ref charging, ref flags);
                    if (st > state) state = st;
                }
                if (state >= 0) break;
            }
            if (state < 0) continue;
            var s = new DeviceStatus
            {
                Key = "mchose:" + BatteryUtil.Hex4(pid),
                Name = BatteryUtil.HidProduct(c),
                Kind = DeviceKind.Mouse,
            };
            if (s.Name.Length == 0) s.Name = "MCHOSE mouse";
            if (state == 1)
            {
                s.Percent = BatteryUtil.Clamp100(level);
                s.Charging = charging != 0;
                s.Via = flags == 0 && charging != 0 ? "USB cable" : "2.4 GHz receiver";
            }
            else
            {
                s.Asleep = true;
                s.Via = "2.4 GHz receiver";
            }
            ctx.Add(s, vid, pid);
            break;
        }
    }

    public static void Poll(PollContext ctx)
    {
        foreach (var (vid, pid) in ctx.Products(kVid)) PollProduct(ctx, vid, pid);
        foreach (ushort pid in kRealtekPids)
        {
            if (ctx.IsClaimed(kVidRealtek, pid)) continue;
            PollProduct(ctx, kVidRealtek, pid);
        }
        if (!ctx.IsClaimed(kA5UltraVid, kA5UltraPid))
        {
            var colls = ctx.Find(kA5UltraVid, kA5UltraPid, _ => true);
            if (colls.Count > 0)
            {
                string n = BatteryUtil.HidProduct(colls[0]).ToLowerInvariant().Trim();
                if (n == "a5 ultra" || n == "mchose a5 ultra") PollProduct(ctx, kA5UltraVid, kA5UltraPid);
            }
        }
    }
}

/// <summary>MCHOSE V9 Pro 2 耳机（3837:6011）"MC" 协议。</summary>
public static class Driver_MchoseHeadset
{
    private const ushort kMchoseVid = 0x3837;
    private const ushort kV9Pro2Pid = 0x6011;
    private const byte kReportId = 0x55, kStart = 0xAA, kVersion = 0x01, kReadBattery = 0x0B, kNotifyBattery = 0x22;

    private enum Reply { None, Off, Level }

    private static Reply ParseBattery(byte[] r, ref int percent, ref bool charging)
    {
        if (r.Length < 9 || r[0] != kReportId) return Reply.None;
        int n = r.Length - 1;
        if (r[1] != kStart || r[2] != kVersion || r[5] != 0x00) return Reply.None;
        bool reply = r[6] == 0x01 && r[7] == kReadBattery;
        bool notify = r[6] == 0x04 && r[7] == kNotifyBattery;
        if (!reply && !notify) return Reply.None;
        int len = r[4];
        if (len < 3 || 6 + len >= n) return Reply.None;
        byte check = 0;
        if (r[3] == 1)
        {
            check = (byte)(r[3] ^ r[4] ^ r[5] ^ r[6]);
            for (int i = 0; i < len; i++) check ^= r[7 + i];
        }
        if (r[7 + len] != check) return Reply.None;
        int body = 8;
        if (r[body] == 0) return Reply.Off;
        int pct = r[body + 1] & 0x7F;
        bool chg = (r[body + 1] & 0x80) != 0;
        percent = pct; charging = chg;
        return pct <= 100 ? Reply.Level : Reply.None;
    }

    private static Reply QueryV9Pro2(HidCollection c, ref int percent, ref bool charging)
    {
        using var d = HidDev.Open(c);
        if (d == null) return Reply.None;
        d.Flush();
        if (!d.Write(new byte[] { kReportId, kStart, kVersion, 0x00, 0x01, 0x00, 0x01, kReadBattery, 0x00 })) return Reply.None;
        long end = Environment.TickCount64 + 1000;
        while (end - Environment.TickCount64 > 0)
        {
            int left = (int)(end - Environment.TickCount64);
            var r = d.Read(left);
            if (r == null) break;
            var got = ParseBattery(r, ref percent, ref charging);
            if (got != Reply.None) return got;
        }
        return Reply.None;
    }

    public static void Poll(PollContext ctx)
    {
        if (ctx.IsClaimed(kMchoseVid, kV9Pro2Pid)) return;
        foreach (var c in ctx.Find(kMchoseVid, kV9Pro2Pid, c => c.UsagePage == 0xFF07 && c.Usage == 0x0222 && c.OutLen >= 64 && c.InLen >= 64))
        {
            int pct = -1; bool chg = false;
            var got = QueryV9Pro2(c, ref pct, ref chg);
            if (got == Reply.None) continue;
            var s = new DeviceStatus
            {
                Key = "mchose:v9pro2",
                Name = BatteryUtil.HidProduct(c),
                Kind = DeviceKind.Headset,
                Via = "2.4 GHz receiver",
                GraceSec = 1800,
            };
            if (s.Name.Length == 0) s.Name = "MCHOSE V9 Pro 2";
            if (got == Reply.Off) s.Asleep = true;
            else { s.Percent = pct; s.Charging = chg; }
            ctx.Add(s, kMchoseVid, kV9Pro2Pid);
            break;
        }
    }
}

/// <summary>MCHOSE 一代 V9 / V9 PRO / S9 PRO / G9 PRO 耳机（291D:385D）"BLK" 协议。</summary>
public static class Driver_MchoseV9Pro
{
    private const ushort kVid = 0x291D, kPid = 0x385D;
    private const byte kReportId = 0x55, kReadBattery = 0x65, kHeadsetOff = 0x0A;

    private enum Reply { None, Off, Level }

    private static Reply ParseBattery(byte[] r, ref int percent, ref bool charging, ref bool full)
    {
        if (r.Length >= 2 && r[0] == kReportId && r[1] == kHeadsetOff) return Reply.Off;
        if (r.Length < 4 || r[0] != kReportId || r[1] != kReadBattery) return Reply.None;
        byte state = r[3];
        if (state == 26) return Reply.Off;
        if (state != 2 && state != 3 && state != 4) return Reply.None;
        if (r[2] > 100) return Reply.None;
        percent = r[2]; charging = state == 3; full = state == 4;
        return Reply.Level;
    }

    private static Reply QueryBattery(HidCollection c, ref int percent, ref bool charging, ref bool full, out bool opened)
    {
        using var d = HidDev.Open(c);
        opened = d != null;
        if (d == null) return Reply.None;
        for (int attempt = 0; attempt < 2; attempt++)
        {
            d.Flush();
            if (!d.Write(new byte[] { kReportId, kReadBattery, 0x01 })) return Reply.None;
            long end = Environment.TickCount64 + 1000;
            while (end - Environment.TickCount64 > 0)
            {
                int left = (int)(end - Environment.TickCount64);
                var r = d.Read(left);
                if (r == null) break;
                var got = ParseBattery(r, ref percent, ref charging, ref full);
                if (got != Reply.None) return got;
            }
        }
        return Reply.None;
    }

    public static void Poll(PollContext ctx)
    {
        if (ctx.IsClaimed(kVid, kPid)) return;
        foreach (var c in ctx.Find(kVid, kPid, c => c.UsagePage == 0xFF90 && c.Usage == 0x0001 && c.OutLen >= 64 && c.InLen >= 64))
        {
            int pct = -1; bool chg = false, full = false;
            var got = QueryBattery(c, ref pct, ref chg, ref full, out bool opened);
            if (!opened) continue;
            var s = new DeviceStatus
            {
                Key = "mchose:v9pro1",
                Name = BatteryUtil.HidProduct(c),
                Kind = DeviceKind.Headset,
                Via = "2.4 GHz receiver",
                GraceSec = 1800,
            };
            if (s.Name.Length == 0) s.Name = "MCHOSE V9 PRO";
            if (got != Reply.Level) s.Asleep = true;
            else { s.Percent = pct; s.Charging = chg; s.Full = full; }
            ctx.Add(s, kVid, kPid);
            break;
        }
    }
}

/// <summary>MCHOSE V9 Turbo+ / V9 Turbo Headset / V9 Turbo（3837:600A / 6009 / 600D）。</summary>
public static class Driver_MchoseV9Turbo
{
    private const ushort kVid = 0x3837;
    private const ushort kPidV9TurboPlus = 0x600A, kPidV9TurboHeadset = 0x6009, kPidV9Turbo = 0x600D;
    private const byte kReportId = 0x55, kReadBattery = 0x65;

    private enum Reply { None, Off, Level }

    private static bool IsBatteryCollection(HidCollection c) =>
        (c.UsagePage == 0xFF90 || c.UsagePage == 0xFF82) && c.Usage == 0x0001 && c.OutLen >= 64 && c.InLen >= 64;

    private static Reply ParseBattery(byte[] r, ref int percent, ref bool charging, ref bool full)
    {
        if (r.Length < 4 || r[0] != kReportId || r[1] != kReadBattery) return Reply.None;
        byte state = r[3];
        if (state == 26) return Reply.Off;
        percent = r[2]; charging = state == 3; full = state == 4;
        return percent <= 100 ? Reply.Level : Reply.None;
    }

    private static Reply QueryBattery(HidCollection c, ref int percent, ref bool charging, ref bool full)
    {
        using var d = HidDev.Open(c);
        if (d == null) return Reply.None;
        d.Flush();
        if (!d.Write(new byte[] { kReportId, kReadBattery, 0x01 })) return Reply.None;
        long end = Environment.TickCount64 + 1000;
        while (end - Environment.TickCount64 > 0)
        {
            int left = (int)(end - Environment.TickCount64);
            var r = d.Read(left);
            if (r == null) break;
            var got = ParseBattery(r, ref percent, ref charging, ref full);
            if (got != Reply.None) return got;
        }
        return Reply.None;
    }

    public static void Poll(PollContext ctx)
    {
        foreach (ushort pid in new[] { kPidV9TurboPlus, kPidV9TurboHeadset, kPidV9Turbo })
        {
            if (ctx.IsClaimed(kVid, pid)) continue;
            foreach (var c in ctx.Find(kVid, pid, IsBatteryCollection))
            {
                int pct = -1; bool chg = false, full = false;
                var got = QueryBattery(c, ref pct, ref chg, ref full);
                if (got == Reply.None) continue;
                var s = new DeviceStatus
                {
                    Key = "mchose:" + BatteryUtil.Hex4(pid),
                    Name = BatteryUtil.HidProduct(c),
                    Kind = DeviceKind.Headset,
                    Via = "2.4 GHz receiver",
                    GraceSec = 1800,
                };
                if (s.Name.Length == 0) s.Name = pid == kPidV9TurboPlus ? "MCHOSE V9 Turbo+" : "MCHOSE V9 Turbo";
                if (got == Reply.Off) s.Asleep = true;
                else { s.Percent = pct; s.Charging = chg; s.Full = full; }
                ctx.Add(s, kVid, pid);
                break;
            }
        }
    }
}

/// <summary>MCHOSE 新一代鼠标与 K87 V3 键盘（3837:1014 等，报告 0x4D 命令 0x0900）。</summary>
public static class Driver_MchoseModern
{
    private const ushort kVid = 0x3837;

    private readonly record struct Target(ushort Pid, string Via, bool Keyboard);

    private static readonly Target[] kTargets =
    {
        new(0x1014, "2.4 GHz receiver", false),
        new(0x1018, "2.4 GHz receiver", false),
        new(0x1016, "2.4 GHz receiver", false),
        new(0x102C, "2.4 GHz receiver", false),
        new(0x102D, "2.4 GHz receiver", false),
        new(0x4028, "USB cable", false),
        new(0x1015, "2.4 GHz receiver", true),
    };

    private const byte kReport = 0x4D;
    private const ushort kCmdDeviceInfo = 0x0900;
    private const int kData = 8;

    private sealed class KeyboardPoll { public long NextAsk; public DeviceStatus Status = new(); }
    private static readonly Dictionary<string, KeyboardPoll> gKeyboards = new();

    private static byte Xor(byte[] b, int from, int to)
    {
        byte x = 0;
        for (int i = from; i <= to && i < b.Length; i++) x ^= b[i];
        return x;
    }

    private static int ParseInfo(byte[] r, bool keyboard, ref int percent, ref bool charging)
    {
        if (r.Length < kData + 2 || r[0] != kReport) return -1;
        if ((ushort)(r[4] | (r[5] << 8)) != kCmdDeviceInfo) return -1;
        int len = r[3];
        if (kData + len >= r.Length) return -1;
        if (len < 14) return keyboard ? (len == 1 && r[kData] == 0xFF ? 0 : -1) : 0;
        if (r[kData + len] != Xor(r, 2, 7 + len)) return -1;
        if ((ushort)(r[kData] | (r[kData + 1] << 8)) != kVid) return -1;
        if (keyboard && (len < 20 || r[kData + 2] != 0x23 || r[kData + 3] != 0x20)) return -1;
        if (r[kData + 10] == 0) return 0;
        if (r[kData + 12] > 100) return -1;
        percent = r[kData + 12];
        charging = r[kData + 11] == 1;
        return 1;
    }

    private static int QueryInfo(HidDev d, HidCollection c, bool keyboard, ref int percent, ref bool charging)
    {
        long deadline = Environment.TickCount64 + 1000;
        for (int attempt = 0; attempt < 3; attempt++)
        {
            int left = (int)(deadline - Environment.TickCount64);
            if (attempt > 0)
            {
                if (left <= 150) break;
                Thread.Sleep(150);
                left = (int)(deadline - Environment.TickCount64);
            }
            if (left <= 0) break;
            byte[] req = new byte[c.OutLen];
            req[0] = kReport; req[1] = 0x01; req[2] = 0x01;
            req[4] = (byte)(kCmdDeviceInfo & 0xFF);
            req[5] = (byte)(kCmdDeviceInfo >> 8);
            req[kData] = Xor(req, 2, 7);
            if (!d.Write(req, Math.Min(left, 250))) continue;
            long end = Math.Min(deadline, Environment.TickCount64 + 250);
            while ((left = (int)(end - Environment.TickCount64)) > 0)
            {
                var r = d.Read(left);
                if (r == null) break;
                int state = ParseInfo(r, keyboard, ref percent, ref charging);
                if (state >= 0) return state;
            }
        }
        return -1;
    }

    public static void Poll(PollContext ctx)
    {
        var present = new HashSet<string>();
        foreach (var c in ctx.Colls)
            if (c.Vid == kVid && c.Pid == 0x1015) present.Add(c.Path);
        foreach (var k in gKeyboards.Keys.ToList())
            if (!present.Contains(k)) gKeyboards.Remove(k);

        foreach (var t in kTargets)
        {
            if (ctx.IsClaimed(kVid, t.Pid)) continue;
            foreach (var c in ctx.Find(kVid, t.Pid, c => t.Keyboard
                         ? c.UsagePage == 0xFF80 && c.Usage == 1 && c.OutLen == 64 && c.InLen == 64
                         : (c.UsagePage == 0xFF01 || c.UsagePage == 0xFF0B) && c.OutLen >= 64 && c.InLen >= 21))
            {
                if (t.Keyboard && gKeyboards.TryGetValue(c.Path, out var kp) && Environment.TickCount64 < kp.NextAsk)
                {
                    ctx.Add(kp.Status, kVid, t.Pid);
                    break;
                }
                using var d = HidDev.Open(c);
                if (d == null) continue;
                d.Flush();
                int percent = -1; bool charging = false;
                int state = QueryInfo(d, c, t.Keyboard, ref percent, ref charging);
                if (state < 0 && !t.Keyboard) continue;
                var s = new DeviceStatus
                {
                    Key = "mchose:" + BatteryUtil.Hex4(kVid) + ":" + BatteryUtil.Hex4(t.Pid),
                    Name = BatteryUtil.HidProduct(c),
                    Kind = t.Keyboard ? DeviceKind.Keyboard : DeviceKind.Mouse,
                    Via = t.Via,
                    GraceSec = 1800,
                };
                if (s.Name.Length == 0) s.Name = t.Keyboard ? "MCHOSE K87 V3" : "MCHOSE mouse";
                if (t.Keyboard && s.Name.Length > 5 && s.Name.EndsWith(" 2.4G", StringComparison.Ordinal)) s.Name = s.Name[..^5];
                if (state == 1) { s.Percent = BatteryUtil.Clamp100(percent); s.Charging = charging; }
                else s.Asleep = true;
                if (t.Keyboard) gKeyboards[c.Path] = new KeyboardPoll { NextAsk = Environment.TickCount64 + 3 * 60 * 1000, Status = s };
                ctx.Add(s, kVid, t.Pid);
                break;
            }
        }
    }
}

/// <summary>MCHOSE G3 V2 鼠标（3837:418C 有线 / 3837:4245 接收器）。</summary>
public static class Driver_MchoseG3
{
    private const ushort kMchoseVid = 0x3837;
    private const ushort kG3V2WiredPid = 0x418C, kG3V2WirelessPid = 0x4245;

    private static bool QueryG3V2(HidCollection c, ref int percent, ref bool charging)
    {
        using var d = HidDev.Open(c);
        if (d == null) return false;
        d.Flush();
        if (!d.Write(new byte[] { 0x00, 0x55, 0x30, 0xA5, 0x0B, 0x2E, 0x01, 0x01, 0x01, 0x00, 0x00 })) return false;
        long end = Environment.TickCount64 + 1000;
        while (end - Environment.TickCount64 > 0)
        {
            int left = (int)(end - Environment.TickCount64);
            var r = d.Read(left);
            if (r == null) break;
            if (r.Length >= 10 && r[0] == 0xAA && r[1] == 0x30)
            {
                if (r[8] < 1 || r[8] > 100) return false;
                percent = r[8]; charging = r[9] == 1;
                return true;
            }
        }
        return false;
    }

    public static void Poll(PollContext ctx)
    {
        bool found = false;
        foreach (ushort pid in new[] { kG3V2WiredPid, kG3V2WirelessPid })
        {
            if (ctx.IsClaimed(kMchoseVid, pid)) continue;
            foreach (var c in ctx.Find(kMchoseVid, pid, c => c.UsagePage == 0xFF01 && c.Usage == 0x0010 && c.OutLen >= 65 && c.InLen >= 65))
            {
                if (found) { ctx.Claim(kMchoseVid, pid); break; }
                int pct = -1; bool chg = false;
                if (!QueryG3V2(c, ref pct, ref chg)) continue;
                var s = new DeviceStatus
                {
                    Key = "mchose:g3v2",
                    Name = BatteryUtil.HidProduct(c),
                    Kind = DeviceKind.Mouse,
                    Via = pid == kG3V2WiredPid ? "USB cable" : "2.4 GHz receiver",
                    Percent = pct,
                    Charging = chg,
                    GraceSec = 1800,
                };
                if (s.Name.Length == 0) s.Name = "MCHOSE G3 V2";
                ctx.Add(s, kMchoseVid, pid);
                found = true;
                break;
            }
        }
    }
}

/// <summary>MCHOSE 一代 A5 Pro / A5 Pro Max（VID 2023，FFFF 页特征报告 0，命令 0x83）。</summary>
public static class Driver_MchoseA5
{
    private const ushort kVid = 0x2023;
    private const byte kReportId = 0x00, kRouteMouse = 0x02, kPage = 0x00, kCmdBattery = 0x83, kOk = 0xA1;

    private readonly record struct Model(ushort Pid, string Name, bool Cable);

    private static readonly Model[] kModels =
    {
        new(0xF013, "MCHOSE A5 Pro / Pro Max", false),
        new(0xF015, "MCHOSE A5 Pro / Pro Max", false),
        new(0xF017, "MCHOSE A5 Pro", true),
        new(0xF018, "MCHOSE A5 Pro Max", false),
        new(0xF019, "MCHOSE A5 Pro Max", true),
    };

    private static readonly HashSet<ushort> answered = new();

    private static byte[] Request(int len)
    {
        byte[] req = new byte[len];
        req[0] = kReportId; req[3] = kRouteMouse; req[4] = 2; req[5] = kPage; req[6] = kCmdBattery;
        return req;
    }

    private static bool Parse(byte[] r, ref int level, ref bool charging)
    {
        if (r.Length < 9) return false;
        if (r[0] != kOk && r[1] != kOk) return false;
        int at = r[1] == kOk ? 1 : 0;
        if (r[at + 4] != kPage || r[at + 5] != kCmdBattery) return false;
        byte lv = r[at + 7];
        if (lv == 0xFF) return false;
        level = lv > 100 ? 100 : lv;
        charging = r[at + 6] != 0;
        return true;
    }

    private static int Query(HidCollection c, ref int level, ref bool charging)
    {
        using var d = HidDev.OpenFeatureOnly(c);
        if (d == null) return -1;
        byte[] req = Request(c.FeatLen);
        if (!d.SetFeature(req)) return -1;
        Thread.Sleep(34);
        for (int attempt = 0; attempt < 8; attempt++)
        {
            if (attempt == 3)
            {
                if (!d.SetFeature(req)) return -1;
                Thread.Sleep(34);
            }
            var r = d.GetFeature(kReportId);
            if (r != null && Parse(r, ref level, ref charging)) return 1;
            Thread.Sleep(30);
        }
        return 0;
    }

    public static void Poll(PollContext ctx)
    {
        foreach (var m in kModels)
        {
            if (ctx.IsClaimed(kVid, m.Pid)) continue;
            var colls = ctx.Find(kVid, m.Pid, c => c.UsagePage == 0xFFFF && c.FeatLen >= 65);
            // interface 2 优先（参考实现都在这里通信）
            colls = colls.OrderByDescending(c => c.Iface == 2).ToList();
            int state = -1, level = 0;
            bool charging = false;
            foreach (var c in colls)
            {
                int st = Query(c, ref level, ref charging);
                if (st > state) state = st;
                if (st == 1) break;
            }
            if (state < 0) continue;
            var s = new DeviceStatus
            {
                Key = "mchose-a5:" + BatteryUtil.Hex4(m.Pid),
                Name = m.Name,
                Kind = DeviceKind.Mouse,
                Via = m.Cable ? "USB cable" : "2.4 GHz receiver",
            };
            if (state == 1)
            {
                answered.Add(m.Pid);
                s.Percent = level;
                s.Charging = charging;
            }
            else
            {
                if (m.Cable || !answered.Contains(m.Pid)) continue;
                s.Asleep = true;
            }
            ctx.Add(s, kVid, m.Pid);
        }
    }
}

/// <summary>MCHOSE 键盘（3837:3033 接收器 / 3837:300D Mix 87-III）GLW 协议。</summary>
public static class Driver_MchoseKeyboard
{
    private const ushort kVid = 0x3837;
    private readonly record struct Target(ushort Pid, string FallbackName);

    private static readonly Target[] kTargets =
    {
        new(0x3033, "MCHOSE keyboard"),
        new(0x300D, "MCHOSE Mix 87-III"),
    };

    private const byte kFlag = 0x55, kCmdFuncConfig = 0x05;
    private const int kPayload = 8, kBattery = 32;
    private const long kAskIntervalMs = 10 * 60 * 1000;

    private sealed class State { public long LastAsk; public int LastPercent = -1; public bool LastCharging; }
    private static readonly State[] states = kTargets.Select(_ => new State()).ToArray();

    private static string DisplayName(HidCollection c, string fallback)
    {
        string name = BatteryUtil.HidProduct(c);
        const string suffix = " 2.4G";
        if (name.Length > suffix.Length && name.EndsWith(suffix, StringComparison.Ordinal)) name = name[..^suffix.Length];
        return name.Length == 0 ? fallback : name;
    }

    private static bool ParseFuncConfig(byte[] r, ref int percent, ref bool charging)
    {
        if (r.Length < kPayload + kBattery + 1) return false;
        if (r[0] != 0xAA || r[1] != kCmdFuncConfig || r[5] != 0 || r[6] != 0) return false;
        int size = r[4];
        if (size < kBattery + 1 || kPayload + size > r.Length) return false;
        int sum = r[4] + r[5] + r[6] + r[7];
        for (int i = 0; i < size; i++) sum += r[kPayload + i];
        if ((sum & 0xFF) != r[3]) return false;
        percent = r[kPayload + kBattery] & 0x7F;
        charging = (r[kPayload + kBattery] >> 7) != 0;
        return percent <= 100;
    }

    private static bool QueryBattery(HidCollection c, ref int percent, ref bool charging)
    {
        using var d = HidDev.Open(c);
        if (d == null) return false;
        d.Flush();
        for (int attempt = 0; attempt < 2; attempt++)
        {
            if (attempt > 0) Thread.Sleep(150);
            if (!d.Write(new byte[] { 0x00, kFlag, kCmdFuncConfig, 0x00, 56, 56, 0x00, 0x00, 0x00 })) continue;
            long end = Environment.TickCount64 + 500;
            while (end - Environment.TickCount64 > 0)
            {
                int left = (int)(end - Environment.TickCount64);
                var r = d.Read(left);
                if (r == null) break;
                if (ParseFuncConfig(r, ref percent, ref charging)) return true;
            }
        }
        return false;
    }

    private static void PollTarget(PollContext ctx, Target t, State st)
    {
        if (ctx.IsClaimed(kVid, t.Pid)) return;
        var cs = ctx.Find(kVid, t.Pid, c => c.InLen == 65 && c.OutLen == 65 &&
            ((c.UsagePage == 0x0001 && c.Usage == 0x0000) || (c.UsagePage == 0xFF31 && c.Usage == 0x0074)));
        if (cs.Count == 0)
        {
            st.LastAsk = 0; st.LastPercent = -1; st.LastCharging = false;
            return;
        }
        long now = Environment.TickCount64;
        bool ask = st.LastAsk == 0 || now - st.LastAsk >= kAskIntervalMs;
        int percent = -1; bool charging = false;
        if (ask)
        {
            st.LastAsk = now;
            foreach (var c in cs)
                if (QueryBattery(c, ref percent, ref charging)) break;
        }
        if (percent < 0 && !ask) { percent = st.LastPercent; charging = st.LastCharging; }
        if (percent < 0 && st.LastPercent < 0) return;
        if (percent >= 0) { st.LastPercent = percent; st.LastCharging = charging; }

        var s = new DeviceStatus
        {
            Key = "mchose:3837:" + BatteryUtil.Hex4(t.Pid),
            Name = DisplayName(cs[0], t.FallbackName),
            Kind = DeviceKind.Keyboard,
            Via = "2.4 GHz receiver",
            GraceSec = 1800,
        };
        if (percent >= 0) { s.Percent = BatteryUtil.Clamp100(percent); s.Charging = charging; }
        else s.Asleep = true;
        ctx.Add(s, kVid, t.Pid);
    }

    public static void Poll(PollContext ctx)
    {
        for (int i = 0; i < kTargets.Length; i++) PollTarget(ctx, kTargets[i], states[i]);
    }
}
