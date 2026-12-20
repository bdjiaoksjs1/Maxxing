namespace ClearLens.Services.Battery;

// ASUS ROG 无线键盘、鼠标与 ROG Pelta / Delta II 耳机（VID 0B05），含 ROG Omni Receiver（0B05:1ACE）。
// 查询：[report id][12][sub]  sub 01 = 键盘电量，sub 07 = 鼠标电量。
// 应答：[report id][12][sub]...  键盘：[6] 百分比（Falchion: [11]），[9] == 1 充电
//                                鼠标：[5] 档位（老款 0-4 档位乘 25），[10] 充电
// [1..2] == FF AA 表示接收器背后的设备未应答（休眠 / 关机）。偏移从报告号字节起算，只发查询命令。
// 协议与型号表出自 公开资料，MIT，基于 公开资料）
// 与 公开资料。

/// <summary>ASUS ROG 键盘 / 鼠标 / 耳机驱动（0B05 全系，Omni 接收器 1ACE、Dongle 1AD0、Pelta/Delta II、Cetra Open）。</summary>
public static class Driver_Rog
{
    private enum KKind { Keyboard, Mouse }

    private sealed class Model
    {
        public ushort Pid;
        public string Name = "";
        public KKind Kind;
        public byte ReportId;   // 0 = 无报告号
        public int Iface;      // USB 接口（-1 = 任意厂商页集合）
        public string? Col;    // 路径中要求的集合标签（"col02"），null = 不要求
        public int Offset;     // 电量字节
        public int Scale;      // 电量倍率
    }

