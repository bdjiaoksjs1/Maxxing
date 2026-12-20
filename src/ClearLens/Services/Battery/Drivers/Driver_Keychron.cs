namespace ClearLens.Services.Battery;

// Keychron 全系鼠标 / 键盘，覆盖：
//   - 经典 Launcher 协议（M4 等）：64 字节无报告号帧，校验和 0xA1 - sum(0..62)；
//   - 4K / 8K 接收器（FF0A / FFC1 / FF60 各集合）与 TurboLink 8K、Ultra-Link 8K；
//   - 1K 接收器（D030/D031，页面 0x8C，特征报告 0x51 命令 0x06）；
//   - Nape Pro 轨迹球（D026 接收器 / 0440 有线，FF60:61 原始 HID，A7 31）；
//   - QMK 无线键盘（KC_GET_BATTERY 补丁，FF60:61，A4）；Ultra 8K 键盘（A7 31，休眠保留读数）。
// 协议出处见 C++ 文件头注释（launcher.keychron.com、nape_pro、公开资料 等）。

/// <summary>Keychron 鼠标与键盘（VID 3434）。</summary>
public static class Driver_Keychron
{
    private const ushort kVid = 0x3434;

    private const ushort kLinkKm = 0xD026;
    private const ushort kNapeUsb = 0x0440;
    private const ushort kNapeInSlot = 0x4004;

    private const ushort kLegacyA = 0xD030;
    private const ushort kLegacyC = 0xD031;
    private const byte kLegacyReport = 0x51;
    private const byte kLegacyStatus = 0x06;

    private const ushort kUltraLink8k = 0xD028;
    private const ushort kLinkKmMouse = 0xD029;
    private const ushort kM5Cable = 0xD048;
    private const ushort kTurboLink8k = 0xD05A;
    private const ushort kG6He8kCable = 0xD09D;
    private const byte kUltraReceiverReport = 0xB5;
    private const byte kUltraMouseReport = 0xB3;

    private const ushort kBm25 = 0xD062;
    private const ushort kM6InSlot = 0xD064;

    // --- 名称表 ----------------------------------------------------------------------------------

    private static string? UltraKeyboardName(ushort pid) => pid == 0x1260 ? "Keychron Q6 Ultra 8K" : null;

    private static string QmkKeyboardName(ushort pid)
    {
        if (pid >= 0x0A50 && pid <= 0x0A58) return "Keychron K5 Max";
        if (pid >= 0x0A80 && pid <= 0x0A85) return "Keychron K8 Max";
        return "Keychron keyboard";
    }

    private static string? Name4k(ushort productId)
    {
        switch (productId)
        {
            case 0x0620: return "Keychron M3 mini 4K";
            case 0x0621: return "Keychron M4 4K";
            case 0x0622: return "Keychron M3 mini 4K";
            case 0x0624: return "Keychron M6 4K";
            case 0x07A0: return "Keychron M3 4K";
            default: return null;
        }
    }

    private static string LegacyName(ushort pid)
    {
        switch (pid)
        {
            case 0xD032: case 0xD033: return "Keychron M3";
            case 0xD035: return "Keychron M1";
            case 0xD036: case 0xD03E: return "Keychron M3 mini";
            case 0xD03B: return "Keychron M2";
            case 0xD03D: return "Keychron M2 mini";
            case 0xD03F: return "Keychron M6";
            case 0xD044: return "Keychron M7";
            default: return "Keychron mouse";
        }
    }

    private static string CleanName(string n)
    {
        if (n.Length == 0 || n.Contains("Link", StringComparison.Ordinal) || n.Contains("Receiver", StringComparison.Ordinal))
            return "Keychron mouse";
        return n;
    }

    // --- 通用收发 --------------------------------------------------------------------------------

    // 32 字节请求发给接收器原始 HID 接口，等待以 cmd 开头的回包。
    private static bool LinkQuery(HidDev d, byte cmd, out byte[]? r, int timeoutMs)
    {
        byte[] req = new byte[33];  // 报告号 0（无编号）+ 32 字节
        req[1] = cmd;
        d.Flush();
        if (!d.Write(req)) { r = null; return false; }
        long end = Environment.TickCount64 + timeoutMs;
        for (;;)
        {
            int left = (int)(end - Environment.TickCount64);
            if (left <= 0) { r = null; return false; }
            r = d.Read(left);
            if (r == null) return false;
            if (r[0] == cmd) return true;
        }
    }

