namespace ClearLens.Services.Battery;

// Corsair 无线耳机 / 鼠标 / 键盘（VID 1B1C），按设备协议实现：
//   * Void / Void Pro / Void Elite / HS70 / HS80 系：输出 C9 64 -> [2] %（bit7 = 麦克风抬起），[4] 状态
//     （0 离线，1-2 正常，4-5 充电）。协议出自 公开资料。
//   * "Bragi" 设备（Virtuoso、Void V2、HS80 MAX、Slipstream 鼠标键盘）：
//     帧 02 <target> 02 <property> = GET；应答 [1] source，[2] 02，[3] 状态（0 ok），[4..7] 小端值。
//     属性 0F = 电量（0..1000），10 = 充电状态（1 充电，3 满），12 = 配对设备 PID（同 公开资料）。
//     Target 08 是设备/接收器自身，09+ 是接收器上配对的设备；GET 为只读，绝不切到软件模式。
//     槽位路由参考 公开资料 usb_bragi.c / keymap.c；接收器最多挂 7 个子设备（id 1-7，target 09..0F），
//     属性 36 是已连接子设备的位掩码（bit i = child i）。
//   * Compx 鼠标（如 Sabre V2 Pro Ultralight Wireless，1B1C:2B2A）：17 字节报告，报告号 08，
//     命令 03 = 在线状态，命令 04 = 电量；byte6 = 百分比，byte7 = 充电，byte8-9 = 毫伏，byte16 = 校验。
//     HID 集合 FF02:0002。协议参考 HeyOkay/公开资料 文档。

/// <summary>Corsair 全系驱动（1B1C）。</summary>
public static class Driver_Corsair
{
    private static readonly ushort[] kVoidPids =
    {
        0x1B1C, 0x1B27, 0x0A14, 0x0A16, 0x0A17, 0x0A1D, 0x0A1A, 0x1B2A, 0x1B23,
        0x1B29, 0x0A55, 0x0A51, 0x0A52, 0x0A38, 0x0A4F, 0x0A2B, 0x0A75, 0x0A56,
    };

    // 2B22: Scimitar Elite Wireless SE 直连 USB 线（target 08 = 鼠标自身；线模式未实测）。
    // 1BDC / 1BA6: 更多沿用同一无编号 GET 的 Slipstream 接收器。
    private static readonly ushort[] kBragiPids =
    {
        0x2A08, 0x2A02, 0x0A97, 0x0A64, 0x0A62, 0x0A3E, 0x0A3D, 0x2B00, 0x2B22, 0x1BDC, 0x1BA6,
    };

    private readonly record struct CompxModel(ushort Pid, string Name);

    private static readonly CompxModel[] kCorsairCompxModels =
    {
        new(0x2B2A, "Corsair Sabre V2 Pro Ultralight"),
        new(0x2B34, "Corsair Sabre v2 PRO WIRELESS MG"), // 设备需求 #2563，未实测
    };

    private readonly record struct PairedModel(ushort Pid, string Name, DeviceKind Kind);

    private static readonly PairedModel[] kPairedModels =
    {
        new(0x1B7E, "Corsair Dark Core RGB Pro SE", DeviceKind.Mouse), // 在 Slipstream 接收器 1BDC 上实测
    };

    private const byte kPropChildren = 0x36; // 接收器：已连接子设备位掩码（bit i = child i）

    private static bool ContainsPid(ushort[] table, ushort pid)
    {
        foreach (ushort p in table) if (p == pid) return true;
        return false;
    }

    private static CompxModel? FindCompxModel(ushort pid)
    {
        foreach (var m in kCorsairCompxModels) if (m.Pid == pid) return m;
        return null;
    }

    private static PairedModel? FindPaired(uint pid)
    {
        foreach (var m in kPairedModels) if (m.Pid == pid) return m;
        return null;
    }

