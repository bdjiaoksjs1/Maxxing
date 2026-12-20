namespace ClearLens.Services.Battery;

// ATK / VGN / VXE / Feker 等 Evision 键盘驱动，按设备协议实现：
//   * 320F:5088（2.4G 共享接收器）/ 320F:5055（USB 有线），FF1C:0092，报告号 04，
//     命令 0x1A，应答电量在 r[8]，状态 r[9]（0 电池供电，1/2 充电）。
//     覆盖 ATK V75X、VGN S99 / V98pro V2 / V98pro / N75 PRO / VXE75(V2)、VXE V87(V2/RGB)、
//     通用 "Wireless Gaming Keyboard"（Feker Alice80 等）、Rainy 75。
//   * 373B:1012 / 373B:305F，FF1C:0092，64 字节收发：ATK Z87、ATK V100 2.4G 接收器。
// 来源：公开资料 providers/atk_keyboard.py（MIT，作者在真机确认）、ATK HUB 3.2.29
// Evision 键盘驱动、VGN HUB（drive.vgnlab.com.cn）的 getElectricQuantity()。
// 接收器路径每 10 分钟最多问一次（有线随插随问）；休眠键盘不主动唤醒。

public static class Driver_AtkKeyboard
{
    private const ushort kVid = 0x320F;
    private const ushort kReceiver = 0x5088;
    private const ushort kCable = 0x5055;
    private const ushort kHecateMouse = 0x706E; // 漫步者 HECATE G3M PRO（320F 为 Evision 方案，同 0x1A 协议）
    private const long kReceiverIntervalMs = 10 * 60 * 1000;

    private const ushort kZ87Vid = 0x373B;

    private sealed class Model
    {
        public string Product;
        public bool Vgn;

        public Model(string product, bool vgn) { Product = product; Vgn = vgn; }
    }

    private static readonly Model[] kModels =
    {
        new("ATK V75X 2.4G Dongle", false),
        new("ATK V75X", false),
        new("VGN S99 2.4G Dongle", true),
        new("VGN S99", true),
        new("VGN V98pro V2 2.4G Dongle", true),
        new("VGN V98pro V2", true),
        new("VGN V98 PRO 2.4G Dongle", true),
        new("VGN V98pro", true),
        new("VGN N75 PRO 2.4G Dongle", true),
        new("VGN N75 PRO", true),
        new("VGN VXE75 V2 2.4G Dongle", true),
        new("VGN VXE75 V2", true),
        new("VGN VXE75 2.4G Dongle", true),
        new("VGN VXE75", true),
        new("VXE V87 2.4G Dongle", true),
        new("VXE V87", true),
        new("VXE V87 RGB", true),
        new("Wireless Gaming Keyboard", false), // 通用接收器名（Feker Alice80 等）
        // Wobkey Rainy 75 一代硬件：同 Evision 控制器，走有线 id 320F:5055。
        new("Rainy 75", false),
    };

    private sealed class Z87Model
    {
        public ushort Pid;
        public string Product, Key, Name;

        public Z87Model(ushort pid, string product, string key, string name)
        {
            Pid = pid; Product = product; Key = key; Name = name;
        }
    }

    private static readonly Z87Model[] kZ87Models =
    {
        new(0x1012, "ATK Z87 Dongle", "atk_keyboard:1012", "ATK Z87"),
        new(0x305F, "ATK V100 2.4G Dongle", "atk_keyboard:305F", "ATK V100"),
    };

    private sealed class Z87Cache
    {
        public ushort Sequence;
        public long NextAsk;
        public int Percent = -1;
        public bool Charging;
    }

    private static readonly Dictionary<ushort, Z87Cache> kZ87Caches = new();
    private static ushort _atkSeq;
    private static long _nextAsk;
    private static int _lastPercent = -1;
    private static bool _lastCharging;

    public static void Poll(PollContext ctx)
    {
        try { PollAtkKeyboard(ctx); } catch { /* 安静失败：设备异常不抛出到轮询引擎 */ }
    }

