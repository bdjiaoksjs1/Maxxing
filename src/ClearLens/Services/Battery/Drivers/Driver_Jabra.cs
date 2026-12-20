namespace ClearLens.Services.Battery;

// Jabra 耳机驱动（GNP，Jabra GN Protocol），按设备协议实现。
// 耳机直接走 USB 线或挂在 Jabra Link 接收器后面。GNP 运行在厂商集合上：usage page FF00，
// usage 05（Link 390、Evolve3）或 01（Link 380、Evolve2），报告 05，64 字节。
//  * query: [05][dst][src 00][seq][40|len][class][op][payload]  len = 报告 id 之后的字节数
//  * reply: [05][dst 00][src][seq][C0|len][class][op][payload]   class FE = NAK，op = 原因
// 地址：08 = 直连 USB 线的耳机，01 = Link 接收器，04 = 接收器后面的耳机（来自 Jabra Direct 的 FWU/DeviceInfo.xml）。
// 接收器按 USB 产品名先问 04，其余先问 08；应答的地址按产品保留。
// 电量 = class 12 / op 02（STATUS__HS_BATTERY），应答负载 [flags][level]；
// flags bit 0 = 充电，bit 7 = 随后是分体左右耳（此时 level 为合并值）。
// 名称 = class 02 / op 00，应答负载 [n][n 字节 UTF-8]。
// 接收器后面的耳机关机时回 NAK（F3，对端离线），接收器本身仍在。
// 不枚举 DECT 基站：基站也在 08 以基站身份应答，耳机在 10。
// 来源：公开资料）、公开资料 的 GNP 驱动；
// 已在 Link 390（0B0E:2E51）+ Evolve3 75 及其 USB 线（0B0E:2548）上验证。

public static class Driver_Jabra
{
    private const ushort kJabra = 0x0B0E;
    private const byte kDongleHeadset = 0x04, kUsbHeadset = 0x08;
    private const byte kNakPeerOffline = 0xF3;

    // DECT 基站与接收器（Engage 65 / 75 含 SE、PRO 9xx、GO 6400、Link 400、NXT UC-7500、H40），
    // 来自 Jabra Direct 的 DeviceInfo.xml；已排序，供二分查找。
    private static readonly ushort[] kDectBases =
    {
        0x1000, 0x1016, 0x1017, 0x1018, 0x1021, 0x1022, 0x1023, 0x1037, 0x1038, 0x1039, 0x1041, 0x1042,
        0x1043, 0x1110, 0x1112, 0x1113, 0x1118, 0x111A, 0x111B, 0x111D, 0x111E, 0x111F, 0x1120, 0x1121,
        0x1122, 0x1123, 0x1124, 0x1126, 0x1131, 0x1132, 0x1133, 0x1134, 0x1135, 0x1136, 0x1140, 0x1141,
        0x1142, 0x1146, 0x1147, 0x1148, 0x114A, 0x114B, 0x114C, 0x114D, 0x114E, 0x114F, 0x1150, 0x1151,
        0xA700, 0xA701, 0xA702, 0xA703, 0xA704, 0xA705, 0xA706, 0xAE60, 0xAE62, 0xAE63,
    };

    private static bool IsDectBase(ushort pid) => Array.BinarySearch(kDectBases, pid) >= 0;

    private enum Reply { Ok, Nak, None }

    // 已知耳机地址（按产品保留）；地址在耳机应答后写入。
    private static readonly Dictionary<ushort, byte> _addresses = new();
    // 在此时间之前不再询问的产品：两个地址的电量查询都被 NAK 时永久跳过；完全不应答时跳过一阵。
    private static readonly Dictionary<ushort, long> _skipUntil = new();
    private const long kSilentRetryMs = 5 * 60 * 1000;
    // 耳机名称（按产品）：连接期间问一次（失败则缓存通用名）；耳机离线后遗忘，以便捡到新配对的耳机。
    private static readonly Dictionary<ushort, string> _names = new();

    private static byte _seq = 0x20;