    private static readonly Model[] kModels =
    {
        // 键盘（Omni = col02 报告 02，接收器/有线 = 接口 1 无编号）
        new() { Pid = 0x1A85, Name = "ROG Azoth", Kind = KKind.Keyboard, ReportId = 2, Iface = 2, Col = "col02", Offset = 6, Scale = 1 },
        new() { Pid = 0x1A85, Name = "ROG Azoth", Kind = KKind.Keyboard, ReportId = 0, Iface = 1, Col = null,    Offset = 6, Scale = 1 },
        new() { Pid = 0x1A83, Name = "ROG Azoth", Kind = KKind.Keyboard, ReportId = 0, Iface = 1, Col = null,    Offset = 6, Scale = 1 },
        new() { Pid = 0x1C10, Name = "ROG Azoth 96 HE", Kind = KKind.Keyboard, ReportId = 0, Iface = 1, Col = null, Offset = 6, Scale = 1 },
        new() { Pid = 0x1B42, Name = "ROG Azoth Extreme", Kind = KKind.Keyboard, ReportId = 2, Iface = 2, Col = "col02", Offset = 6, Scale = 1 },
        new() { Pid = 0x1B3F, Name = "ROG Azoth Extreme", Kind = KKind.Keyboard, ReportId = 0, Iface = 1, Col = null, Offset = 6, Scale = 1 },
        new() { Pid = 0x1CF1, Name = "ROG Azoth Extreme SE", Kind = KKind.Keyboard, ReportId = 2, Iface = 2, Col = "col02", Offset = 6, Scale = 1 },
        new() { Pid = 0x1CEF, Name = "ROG Azoth Extreme SE", Kind = KKind.Keyboard, ReportId = 0, Iface = 1, Col = null, Offset = 6, Scale = 1 },
        new() { Pid = 0x1C25, Name = "ROG Azoth X", Kind = KKind.Keyboard, ReportId = 0, Iface = 1, Col = null, Offset = 6, Scale = 1 },
        new() { Pid = 0x1C24, Name = "ROG Azoth X", Kind = KKind.Keyboard, ReportId = 0, Iface = 1, Col = null, Offset = 6, Scale = 1 },
        new() { Pid = 0x193E, Name = "ROG Falchion", Kind = KKind.Keyboard, ReportId = 0, Iface = 1, Col = null, Offset = 11, Scale = 1 },
        new() { Pid = 0x193C, Name = "ROG Falchion", Kind = KKind.Keyboard, ReportId = 0, Iface = 1, Col = null, Offset = 11, Scale = 1 },
        new() { Pid = 0x1B04, Name = "ROG Falchion RX", Kind = KKind.Keyboard, ReportId = 0, Iface = -1, Col = null, Offset = 11, Scale = 1 },
        new() { Pid = 0x1B06, Name = "ROG Falchion RX Low Profile", Kind = KKind.Keyboard, ReportId = 2, Iface = 2, Col = "col02", Offset = 11, Scale = 1 },
        new() { Pid = 0x1AB0, Name = "ROG Strix Scope II 96", Kind = KKind.Keyboard, ReportId = 2, Iface = 2, Col = "col02", Offset = 6, Scale = 1 },
        new() { Pid = 0x1AAE, Name = "ROG Strix Scope II 96", Kind = KKind.Keyboard, ReportId = 0, Iface = 1, Col = null, Offset = 6, Scale = 1 },
        new() { Pid = 0x1B7A, Name = "ROG Strix Scope II 96 RX", Kind = KKind.Keyboard, ReportId = 2, Iface = 2, Col = "col02", Offset = 6, Scale = 1 },
        new() { Pid = 0x1B78, Name = "ROG Strix Scope II 96 RX", Kind = KKind.Keyboard, ReportId = 0, Iface = 1, Col = null, Offset = 6, Scale = 1 },
        new() { Pid = 0x1A07, Name = "ROG Strix Scope RX TKL", Kind = KKind.Keyboard, ReportId = 0, Iface = -1, Col = null, Offset = 6, Scale = 1 },
        // 鼠标（Omni = col03 报告 03，接收器/有线 = 接口 0 无编号）
        new() { Pid = 0x18E5, Name = "ROG Chakram", Kind = KKind.Mouse, ReportId = 0, Iface = 0, Col = null, Offset = 5, Scale = 25 },
        new() { Pid = 0x18E3, Name = "ROG Chakram", Kind = KKind.Mouse, ReportId = 0, Iface = 0, Col = null, Offset = 5, Scale = 25 },
        new() { Pid = 0x1A1A, Name = "ROG Chakram X", Kind = KKind.Mouse, ReportId = 0, Iface = 0, Col = null, Offset = 5, Scale = 1 },
        new() { Pid = 0x1A18, Name = "ROG Chakram X", Kind = KKind.Mouse, ReportId = 0, Iface = 0, Col = null, Offset = 5, Scale = 1 },
        new() { Pid = 0x18A0, Name = "ROG Gladius II Wireless", Kind = KKind.Mouse, ReportId = 0, Iface = 2, Col = null, Offset = 5, Scale = 25 },
        new() { Pid = 0x197F, Name = "ROG Gladius III Wireless", Kind = KKind.Mouse, ReportId = 0, Iface = 0, Col = null, Offset = 5, Scale = 1 },
        new() { Pid = 0x197D, Name = "ROG Gladius III Wireless", Kind = KKind.Mouse, ReportId = 0, Iface = 0, Col = null, Offset = 5, Scale = 1 },
        new() { Pid = 0x1A72, Name = "ROG Gladius III Aimpoint", Kind = KKind.Mouse, ReportId = 3, Iface = 2, Col = "col03", Offset = 5, Scale = 1 },
        new() { Pid = 0x1A72, Name = "ROG Gladius III Aimpoint", Kind = KKind.Mouse, ReportId = 0, Iface = 0, Col = null, Offset = 5, Scale = 1 },
        new() { Pid = 0x1A70, Name = "ROG Gladius III Aimpoint", Kind = KKind.Mouse, ReportId = 0, Iface = 0, Col = null, Offset = 5, Scale = 1 },
        new() { Pid = 0x1B0C, Name = "ROG Gladius III Aimpoint EVA-02", Kind = KKind.Mouse, ReportId = 0, Iface = 0, Col = null, Offset = 5, Scale = 1 },
        new() { Pid = 0x1B0A, Name = "ROG Gladius III Aimpoint EVA-02", Kind = KKind.Mouse, ReportId = 0, Iface = 0, Col = null, Offset = 5, Scale = 1 },
        new() { Pid = 0x1A94, Name = "ROG Harpe Ace Aim Lab Edition", Kind = KKind.Mouse, ReportId = 3, Iface = 2, Col = "col03", Offset = 5, Scale = 1 },
        new() { Pid = 0x1A94, Name = "ROG Harpe Ace Aim Lab Edition", Kind = KKind.Mouse, ReportId = 0, Iface = 0, Col = null, Offset = 5, Scale = 1 },
        new() { Pid = 0x1A92, Name = "ROG Harpe Ace Aim Lab Edition", Kind = KKind.Mouse, ReportId = 0, Iface = 0, Col = null, Offset = 5, Scale = 1 },
        new() { Pid = 0x1B68, Name = "ROG Harpe Ace Extreme", Kind = KKind.Mouse, ReportId = 3, Iface = 2, Col = "col03", Offset = 5, Scale = 1 },
        new() { Pid = 0x1B69, Name = "ROG Harpe Ace Extreme", Kind = KKind.Mouse, ReportId = 3, Iface = 2, Col = "col03", Offset = 5, Scale = 1 },
        new() { Pid = 0x1B67, Name = "ROG Harpe Ace Extreme", Kind = KKind.Mouse, ReportId = 0, Iface = 0, Col = null, Offset = 5, Scale = 1 },
        new() { Pid = 0x1B65, Name = "ROG Harpe Ace Mini", Kind = KKind.Mouse, ReportId = 3, Iface = 2, Col = "col03", Offset = 5, Scale = 1 },
        new() { Pid = 0x1B63, Name = "ROG Harpe Ace Mini", Kind = KKind.Mouse, ReportId = 0, Iface = 0, Col = null, Offset = 5, Scale = 1 },
        new() { Pid = 0x1AD0, Name = "ROG Harpe II Ace", Kind = KKind.Mouse, ReportId = 3, Iface = 2, Col = "col03", Offset = 5, Scale = 1 },
        new() { Pid = 0x1C69, Name = "ROG Harpe II Ace", Kind = KKind.Mouse, ReportId = 0, Iface = 0, Col = null, Offset = 5, Scale = 1 },
        new() { Pid = 0x1960, Name = "ROG Keris Wireless", Kind = KKind.Mouse, ReportId = 0, Iface = 0, Col = null, Offset = 5, Scale = 25 },
        new() { Pid = 0x195E, Name = "ROG Keris Wireless", Kind = KKind.Mouse, ReportId = 0, Iface = 0, Col = null, Offset = 5, Scale = 25 },
        new() { Pid = 0x1A59, Name = "ROG Keris Wireless EVA Edition", Kind = KKind.Mouse, ReportId = 0, Iface = 0, Col = null, Offset = 5, Scale = 25 },
        new() { Pid = 0x1A57, Name = "ROG Keris Wireless EVA Edition", Kind = KKind.Mouse, ReportId = 0, Iface = 0, Col = null, Offset = 5, Scale = 25 },
        new() { Pid = 0x1A68, Name = "ROG Keris Wireless Aimpoint", Kind = KKind.Mouse, ReportId = 3, Iface = 2, Col = "col03", Offset = 5, Scale = 1 },
        new() { Pid = 0x1A6A, Name = "ROG Keris Wireless Aimpoint", Kind = KKind.Mouse, ReportId = 3, Iface = 2, Col = "col03", Offset = 5, Scale = 1 },
        new() { Pid = 0x1A68, Name = "ROG Keris Wireless Aimpoint", Kind = KKind.Mouse, ReportId = 0, Iface = 0, Col = null, Offset = 5, Scale = 1 },
        new() { Pid = 0x1A66, Name = "ROG Keris Wireless Aimpoint", Kind = KKind.Mouse, ReportId = 0, Iface = 0, Col = null, Offset = 5, Scale = 1 },
        new() { Pid = 0x1B1A, Name = "ROG Keris II Ace", Kind = KKind.Mouse, ReportId = 3, Iface = 2, Col = "col03", Offset = 5, Scale = 1 },
        new() { Pid = 0x1B18, Name = "ROG Keris II Ace", Kind = KKind.Mouse, ReportId = 3, Iface = 2, Col = "col03", Offset = 5, Scale = 1 },
        new() { Pid = 0x1B16, Name = "ROG Keris II Ace", Kind = KKind.Mouse, ReportId = 0, Iface = 0, Col = null, Offset = 5, Scale = 1 },
        new() { Pid = 0x1C0E, Name = "ROG Keris II Origin", Kind = KKind.Mouse, ReportId = 3, Iface = 2, Col = "col03", Offset = 5, Scale = 1 },
        new() { Pid = 0x1C0C, Name = "ROG Keris II Origin", Kind = KKind.Mouse, ReportId = 0, Iface = 0, Col = null, Offset = 5, Scale = 1 },
        new() { Pid = 0x1D4E, Name = "ROG Keris II Origin KJP", Kind = KKind.Mouse, ReportId = 3, Iface = 2, Col = "col03", Offset = 5, Scale = 1 },
        new() { Pid = 0x1D4C, Name = "ROG Keris II Origin KJP", Kind = KKind.Mouse, ReportId = 0, Iface = 0, Col = null, Offset = 5, Scale = 1 },
        new() { Pid = 0x1908, Name = "ROG Pugio II", Kind = KKind.Mouse, ReportId = 0, Iface = 0, Col = null, Offset = 5, Scale = 25 },
        new() { Pid = 0x1906, Name = "ROG Pugio II", Kind = KKind.Mouse, ReportId = 0, Iface = 0, Col = null, Offset = 5, Scale = 25 },
        new() { Pid = 0x1979, Name = "ROG Spatha X", Kind = KKind.Mouse, ReportId = 0, Iface = 0, Col = null, Offset = 5, Scale = 1 },
        new() { Pid = 0x1977, Name = "ROG Spatha X", Kind = KKind.Mouse, ReportId = 0, Iface = 0, Col = null, Offset = 5, Scale = 1 },
        new() { Pid = 0x18B4, Name = "ROG Strix Carry", Kind = KKind.Mouse, ReportId = 0, Iface = 1, Col = null, Offset = 7, Scale = 25 },
        new() { Pid = 0x1949, Name = "ROG Strix Impact II Wireless", Kind = KKind.Mouse, ReportId = 0, Iface = 0, Col = null, Offset = 5, Scale = 25 },
        new() { Pid = 0x1947, Name = "ROG Strix Impact II Wireless", Kind = KKind.Mouse, ReportId = 0, Iface = 0, Col = null, Offset = 5, Scale = 25 },
        new() { Pid = 0x1AD7, Name = "ROG Strix Impact III Wireless", Kind = KKind.Mouse, ReportId = 3, Iface = 2, Col = "col03", Offset = 5, Scale = 1 },
        // TUF / TX 鼠标：
        // 同一 00 12 07 读接口 0，档位即百分比，未在本机验证。
        new() { Pid = 0x19F4, Name = "TUF Gaming M4 Wireless", Kind = KKind.Mouse, ReportId = 0, Iface = 0, Col = null, Offset = 5, Scale = 1 },
        new() { Pid = 0x1A8D, Name = "TX Gaming Mouse", Kind = KKind.Mouse, ReportId = 0, Iface = 0, Col = null, Offset = 5, Scale = 1 },
        new() { Pid = 0x1AF5, Name = "TX Gaming Mouse Mini", Kind = KKind.Mouse, ReportId = 0, Iface = 0, Col = null, Offset = 5, Scale = 1 },
        new() { Pid = 0x1AF3, Name = "TX Gaming Mouse Mini", Kind = KKind.Mouse, ReportId = 0, Iface = 0, Col = null, Offset = 5, Scale = 1 },
        new() { Pid = 0x1C57, Name = "TUF Gaming Mini Miku Edition", Kind = KKind.Mouse, ReportId = 0, Iface = 0, Col = null, Offset = 5, Scale = 1 },
        new() { Pid = 0x1C56, Name = "TUF Gaming Mini Miku Edition", Kind = KKind.Mouse, ReportId = 0, Iface = 0, Col = null, Offset = 5, Scale = 1 },
    };

