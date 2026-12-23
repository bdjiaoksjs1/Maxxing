using System.Text;

namespace Maxxing.Services.Battery;

// 覆盖 Logitech HID++（VID 046D）：Unifying / Bolt / Lightspeed / Nano 接收器，有线或蓝牙设备，以及 G 系列耳机。
// 通过 root feature 动态发现电池特性，无需逐型号表：
//   [report][device index][feature index][function << 4 | sw id][params...]
//   report 0x10 = short(7 字节)、0x11 = long(20 字节)
//   HID++ 2.0 错误 [.., 0xFF, feature, fn|sw, code]；HID++ 1.0 错误 [.., 0x8F, sub id, address, code]
//   电池特性：0x1004 unified battery、0x1000 battery level、0x1001 battery voltage、
//   0x1F20 ADC measurement（耳机）；HID++ 1.0 设备：寄存器 0x0D 与 0x07。
// 参考：Logitech HID++ 2.0 规范草案、公开资料、公开资料（耳机电压曲线）、G HUB 电量模型（046D:0ABA）。

/// <summary>Logitech 品牌总入口：按既定顺序先跑各耳机专用驱动，再跑通用 HID++ 驱动。</summary>
public static class Driver_Logitech
{
    public static void Poll(PollContext ctx)
    {
// 顺序：耳机专用驱动在通用 HID++ 之前（共用 046D 厂商号）。
        Run(() => Driver_LogitechG435.Poll(ctx));
        Run(() => Driver_LogitechG435Acb.Poll(ctx));
        Run(() => Driver_LogitechG435Jieli.Poll(ctx));
        Run(() => Driver_LogitechG735.Poll(ctx));
        Run(() => Driver_LogitechCenturion.Poll(ctx));
        Run(() => Driver_LogitechG321.Poll(ctx));
        Run(() => PollHidpp(ctx));
    }

    private static void Run(Action a)
    {
        try { a(); } catch { /* 单个子驱动失败不影响其它 Logitech 设备 */ }
    }

    private const ushort kPidLogitech = 0x046D;
    private const byte kSwId = 0x0D;

    // 本会话里 HID++ 报过电量的产品：之后某次读取失败也保持 Claim，
    // 这样 PollBluetooth 不会用 Windows 容器再列一遍同一个设备（HID++ 条目的 grace 期覆盖空档）。
    private static readonly HashSet<ushort> s_hidppSeen = new();

    // LIGHTSPEED 直通接收器（只讲 HID++ 2.0，转发单台配对设备）：接收器自己在 index 0xFF 应答 ping，
    // 鼠标在 index 1。046D:C54F = PRO X3 SUPERSTRIKE 接收器（公开资料 PR #3352 PASSTHROUGH_DONGLE_IDS）。
    private static bool IsPassthroughDongle(ushort pid) => pid == 0xC54F;

    private sealed class Hidpp : IDisposable
    {
        private HidDev? _s;
        private HidDev? _l;
        private bool _hasShort;
        private bool _hasLong;

        public bool HasLong => _hasLong;

        public bool Open(HidCollection? shortC, HidCollection? longC)
        {
            if (shortC != null) { _s = HidDev.Open(shortC); _hasShort = _s != null; }
            if (longC != null) { _l = HidDev.Open(longC); _hasLong = _l != null; }
            return _hasShort || _hasLong;
        }

        public void Dispose()
        {
            _s?.Dispose();
            _l?.Dispose();
        }

