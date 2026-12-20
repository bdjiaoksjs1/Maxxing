namespace ClearLens.Services.Battery;

// Pulsar X2 V3 / X2 V3 eS 及其他 Sonix 方案 Pulsar 鼠标（VID 3710）：
//   3402 有线 "X2 v3"，5402 1K 接收器；3406 有线 X2 V3 eS，5403 8K 接收器；
//   5404 Feinmann FO1 8K 接收器；7401 ZYWOO The Chosen X 有线；5405 PRO Dongle。
// Sonix 特征报告 0（64 字节包）：[00][category][register][sub][00..][sum lo][sum hi]，
// sum = 包字节 0..61 的 16 位和（小端，字节 62..63）。电量读命令 08 81 01，SET_FEATURE 后
// 每 ~50ms GET_FEATURE，应答回显命令：[status][08][81][01]..[百分比]（字节 6，FF=无读数）。
// 01=已应答，02=挂起中；05 先按挂起处理，放弃时仍是最后应答才视为离线。
// 5405 / 7401 走 B4 状态交换：65 字节 Generic Desktop 集合，输出 B4 零报告，输入 B4 报告
// 字节 1=百分比，字节 5=0x40，字节 6=充电标志。

public static class Driver_Pulsar
{
    private const ushort kVid = 0x3710;
    private const ushort kOneKPid = 0x5402;
    private const int kOneKDeadlineMs = 1000;
    private const int kOneKPollMs = 10;
    private const int kOneKStalePolls = 5;      // 显示旧应答多少次后视为请求丢失
    private const int kOneKStaleResends = 2;    // 每个请求允许重发次数
    private const int kOneKResendRoomMs = 350;  // 距截止时间这么近则不再重发，避免挂起

    private readonly record struct Product(ushort Pid, bool Cable, string? Name);

    private static readonly Product[] kProducts =
    {
        new(0x3402, true, "Pulsar X2 V3"),
        new(0x3406, true, "Pulsar X2 V3 eS"),
        new(0x5402, false, null),    // 1K 接收器
        new(0x5403, false, null),     // 8K 接收器
        new(0x5404, false, "Pulsar Feinmann FO1"),  // 专用 Feinmann 8K 接收器 (#3753)
        new(0x7401, true, null),      // ZYWOO The Chosen X 有线
        new(0x5405, false, null),      // PRO Dongle
    };

    private static readonly Dictionary<string, HidDev?> g_b4Devices = new();
    private static readonly HashSet<ushort> g_knownB4Products = new();

    private enum Reply { Battery, Offline, None }

    private enum Link { Ok, NoLink, NoReply, IoError }

    // 解码 PRO Dongle（5405）/ 有线 ZYWOO（7401）的 B4 输入报告。
    private static bool DecodeB4Battery(byte[] r, ref int pct, ref bool charging)
    {
        if (r.Length < 7 || r[0] != 0xB4 || r[1] > 100 || r[5] != 0x40 || r[6] > 1)
            return false;
        pct = r[1];
        charging = r[6] != 0;
        return true;
    }

    // 发 B4 请求并等待应答；超时或 I/O 失败返回 false。成功时 pct / charging 为其状态。
    private static bool QueryB4Battery(HidDev d, HidCollection c, ref int pct, ref bool charging)
    {
        if (!d.IsOpen && !d.ReopenReadWrite()) return false;

        long deadline = Environment.TickCount64 + 1000;
        byte[] request = new byte[65];
        request[1] = 0xB4;
        byte[]? r;
        int n = d.WriteAndRead(request, out r, 1000, out _);
        if (n < 0)
        {
            d.Close();
            return false;
        }
        for (int attempt = 0; attempt < 5; ++attempt)
        {
            if (DecodeB4Battery(r, ref pct, ref charging)) return true;
            long now = Environment.TickCount64;
            if (now >= deadline) break;
            int timeoutMs = (int)Math.Min(50, deadline - now);
            r = d.Read(timeoutMs);
            if (r == null)
            {
                d.Close();
                return false;
            }
        }
        d.Close();
        return false;
    }