    private static bool PollVoid(HidCollection c, DeviceStatus s)
    {
        using var d = HidDev.Open(c);
        if (d == null) return false;
        d.Flush();
        if (!d.Write(new byte[] { 0xC9, 0x64 })) return false;
        long end = Environment.TickCount64 + 1000;
        byte[]? r;
        while (true)
        {
            long left = end - Environment.TickCount64;
            if (left <= 0 || (r = d.Read((int)left)) == null || r.Length < 5) return false;
            break;
        }
        byte st = r[4];
        s.Key = "corsair:" + BatteryUtil.Hex4(c.Pid);
        s.Name = BatteryUtil.HidProduct(c);
        if (s.Name.Length == 0) s.Name = "Corsair wireless headset";
        s.Kind = DeviceKind.Headset;
        s.Via = "2.4 GHz receiver";
        s.Connected = st != 0;
        s.Charging = st == 4 || st == 5;
        if (st == 1 || st == 2 || s.Charging) s.Percent = BatteryUtil.Clamp100(r[2] & 0x7F);
        return true;
    }

    private sealed class Bragi : IDisposable
    {
        private enum Mode { Unknown, Prefixed, Plain }

        private readonly HidDev? _d;
        private readonly bool _numbered;
        private bool _ok;
        private Mode _mode = Mode.Unknown;

        public Bragi(HidCollection c)
        {
            _numbered = c.OutLen == 64;
            _d = HidDev.Open(c);
            _ok = _d != null;
        }

        public bool Ok() => _ok;

        // 成功并写入 value；status 为应答状态（0 = ok，5 = 无此属性）。
        // 两种帧格式："Prefixed"（老 Bragi）02 <target> 02 <prop>，应答 02 <source> 02 <status> <value>；
        // "Plain"（新 Slipstream 接收器，如 1B1C:2B00 Scimitar Elite SE Wireless）
        // 00 <target> 02 <prop>（报告号 0），应答 <source> 02 <status> <value>。哪种先应答就在本句柄上记住。
        public bool Get(byte target, byte prop, out uint value, int timeoutMs = 300)
        {
            value = 0;
            if (_mode != Mode.Plain && GetFramed(false, target, prop, out value, timeoutMs)) { _mode = Mode.Prefixed; return true; }
            if (_mode == Mode.Prefixed) return false;
            if (GetFramed(true, target, prop, out value, timeoutMs)) { _mode = Mode.Plain; return true; }
            return false;
        }

        private bool GetFramed(bool plain, byte target, byte prop, out uint value, int timeoutMs)
        {
            if (_d == null) { value = 0; return false; }
            byte[] req = plain
                ? new byte[] { 0x00, target, 0x02, prop }
                : _numbered
                    ? new byte[] { 0x02, target, 0x02, prop }
                    : new byte[] { 0x00, 0x02, target, 0x02, prop };
            _d.Flush();
            if (!_d.Write(req)) { value = 0; return false; }
            byte source = (byte)(target & 0x07); // 接收器 = 0，配对槽 09/0A/0B = 1/2/3
            int o = plain ? 0 : 1;              // 应答里 source 字节的偏移
            long end = Environment.TickCount64 + timeoutMs;
            value = 0;
            while (true)
            {
                long left = end - Environment.TickCount64;
                if (left <= 0) return false;
                var r = _d.Read((int)left);
                if (r == null) return false;
                if (r.Length < o + 7) continue;
                if (r[o + 1] != 0x02 || r[o] != source) continue; // 通知或别的程序的应答
                if (r[o + 2] != 0x00) return false;
                value = (uint)(r[o + 3] | (r[o + 4] << 8) | (r[o + 5] << 16) | (r[o + 6] << 24));
                return true;
            }
        }

        public void Dispose() => _d?.Dispose();
    }