        // 发请求并等回包：1 = 收到回包（参数在 p），0 = 错误回包（code 在 err），-1 = 无应答。
        // timedOut 区分"等满超时"与"发送失败"。
        public int Request(byte idx, byte b2, byte b3, byte[] prms, out byte[] p, out byte err,
            bool forceShort, int timeoutMs, out bool timedOut)
        {
            timedOut = false;
            p = Array.Empty<byte>();
            err = 0;
            bool useLong = _hasLong && !forceShort;
            if (!useLong && !_hasShort) return -1;
            byte[] msg = new byte[useLong ? 20 : 7];
            msg[0] = (byte)(useLong ? 0x11 : 0x10);
            msg[1] = idx;
            msg[2] = b2;
            msg[3] = b3;
            int i = 4;
            foreach (byte v in prms) if (i < msg.Length) msg[i++] = v;
            _l?.Flush();
            _s?.Flush();
            HidDev? wd = useLong ? _l : _s;
            if (wd == null || !wd.Write(msg)) return -1;

            long end = Environment.TickCount64 + timeoutMs;
            while (end - Environment.TickCount64 > 0)
            {
                foreach (HidDev? d in new[] { _l, _s })
                {
                    while (d != null && d.IsOpen && end - Environment.TickCount64 > 0)
                    {
                        byte[]? r = d.Read(15);
                        if (r == null || r.Length < 7) break;
                        if ((r[0] != 0x10 && r[0] != 0x11) || r[1] != idx) continue;
                        if (r[2] == b2 && r[3] == b3)
                        {
                            p = r[4..];
                            return 1;
                        }
                        if ((r[2] == 0xFF || r[2] == 0x8F) && r[3] == b2 && r[4] == b3)
                        {
                            err = r[5];
                            return 0;
                        }
                    }
                }
            }
            timedOut = true;
            return -1;
        }

        public int Request(byte idx, byte b2, byte b3, byte[] prms, out byte[] p, out byte err,
            bool forceShort = false, int timeoutMs = 500)
        {
            return Request(idx, b2, b3, prms, out p, out err, forceShort, timeoutMs, out _);
        }

        // HID++ 2.0 调用：feature index + function number。
        public int Call(byte idx, byte feature, byte fn, byte[] prms, out byte[] p)
        {
            return Request(idx, feature, (byte)((fn << 4) | kSwId), prms, out p, out _, false, 500, out _) == 1 ? 1 : 0;
        }

        public byte FeatureIndex(byte idx, ushort featureId)
        {
            if (Call(idx, 0x00, 0, new[] { (byte)(featureId >> 8), (byte)featureId }, out byte[] p) != 0 && p.Length > 0)
                return p[0];
            return 0;
        }
    }

    // 电压 -> %：典型锂离子电芯（鼠标/键盘）。
    private static int LiIonPercent(int mv)
    {
        int[] v = { 4186, 4067, 3989, 3922, 3859, 3811, 3778, 3751, 3717, 3671, 3646, 3579, 3500 };
        int[] p = { 100, 90, 80, 70, 60, 50, 40, 30, 20, 10, 5, 2, 0 };
        return BatteryUtil.Interpolate(mv, v, p);
    }

    // 电压 -> %：G 系列耳机（公开资料 与 G HUB 电量模型）。
    private static int HeadsetPercent(ushort pid, int mv)
    {
        int[] g533v = { 4200, 3850, 3790, 3750, 3680, 3330 }, g533p = { 100, 50, 30, 20, 5, 0 };
        int[] g535v = { 4175, 3817, 3766, 3730, 3664, 3310 }, g535p = { 100, 50, 30, 20, 5, 0 };
        int[] g633v = { 4100, 3950, 3850, 3750, 3650, 3500, 3300, 3150 }, g633p = { 100, 80, 60, 40, 20, 10, 5, 0 };
        // G733 046D:0AB5：采样 G HUB g733_0ab5/battery_0ab5.xml 放电曲线（每 5% 剩余能量）。
        int[] g733v = { 4175, 4127, 4086, 4054, 4001, 3968, 3944, 3914, 3875, 3840, 3818,
                        3800, 3783, 3771, 3759, 3744, 3725, 3695, 3675, 3630, 3341 };
        int[] g733p = { 100, 95, 90, 85, 80, 75, 70, 65, 60, 55, 50, 45, 40, 35, 30, 25, 20, 15, 10, 5, 0 };
        int[] gprov = { 4150, 3830, 3780, 3740, 3670, 3320 }, gprop = { 100, 50, 30, 20, 5, 0 };
        int[] proxv = { 4102, 4046, 3993, 3950, 3915, 3877, 3838, 3809, 3789, 3772, 3758, 3747, 3736, 3722, 3707, 3687, 3661, 3644, 3548, 3426, 3293 };
        int[] proxp = { 100, 95, 90, 85, 80, 75, 70, 65, 60, 55, 50, 45, 40, 35, 30, 25, 20, 15, 10, 5, 0 };
        int[] defv = { 4100, 3850, 3780, 3730, 3650, 3300 }, defp = { 100, 50, 30, 20, 5, 0 };
        switch (pid)
        {
            case 0x0A66: return BatteryUtil.Interpolate(mv, g533v, g533p);
            case 0x0AC4: return BatteryUtil.Interpolate(mv, g535v, g535p);
            case 0x0A5C: case 0x0A89: case 0x0A5B: case 0x0A87: case 0x0AFE: return BatteryUtil.Interpolate(mv, g633v, g633p);
            case 0x0AB5: return BatteryUtil.Interpolate(mv, g733v, g733p);
            case 0x0AAA: case 0x0ABA: return BatteryUtil.Interpolate(mv, proxv, proxp);
            case 0x0AA7: case 0x0AFB: return BatteryUtil.Interpolate(mv, gprov, gprop);
            default: return BatteryUtil.Interpolate(mv, defv, defp);
        }
    }