    private sealed class HeadsetModel
    {
        public ushort Pid;
        public string Name = "";
        public ushort KeyPid;  // 结果挂在哪个 pid 条目下
        public bool Cable;
    }

    private static readonly HeadsetModel[] kHeadsets =
    {
        new() { Pid = 0x1B82, Name = "ROG Pelta", KeyPid = 0x1B84, Cable = true },
        new() { Pid = 0x1B84, Name = "ROG Pelta", KeyPid = 0x1B84, Cable = false },
        new() { Pid = 0x1AFA, Name = "ROG Delta II", KeyPid = 0x1AFA, Cable = false },
    };

    private enum Reply { Ok, Asleep, None }

    // 接收器本轮已真正唤醒应答过的型号（跨轮询保留，对应 C++ static set）
    private static readonly HashSet<ushort> _AwakeModels = new();
    // Azoth 96 HE 本轮会话内是否真正醒过（对应 C++ static bool）
    private static bool _AzothAwake;

    private static bool PathHas(string path, string tag)
    {
        string p = path.ToLowerInvariant();
        return p.Contains(tag, StringComparison.Ordinal);
    }

    // 写 [rid][cmd][sub] 并等应答；500 ms 超时。
    private static Reply Query(HidDev d, byte rid, byte cmd, byte sub, ref byte[]? reply)
    {
        d.Flush();
        if (!d.Write(new[] { rid, cmd, sub })) return Reply.None;
        long end = Environment.TickCount64 + 500;
        for (;;)
        {
            long left = end - Environment.TickCount64;
            if (left <= 0) return Reply.None;
            var r0 = d.Read((int)left);
            if (r0 == null || r0.Length < 11) return Reply.None;
            var r = r0;
            if (rid == 0)
            {
                // 补回报告号占位字节，使偏移与 C++ 一致
                var restored = new byte[r.Length + 1];
                restored[0] = 0x00;
                Array.Copy(r, 0, restored, 1, r.Length);
                r = restored;
            }
            if (r.Length < 12) continue;
            if (r[1] == 0xFF && r[2] == 0xAA) return Reply.Asleep;
            if (r[1] == cmd && r[2] == sub) { reply = r; return Reply.Ok; }
        }
    }