    // Ok 时 payload 为应答负载；Nak 时为单字节原因。
    private static Reply Query(HidDev d, byte dst, byte cls, byte op, out byte[] payload, int timeoutMs)
    {
        byte s = _seq++;
        d.Flush();
        if (!d.Write(new byte[] { 0x05, dst, 0x00, s, 0x46, cls, op }, 300))
        {
            payload = Array.Empty<byte>();
            return Reply.None;
        }

        long end = Environment.TickCount64 + timeoutMs;
        while (end - Environment.TickCount64 > 0)
        {
            int left = (int)(end - Environment.TickCount64);
            byte[]? r = d.Read(left);
            if (r == null) { payload = Array.Empty<byte>(); return Reply.None; }
            if (r.Length < 7) continue;  // 无关短报告
            if (r[0] != 0x05 || r[1] != 0x00 || r[2] != dst || r[3] != s || (r[4] & 0xC0) != 0xC0) continue;
            if (r[5] == 0xFE)
            {
                payload = new[] { r[6] };
                return Reply.Nak;
            }
            int len = r[4] & 0x3F;  // 从 r[1] 起算
            if (r[5] != cls || r[6] != op || len < 6 || len + 1 > r.Length) continue;
            payload = r[7..(len + 1)];
            return Reply.Ok;
        }
        payload = Array.Empty<byte>();
        return Reply.None;
    }

    private static string HeadsetName(HidDev d, byte address)
    {
        if (Query(d, address, 0x02, 0x00, out var p, 400) != Reply.Ok ||
            p.Length == 0 || p[0] == 0 || p[0] + 1 > p.Length)
            return "";
        return System.Text.Encoding.UTF8.GetString(p, 1, p[0]);
    }

    public static void Poll(PollContext ctx)
    {
        long now = Environment.TickCount64;

        foreach (var (vid, pid) in ctx.Products(kJabra))
        {
            if (IsDectBase(pid)) continue;
            if (_skipUntil.TryGetValue(pid, out long skip) && now < skip) continue;

            var colls = ctx.Find(vid, pid, c =>
                c.UsagePage == 0xFF00 && (c.Usage == 0x05 || c.Usage == 0x01) && c.OutLen >= 64 && c.InLen >= 64);
            // 同时暴露两个集合的产品（USB 上的 Evolve3 75）在 05 上应答：稳定分区，05 在前。
            var ordered = colls.Where(c => c.Usage == 0x05)
                               .Concat(colls.Where(c => c.Usage != 0x05))
                               .ToList();

            // 跨所有集合判断：是否完整探测过但没找到、是否所有应答都是 NAK。接收器和已知地址永不跳过。
            bool reported = false, probed = false, skippable = true, allNak = true;

            foreach (var c in ordered)
            {
                using var d = HidDev.Open(c);
                if (d == null) continue;

                bool known = _addresses.TryGetValue(pid, out byte knownAddr);
                bool dongle = known ? knownAddr == kDongleHeadset
                                    : BatteryUtil.HidProduct(c).Contains("Link", StringComparison.Ordinal);

                List<byte> order;
                if (known) order = new List<byte> { knownAddr };
                else if (dongle) order = new List<byte> { kDongleHeadset, kUsbHeadset };
                else order = new List<byte> { kUsbHeadset, kDongleHeadset };

                byte[] p = Array.Empty<byte>();
                byte address = 0;
                bool offline = false;
                if (dongle || order.Count == 1) skippable = false;

                foreach (byte a in order)
                {
                    Reply rep = Query(d, a, 0x12, 0x02, out p, 700);
                    if (rep == Reply.Ok && p.Length >= 2)
                    {
                        address = a;
                        break;
                    }
                    // 接收器报告其耳机离线（F3）而非缺席；其余产品上任何其他 NAK 都表示该地址没有带电量的耳机。
                    if (rep == Reply.Nak && a == kDongleHeadset && (dongle || p[0] == kNakPeerOffline))
                    {
                        address = a;
                        offline = true;
                        break;
                    }
                    if (rep != Reply.Nak) allNak = false;
                }

                if (address == 0)
                {
                    _addresses.Remove(pid);
                    probed = true;
                    continue;
                }
                _addresses[pid] = address;

                var s = new DeviceStatus
                {
                    Key = "jabra:" + BatteryUtil.Hex4(pid),
                    Kind = DeviceKind.Headset,
                    Via = address == kDongleHeadset ? "Jabra Link dongle" : "USB cable",
                };

                if (!offline)
                {
                    s.Percent = p[1] <= 100 ? p[1] : -1;
                    s.Charging = (p[0] & 0x01) != 0;
                    if (!_names.ContainsKey(pid))
                    {
                        string n = HeadsetName(d, address);
                        _names[pid] = n.Length == 0 ? "Jabra headset" : n;
                    }
                    s.Name = _names[pid];
                }
                else
                {
                    s.Connected = false;  // 接收器在，耳机关机或超出范围
                    s.Name = _names.TryGetValue(pid, out string? n) ? n : "Jabra headset";
                    _names.Remove(pid);
                }

                ctx.Add(s, kJabra, pid);
                reported = true;
                break;
            }

            if (!reported && probed && skippable)
                _skipUntil[pid] = allNak ? long.MaxValue : now + kSilentRetryMs;
        }
    }
}