    private static DeviceKind KindFromType(byte t)
    {
        switch (t)
        {
            case 0x00: case 0x02: return DeviceKind.Keyboard;
            case 0x03: case 0x04: case 0x05: return DeviceKind.Mouse;
            case 0x08: return DeviceKind.Headset;
            case 0x0B: case 0x0C: return DeviceKind.Gamepad;
            default: return DeviceKind.Other;
        }
    }

    // 用设备实际拥有的电池特性填字段（有哪个用哪个）。都没有返回 false。
    private static bool ReadBattery20(Hidpp h, byte idx, ushort pid, DeviceStatus s)
    {
        byte f = h.FeatureIndex(idx, 0x1004);  // UNIFIED_BATTERY: get_status (fn 1)
        if (f != 0)
        {
            if (h.Call(idx, f, 1, Array.Empty<byte>(), out byte[] p) != 0 && p.Length >= 3)
            {
                int soc = p[0], level = p[1], st = p[2];
                if (soc > 0 && soc <= 100)
                {
                    s.Percent = soc;
                }
                else if (level != 0)
                {
                    s.Percent = (level & 8) != 0 ? 100 : (level & 4) != 0 ? 60 : (level & 2) != 0 ? 20 : 5;
                    s.LevelText = (level & 8) != 0 ? "Full" : (level & 4) != 0 ? "Good" : (level & 2) != 0 ? "Low" : "Critical";
                }
                s.Charging = st == 1 || st == 2 || st == 3;
                s.Full = st == 3;  // 充电完成
                return true;
            }
        }
        f = h.FeatureIndex(idx, 0x1000);  // BATTERY_STATUS: GetBatteryLevelStatus (fn 0)
        if (f != 0)
        {
            if (h.Call(idx, f, 0, Array.Empty<byte>(), out byte[] p) != 0 && p.Length >= 3)
            {
                int st = p[2];
                s.Charging = st >= 1 && st <= 4;
                s.Full = st == 3;  // 充电完成
                s.Percent = p[0] <= 100 ? p[0] : -1;
                if (s.Percent == 0 && st == 3) s.Percent = 100;
                return true;
            }
        }
        f = h.FeatureIndex(idx, 0x1001);  // BATTERY_VOLTAGE: GetBatteryInfo (fn 0)
        if (f != 0)
        {
            if (h.Call(idx, f, 0, Array.Empty<byte>(), out byte[] p) != 0 && p.Length >= 3)
            {
                s.Millivolts = (p[0] << 8) | p[1];
                s.Charging = (p[2] & 0x80) != 0;
                if (s.Millivolts != 0) s.Percent = LiIonPercent(s.Millivolts);
                return true;
            }
        }
        f = h.FeatureIndex(idx, 0x1F20);  // ADC_MEASUREMENT（耳机）
        if (f != 0)
        {
            if (h.Call(idx, f, 0, Array.Empty<byte>(), out byte[] p) != 0 && p.Length >= 3)
            {
                s.Millivolts = (p[0] << 8) | p[1];
                s.Charging = p[2] == 0x03;
                if (s.Millivolts != 0) s.Percent = HeadsetPercent(pid, s.Millivolts);
                return true;
            }
        }
        return false;
    }