    // 通过已打开的集合读一台型号；未应答返回 false。
    private static bool ReadModel(HidDev d, Model m, DeviceStatus s)
    {
        byte[]? r = null;
        Reply res = Query(d, m.ReportId, 0x12, m.Kind == KKind.Keyboard ? (byte)0x01 : (byte)0x07, ref r);
        if (res == Reply.None) return false;
        s.Key = "rog:" + BatteryUtil.Hex4(m.Pid) + (m.Kind == KKind.Keyboard ? ":kb" : ":ms");
        s.Name = m.Name;
        s.Kind = m.Kind == KKind.Keyboard ? DeviceKind.Keyboard : DeviceKind.Mouse;
        s.Via = m.ReportId != 0 ? "ROG Omni Receiver" : "2.4 GHz receiver / USB";
        if (res == Reply.Asleep)
        {
            s.Asleep = true;
        }
        else if (m.Kind == KKind.Keyboard)
        {
            if (r![m.Offset] <= 100) s.Percent = r[m.Offset];
            s.Charging = r[9] == 1;
        }
        else
        {
            int v = r![m.Offset] * m.Scale;
            if (v > 0 && v <= 100) s.Percent = v;
            else s.Asleep = true;  // 0 表示未上报，不是空电
            s.Charging = r[10] != 0;
        }
        return true;
    }