    // 发一次 Sonix 读命令（category / register / sub）并等待回显。Reply::Battery 时 w 为
    // 64 字节应答包（不含报告号）。Offline = 接收器应答鼠标未链接。
    private static Reply Query(HidDev d, byte cat, byte reg, byte sub, out byte[] w)
    {
        byte[] req = new byte[65];  // [0] = 报告号 0，后接 64 字节包
        byte[] p = req;
        p[1] = cat;
        p[2] = reg;
        p[3] = sub;
        uint sum = 0;
        for (int i = 0; i < 62; i++) sum += p[i];
        p[62] = (byte)(sum & 0xFF);
        p[63] = (byte)(sum >> 8);
        bool sawOffline = false;
        for (int attempt = 0; attempt < 3; ++attempt)
        {
            if (!d.SetFeature(req)) { w = Array.Empty<byte>(); return Reply.None; }
            for (int read = 0; read < 6; ++read)
            {
                Thread.Sleep(50);
                byte[]? r = d.GetFeature(0x00);
                if (r == null || r.Length < 65) { w = Array.Empty<byte>(); return Reply.None; }
                if (r[2] != cat || r[3] != reg || r[4] != sub) continue;  // 还不是我们的应答
                if (r[1] == 0x01) { w = r[1..]; return Reply.Battery; }
                sawOffline = r[1] == 0x05;  // 02（或 05）= 挂起：继续轮询
            }
        }
        w = Array.Empty<byte>();
        return sawOffline ? Reply.Offline : Reply.None;
    }

    private static Reply ReadBattery(HidDev d, ref int pct)
    {
        Reply rep = Query(d, 0x08, 0x81, 0x01, out byte[] w);
        if (rep != Reply.Battery) return rep;
        if (w.Length <= 6 || w[6] > 100) return Reply.None;  // FF = 无读数
        pct = w[6];
        return Reply.Battery;
    }

    // 1K 接收器（5402）报告的已配对鼠标 VID:PID（PR #164）。
    private static string? PairedMouseName(ushort vid, ushort pid)
    {
        if (vid != kVid) return null;
        return pid switch
        {
            0x3401 => "Pulsar Xlite v4",
            0x3409 => "Pulsar X3",
            _ => null,
        };
    }

    // --- 1K 接收器 5402 ---

    private sealed class OneKDongle
    {
        private readonly HidDev _d;
        private readonly long _deadline;
        private byte[]? _prev;
        private bool _idle;  // 上一次读到终态，当前没有我们挂起的请求

        public OneKDongle(HidDev d, long deadline)
        {
            _d = d;
            _deadline = deadline;
        }

        // Link::Ok 时 w 为 64 字节应答包（不含报告号）。
        public Link Read(byte cat, byte reg, byte sub, out byte[] w)
        {
            byte[] req = new byte[65];
            byte[] p = req;
            p[1] = cat;
            p[2] = reg;
            p[3] = sub;
            uint sum = 0;
            for (int i = 0; i < 62; i++) sum += p[i];
            p[62] = (byte)(sum & 0xFF);
            p[63] = (byte)(sum >> 8);
            byte[] prev = _prev ?? Array.Empty<byte>();
            _prev = req;
            byte[]? r;
            // 应答缓冲属于接收器：上一轮（或别的程序）的请求可能还挂在里面，等它走完再发。
            if (!_idle)
            {
                for (;;)
                {
                    r = _d.GetFeature(0x00);
                    if (r == null || r.Length < 65) { w = Array.Empty<byte>(); return Link.IoError; }
                    if (r[1] != 0x02) break;
                    if (Environment.TickCount64 >= _deadline) { w = Array.Empty<byte>(); return Link.NoReply; }
                    Thread.Sleep(kOneKPollMs);
                }
            }
            _idle = false;
            if (!_d.SetFeature(req)) { w = Array.Empty<byte>(); return Link.IoError; }
            int sends = 1, stale = 0;
            bool shown = false;
            for (;;)
            {
                r = _d.GetFeature(0x00);
                if (r == null || r.Length < 65) { w = Array.Empty<byte>(); return Link.IoError; }
                if (Echoes(r, req))
                {
                    stale = 0;
                    if (r[1] == 0x01)
                    {
                        _idle = true;
                        w = r[1..];
                        return Link.Ok;
                    }
                    if (r[1] == 0x05)
                    {
                        _idle = true;
                        w = Array.Empty<byte>();
                        return Link.NoLink;
                    }
                    shown = true;  // 挂起：等待，绝不重发
                }
                else if (r[1] == 0x01 && (shown || Echoes(r, prev)))
                {
                    // 缓冲回到旧应答：接收器丢了请求。
                    if (++stale >= kOneKStalePolls && sends <= kOneKStaleResends &&
                        Environment.TickCount64 + kOneKResendRoomMs < _deadline)
                    {
                        if (!_d.SetFeature(req)) { w = Array.Empty<byte>(); return Link.IoError; }
                        sends++;
                        stale = 0;
                    }
                }
                else
                {
                    stale = 0;
                }
                if (Environment.TickCount64 >= _deadline) { w = Array.Empty<byte>(); return Link.NoReply; }
                Thread.Sleep(kOneKPollMs);
            }
        }