    // 接收器上看到的配对设备，按它自报的产品 ID（属性 12）识别。
    private static byte[] Targets(bool haveBits, uint bits)
    {
        var t = new List<byte>();
        for (int i = 1; i <= 7; i++)
            if (haveBits ? ((bits >> i) & 1) != 0 : i <= 3) t.Add((byte)(0x08 | i));
        t.Add(0x08);
        return t.ToArray();
    }

    // Corsair Compx 电量协议（17 字节报告）。
    private static byte CompxChecksum(byte[] b)
    {
        uint sum = 0;
        for (int i = 0; i < 16; i++) sum += b[i];
        return (byte)(0x55 - sum);
    }

    private static bool CorsairCompxQuery(HidDev d, byte cmd, out byte[] r)
    {
        byte[] req = new byte[17];
        req[0] = 0x08;
        req[1] = cmd;
        req[16] = CompxChecksum(req);
        d.Flush();
        if (!d.Write(req)) { r = Array.Empty<byte>(); return false; }
        long end = Environment.TickCount64 + 500;
        while (true)
        {
            long left = end - Environment.TickCount64;
            var rr = d.Read((int)left);
            if (left <= 0 || rr == null || rr.Length < 17) { r = Array.Empty<byte>(); return false; }
            r = rr;
            if (r[0] == 0x08 && r[1] == cmd && r[16] == CompxChecksum(r)) return true;
        }
    }

    private static bool PollCorsairCompx(PollContext ctx, HidCollection c, ushort vid, ushort pid, CompxModel model)
    {
        using var d = HidDev.Open(c);
        if (d == null) return false;
        var s = new DeviceStatus();
        bool answered = false;
        // 先看鼠标是否连在接收器上。
        if (CorsairCompxQuery(d, 0x03, out var r)) { answered = true; s.Connected = r[6] != 0; }
        // 若命令 03 不被支持，直接试电量查询。
        if ((!answered || s.Connected) && CorsairCompxQuery(d, 0x04, out r))
        {
            answered = true;
            s.Connected = true;
            if (r[6] <= 100) s.Percent = r[6];
            s.Charging = r[7] != 0;
            s.Millivolts = (r[8] << 8) | r[9];
        }
        else if (answered && s.Connected)
        {
            // 接收器报鼠标在线，但电量查询失败。
            s.Asleep = true;
        }
        if (!answered) return false;
        if (!s.Connected) { ctx.Claim(vid, pid); return true; }
        s.Key = "corsair:" + BatteryUtil.Hex4(pid);
        s.Name = model.Name;
        s.Kind = DeviceKind.Mouse;
        s.Via = "2.4 GHz receiver";
        s.GraceSec = 1800;
        ctx.Add(s, vid, pid);
        return true;
    }