    private static void AddOnce(PollContext ctx, List<string> seen, DeviceStatus s)
    {
        foreach (string n in seen)
            if (n == s.Name) return;
        seen.Add(s.Name);
        if (string.IsNullOrEmpty(s.Driver)) s.Driver = ctx.CurrentDriver;
        ctx.Out.Add(s);
    }

    // ROG Omni Receiver（0B05:1ACE）：先问它配对了哪些设备（col01 上 [01 A0 00]，产品 pid 从字节 5 起
    // 每 4 字节一个槽位），再在接收器各自的通道上读每一台设备。
    private static void PollOmni(PollContext ctx, List<string> seen)
    {
        if (ctx.IsClaimed(0x0B05, 0x1ACE)) return;

        // 仅靠容器 ID 可能被无关 USB 设备共享；这里用 Windows HID 路径里的设备实例（去掉集合后缀）
        // 区分物理接收器，即使 VID/PID 相同。
        static string ReceiverKey(string path)
        {
            string p = path.ToLowerInvariant();
            const string prefix = @"\\?\hid#vid_0b05&pid_1ace&mi_02&col";
            if (!p.StartsWith(prefix, StringComparison.Ordinal)) return "";
            int first = p.IndexOf('#', prefix.Length);
            if (first != prefix.Length + 2) return "";
            int last = p.IndexOf('#', first + 1);
            if (last < 0 || last == first + 1) return "";
            string instance = p.Substring(first + 1, last - first - 1);
            int suffix = instance.LastIndexOf('&');
            if (suffix >= 0 && instance.Length - suffix == 5)
            {
                bool hexOnly = true;
                for (int i = suffix + 1; i < instance.Length; i++)
                {
                    char ch = instance[i];
                    if (ch is not ('0' or '1' or '2' or '3' or '4' or '5' or '6' or '7' or '8' or '9'
                        or 'a' or 'b' or 'c' or 'd' or 'e' or 'f')) { hexOnly = false; break; }
                }
                if (hexOnly) instance = instance.Substring(0, suffix);
            }
            return instance;
        }

        var colls = ctx.Find(0x0B05, 0x1ACE, c =>
            c.Iface == 2 && c.OutLen >= 12 &&
            (PathHas(c.Path, "col01") || PathHas(c.Path, "col02") || PathHas(c.Path, "col03")));
        var receivers = new Dictionary<string, List<HidCollection>>();
        foreach (HidCollection c in colls)
        {
            string key = ReceiverKey(c.Path);
            if (key.Length == 0) continue;
            if (!receivers.TryGetValue(key, out var group))
            {
                group = new List<HidCollection>();
                receivers[key] = group;
            }
            group.Add(c);
        }

        bool queried = false;
        foreach (var entry in receivers)
        {
            var group = entry.Value;
            byte[]? r = null;
            bool paired = false;
            foreach (HidCollection c in group)
            {
                if (!PathHas(c.Path, "col01")) continue;
                using var d = HidDev.Open(c);
                if (d == null) continue;
                if (Query(d, 0x01, 0xA0, 0x00, ref r) == Reply.Ok) { paired = true; break; }
            }
            if (!paired) continue;
            queried = true;

            for (int at = 5; at + 1 < r!.Length; at += 4)
            {
                ushort pid = (ushort)(r[at] | (r[at + 1] << 8));
                if (pid == 0) break;
                foreach (Model m in kModels)
                {
                    if (m.Pid != pid || m.ReportId == 0) continue;
                    foreach (HidCollection c in group)
                    {
                        if (!PathHas(c.Path, m.Col!)) continue;
                        using var dev = HidDev.Open(c);
                        if (dev == null) continue;
                        var s = new DeviceStatus();
                        if (ReadModel(dev, m, s)) { AddOnce(ctx, seen, s); break; }
                    }
                    break;
                }
            }
        }
        // 所有物理接收器都尝试过后才认领这个共享产品。
        if (queried) ctx.Claim(0x0B05, 0x1ACE);
    }