        private static bool Echoes(byte[] r, byte[] req)
        {
            return r.Length >= 5 && req.Length >= 5 &&
                   r[2] == req[2] && r[3] == req[3] && r[4] == req[4];
        }
    }

    private static void PollOneK(PollContext ctx)
    {
        bool present = false;
        foreach (var c in ctx.Colls) present |= c.Vid == kVid && c.Pid == kOneKPid;
        if (!present) return;
        ctx.Claim(kVid, kOneKPid);  // 即使不应答：绝不能让 kysona 的探针打到它
        foreach (var c in ctx.Find(kVid, kOneKPid, c =>
                     c.Iface == 3 && c.UsagePage == 0xFFFF && c.Usage == 0x0001 && c.FeatLen == 65))
        {
            using var d = HidDev.OpenFeatureOnly(c);
            if (d == null) continue;
            var dongle = new OneKDongle(d, Environment.TickCount64 + kOneKDeadlineMs);
            Link bat = dongle.Read(0x08, 0x81, 0x01, out byte[] w);
            if (bat == Link.IoError) continue;
            var s = new DeviceStatus
            {
                Key = "pulsar:" + BatteryUtil.Hex4(kOneKPid),
                Name = "Pulsar wireless mouse",
                Kind = DeviceKind.Mouse,
                Via = "2.4 GHz receiver",
                GraceSec = 1800,
            };
            if (bat == Link.Ok && w.Length > 6 && w[6] >= 1 && w[6] <= 100)
            {
                s.Percent = w[6];
                if (dongle.Read(0x08, 0x83, 0x01, out byte[] wCharging) == Link.Ok)
                    s.Charging = wCharging.Length > 6 && wCharging[6] == 1;
            }
            else if (bat == Link.Ok)
            {
                s.Connected = false;  // 0 或 FF：鼠标未配对或超出范围
            }
            else
            {
                s.Asleep = true;  // 05（休眠）或超时未应答：保留上次读数
            }
            // 应答来自接收器本身，休眠时也由它报型号。
            if (bat != Link.NoReply && dongle.Read(0x01, 0x84, 0x04, out byte[] wName) == Link.Ok &&
                wName.Length >= 10)
            {
                ushort pairedVid = (ushort)(wName[6] | (wName[7] << 8));
                ushort pairedPid = (ushort)(wName[8] | (wName[9] << 8));
                string? m = PairedMouseName(pairedVid, pairedPid);
                if (m != null) s.Name = m;
            }
            ctx.Add(s, kVid, kOneKPid);
            break;
        }
    }