    private static void ReadNameAndType20(Hidpp h, byte idx, DeviceStatus s)
    {
        byte f = h.FeatureIndex(idx, 0x0005);  // DEVICE_NAME
        if (f == 0) return;
        if (h.Call(idx, f, 0, Array.Empty<byte>(), out byte[] p) != 0 && p.Length > 0)
        {
            int len = p[0];
            var name = new StringBuilder();
            while (name.Length < len)
            {
                if (h.Call(idx, f, 1, new[] { (byte)name.Length }, out p) == 0 || p.Length == 0) break;
                int before = name.Length;
                foreach (byte ch in p)
                {
                    if (name.Length >= len || ch == 0) break;
                    name.Append((char)ch);
                }
                if (name.Length == before) break;
            }
            if (name.Length > 0)
            {
                string w = name.ToString();
                s.Name = (w.StartsWith("Logitech", StringComparison.Ordinal) || w.StartsWith("G ", StringComparison.Ordinal) || w.StartsWith("MX", StringComparison.Ordinal))
                    ? w : "Logitech " + w;
            }
        }
        if (h.Call(idx, f, 2, Array.Empty<byte>(), out p) != 0 && p.Length > 0) s.Kind = KindFromType(p[0]);
    }

    // DEVICE_INFORMATION (0x0003) getDeviceInfo: [entity count][unit id x4][transport x2][model id x6]...
    // unit id 标识物理设备：鼠标无论是经接收器还是经充电线直连（另一个 pid / device index）都保持同一条目。
    private static string ReadUnitId20(Hidpp h, byte idx)
    {
        byte f = h.FeatureIndex(idx, 0x0003);
        if (f == 0) return "";
        if (h.Call(idx, f, 0, Array.Empty<byte>(), out byte[] p) == 0 || p.Length < 5) return "";
        if (p[1] == 0 && p[2] == 0 && p[3] == 0 && p[4] == 0) return "";
        return BatteryUtil.Hex4((ushort)((p[1] << 8) | p[2])) + BatteryUtil.Hex4((ushort)((p[3] << 8) | p[4]));
    }

    // HID++ 1.0 设备：寄存器 0x0D（电量 %）或 0x07（电量档位 1..7）。
    private static bool ReadBattery10(Hidpp h, byte idx, DeviceStatus s)
    {
        if (h.Request(idx, 0x81, 0x0D, Array.Empty<byte>(), out byte[] p, out _, true, 500) == 1 && p.Length >= 3 && p[0] != 0 && p[0] <= 100)
        {
            s.Percent = p[0];
            s.Charging = p[2] >= 0x21 && p[2] <= 0x26;
            return true;
        }
        if (h.Request(idx, 0x81, 0x07, Array.Empty<byte>(), out p, out _, true, 500) == 1 && p.Length >= 2 && p[0] != 0)
        {
            int[] pct = { 0, 5, 10, 20, 35, 50, 75, 100 };
            s.Percent = pct[p[0] > 7 ? 7 : p[0]];
            s.LevelText = p[0] >= 7 ? "Full" : p[0] >= 5 ? "Good" : p[0] >= 3 ? "Low" : "Critical";
            s.Charging = p[1] >= 0x21 && p[1] <= 0x26;
            return true;
        }
        return false;
    }