    private static void SetChecksum(byte[] payload)  // 64 字节，不含报告号
    {
        uint sum = 0;
        for (int i = 0; i < 63; i++) sum += payload[i];
        payload[63] = (byte)(0xA1 - sum);
    }

    // 发送 [cmd][00][81][sub]，600 ms 内等待 cmd 开头且第 4 字节为 sub 的回包。
    private static bool Query(HidDev d, byte cmd, out byte[]? r, byte sub = 0x01)
    {
        byte[] payload = new byte[64];
        payload[0] = cmd;
        payload[2] = 0x81;
        payload[3] = sub;
        SetChecksum(payload);
        byte[] req = new byte[1 + 64];  // 报告号 0（无编号）
        Array.Copy(payload, 0, req, 1, 64);
        d.Flush();
        if (!d.Write(req)) { r = null; return false; }
        long end = Environment.TickCount64 + 600;
        while (end - Environment.TickCount64 > 0)
        {
            int left = (int)(end - Environment.TickCount64);
            r = d.Read(left);
            if (r == null) return false;
            if (r.Length < 13) return false;
            if (r[0] == cmd && r[3] == sub) return true;
        }
        r = null;
        return false;
    }

    // FF60:61 原始 HID 请求：报告号 0 + 32 字节。600 ms 内等待与请求前缀匹配的回包；未主动通知帧跳过。
    private static bool RawQuery(HidDev d, byte[] cmd, out byte[]? r)
    {
        byte[] req = new byte[33];
        Array.Copy(cmd, 0, req, 1, cmd.Length);
        d.Flush();
        if (!d.Write(req)) { r = null; return false; }
        long end = Environment.TickCount64 + 600;
        while (end - Environment.TickCount64 > 0)
        {
            int left = (int)(end - Environment.TickCount64);
            var n = d.Read(left);
            if (n == null) { r = null; return false; }
            if (n.Length < cmd.Length + 2) continue;
            bool match = true;
            for (int i = 0; i < cmd.Length; i++)
                if (n[i] != cmd[i]) { match = false; break; }
            if (match) { r = n; return true; }
        }
        r = null;
        return false;
    }

    // FFC1 集合上发送报告 id [cmd]，600 ms 内等待输入报告负载首字节为 cmd；通道上其它报告跳过。
    private static bool UltraQuery(HidDev d, byte id, byte cmd, out byte[]? r, byte replyId = 0)
    {
        d.Flush();
        if (!d.Write(new byte[] { id, cmd })) { r = null; return false; }
        long end = Environment.TickCount64 + 600;
        while (end - Environment.TickCount64 > 0)
        {
            int left = (int)(end - Environment.TickCount64);
            var n = d.Read(left);
            if (n == null) { r = null; return false; }
            if (n.Length >= 21 && n[1] == cmd && (replyId == 0 || n[0] == replyId)) { r = n; return true; }
        }
        r = null;
        return false;
    }

    private static bool IsRawHid(HidCollection c) =>
        c.UsagePage == 0xFF60 && c.Usage == 0x61 && c.OutLen == 33;

    // --- Nape Pro 轨迹球 -------------------------------------------------------------------------