    // ROG Azoth 96 HE（0B05:1C10）走 SpeedNova 8K 接收器（0B05:1AD0）。接收器自身 pid 是 Harpe II Ace
    // 鼠标通道，所以这里不认领该 pid。col02 集合上键盘查询 [02][12][01]：[6] 电量 %，[9] == 1 充电。
    // FF AA 表示键盘休眠，但接收器在未配对时也给同样应答，因此只有本轮会话内真正醒过才显示休眠（与接收器鼠标同规则）。
    private static void PollAzothDongle(PollContext ctx, List<string> seen)
    {
        var colls = ctx.Find(0x0B05, 0x1AD0, c => c.Iface == 2 && c.OutLen >= 12 && PathHas(c.Path, "col02"));
        // 存在多个 col02 实例：一个可能答休眠、另一个答电量，所以真实应答压过任何休眠应答。
        bool sawAsleep = false;
        foreach (HidCollection c in colls)
        {
            using var d = HidDev.Open(c);
            if (d == null) continue;
            byte[]? r = null;
            Reply res = Query(d, 0x02, 0x12, 0x01, ref r);
            if (res == Reply.Asleep) sawAsleep = true;
            if (res != Reply.Ok) continue;
            _AzothAwake = true;
            var s = new DeviceStatus
            {
                Key = "rog:1C10:kb",
                Name = "ROG Azoth 96 HE",
                Kind = DeviceKind.Keyboard,
                Via = "2.4 GHz receiver",
            };
            if (r![6] <= 100) s.Percent = r[6];
            s.Charging = r[9] == 1;
            AddOnce(ctx, seen, s);
            return;
        }
        if (sawAsleep && _AzothAwake)
        {
            var s = new DeviceStatus
            {
                Key = "rog:1C10:kb",
                Name = "ROG Azoth 96 HE",
                Kind = DeviceKind.Keyboard,
                Via = "2.4 GHz receiver",
                Asleep = true,
            };
            AddOnce(ctx, seen, s);
        }
    }

