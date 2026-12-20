namespace ClearLens.Services.Battery;

// Razer 无线鼠标 / 键盘 / 接收器（VID 1532）。90 字节特征报告（报告号 0）：
//   [0] 状态 [1] 事务号 [2..3] 剩余包 [4] 协议类型 [5] 数据长度
//   [6] 命令类 [7] 命令号 [8..87] 参数 [88] CRC（2..87 异或） [89] 保留
// 电量：类 07 号 80 -> args[1] = 0..255；充电：类 07 号 84 -> args[1] = 1。
// 应答状态：01 忙，02 成功，03 失败，04 超时，05 不支持。
// 协议出处：公开资料）。
public static partial class Driver_Razer
{
    private const ushort kVid = 0x1532;

    // 公开资料 razerkbd_driver.c 中键盘电量/充电状态读取使用的事务号。
    private static byte KeyboardBatteryTid(ushort pid)
    {
        switch (pid)
        {
            case 0x025C: case 0x0271: case 0x0290: case 0x0296:
            case 0x02BA: case 0x02C9: case 0x02D2: case 0x02D5: return 0x9F;  // 无线键盘
            case 0x0258: case 0x0292: case 0x0298: case 0x02B9:
            case 0x02CD: case 0x02D4: case 0x02D7: return 0x1F;  // 有线键盘 / Joro
            case 0x025A: return 0x3F;  // BlackWidow V3 Pro 有线
            default: return 0;
        }
    }

    private enum Rz { Ok, Offline, Unsupported, NoReply }

    private static Rz Command(HidDev d, byte tid, byte cls, byte id, byte size, List<byte> args, byte firstArg = 0)
    {
        byte[] rep = new byte[91];  // [0] = 报告号 0，其后是 90 字节报告
        byte[] r = rep;
        r[1] = tid;
        r[5] = size;
        r[6] = cls;
        r[7] = id;
        r[8] = firstArg;
        byte crc = 0;
        for (int i = 2; i < 88; i++) crc ^= r[i];
        r[88] = crc;

        bool send = true;
        Rz res = Rz.NoReply;
        bool slotQuery = cls == 0x00 && id == 0xBF;
        int attempts = slotQuery ? 4 : 8;
        for (int attempt = 0; attempt < attempts; attempt++)
        {
            if (send && !d.SetFeature(rep)) return Rz.NoReply;
            // 槽位表属于接收器本地；等待过久会让 Synapse 顶替应答。
            Thread.Sleep((slotQuery || KeyboardBatteryTid(d.Collection!.Pid) != 0) ? 5 : (attempt == 0 ? 15 : 40));
            send = true;
            res = Rz.NoReply;
            var resp = d.GetFeature(0);
            if (resp == null || resp.Length < 91) continue;
            byte[] a = resp;
            byte replyCrc = 0;
            for (int i = 2; i < 88; i++) replyCrc ^= a[i];
            // Synapse 共享特征报告信箱；应答不符需要重新请求。
            if (a[1] != tid || a[2] != 0 || a[3] != 0 || a[4] != 0 || a[5] != size ||
                a[6] != cls || a[7] != id || a[88] != replyCrc) continue;
            if (a[0] == 0x01) { send = false; continue; }  // 忙：等本次请求完成
            if (a[0] == 0x02)
            {
                args.Clear();
                for (int i = 8; i < 88; i++) args.Add(a[i]);
                return Rz.Ok;
            }
            if (a[0] == 0x04) { res = Rz.Offline; continue; }  // 接收器瞬时超时，重试
            if (a[0] == 0x05 || a[0] == 0x03) return Rz.Unsupported;
        }
        return res;
    }

    private static string CleanName(string n)
    {
        string[] suffixes = { " Dongle", " (Wired)", " (Wireless)", " Wireless Receiver", " Receiver", " HyperSpeed Dongle" };
        foreach (string suffix in suffixes)
        {
            int l = suffix.Length;
            if (n.Length > l && n[^l..] == suffix) n = n[..^l];
        }
        if (n.Length == 0) n = "Razer device";
        return n;
    }