    private static void PollNape(PollContext ctx)
    {
        foreach (ushort pid in new[] { kLinkKm, kNapeUsb })
        {
            foreach (var c in ctx.Find(kVid, pid, IsRawHid))
            {
                using var d = HidDev.Open(c);
                if (d == null) continue;
                if (pid == kLinkKm)
                {
                    // 只有接收器槽位里坐着 Nape Pro 且已连接时才问。
                    if (!RawQuery(d, new byte[] { 0xB2 }, out var r) || r == null || r.Length < 17) continue;
                    bool connected = false;
                    foreach (int off in new[] { 2, 7, 12 })
                        if (((r[off + 2] << 8) | r[off + 3]) == kNapeInSlot) connected = r[off + 4] == 1;
                    if (!connected) continue;
                }
                if (!RawQuery(d, new byte[] { 0xA7, 0x31 }, out var bat) || bat == null || bat[2] > 100) continue;
                var s = new DeviceStatus
                {
                    Key = "keychron:nape",
                    Name = "Keychron Nape Pro",
                    Kind = DeviceKind.Mouse,
                    Via = pid == kLinkKm ? "2.4 GHz receiver" : "USB cable",
                    Percent = bat[2],
                    Charging = bat[3] != 0,
                };
                ctx.Add(s, kVid, pid);
                return;
            }
        }
    }

    // --- 1K 接收器 / 有线旧鼠标 -------------------------------------------------------------------

    private static bool PollLegacyDevice(PollContext ctx, ushort pid, bool wired)
    {
        foreach (var c in ctx.Find(kVid, pid, c => c.UsagePage == 0x8C && c.FeatLen >= 16))
        {
            HidDev? d = HidDev.Open(c);
            if (d == null) d = HidDev.OpenFeatureOnly(c);
            if (d == null) continue;
            try
            {
                if (!d.SetFeature(new byte[] { kLegacyReport, kLegacyStatus })) continue;
                byte[]? r = null;
                bool got = false;
                for (int i = 0; i < 5 && !got; i++)  // 通常立即回包，给鼠标最多约 200 ms
                {
                    Thread.Sleep(40);
                    r = d.GetFeature(kLegacyReport);
                    got = r != null && r.Length >= 13 && r[0] == kLegacyReport && r[1] == kLegacyStatus;
                }
                if (!got || r == null || r[2] != 0x01 || (r[4] | (r[5] << 8)) != kVid || r[11] > 100) continue;
                ushort mpid = wired ? pid : (ushort)(r[6] | (r[7] << 8));
                var s = new DeviceStatus
                {
                    Key = "keychron:" + BatteryUtil.Hex4(mpid),
                };
                // 鼠标切到有线时接收器可能仍在应答，有线读数优先。
                bool listed = ctx.Out.Any(o => o.Key == s.Key);
                if (listed) { ctx.Claim(kVid, pid); return true; }
                s.Name = LegacyName(mpid);
                s.Kind = DeviceKind.Mouse;
                s.Via = wired ? "USB cable" : "2.4 GHz receiver";
                s.Percent = r[11];
                s.Charging = r[12] == 0x01;
                ctx.Add(s, kVid, pid);
                return true;
            }
            finally
            {
                d.Dispose();
            }
        }
        return false;
    }

    private static void PollLegacy(PollContext ctx)
    {
        // 有线优先：1K 接收器上报的鼠标 pid 在自己的 USB 线上枚举。
        foreach (ushort mpid in new[] { 0xD032, 0xD033, 0xD035, 0xD036, 0xD03B, 0xD03D, 0xD03E, 0xD03F, 0xD044 })
            PollLegacyDevice(ctx, mpid, true);
        foreach (ushort rpid in new[] { kLegacyA, kLegacyC })
            PollLegacyDevice(ctx, rpid, false);
    }

    // --- Ultra-Link 8K / Link-KM 鼠标（Launcher "8k"） ------------------------------------------