    // 识别 HID 集合属于哪个物理设备，让两个相同 pid 的接收器（如两个 LIGHTSPEED C547）
    // 分别轮询。集合路径形如
    //   \\?\hid#vid_046d&pid_c547&mi_02&col01#8&2a2b3c4d&0&0000#{guid}
    // 同一接口的集合只在 "&colNN" 与实例段最后一个 "&NNNN" 上不同。其它形状返回空串（归为一组）。
    private static string PhysicalKey(HidCollection c)
    {
        string p = c.Path.ToLowerInvariant();
        int a = p.IndexOf('#');
        int b = a < 0 ? -1 : p.IndexOf('#', a + 1);
        int e = b < 0 ? -1 : p.IndexOf('#', b + 1);
        if (e < 0) return "";
        string hw = p.Substring(a + 1, b - a - 1);
        string inst = p.Substring(b + 1, e - b - 1);
        int col = hw.IndexOf("&col", StringComparison.Ordinal);
        if (col >= 0) hw = hw.Remove(col, Math.Min(6, hw.Length - col));
        int amp = inst.LastIndexOf('&');
        if (amp >= 0) inst = inst.Substring(0, amp);
        return hw + "#" + inst;
    }

    // 给定一个物理设备（接收器 / 数据线 / 蓝牙链路）的 HID++ 集合后轮询它。
    // suffix 用于区分相同接收器的回退 key。报出设备返回 true。
    private static bool PollLogitechDevice(PollContext ctx, ushort pid, List<HidCollection> shorts,
        List<HidCollection> longs, string suffix)
    {
        if (shorts.Count == 0 && longs.Count == 0) return false;
        using var h = new Hidpp();
        if (!h.Open(shorts.Count == 0 ? null : shorts[0], longs.Count == 0 ? null : longs[0])) return false;

        HidCollection first = longs.Count == 0 ? shorts[0] : longs[0];
        string product = BatteryUtil.HidProduct(first);
        bool isReceiver = product.Contains("Receiver", StringComparison.Ordinal) || product.Contains("USB Receiver", StringComparison.Ordinal);

        // 在 index 0xFF 应答 HID++ 2.0 ping 的是直连设备（USB 线、蓝牙、无接收器耳机）；
        // 否则是按配对设备分槽的接收器。
        var indices = new List<byte>();
        string path = first.Path.ToLowerInvariant();
        // 蓝牙 HID 路径（HOGP 服务 1812、经典 HID 1124）一定是直连链路。
        bool bluetooth = path.Contains("{00001812-", StringComparison.Ordinal) || path.Contains("{00001124-", StringComparison.Ordinal);
        bool passthrough = IsPassthroughDongle(pid);
        if (passthrough)
        {
            indices.Add(1);
        }
        else if (bluetooth ||
                 (!isReceiver && h.Request(0xFF, 0x00, (byte)(0x10 | kSwId), new byte[] { 0, 0, 0x5A }, out byte[] p0, out _, false, 400) == 1 && p0.Length >= 3 && p0[0] >= 2))
        {
            indices.Add(0xFF);
        }
        else
        {
            indices.AddRange(new byte[] { 1, 2, 3, 4, 5, 6 });
        }

        bool any = false;
        // C534 键盘从唤醒可能要一秒多（issue #4116）：每个物理接收器每轮只允许多补一次 ping。
        bool wakeRetryAvailable = pid == 0xC534;
        foreach (byte idx in indices)
        {
            string sname = (idx == 0xFF && product.Length > 0) ? product : "Logitech wireless device";
            var s = new DeviceStatus
            {
                Key = "logi:" + BatteryUtil.Hex4(pid) + suffix + ":" + idx,
                Name = sname,
                Via = idx == 0xFF ? "USB / Bluetooth" : "Logitech receiver",
                GraceSec = idx == 0xFF ? 0 : 1800,  // 接收器设备休眠时会从链路掉线
                Kind = passthrough ? DeviceKind.Mouse : BatteryUtil.GuessKind(sname),
            };

            // Logi Bolt（BLE 底层）键盘/鼠标从空闲唤醒首次 ping 要 ~600-800 ms；
            // 空槽或离线槽则由接收器在 ~20 ms 内回 0x8F 错误。
            int pingTimeoutMs = idx == 0xFF ? 400 : 1000;
            int r = h.Request(idx, 0x00, (byte)(0x10 | kSwId), new byte[] { 0, 0, 0x5A }, out byte[] p, out byte err, false, pingTimeoutMs, out bool timedOut);
            if (idx != 0xFF && wakeRetryAvailable && r == -1 && timedOut)
            {
                wakeRetryAvailable = false;
                // 已在唤醒的键盘第二次 ping 通常 200 ms 内应答；保持原 1000 ms 窗口；从不重试明确的接收器错误。
                r = h.Request(idx, 0x00, (byte)(0x10 | kSwId), new byte[] { 0, 0, 0x5A }, out p, out err, false, pingTimeoutMs);
            }
            bool found = false;
            if (r == 1 && p.Length >= 3 && p[0] >= 2)
            {
                ReadNameAndType20(h, idx, s);
                found = ReadBattery20(h, idx, pid, s);
                string unit = found ? ReadUnitId20(h, idx) : "";
                if (unit.Length > 0)
                {
                    s.Key = "logi:unit:" + unit;
                    // 拔掉线时接收器设备交还给接收器；保留一分钟避免链路恢复时条目闪没。
                    // 蓝牙下休眠设备会连续几分钟读不到，同接收器。
                    if (idx == 0xFF) s.GraceSec = bluetooth ? 1800 : 60;
                }
                if (found && s.Kind == DeviceKind.Other && longs.Count > 0 && longs[0].UsagePage == 0xFF43) s.Kind = DeviceKind.Headset;
            }
            else if (r == 0 && err == 0x01)
            {
                // "invalid sub id"：HID++ 1.0 设备
                found = ReadBattery10(h, idx, s);
            }
            if (found)
            {
                if (s.Kind == DeviceKind.Other) s.Kind = BatteryUtil.GuessKind(s.Name);
                s.Driver = ctx.CurrentDriver;
                ctx.Out.Add(s);   // C++ 直接 push_back：不 Claim（在下面按产品统一 Claim）
                any = true;
            }
        }
        return any;
    }