    // 精确的键盘/小键盘/笔记本与鼠标/接收器 PID（取自 公开资料，不做 PID 段猜测）。
    // https://公开资料
    // https://公开资料
    private static readonly ushort[] kKeyboardPids =
    {
        0x010D, 0x010E, 0x010F, 0x0111, 0x0113, 0x0118, 0x011A, 0x011B, 0x011C, 0x0201,
        0x0202, 0x0203, 0x0204, 0x0205, 0x0207, 0x0208, 0x0209, 0x020F, 0x0210, 0x0211,
        0x0214, 0x0216, 0x0217, 0x021A, 0x021E, 0x021F, 0x0220, 0x0221, 0x0224, 0x0225,
        0x0226, 0x0227, 0x0228, 0x022A, 0x022B, 0x022C, 0x022D, 0x022F, 0x0232, 0x0233,
        0x0234, 0x0235, 0x0237, 0x0239, 0x023A, 0x023B, 0x023F, 0x0240, 0x0241, 0x0243,
        0x0244, 0x0245, 0x0246, 0x024A, 0x024B, 0x024C, 0x024D, 0x024E, 0x0252, 0x0253,
        0x0255, 0x0256, 0x0257, 0x0258, 0x0259, 0x025A, 0x025C, 0x025D, 0x025E, 0x0266,
        0x0268, 0x0269, 0x026A, 0x026B, 0x026C, 0x026D, 0x026E, 0x026F, 0x0270, 0x0271,
        0x0276, 0x0279, 0x027A, 0x0282, 0x0287, 0x028A, 0x028B, 0x028C, 0x028D, 0x028F,
        0x0290, 0x0292, 0x0293, 0x0294, 0x0295, 0x0296, 0x0298, 0x029D, 0x029E, 0x029F,
        0x02A0, 0x02A1, 0x02A2, 0x02A3, 0x02A5, 0x02A6, 0x02A7, 0x02B0, 0x02B6, 0x02B8,
        0x02B9, 0x02BA, 0x02C5, 0x02C6, 0x02C7, 0x02C9, 0x02CD,
        0x02CF, 0x02D2, 0x02D4, 0x02D5, 0x02D7, 0x02E0, 0x02E1, 0x02EA, 0x0A24,
    };

    private static readonly ushort[] kMousePids =
    {
        0x0013, 0x0015, 0x0016, 0x001F, 0x0020, 0x0024, 0x0025, 0x0029, 0x002E, 0x002F,
        0x0032, 0x0034, 0x0036, 0x0037, 0x0038, 0x0039, 0x003E, 0x003F, 0x0040, 0x0041,
        0x0042, 0x0043, 0x0044, 0x0045, 0x0046, 0x0048, 0x004C, 0x004F, 0x0050, 0x0053,
        0x0054, 0x0059, 0x005A, 0x005B, 0x005C, 0x005E, 0x005F, 0x0060, 0x0062, 0x0064,
        0x0065, 0x0067, 0x006A, 0x006B, 0x006C, 0x006E, 0x006F, 0x0070, 0x0071, 0x0072,
        0x0073, 0x0077, 0x0078, 0x007A, 0x007B, 0x007C, 0x007D, 0x0080, 0x0083, 0x0084,
        0x0085, 0x0086, 0x0088, 0x008A, 0x008C, 0x008D, 0x008F, 0x0090, 0x0091, 0x0094,
        0x0095, 0x0096, 0x0098, 0x0099, 0x009A, 0x009C, 0x009E, 0x009F, 0x00A1, 0x00A3,
        0x00A5, 0x00A6, 0x00A7, 0x00A8, 0x00AA, 0x00AB, 0x00AF, 0x00B0, 0x00B2, 0x00B3,
        0x00B4, 0x00B6, 0x00B7, 0x00B8, 0x00B9, 0x00BE, 0x00BF, 0x00C0, 0x00C1, 0x00C2,
        0x00C3, 0x00C4, 0x00C5, 0x00C7, 0x00C8, 0x00CB, 0x00CC, 0x00CD, 0x00D0, 0x00D1,
        0x00D3, 0x00D4, 0x00D6, 0x00D7, 0x00DA, 0x00DB, 0x00DE, 0x00DF, 0x00E0, 0x00E5,
        0x00E6,
    };

    private static DeviceKind Kind(List<HidCollection> colls, ushort vid, ushort pid)
    {
        // 键盘和鼠标都可能为宏/按键同时暴露键盘与鼠标集合。
        if (vid == kVid)
        {
            foreach (ushort p in kKeyboardPids) if (p == pid) return DeviceKind.Keyboard;
            foreach (ushort p in kMousePids) if (p == pid) return DeviceKind.Mouse;
        }
        return BatteryUtil.KindFromCollections(colls, vid, pid);
    }

    private sealed class ReceiverSlot
    {
        public ushort Pid;
        public byte Tid;
        public bool Active;
    }