    private static void PollUltraLink(PollContext ctx)
    {
        foreach (ushort rpid in new[] { kUltraLink8k, kLinkKmMouse, kTurboLink8k, kM5Cable, kG6He8kCable })
        {
            foreach (var c in ctx.Find(kVid, rpid, c => c.UsagePage == 0xFFC1 && c.Usage == 0x01 &&
                c.OutLen >= 21 && c.InLen >= 21))
            {
                using var d = HidDev.Open(c);
                if (d == null) continue;
                // 只有接收器槽位里坐着已连接的鼠标才问（有线鼠标本来就在）。
                bool cable = rpid == kM5Cable || rpid == kG6He8kCable;
                byte[]? r = null;
                if (!cable && !UltraQuery(d, kUltraReceiverReport, 0x03, out r)) continue;
                bool connected = cable;
                ushort mousePid = 0;
                foreach (int off in new[] { 3, 8, 13 })  // 负载偏移 2/7/12（+1 为报告号）：vid LE16、pid LE16、状态
                {
                    if (cable || r == null) break;
                    // 槽位里的键盘不应答 B3 06（真机 Q6 Ultra 8K 已验证），不等它。
                    ushort slotPid = (ushort)(r[off + 2] | (r[off + 3] << 8));
                    bool keyboard = UltraKeyboardName(slotPid) != null;
                    bool here = !keyboard && (r[off] | r[off + 1]) != 0 && r[off + 4] != 0;
                    if (here && mousePid == 0) mousePid = slotPid;
                    connected |= here;
                }
                if (!connected) continue;
                if (!UltraQuery(d, kUltraMouseReport, 0x06, out r) || r == null) continue;
                byte power = r[20];  // 负载第 19 字节
                int percent = power & 0x7F;
                if (percent < 1 || percent > 100) continue;
                var s = new DeviceStatus
                {
                    Key = "keychron:" + BatteryUtil.Hex4(rpid),
                    Kind = DeviceKind.Mouse,
                    Via = cable ? "USB cable" : "2.4 GHz receiver",
                    Percent = percent,
                    Charging = (power & 0x80) != 0,
                };
                if (rpid == kLinkKmMouse) s.Name = mousePid == kM6InSlot ? "Keychron M6" : "Keychron mouse";
                else if (rpid == kM5Cable) s.Name = "Keychron M5";
                else if (rpid == kG6He8kCable) s.Name = "Keychron G6 HE 8K";
                else s.Name = CleanName(BatteryUtil.HidProduct(c));
                ctx.Add(s, kVid, rpid);
                break;
            }
        }
    }

    // --- BM25 / M6（D026 接收器） ---------------------------------------------------------------

    private static void PollBm25(PollContext ctx)
    {
        // 充电时优先有线；两种传输共用同一 key。
        foreach (ushort pid in new[] { kBm25, kLinkKm })
        {
            bool wired = pid == kBm25;
            foreach (var c in ctx.Find(kVid, pid, c =>
                c.UsagePage == 0xFFC1 && c.Usage == 1 && c.InLen == 64 && c.OutLen == 64))
            {
                using var d = HidDev.Open(c);
                if (d == null) continue;
                ushort mouse = kBm25;
                byte[]? r = null;
                if (!wired)
                {
                    if (!UltraQuery(d, kUltraReceiverReport, 0x03, out r, 0xB6) || r == null) continue;
                    mouse = 0;
                    foreach (int off in new[] { 3, 8, 13 })
                    {
                        ushort vid = (ushort)(r[off] | (r[off + 1] << 8));
                        ushort model = (ushort)(r[off + 2] | (r[off + 3] << 8));
                        if (vid == kVid && (model == kBm25 || model == kM6InSlot) && r[off + 4] == 1 && mouse == 0)
                            mouse = model;
                    }
                    if (mouse == 0) continue;
                }
                if (!UltraQuery(d, kUltraMouseReport, 0x06, out r, 0xB4) || r == null) continue;
                byte power = r[20];  // 负载第 19 字节
                int percent = power & 0x7F;
                if (power == 0 || percent > 100) continue;
                var s = new DeviceStatus
                {
                    Key = "keychron:" + BatteryUtil.Hex4(mouse),
                    Name = mouse == kBm25 ? "Keychron BM25" : "Keychron M6",
                    Kind = DeviceKind.Mouse,
                    Via = wired ? "USB cable" : "2.4 GHz receiver",
                    Percent = percent,
                    Charging = (power & 0x80) != 0,
                };
                ctx.Add(s, kVid, pid);
                return;
            }
        }
    }

    // --- Ultra 8K 键盘 ---------------------------------------------------------------------------