    public static void Poll(PollContext ctx)
    {
        foreach (var (vid, pid) in ctx.Products(0x1B1C))
        {
            if (ContainsPid(kVoidPids, pid))
            {
                foreach (var c in ctx.Find(vid, pid, c => (c.UsagePage == 0xFFC5 || c.UsagePage == 0xFF00) && c.OutLen > 0))
                {
                    var s = new DeviceStatus();
                    if (PollVoid(c, s)) { ctx.Add(s, vid, pid); break; }
                }
                continue;
            }

            // Corsair Compx 电量协议鼠标。
            if (FindCompxModel(pid) is { } compx)
            {
                foreach (var c in ctx.Find(vid, pid, c =>
                    c.UsagePage == 0xFF02 && c.Usage == 0x0002 && c.OutLen >= 17 && c.InLen >= 17))
                {
                    if (PollCorsairCompx(ctx, c, vid, pid, compx)) break;
                }
                continue;
            }

            bool knownBragi = ContainsPid(kBragiPids, pid);
            var colls = ctx.Find(vid, pid, c =>
            {
                bool sizes = (c.OutLen == 64 || c.OutLen == 65) && (c.InLen == 64 || c.InLen == 65);
                return sizes && (c.UsagePage == 0xFF42 || (knownBragi && c.UsagePage >= 0xFF00) || (knownBragi && c.Iface == 4));
            });
            foreach (var c in colls)
            {
                using var b = new Bragi(c);
                if (!b.Ok()) continue;
                bool any = false;
                string product = BatteryUtil.HidProduct(c);
                // 先接收器后面的配对设备，再设备自身（有线 / 蓝牙）。
                uint bits = 0;
                bool haveBits = b.Get(0x08, kPropChildren, out bits) && (bits & 0xFE) != 0;
                foreach (byte target in Targets(haveBits, bits))
                {
                    if (target == 0x08 && any) break;
                    uint level = 0;
                    bool ok = b.Get(target, 0x0F, out level);
                    for (int retry = 0; ok && (level == 0 || level > 1000) && retry < 2; retry++)
                        ok = b.Get(target, 0x0F, out level);
                    if (!ok || level > 1000) continue;
                    var s = new DeviceStatus();
                    s.Key = "corsair:" + BatteryUtil.Hex4(pid) + ":" + target;
                    s.Name = product.Length == 0 ? "Corsair wireless device" : product;
                    s.Kind = BatteryUtil.GuessKind(s.Name);
                    // 接收器报自己的名字，而不是背后设备的；它自己也有鼠标集合。
                    // 属性 12 是配对设备的产品 ID（只读）；Corsair 耳机用 0Axx。
                    uint devPid = 0;
                    bool otherDevice = false; // 非耳机的配对设备（Slipstream 鼠标 / 键盘）
                    bool receiver = product.Length == 0 || product.Contains("Receiver", StringComparison.Ordinal);
                    if (target != 0x08 && b.Get(target, 0x12, out devPid) && devPid != 0)
                    {
                        if (FindPaired(devPid) is { } m)
                        {
                            s.Name = m.Name;
                            s.Kind = m.Kind;
                        }
                        else if ((devPid >> 8) == 0x0A)
                        {
                            s.Kind = DeviceKind.Headset;
                            if (receiver) s.Name = "Corsair wireless headset";
                        }
                        else
                        {
                            otherDevice = true;
                            // 接收器自己的名字（"... SLIPSTREAM WIRELESS USB Receiver"）不是设备名。
                            if (receiver) s.Name = "Corsair wireless device";
                            if (s.Kind == DeviceKind.Headset) s.Kind = DeviceKind.Other;
                        }
                    }
                    // Corsair 耳机及其接收器用 0Axx 产品 ID（HS80 RGB 接收器 0A6B 自报 "... Wireless Gaming Receiver"，
                    // 集合看着像键盘）。耳机接收器后面挂的鼠标/键盘类型未知：那些集合什么都不说明。
                    bool headsetReceiver = (pid >> 8) == 0x0A;
                    if (s.Kind == DeviceKind.Other && headsetReceiver && !otherDevice) s.Kind = DeviceKind.Headset;
                    if (s.Kind == DeviceKind.Other && !(headsetReceiver && otherDevice))
                        s.Kind = BatteryUtil.KindFromCollections(ctx.Colls, vid, pid);
                    if (otherDevice && receiver && s.Kind == DeviceKind.Mouse) s.Name = "Corsair wireless mouse";
                    if (otherDevice && receiver && s.Kind == DeviceKind.Keyboard) s.Name = "Corsair wireless keyboard";
                    s.Via = target == 0x08 ? "USB / Bluetooth" : "Corsair receiver";
                    s.Percent = BatteryUtil.Clamp100((int)(level + 5) / 10);
                    uint charge = 0;
                    if (b.Get(target, 0x10, out charge))
                    {
                        s.Charging = charge == 1 || charge == 3;
                        s.Full = charge == 3; // 已充满（PR #632）
                    }
                    ctx.Out.Add(s);
                    any = true;
                }
                if (any) { ctx.Claim(vid, pid); break; }
            }
        }
    }
}