    // ROG Pelta（0B05:1B84）与 ROG Delta II（0B05:1AFA）耳机。接口 3 厂商集合 FF00:0001，报告号 CC，各 64 字节。
    //   CC 12 07 -> CC 12 07 00 00 [5] 睡眠分钟 [6] 电量 %（FE = 未知）[7] 低电告警 %
    //   CC 12 08 -> CC 12 08 00 00 [5] 1 = 充电
    // 休眠或关机的耳机在 [5..6] 或 [1..2] 答 FF AA。
    // Pelta 数据线（1B82）走同一协议（pelta-control），排在前面并与接收器条目共用，充电时只显示一次。
    private static Reply PeltaQuery(HidDev d, byte cmd, ref byte[]? reply)
    {
        d.Flush();
        // 耳机重连后第一条应答可能要 ~750 ms。
        long end = Environment.TickCount64 + 1200;
        var data = new[] { (byte)0xCC, (byte)0x12, cmd };
        int n = d.SetOutputAndRead(data, out byte[] r, 1200);
        if (n < 0 && d.Write(data))
        {
            long left = end - Environment.TickCount64;
            if (left > 0)
            {
                var rr = d.Read((int)left);
                if (rr != null) { r = rr; n = rr.Length; }
                else n = -1;
            }
        }
        while (n >= 8)
        {
            if (r[0] == 0xCC && r[1] == 0xFF && r[2] == 0xAA) return Reply.Asleep;
            if (r[0] == 0xCC && r[1] == 0x12)
            {
                if (r[5] == 0xFF && r[6] == 0xAA) return Reply.Asleep;
                if (r[2] == cmd) { reply = r; return Reply.Ok; }
            }
            long left = end - Environment.TickCount64;
            if (left <= 0) break;
            var rr = d.Read((int)left);
            if (rr == null) break;
            r = rr;
            n = rr.Length;
        }
        return Reply.None;
    }

    private static void PollPelta(PollContext ctx)
    {
        foreach (HeadsetModel hs in kHeadsets)
        {
            if (ctx.IsClaimed(0x0B05, hs.Pid)) continue;
            bool listed = false;
            foreach (var o in ctx.Out)
                if (o.Key == "rog:" + BatteryUtil.Hex4(hs.KeyPid) + ":hs") { listed = true; break; }
            if (listed) { ctx.Claim(0x0B05, hs.Pid); continue; }  // 已通过数据线读出

            var colls = ctx.Find(0x0B05, hs.Pid, c =>
                c.Iface == 3 && c.UsagePage == 0xFF00 && c.Usage == 0x0001 && c.InLen >= 8 && c.OutLen >= 8);
            foreach (HidCollection c in colls)
            {
                using var d = HidDev.Open(c);
                if (d == null) continue;
                byte[]? r = null;
                Reply res = PeltaQuery(d, 0x07, ref r);
                if (res == Reply.None) continue;
                var s = new DeviceStatus
                {
                    Key = "rog:" + BatteryUtil.Hex4(hs.KeyPid) + ":hs",
                    Name = hs.Name,
                    Kind = DeviceKind.Headset,
                    Via = hs.Cable ? "USB cable" : "2.4 GHz receiver",
                };
                if (res == Reply.Asleep)
                {
                    s.Asleep = true;
                }
                else
                {
                    if (r![6] <= 100) s.Percent = r[6];
                    else s.Asleep = true;  // FE = 档位尚未可知
                    byte[]? ch = null;
                    if (PeltaQuery(d, 0x08, ref ch) == Reply.Ok) s.Charging = ch![5] == 1;
                    if (hs.Cable) s.Charging = true;  // 插线即在供电
                }
                if (string.IsNullOrEmpty(s.Driver)) s.Driver = ctx.CurrentDriver;
                ctx.Out.Add(s);
                ctx.Claim(0x0B05, hs.Pid);
                break;
            }
        }
    }