    // A7 31 -> [A7][31][电量%][充电]。出厂固件回显全零：拒绝。
    private static bool QueryUltraBattery(HidDev d, DeviceStatus s)
    {
        if (!RawQuery(d, new byte[] { 0xA7, 0x31 }, out var r) || r == null) return false;
        if (r[2] < 1 || r[2] > 100 || r[3] > 1) return false;
        s.Kind = DeviceKind.Keyboard;
        s.Percent = r[2];
        s.Charging = r[3] != 0;
        return true;
    }

    private static void PollUltraKeyboard(PollContext ctx)
    {
        foreach (var c in ctx.Find(kVid, kUltraLink8k, IsRawHid))
        {
            using var d = HidDev.Open(c);
            if (d == null) continue;
            if (!RawQuery(d, new byte[] { 0xB2 }, out var r) || r == null || r.Length < 17) continue;
            foreach (int off in new[] { 2, 7, 12 })
            {
                ushort kbPid = (ushort)(r[off + 2] | (r[off + 3] << 8));
                string? name = UltraKeyboardName(kbPid);
                // 只有槽位里是已知键盘且已连接（未休眠/未关机）时才问。
                if ((r[off] | (r[off + 1] << 8)) != kVid || name == null || r[off + 4] != 1) continue;
                var s = new DeviceStatus();
                if (!QueryUltraBattery(d, s)) break;
                s.Key = "keychron-kb:" + BatteryUtil.Hex4(kbPid);  // 接收器与有线共用 key
                s.Name = name;
                s.Via = "2.4 GHz receiver";
                s.GraceSec = 1800;  // 休眠时槽位读“未连接”：保留上一次读数
                s.Driver = ctx.CurrentDriver;
                ctx.Out.Add(s);  // 接收器不 Claim：另一个槽位还可能坐着鼠标
                return;
            }
        }
        foreach (var (vid, pid) in ctx.Products(kVid))
        {
            string? name = UltraKeyboardName(pid);
            if (name == null) continue;
            foreach (var c in ctx.Find(vid, pid, IsRawHid))
            {
                using var d = HidDev.Open(c);
                var s = new DeviceStatus();
                if (d == null || !QueryUltraBattery(d, s)) continue;
                s.Key = "keychron-kb:" + BatteryUtil.Hex4(pid);
                s.Name = name;
                s.Via = "USB cable";
                ctx.Add(s, vid, pid);
                break;
            }
        }
    }

    // --- QMK 无线键盘（KC_GET_BATTERY 补丁） -----------------------------------------------------

    private static void PollKeychronLinkKeyboard(PollContext ctx, ushort vid, ushort pid)
    {
        if (pid == kLinkKm || pid == kNapeUsb) return;  // Nape：PollNape 处理
        if (UltraKeyboardName(pid) != null) return;     // Ultra 8K 有线：PollUltraKeyboard 处理
        foreach (var c in ctx.Find(vid, pid, IsRawHid))
        {
            using var d = HidDev.Open(c);
            if (d == null) continue;
            ushort kbPid = 0;
            byte[]? r = null;
            bool viaLink = LinkQuery(d, 0xB2, out r, 300);
            if (viaLink)
            {
                if (r == null) return;
                int slots = r[1] < 5 ? r[1] : 5;
                for (int i = 0; i < slots && 2 + 5 * i + 4 < r.Length; i++)
                {
                    int at = 2 + 5 * i;
                    if ((r[at] | (r[at + 1] << 8)) == kVid && r[at + 4] != 0)
                    {
                        kbPid = (ushort)(r[at + 2] | (r[at + 3] << 8));
                        break;
                    }
                }
                if (kbPid == 0) return;  // 键盘关机/休眠/插有线：保留上一次值
                if (UltraKeyboardName(kbPid) != null) return;  // A4 回 FF：PollUltraKeyboard 处理
                // 链路空闲后第一条会在唤醒时丢失，第二条约 60 ms 内应答；出厂固件最坏约 1.1 s。
                if (!LinkQuery(d, 0xA4, out r, 400) && !LinkQuery(d, 0xA4, out r, 400)) return;
            }
            else
            {
                // 不是接收器（键盘对 B2 回 VIA 的未处理 FF）：直接问它。
                kbPid = pid;
                if (!LinkQuery(d, 0xA4, out r, 400)) continue;  // 出厂固件回 FF，永不应答 A4
            }
            if (r == null || r[1] > 100) return;
            var s = new DeviceStatus
            {
                Key = "keychron-kb:" + BatteryUtil.Hex4(kbPid),  // 接收器与有线共用 key
                Name = QmkKeyboardName(kbPid),
                Kind = DeviceKind.Keyboard,
                Via = viaLink ? "2.4 GHz receiver" : "USB cable",
                Percent = r[1],
                Millivolts = r[2] | (r[3] << 8),
                Charging = r[4] == 1,  // 0 用电池，1 充电，2 满电
            };
            ctx.Add(s, vid, pid);
            return;
        }
    }