    private static bool ReadReceiverSlots(HidDev d, ReceiverSlot[] slots)
    {
        // HyperSpeed 多设备槽位表（公开资料 issue #1892 抓取）。
        // 每条目为 [active, PID 高, PID 低]；鼠标用 1F，键盘用 9F。
        var args = new List<byte>();
        if (Command(d, 0x1F, 0x00, 0xBF, 0x31, args, 0x10) != Rz.Ok || args[0] != slots.Length) return false;
        if (args[1] > 1 || args[4] > 1) return false;
        slots[0] = new ReceiverSlot { Pid = (ushort)((args[2] << 8) | args[3]), Tid = 0x1F, Active = args[1] == 1 };
        slots[1] = new ReceiverSlot { Pid = (ushort)((args[5] << 8) | args[6]), Tid = 0x9F, Active = args[4] == 1 };
        // 空槽位回落到普通单设备路径。
        return slots[0].Pid != 0 && slots[0].Pid != 0xFFFF &&
               slots[1].Pid != 0 && slots[1].Pid != 0xFFFF &&
               slots[0].Pid != slots[1].Pid;
    }

    private static string SlotName(PollContext ctx, ushort pid, DeviceKind kind)
    {
        foreach (var c in ctx.Colls)
        {
            if (c.Vid != kVid || c.Pid != pid) continue;
            string name = BatteryUtil.HidProduct(c);
            if (name.Length > 0) return CleanName(name);
        }
        // 共享接收器上的子设备自身没有 USB 产品字符串。
        switch (pid)
        {
            case 0x00A8: return "Razer Naga V2 Pro";
            case 0x00DF: return "Razer Viper V3 Pro SE";
            case 0x0296: return "Razer DeathStalker V2 Pro Tenkeyless";
            case 0x02D5: return "Razer BlackWidow V4 Tenkeyless HyperSpeed";
        }
        return (kind == DeviceKind.Mouse ? "Razer Mouse (" : "Razer Keyboard (") + BatteryUtil.Hex4(pid) + ")";
    }

    private static void SetBatteryReading(DeviceStatus s, HidDev d, byte tid, Rz res, List<byte> args)
    {
        s.Connected = res == Rz.Ok;
        if (!s.Connected) return;
        s.Percent = BatteryUtil.Clamp100((args[1] * 100 + 127) / 255);
        var ch = new List<byte>();
        if (Command(d, tid, 0x07, 0x84, 0x02, ch) == Rz.Ok) s.Charging = ch[1] == 1;
    }

    private sealed class LastReading
    {
        public string Path = "";
        public DeviceStatus Status = new();
    }

    private static readonly Dictionary<ushort, LastReading> lastGood = new();