    private static void PollHidpp(PollContext ctx)
    {
        foreach (var (vid, pid) in ctx.Products(kPidLogitech))
        {
            bool passthrough = IsPassthroughDongle(pid);
            // SUPERSTRIKE 接收器在 FF43:0301（short）与 FF43:0302（long）暴露 HID++。
            var allShorts = ctx.Find(vid, pid, c =>
                c.OutLen == 7 &&
                ((c.UsagePage == 0xFF00 && c.Usage == 0x0001) ||
                 (passthrough && c.UsagePage == 0xFF43 && c.Usage == 0x0301)));
            var allLongs = ctx.Find(vid, pid, c =>
                c.OutLen == 20 &&
                ((c.UsagePage == 0xFF00 && c.Usage == 0x0002) ||
                 (c.UsagePage == 0xFF43 && (c.Usage == 0x0202 || (passthrough && c.Usage == 0x0302)))));

            // 每个物理设备一组：它的 short 与 long HID++ 集合。
            var groups = new List<string>();
            foreach (var list in new[] { allShorts, allLongs })
                foreach (var c in list)
                {
                    string k = PhysicalKey(c);
                    if (!groups.Contains(k)) groups.Add(k);
                }

            bool any = false;
            for (int g = 0; g < groups.Count; g++)
            {
                var shorts = new List<HidCollection>();
                var longs = new List<HidCollection>();
                foreach (var c in allShorts) if (PhysicalKey(c) == groups[g]) shorts.Add(c);
                foreach (var c in allLongs) if (PhysicalKey(c) == groups[g]) longs.Add(c);
                // 第一台设备的 key 维持原样；第二台相同接收器得 "#2" ...
                string suffix = g != 0 ? "#" + (g + 1) : "";
                if (PollLogitechDevice(ctx, pid, shorts, longs, suffix)) any = true;
            }
            if (any) s_hidppSeen.Add(pid);
            if (any || s_hidppSeen.Contains(pid)) ctx.Claim(vid, pid);
        }
    }
}