    // --- 主入口 ----------------------------------------------------------------------------------

    public static void Poll(PollContext ctx)
    {
        try
        {
            PollNape(ctx);
            PollLegacy(ctx);
            PollUltraLink(ctx);
            PollBm25(ctx);
            PollUltraKeyboard(ctx);

            foreach (var (vid, pid) in ctx.Products(kVid))
            {
                foreach (var c in ctx.Find(vid, pid, c => c.UsagePage >= 0xFF00 && c.OutLen == 65 && c.InLen == 65))
                {
                    using var d = HidDev.Open(c);
                    if (d == null) continue;
                    int percent = -1;
                    bool charging = false, wireless = true;
                    byte[]? r1 = null;
                    bool got1 = Query(d, 0x01, out r1);
                    ushort tag = got1 && r1 != null ? (ushort)(r1[6] | (r1[7] << 8)) : (ushort)0;
                    if (got1 && c.UsagePage == 0xFF0A && c.Usage == 1 && tag != kVid && tag != 0x362D)
                    {
                        // 4K 鼠标（4K Link 接收器，Launcher "4k"）：8K 帧布局不适用。
                        byte[]? r = null;
                        if (!Query(d, 0x41, out r) || r == null || r[6] < 1 || r[6] > 100) continue;
                        var s4 = new DeviceStatus
                        {
                            Key = "keychron:" + BatteryUtil.Hex4(pid),
                            Name = CleanName(BatteryUtil.HidProduct(c)),
                            Kind = DeviceKind.Mouse,
                            Via = "2.4 GHz receiver",
                            Percent = r[6],
                            Charging = r[5] != 0,
                        };
                        if (Query(d, 0x40, out var st, 0x00) && st != null)
                        {
                            string? n = Name4k((ushort)(st[4] | (st[5] << 8)));
                            if (n != null) s4.Name = n;
                        }
                        ctx.Add(s4, vid, pid);
                        break;
                    }
                    if (got1 && tag == kVid && r1 != null && r1[11] <= 100)
                    {
                        percent = r1[11];  // M4 等经典协议：回包自带厂商 id
                        charging = r1[10] != 0;
                    }
                    else if (Query(d, 0x41, out var r) && r != null && r[10] <= 3 && r[11] <= 100)
                    {
                        percent = r[11];  // 接收器上的 8K 鼠标
                        charging = r[10] == 1;
                    }
                    else if (got1 && r1 != null && r1[10] <= 3 && r1[11] >= 1 && r1[11] <= 100 && r1[5] >= 1 && r1[5] <= 8)
                    {
                        percent = r1[11];  // USB 线上的 8K 鼠标（无 bit 6）；字节 5 = 最高轮询率档位
                        charging = r1[10] == 1;
                        wireless = false;
                    }
                    if (percent < 0) continue;
                    var s = new DeviceStatus
                    {
                        Key = "keychron:" + BatteryUtil.Hex4(pid),
                        Name = CleanName(BatteryUtil.HidProduct(c)),
                        Kind = DeviceKind.Mouse,
                        Via = wireless ? "2.4 GHz receiver" : "USB cable",
                        Percent = percent,
                        Charging = charging,
                    };
                    ctx.Add(s, vid, pid);
                    break;
                }
                PollKeychronLinkKeyboard(ctx, vid, pid);
            }
        }
        catch
        {
            // 安静失败：设备不应答的命令可能超时/失败，任何路径都不抛到 Poll 之外。
        }
    }
}