    private static void PollMiceKeyboards(PollContext ctx)
    {
        // 已拔出的接收器与“背后休眠的鼠标”要区分开。
        foreach (var kv in lastGood.Where(kv => ctx.Colls.All(c => c.Path != kv.Value.Path)).ToList())
        {
            DeviceStatus gone = kv.Value.Status;
            gone.Connected = false;
            gone.Percent = -1;
            gone.Charging = false;
            ctx.Out.Add(gone);
            lastGood.Remove(kv.Key);
        }

        int firstRazer = ctx.Out.Count;
        void AddReading(DeviceStatus s, ushort vid, ushort pid)
        {
            // 同一设备可能通过线缆、自己的接收器或共享接收器应答。
            DeviceStatus? existing = null;
            for (int i = firstRazer; i < ctx.Out.Count; i++)
            {
                var o = ctx.Out[i];
                if (o.Key == s.Key || o.Name == s.Name) { existing = o; break; }
            }
            if (existing == null)
            {
                ctx.Add(s, vid, pid);
            }
            else
            {
                ctx.Claim(vid, pid);
                if (s.Percent >= 0 && existing.Percent < 0)  // 实时读数胜过休眠读数
                {
                    existing.Connected = true;
                    existing.Percent = s.Percent;
                    existing.Asleep = false;
                }
                existing.Charging |= s.Charging;
            }
        }

        foreach (var (vid, pid) in ctx.Products(kVid))
        {
            DeviceKind kind = Kind(ctx.Colls, vid, pid);
            foreach (var c in ctx.Find(vid, pid, c => c.FeatLen == 91))
            {
                using var d = HidDev.OpenFeatureOnly(c);
                if (d == null) continue;
                var args = new List<byte>();
                var slots = new ReceiverSlot[2];
                if ((kind == DeviceKind.Mouse || kind == DeviceKind.Keyboard) && ReadReceiverSlots(d, slots))
                {
                    foreach (var slot in slots)
                    {
                        DeviceKind slotKind = slot.Tid == 0x1F ? DeviceKind.Mouse : DeviceKind.Keyboard;
                        Rz slotRes = slot.Active ? Command(d, slot.Tid, 0x07, 0x80, 0x02, args) : Rz.Offline;
                        if (slotRes != Rz.Ok && slotRes != Rz.Offline) continue;
                        var s = new DeviceStatus
                        {
                            Key = "razer:" + BatteryUtil.Hex4(slot.Pid),
                            Kind = slotKind,
                            Name = SlotName(ctx, slot.Pid, slotKind),
                            Via = "Razer receiver",
                            GraceSec = 120,
                        };
                        SetBatteryReading(s, d, slot.Tid, slotRes, args);
                        AddReading(s, vid, pid);
                    }
                    ctx.Claim(vid, pid);
                    break;
                }

                Rz res = Rz.NoReply;
                byte tid = 0;
                bool sawOffline = false;
                byte keyboardTid = KeyboardBatteryTid(pid);
                byte[] tids = keyboardTid != 0
                    ? new[] { keyboardTid }
                    : new[] { (byte)0x1F, (byte)0x3F, (byte)0xFF, (byte)0x08, (byte)0x9F };
                foreach (byte t in tids)
                {
                    Rz r = Command(d, t, 0x07, 0x80, 0x02, args);
                    if (r == Rz.Ok) { res = r; tid = t; break; }
                    sawOffline |= r == Rz.Offline;  // 也可能是事务号不对：继续试
                }
                if (res != Rz.Ok && sawOffline) res = Rz.Offline;
                if (res != Rz.Ok && res != Rz.Offline) continue;

                var st = new DeviceStatus
                {
                    Key = "razer:" + BatteryUtil.Hex4(pid),
                    Name = CleanName(BatteryUtil.HidProduct(c)),
                    Kind = kind,
                    Via = "Razer receiver",
                    GraceSec = 120,
                };
                if (st.Kind == DeviceKind.Other) st.Kind = BatteryUtil.GuessKind(st.Name);
                // Viper V2 Pro 在线缆（00A5）与接收器（00A6，PR #1422）间 PID 会变：共用一个 key，
                // 历史、名称与位置在换线后保留。
                if (pid == 0x00A5 || pid == 0x00A6)
                {
                    st.Key = "razer:00A6";
                    if (pid == 0x00A5) st.Via = "USB cable";
                }
                SetBatteryReading(st, d, tid, res, args);
                if (res == Rz.Offline)
                {
                    // 接收器超时无法区分休眠与电源开关（PR #3787）。接收器仍插着时，
                    // 保留之前见过的鼠标置灰。
                    st.Asleep = st.Kind == DeviceKind.Mouse && lastGood.ContainsKey(pid);
                    st.Connected = st.Asleep;
                }
                else if (st.Kind == DeviceKind.Mouse)
                {
                    lastGood[pid] = new LastReading { Path = c.Path, Status = st };
                }
                AddReading(st, vid, pid);

                // 独占接收器上的鼠标是独立 USB 设备，在那里读取。只有该设备缺席时，
                // 才认为鼠标配对在本键盘接收器上。0x1F（老鼠标 0x3F）；两者都应答时 0x3F 别名 0x1F。
                bool SeparateMouse(ushort keyboardPid)
                {
                    foreach (var col in ctx.Colls)
                    {
                        if (col.Vid != kVid || col.Pid == keyboardPid) continue;
                        if (Kind(ctx.Colls, col.Vid, col.Pid) == DeviceKind.Mouse) return true;
                    }
                    return false;
                }

                if (keyboardTid == 0x9F && !SeparateMouse(pid))
                {
                    foreach (byte mt in new[] { (byte)0x1F, (byte)0x3F })
                    {
                        var margs = new List<byte>();
                        Rz mr = Command(d, mt, 0x07, 0x80, 0x02, margs);
                        if (mr == Rz.Offline || mr == Rz.NoReply) break;
                        if (mr != Rz.Ok || margs.Count < 2) continue;
                        var m = new DeviceStatus
                        {
                            Key = "razer:" + BatteryUtil.Hex4(pid) + (mt == 0x1F ? ":1F" : ":3F"),
                            Name = "Razer mouse",
                            Kind = DeviceKind.Mouse,
                            Via = "Razer receiver",
                            GraceSec = 120,
                            Percent = BatteryUtil.Clamp100((margs[1] * 100 + 127) / 255),
                        };
                        var ch = new List<byte>();
                        if (Command(d, mt, 0x07, 0x84, 0x02, ch) == Rz.Ok && ch.Count > 1) m.Charging = ch[1] == 1;
                        AddReading(m, vid, pid);
                        break;
                    }
                }
                break;
            }
        }
    }

    /// <summary>Razer 系列轮询入口：先 Barracuda Pro，再通用鼠标/键盘，再耳机系列，最后 Kraken V3 Pro。</summary>
    public static void Poll(PollContext ctx)
    {
        Driver_RazerBarracudaPro.Poll(ctx);
        PollMiceKeyboards(ctx);
        Driver_RazerHeadset.Poll(ctx);
        Driver_RazerKraken.Poll(ctx);
    }
}