    private static Model? FindModel(string name)
    {
        while (name.Length > 0 && name[^1] == ' ') name = name[..^1];
        foreach (var m in kModels)
            if (string.Equals(name, m.Product, StringComparison.OrdinalIgnoreCase)) return m;
        return null;
    }

    private static string KeyboardName(string product)
    {
        const string suffix = " 2.4G Dongle";
        if (product.Length > suffix.Length &&
            string.Equals(product[^suffix.Length..], suffix, StringComparison.OrdinalIgnoreCase))
            return product[..^suffix.Length];
        return product;
    }

    private static bool ReadBattery(HidCollection c, bool vgn, out int percent, out bool charging)
    {
        percent = -1;
        charging = false;
        _atkSeq = (ushort)(_atkSeq % 0xFFFF + 1);
        using var d = HidDev.Open(c);
        if (d == null) return false;
        d.Flush();
        var req = new byte[32];
        req[0] = 0x04;
        req[1] = (byte)(_atkSeq & 0xFF);
        req[2] = (byte)(_atkSeq >> 8);
        req[3] = 0x1A;
        req[4] = vgn ? (byte)0x06 : (byte)0x00;
        if (!d.Write(req)) return false;

        long end = Environment.TickCount64 + 2500;
        for (;;)
        {
            if (end - Environment.TickCount64 <= 0) return false;
            var r = d.Read(100);
            if (r == null || r.Length < 10) continue;
            if (r[0] != 0x04 || r[1] != (byte)(_atkSeq & 0xFF) || r[2] != (byte)(_atkSeq >> 8) ||
                r[3] != 0x1A || r[5] != 0 || r[6] != 0)
                continue;
            if (r[8] > 100 || r[9] > 2) return false;
            percent = r[8];
            charging = r[9] == 1 || r[9] == 2;
            return true;
        }
    }

    private static bool ReadZ87Battery(HidCollection c, ref ushort seq, out int percent, out bool charging)
    {
        percent = -1;
        charging = false;
        seq = (ushort)(seq % 0xFFFF + 1);
        using var d = HidDev.Open(c);
        if (d == null) return false;
        d.Flush();
        var req = new byte[32]; // HidDev 按输出报告长度补零（Z87 为 64）。
        req[0] = 0x04;
        req[1] = (byte)(seq & 0xFF);
        req[2] = (byte)(seq >> 8);
        req[3] = 0x1A;
        long end = Environment.TickCount64 + 1000;
        if (!d.Write(req)) return false;

        for (;;)
        {
            long now = Environment.TickCount64;
            if (now >= end) return false;
            var r = d.Read((int)(end - now));
            if (r == null) return false;
            if (r.Length < 4 || r[0] != 0x04 || r[1] != req[1] || r[2] != req[2]) continue;
            if (c.Vid == kZ87Vid && r[3] == 0xFF) return false; // 休眠键盘
            if (r.Length < 10 || r[3] != 0x1A || r[5] != 0 || r[6] != 0) continue;
            if (r[8] > 100 || r[9] > 2) return false;
            percent = r[8];
            charging = r[9] == 1 || r[9] == 2;
            return true;
        }
    }

    private static void PollZ87Model(PollContext ctx, Z87Model m)
    {
        if (!kZ87Caches.TryGetValue(m.Pid, out var cache))
        {
            cache = new Z87Cache();
            kZ87Caches[m.Pid] = cache;
        }
        if (ctx.IsClaimed(kZ87Vid, m.Pid)) return;

        foreach (var c in ctx.Find(kZ87Vid, m.Pid, c =>
            c.UsagePage == 0xFF1C && c.Usage == 0x0092 && c.InLen == 64 && c.OutLen == 64))
        {
            string name = BatteryUtil.HidProduct(c);
            while (name.Length > 0 && name[^1] == ' ') name = name[..^1];
            if (!string.Equals(name, m.Product, StringComparison.OrdinalIgnoreCase)) continue;

            long now = Environment.TickCount64;
            if (now >= cache.NextAsk)
            {
                cache.NextAsk = now + kReceiverIntervalMs;
                if (!ReadZ87Battery(c, ref cache.Sequence, out cache.Percent, out cache.Charging))
                {
                    cache.Percent = -1;
                    cache.Charging = false;
                    cache.NextAsk = now + 30 * 1000;
                }
            }

            var s = new DeviceStatus
            {
                Key = m.Key,
                Name = m.Name,
                Kind = DeviceKind.Keyboard,
                Via = "2.4 GHz receiver",
                GraceSec = 1800,
                Percent = cache.Percent,
                Charging = cache.Charging,
                Asleep = cache.Percent < 0,
            };
            ctx.Add(s, kZ87Vid, m.Pid);
            return;
        }
        // 重连不应继承旧接收器读数。
        kZ87Caches[m.Pid] = new Z87Cache();
    }