    // ROG Cetra Open Wireless（0B05:1CAC）耳塞，走 SpeedNova USB-C 接收器。厂商集合与报告同 Pelta
    // （FF00:0001，接口 3，报告号 CC，64 字节），但电量在 sub 12 后面（该接收器上 sub 07 回无关数据）：
    //   CC 12 12 -> CC 12 12 00 00 [5] 左 % [6] 右 % [7] 充电盒 %
    // 已对照 Armoury Crate 真机验证（L 99 / R 99 / 盒 86）；只放左耳塞时 [5] 由 99 升到 100。盒电量是上次上报值
    // （Armoury Crate 注明非实时）。档位 0 视为未上报。两只耳塞都在合上的盒里时接收器答 FF AA，显示为休眠。
    private static void PollCetraOpen(PollContext ctx)
    {
        const ushort pid = 0x1CAC;
        if (ctx.IsClaimed(0x0B05, pid)) return;
        var colls = ctx.Find(0x0B05, pid, c =>
            c.Iface == 3 && c.UsagePage == 0xFF00 && c.Usage == 0x0001 && c.InLen >= 8 && c.OutLen >= 8);
        foreach (HidCollection c in colls)
        {
            using var d = HidDev.Open(c);
            if (d == null) continue;
            byte[]? r = null;
            Reply res = PeltaQuery(d, 0x12, ref r);
            if (res == Reply.None) continue;
            var s = new DeviceStatus
            {
                Key = "rog:" + BatteryUtil.Hex4(pid) + ":hs",
                Name = "ROG Cetra Open Wireless",
                Kind = DeviceKind.Headset,
                Via = "2.4 GHz receiver",
            };
            int Level(int at) => r!.Length > at && r[at] > 0 && r[at] <= 100 ? (int)r[at] : -1;
            int left = res == Reply.Ok ? Level(5) : -1;
            int right = res == Reply.Ok ? Level(6) : -1;
            int box = res == Reply.Ok ? Level(7) : -1;
            if (left < 0 && right < 0)
            {
                s.Asleep = true;
            }
            else
            {
                s.Percent = left < 0 ? right : right < 0 ? left : Math.Min(left, right);
                var detail = "";
                void Part(string label, int v)
                {
                    if (v < 0) return;
                    if (detail.Length > 0) detail += ", ";
                    detail += label + v + "%";
                }
                Part("L ", left);
                Part("R ", right);
                Part("case ", box);
                s.Detail = detail;
            }
            if (string.IsNullOrEmpty(s.Driver)) s.Driver = ctx.CurrentDriver;
            ctx.Out.Add(s);
            ctx.Claim(0x0B05, pid);
            break;
        }
    }

    public static void Poll(PollContext ctx)
    {
        var seen = new List<string>();  // 每个设备名一条（充电时有线与接收器同时在）
        PollPelta(ctx);
        PollCetraOpen(ctx);
        PollOmni(ctx, seen);
        PollAzothDongle(ctx, seen);

        foreach (Model m in kModels)
        {
            if (ctx.IsClaimed(0x0B05, m.Pid)) continue;
            var colls = ctx.Find(0x0B05, m.Pid, c =>
            {
                if (c.OutLen < 12 || c.UsagePage < 0xFF00) return false;
                if (m.Iface >= 0 && c.Iface != m.Iface) return false;
                return m.Col == null || PathHas(c.Path, m.Col);
            });
            foreach (HidCollection c in colls)
            {
                using var d = HidDev.Open(c);
                if (d == null) continue;
                var s = new DeviceStatus();
                if (!ReadModel(d, m, s)) continue;
                // 接收器通道（如 SpeedNova 8K 接收器 1AD0）在未配对时也答“休眠”，所以型号只有真正应答过才在那里显示（issue #140）。
                if (m.ReportId != 0 && s.Asleep && !_AwakeModels.Contains(m.Pid)) continue;
                if (m.ReportId != 0 && !s.Asleep) _AwakeModels.Add(m.Pid);
                AddOnce(ctx, seen, s);
                ctx.Claim(0x0B05, m.Pid);
                break;
            }
        }
    }
}