    public static void Poll(PollContext ctx)
    {
        var presentB4Devices = new HashSet<string>();
        var enumeratedB4Products = new HashSet<ushort>();
        foreach (var c in ctx.Colls)
            if (c.Vid == kVid && (c.Pid == 0x5405 || c.Pid == 0x7401)) enumeratedB4Products.Add(c.Pid);

        foreach (var prod in kProducts)
        {
            if (ctx.IsClaimed(kVid, prod.Pid)) continue;
            if (prod.Pid == kOneKPid)
            {
                PollOneK(ctx);
                continue;
            }
            if (prod.Pid == 0x5405 || prod.Pid == 0x7401)
            {
                bool directMouse = prod.Pid == 0x7401;  // B4：7401 有线 ZYWOO；5405 PRO Dongle。
                bool matchingCollection = false;
                bool reported = false;
                foreach (var c in ctx.Find(kVid, prod.Pid, c =>
                             c.UsagePage == 0x0001 && c.Usage == 0x0000 && c.InLen == 65 && c.OutLen == 65))
                {
                    matchingCollection = true;
                    presentB4Devices.Add(c.Path);
                    if (!g_b4Devices.TryGetValue(c.Path, out HidDev? slot) || slot == null)
                    {
                        slot = HidDev.Open(c);
                        if (slot == null) { g_b4Devices.Remove(c.Path); continue; }
                        g_b4Devices[c.Path] = slot;
                    }
                    int pct = -1;
                    bool charging = false;
                    if (!QueryB4Battery(slot, c, ref pct, ref charging)) continue;
                    g_knownB4Products.Add(prod.Pid);
                    string productName = directMouse ? BatteryUtil.HidProduct(c) : "";
                    var s = new DeviceStatus
                    {
                        Key = "pulsar:" + BatteryUtil.Hex4(prod.Pid),
                        Name = productName.Length == 0 ? "Pulsar wireless mouse" : productName,
                        Kind = DeviceKind.Mouse,
                        Via = directMouse ? "USB cable" : "2.4 GHz receiver",
                        Percent = pct,
                        Charging = charging,
                        GraceSec = 1800,
                    };
                    ctx.Add(s, kVid, prod.Pid);
                    reported = true;
                    break;
                }
                if (matchingCollection && !reported && !directMouse && g_knownB4Products.Contains(prod.Pid))
                {
                    // 接收器在场，但之前识别到的无线鼠标没有应答。
                    var s = new DeviceStatus
                    {
                        Key = "pulsar:" + BatteryUtil.Hex4(prod.Pid),
                        Name = "Pulsar wireless mouse",
                        Kind = DeviceKind.Mouse,
                        Via = "2.4 GHz receiver",
                        Asleep = true,
                        GraceSec = 1800,
                    };
                    ctx.Add(s, kVid, prod.Pid);
                }
                continue;
            }

            var colls = ctx.Find(kVid, prod.Pid, c =>
            {
                if (c.FeatLen < 65) return false;
                if (prod.Pid != 0x5404) return true;
                // FO1 接收器暴露两个 FFFF 集合；只有接口 3 是文档化的 64 字节特征控制通道。
                return c.Iface == 3 && c.UsagePage == 0xFFFF && c.Usage == 0x0001 &&
                       c.InLen == 65 && c.OutLen == 65;
            });
            colls.Sort((a, b) => b.Iface.CompareTo(a.Iface));
            foreach (var c in colls)
            {
                using var d = HidDev.OpenFeatureOnly(c);
                if (d == null) continue;
                int pct = -1;
                Reply rep = ReadBattery(d, ref pct);
                if (rep == Reply.None) continue;
                var s = new DeviceStatus
                {
                    Key = "pulsar:" + BatteryUtil.Hex4(prod.Pid),
                    Kind = DeviceKind.Mouse,
                };
                if (prod.Cable)
                {
                    s.Name = prod.Name!;
                    s.Via = "USB cable";
                    s.Charging = true;
                }
                else
                {
                    string n = BatteryUtil.HidProduct(c);
                    bool generic = n.Length == 0 ||
                                   n.Contains("Dongle", StringComparison.Ordinal) ||
                                   n.Contains("Receiver", StringComparison.Ordinal);
                    // 5404 专属于 Feinmann FO1；5402/5403 是共用接收器。
                    s.Name = prod.Name ?? (generic ? "Pulsar wireless mouse" : n);
                    s.Via = "2.4 GHz receiver";
                    s.Connected = rep == Reply.Battery && pct > 0;
                }
                if (rep == Reply.Battery && (pct > 0 || prod.Cable)) s.Percent = pct;
                ctx.Add(s, kVid, prod.Pid);
                break;
            }
        }

        foreach (string path in g_b4Devices.Keys.Where(p => !presentB4Devices.Contains(p)).ToList())
            g_b4Devices.Remove(path);

        foreach (ushort pid in g_knownB4Products)
        {
            if (enumeratedB4Products.Contains(pid)) continue;
            var s = new DeviceStatus
            {
                Key = "pulsar:" + BatteryUtil.Hex4(pid),
                Name = pid == 0x7401 ? "Pulsar ZYWOO The Chosen X" : "Pulsar wireless mouse",
                Kind = DeviceKind.Mouse,
                Via = pid == 0x7401 ? "USB cable" : "2.4 GHz receiver",
                Connected = false,
            };
            ctx.Add(s, kVid, pid);
        }
    }
}