    private static void PollZ87(PollContext ctx)
    {
        foreach (var m in kZ87Models) PollZ87Model(ctx, m);
    }

    /// <summary>
    /// 320F:706E 的 HECATE / 漫步者 G3M PRO 鼠标：和 ATK 键盘共用同样的 0x1A 电量查询，
    /// 但它不是键盘，链路也只有 USB，因此单独列出、独立 Key、不再走键盘的“休眠缓存 30 分钟”逻辑。
    /// </summary>
    private static void PollHecateMouse(PollContext ctx)
    {
        if (ctx.IsClaimed(kVid, kHecateMouse)) return;
        foreach (var c in ctx.Find(kVid, kHecateMouse, c =>
            c.UsagePage == 0xFF1C && c.Usage == 0x0092 && c.InLen >= 64 && c.OutLen >= 64))
        {
            long now = Environment.TickCount64;
            bool ok = ReadBattery(c, false, out int percent, out bool charging);
            var s = new DeviceStatus
            {
                Key = "hecate:g3mpro",
                Name = "G3M PRO",
                Kind = DeviceKind.Mouse,
                Via = "USB 连接",
                GraceSec = 0,
                Percent = ok ? percent : -1,
                Charging = ok && charging,
                Asleep = !ok,
            };
            ctx.Add(s, kVid, kHecateMouse);
            return;
        }
    }

    private static void PollAtkKeyboard(PollContext ctx)
    {
        PollZ87(ctx);
        PollHecateMouse(ctx);

        // 有线与接收器都在时，有线优先。
        foreach (ushort pid in new[] { kCable, kReceiver })
        {
            if (ctx.IsClaimed(kVid, pid)) continue;
            bool cable = pid == kCable;

            foreach (var c in ctx.Find(kVid, pid, c =>
                c.UsagePage == 0xFF1C && c.Usage == 0x0092))
            {
                string product = BatteryUtil.HidProduct(c);
                var model = FindModel(product);
                if (model == null) continue;

                var s = new DeviceStatus
                {
                    Key = "atk_keyboard:5088", // 两种链路同一台键盘，只列一条
                    Name = KeyboardName(model.Product),
                    Kind = DeviceKind.Keyboard,
                    Via = cable ? "USB cable" : "2.4 GHz receiver",
                    GraceSec = 1800,
                };

                long now = Environment.TickCount64;
                bool ask = cable || now >= _nextAsk;
                int percent = -1;
                bool charging = false;

                if (ask)
                {
                    if (ReadBattery(c, model.Vgn, out percent, out charging))
                    {
                        _lastPercent = percent;
                        _lastCharging = charging;
                        _nextAsk = now + kReceiverIntervalMs;
                    }
                    else
                    {
                        _nextAsk = now + (_lastPercent < 0 ? 30 * 1000 : kReceiverIntervalMs);
                    }
                }

                if (ask && percent < 0)
                {
                    s.Asleep = true; // 无应答：休眠/关机/忙碌，保留上一次读数
                }
                else
                {
                    s.Percent = ask ? percent : _lastPercent;
                    s.Charging = ask ? charging : _lastCharging;
                    if (s.Percent < 0) s.Asleep = true;
                }

                ctx.Add(s, kVid, pid);
                if (cable) ctx.Claim(kVid, kReceiver);
                return;
            }
        }
    }
}
