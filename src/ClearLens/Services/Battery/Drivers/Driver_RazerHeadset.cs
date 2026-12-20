namespace ClearLens.Services.Battery;

// Razer BlackShark / Barracuda 耳机系列（各自厂商协议，不走 90 字节 Razer 特征报告）。
//
// BlackShark V3 / V3 Pro（1532:0576/0577 V3 Pro，0579/057A V3，0A4E/0A55 Xbox 版，接口 5）；
// V3 X 见下。64 字节输出报告 02: [02][00][60][00 00][00][size][00 00][dir][class][sub][argc][args]..
// [62] = 0..61 异或。GET 电量 = 类 21 -> 应答 args [level %][charging]。
// 耳机每隔几秒被查询就会掉 2.4G 链路，因此最多每 5 分钟问一次，期间复用上一次读数。
// 协议出处：公开资料 PR #2794（docs/v3_pro_protocol.md）与 公开资料。
//
// BlackShark V2 Pro (2020) 接收器 1532:0528、Barracuda X (2021) 接收器 1532:0536，
// 走同一 Avnera 电量查询：接口 3、FF00:0001 的 64 字节特征报告 FF。
//
// BlackShark V2 Pro (2023) HyperSpeed 接收器 1532:0555，厂商集合（FF00）。
// 64 字节输出报告 02，"PA" 封装：[02][80][8+len][00 00]['P']['A'][08][00][type][cmd][flag][len]。
//
// Barracuda X (2022) YS-Tech 接收器 1532:0550（054E 同协议真机验证），厂商集合 FF00:0001，报告号 02；
// 0552 为 Macronix 桥接，报告号 01，无 CRC 与 'O'/'F' 应答。
// 轮询间隔由内联的 barracuda 限流器控制（耳机可能静音直到重新插拔）。
// 协议出处：公开资料
// 公开资料。
public static partial class Driver_Razer
{
    private sealed class Driver_RazerHeadset
    {
        private const long kMinIntervalMs = 5 * 60 * 1000;

        // ---- 限流闸 ----------------------------------------------
        private sealed class Gate
        {
            private const long kMinGapMs = 60 * 1000;             // 每分钟最多一轮查询
            private const long kSettleMs = 15 * 1000;             // 刚出现的接收器静置这么久
            private const long kBackoffBaseMs = 2 * 60 * 1000;    // 失败后退避 2,4,8,16,30 分钟
            private const long kBackoffMaxMs = 30 * 60 * 1000;

            private bool _seen, _queried;
            private long _notBefore, _lastQuery, _retryAt;
            private int _failures;

            // 每次看到接收器都调用；appRunning 为 false 表示应用首轮轮询，接收器应当已插了一阵，不必静置。
            public void Seen(long now, bool appRunning)
            {
                if (_seen) return;
                _seen = true;
                _notBefore = appRunning ? now + kSettleMs : now;
            }

            public bool MayQuery(long now) =>
                _seen && now >= _notBefore && now >= _retryAt && (!_queried || now - _lastQuery >= kMinGapMs);

            public bool BackingOff(long now) => _failures > 0 && now < _retryAt;

            public void Begin(long now)
            {
                _queried = true;
                _lastQuery = now;
            }

            public void Succeeded()
            {
                _failures = 0;
                _retryAt = 0;
            }

            public void Failed(long now)
            {
                int shift = Math.Min(_failures, 4);
                _failures++;
                _retryAt = now + Math.Min(kBackoffBaseMs << shift, kBackoffMaxMs);
            }
        }

        // ---- BlackShark V3 / V3 Pro 通用帧 ---------------------------------------------------------
        private static byte[] Packet(byte dir, byte cls)
        {
            byte[] b = new byte[64];
            b[0] = 0x02;
            b[2] = 0x60;
            b[6] = 0x04;  // 数据长度：dir、class、sub、argc
            b[9] = dir;
            b[10] = cls;
            byte crc = 0;
            for (int i = 0; i < 62; i++) crc ^= b[i];
            b[62] = crc;
            return b;
        }

        private static bool Get(HidDev d, byte cls, ref byte[] reply)
        {
            if (!d.Write(Packet(0x80, cls))) return false;
            long end = Environment.TickCount64 + 600;
            while (end - Environment.TickCount64 > 0)
            {
                int left = (int)(end - Environment.TickCount64);
                var r = d.Read(left);
                if (r == null || r.Length < 15) return false;
                reply = r;
                if (reply[0] == 0x02 && reply[2] == 0x60 && reply[10] == cls) return true;
            }
            return false;
        }

        private struct Cached
        {
            public long At;
            public DeviceStatus Status;
            public bool Valid;
        }

        private static readonly Dictionary<ushort, Cached> gCache = new();

        private static string Name(ushort pid)
        {
            if (pid == 0x0A4E || pid == 0x0A55) return "Razer BlackShark V3 Pro for Xbox";
            return (pid == 0x0576 || pid == 0x0577) ? "Razer BlackShark V3 Pro" : "Razer BlackShark V3";
        }

        // 每对中较低 id 是 USB 线缆，较高 id 是无线接收器（0579 线缆 / 057A 接收器）。
        private static bool Cable(ushort pid) => pid == 0x0576 || pid == 0x0579 || pid == 0x0A4E;

        // ---- BlackShark V2 HyperSpeed: MediaTek 厂商 HID（不是 V2 Pro PA 协议） ---------------------
        // 依据 justik13/razer-blackshark-v2-hyperspeed-webhid (MIT)。
        // 接收器 1532:0565，厂商集合 usage page FF14（回退 FF00），通常接口 3。
        // 报告: [02][00][60|seq][00 00 00][04][00][00][80][cmd][00][00]...[xor][00]。
        // 只发 GET 0x21（电量）与 GET 0x2A（充电），不修改任何设置。
        private static byte _hsSeq;

        private static byte NextHsSeq()
        {
            byte s = _hsSeq;
            _hsSeq = (byte)(_hsSeq + 1);
            return (byte)(0x60 | (s & 0x1F));
        }

        private static byte[] HsQueryFrame(byte cmd, byte seq)
        {
            byte[] b = new byte[64];
            b[0] = 0x02;  // 报告号，WebHID 负载里不含，Win32 Write 含
            b[2] = seq;
            b[6] = 0x04;  // GET 请求长度
            b[9] = 0x80;  // 从 RF 接收器路由到耳机
            b[10] = cmd;
            byte checksum = 0;
            for (int i = 0; i < 62; ++i) checksum ^= b[i];
            b[62] = checksum;
            return b;
        }

        // Win32 HID 层在 r[0] 返回报告号，因此这里相对 WebHID 负载偏移多一位。
        private static bool ParseHsReply(byte[] r, byte cmd, byte seq, ref int value, bool chroma = false)
        {
            if (r.Length < 64 || r[0] != 0x02 || r[2] != seq || r[10] != cmd || r[12] < 1) return false;
            byte checksum = 0;
            for (int i = 1; i < 62; ++i) checksum ^= r[i];
            if (checksum != r[62]) return false;
            // Chroma 用固定 0x60 事务号；校验整个应答头，拒绝陈旧事件、接收器应答与错误状态（耳机不在线）。
            if (chroma && (r[1] != 0x02 || r[3] != 0 || r[4] != 0 || r[5] != 0 ||
                           r[6] != 0x05 || r[7] != 0 || r[8] != 0x80 || r[9] != 0x80 ||
                           r[11] != 0x01 || r[12] != 0x01)) return false;
            value = r[13];
            return true;
        }

        private static int HsQuery(HidDev d, byte cmd, bool chroma = false)
        {
            byte seq = chroma ? (byte)0x60 : NextHsSeq();
            d.Flush();
            if (!d.Write(HsQueryFrame(cmd, seq))) return -1;
            long end = Environment.TickCount64 + 650;
            while (Environment.TickCount64 < end)
            {
                int remaining = (int)(end - Environment.TickCount64);
                var r = d.Read(remaining);
                if (r == null) break;
                int value = -1;
                if (ParseHsReply(r, cmd, seq, ref value, chroma)) return value;
            }
            return -1;
        }

        private static void PollBlackSharkV2HyperSpeed(PollContext ctx)
        {
            const ushort pid = 0x0565;  // 2.4G 接收器，不是有线 056E 变体
            if (ctx.IsClaimed(kRazerVid, pid)) return;
            var colls = ctx.Find(kRazerVid, pid, c =>
                (c.UsagePage == 0xFF14 || c.UsagePage == 0xFF00) &&
                c.Usage == 0x01 && c.OutLen >= 64 && c.InLen >= 64);
            // 优先选专用厂商控制接口，避免触碰音频/电话端点。
            foreach (var page in new[] { 0xFF14, 0xFF00 })
            {
                foreach (var c in colls)
                {
                    if (c.UsagePage != page) continue;
                    using var d = HidDev.Open(c);
                    if (d == null) continue;
                    int level = HsQuery(d, 0x21);
                    if (level < 0 || level > 100) continue;
                    int charging = HsQuery(d, 0x2A);
                    var s = new DeviceStatus
                    {
                        Key = "blackshark:" + BatteryUtil.Hex4(pid),
                        Name = "Razer BlackShark V2 HyperSpeed",
                        Kind = DeviceKind.Headset,
                        Via = "2.4 GHz receiver",
                        Percent = level,
                        Charging = charging > 0,
                    };
                    ctx.Add(s, kRazerVid, pid);
                    return;
                }
            }
        }

        // Barracuda X Chroma（1532:0574）：已验证 0x60 / GET 21, 2A 协议。
        // 设备抓取：tochtlani/synapseless PROTOCOL.md、itayavra/batterywatch#55。
        // 接收器在接口 3 暴露 FF14:0001。耳机关机时不应答。
        private static void PollBarracudaXChroma(PollContext ctx)
        {
            const ushort vid = 0x1532, pid = 0x0574;
            if (ctx.IsClaimed(vid, pid)) return;
            var colls = ctx.Find(vid, pid, c =>
                c.Iface == 3 && c.UsagePage == 0xFF14 && c.Usage == 0x0001 &&
                c.OutLen >= 64 && c.InLen >= 64);
            foreach (var c in colls)
            {
                using var d = HidDev.Open(c);
                if (d == null) continue;
                int level = HsQuery(d, 0x21, true);
                if (level < 0 || level > 100) continue;
                int charge = HsQuery(d, 0x2A, true);
                var s = new DeviceStatus
                {
                    Key = "barracuda:" + BatteryUtil.Hex4(pid),
                    Name = "Razer Barracuda X Chroma",
                    Kind = DeviceKind.Headset,
                    Via = "2.4 GHz receiver",
                    Percent = level,
                    Charging = charge == 1,
                };
                ctx.Add(s, vid, pid);
                return;
            }
        }

        private static void PollRazerAvneraHeadset(PollContext ctx, ushort pid, string name, string key, int iface = 3)
        {
            const ushort vid = 0x1532;
            const int reportLen = 64, maxReads = 5;
            byte[] reply = { 0xFF, 0x0F, 0x05, 0xFE, 0x12, 0x04, 0x1F, 0x08, 0x05 };
            byte[] stale = { 0xFF, 0x01, 0x00, 0xFE, 0x12, 0x04, 0x1F, 0x08, 0x05 };
            if (ctx.IsClaimed(vid, pid)) return;
            var colls = ctx.Find(vid, pid, c =>
                c.Iface == iface && c.UsagePage == 0xFF00 && c.Usage == 0x0001 && c.FeatLen == reportLen);
            foreach (var c in colls)
            {
                using var d = HidDev.OpenFeatureOnly(c);
                if (d == null) continue;
                if (!d.SetFeature(new byte[] { 0xFF, 0x0A, 0x00, 0xFD, 0x04, 0x12, 0xF1, 0x02, 0x05 })) continue;

                byte[] r = Array.Empty<byte>();
                for (int read = 0; read < maxReads; ++read)
                {
                    Thread.Sleep(100);  // Synapse 约等 100 ms 让接收器取耳机状态
                    var got = d.GetFeature(0xFF);
                    if (got == null || got.Length != reportLen) continue;
                    r = got;
                    bool fresh = true;
                    for (int i = 0; i < reply.Length; i++) if (r[i] != reply[i]) { fresh = false; break; }
                    // 给在途请求时间替换旧负载，再报离线。
                    bool offline = read == maxReads - 1;
                    if (offline)
                    {
                        for (int i = 0; i < stale.Length; i++) if (r[i] != stale[i]) { offline = false; break; }
                    }
                    if (!fresh && !offline) continue;

                    var s = new DeviceStatus
                    {
                        Key = key,
                        Name = name,
                        Kind = DeviceKind.Headset,
                        Via = "2.4 GHz receiver",
                        Millivolts = fresh ? (ushort)((r[12] << 8) | r[13]) : 0,
                    };
                    s.Connected = s.Millivolts != 0;
                    if (s.Connected)
                    {
                        s.Charging = r[11] == 0x09;
                        s.Full = r[11] == 0x06;  // 已充满（Nari 电源状态，HaloBattery / BrimDeck）
                        // BlackShark 接收器刚开始充电就可能跳到 80%，哪怕从 10% 起。
                        if (!s.Charging && r[14] <= 100) s.Percent = r[14];
                    }
                    ctx.Add(s, vid, pid);
                    return;
                }
            }
        }

        // ---- BlackShark V2 Pro (2023): "PA" 封装 ---------------------------------------------------
        private static byte[] PaFrame(byte totalLen, byte innerLen, byte type, byte cmd, byte flag)
        {
            byte[] b = new byte[64];
            b[0] = 0x02;
            b[1] = 0x80;
            b[2] = totalLen;
            b[5] = (byte)'P';
            b[6] = (byte)'A';
            b[7] = innerLen;
            b[9] = type;
            b[10] = cmd;
            b[11] = flag;
            return b;
        }

        private static bool PaRemote(HidDev d, bool on)
        {
            bool ok = d.Write(PaFrame(0x07, 0x0E, 0x02, 0xE1, on ? (byte)1 : (byte)0));
            Thread.Sleep(35);
            return ok;
        }

        // 查询一个值；耳机不应答时返回首负载字节 -1。
        private static int PaQuery(HidDev d, byte cmd)
        {
            d.Flush();
            PaRemote(d, true);  // 牺牲帧：唤醒打瞌睡的链路
            int value = -1;
            for (int attempt = 0; attempt < 3 && value < 0; attempt++)
            {
                PaRemote(d, true);
                if (!d.Write(PaFrame(0x08, 0x08, 0x03, cmd, 0))) break;
                long end = Environment.TickCount64 + 150;
                while (end - Environment.TickCount64 > 0)
                {
                    int left = (int)(end - Environment.TickCount64);
                    var r = d.Read(left);
                    if (r == null || r.Length < 16) break;
                    if (r[0] == 0x02 && r[12] == cmd && r[13] == 0x01 && r[14] >= 1) { value = r[15]; break; }
                }
            }
            PaRemote(d, false);
            return value;
        }

        // BlackShark V2 Pro for Xbox（接收器 0A49）在同一集合上走同一交换，
        // 如 BatteryTray (公开资料 RazerHeadsetProtocol.cs) 在该接收器读取；本机未验证。
        private static void PollBlackSharkV2Pro2023(PollContext ctx)
        {
            foreach (ushort pid in new[] { (ushort)0x0555, (ushort)0x0A49 })
            {
                if (ctx.IsClaimed(kRazerVid, pid)) continue;
                var colls = ctx.Find(kRazerVid, pid, c => c.UsagePage == 0xFF00 && c.OutLen >= 64 && c.InLen >= 16);
                foreach (var c in colls)
                {
                    using var d = HidDev.Open(c);
                    if (d == null) continue;
                    int level = PaQuery(d, 0x21);
                    if (level < 0 || level > 100) continue;
                    int charging = PaQuery(d, 0x2A);
                    var s = new DeviceStatus
                    {
                        Key = "blackshark:" + BatteryUtil.Hex4(pid),
                        Name = pid == 0x0A49 ? "Razer BlackShark V2 Pro (Xbox)" : "Razer BlackShark V2 Pro (2023)",
                        Kind = DeviceKind.Headset,
                        Via = "2.4 GHz receiver",
                        Percent = level,
                        Charging = charging > 0,
                    };
                    ctx.Add(s, kRazerVid, pid);
                    break;
                }
            }
        }

        // ---- Barracuda X (2022), YS-Tech 接收器 1532:0550 ------------------------------------------
        private static ushort Crc16Xmodem(byte[] data)
        {
            ushort crc = 0;
            foreach (byte b in data)
            {
                crc ^= (ushort)(b << 8);
                for (int i = 0; i < 8; i++) crc = (crc & 0x8000) != 0 ? (ushort)((crc << 1) ^ 0x1021) : (ushort)(crc << 1);
            }
            return crc;
        }

        private sealed class BarracudaLink
        {
            // macronix: 1532:0552 接收器，接受命令前要先切到应用模式。
            public bool Open(HidCollection c, bool macronix)
            {
                _macronix = macronix;
                _dev = HidDev.Open(c);
                if (_dev == null) return false;
                if (!_macronix) return true;
                _dev.Flush();
                if (!_dev.Write(new byte[] { 0x01, 0x40 })) return false;
                long end = Environment.TickCount64 + 500;
                for (;;)
                {
                    int left = (int)(end - Environment.TickCount64);
                    var r = _dev.Read(left);
                    if (left <= 0 || r == null || r.Length < 4) return false;
                    if (r[0] == 0x01 && r[1] == 0x40) return r[2] == 0x01 && r[3] == 0x01;
                }
            }

            // 发一条 Airoha 命令 [50 41][group][seq][body..]；序号保存在 _seq。
            public bool Command(byte group, params byte[] body)
            {
                _seq = (byte)(_seq % 127 + 1);
                byte[] payload = new byte[4 + body.Length];
                payload[0] = 0x50; payload[1] = 0x41; payload[2] = group; payload[3] = _seq;
                Array.Copy(body, 0, payload, 4, body.Length);

                if (_macronix)
                {
                    byte[] fMac = new byte[64];
                    fMac[0] = 0x01;
                    fMac[1] = 0x80;
                    fMac[2] = (byte)payload.Length;
                    Array.Copy(payload, 0, fMac, 3, payload.Length);
                    return _dev!.Write(fMac);
                }

                byte[] fYs = new byte[64];
                fYs[0] = 0x02;
                fYs[1] = 0x80;
                fYs[2] = (byte)payload.Length;
                Array.Copy(payload, 0, fYs, 5, payload.Length);
                ushort crc = Crc16Xmodem(fYs);
                fYs[3] = (byte)(crc & 0xFF);
                fYs[4] = (byte)(crc >> 8);
                for (int attempt = 0; attempt < 5; attempt++)
                {
                    if (attempt > 0) Thread.Sleep(50);
                    if (!_dev!.Write(fYs)) return false;
                    var status = _dev.GetInputReport(0x02);
                    if (status == null || status.Length < 2) return false;
                    if (status[1] == 'O') return true;
                    if (status[1] != 'F') return false;  // 既非“已取走”也非“忙”，桥接拒绝
                }
                return false;
            }

            // 等待第一条被 match 接受的应答帧；无关帧（事件、其它应答）跳过。
            public bool Await(Func<byte[], bool> match, int timeoutMs, out byte[] frame)
            {
                long end = Environment.TickCount64 + timeoutMs;
                for (;;)
                {
                    while (_stream.Count >= 2)
                    {
                        int start = IndexOfMagic();
                        _stream.RemoveRange(0, start);
                        if (_stream.Count < 10) break;
                        int len = 10 + (_stream[8] | (_stream[9] << 8));
                        if (_stream.Count < len) break;
                        frame = _stream.GetRange(0, len).ToArray();
                        _stream.RemoveRange(0, len);
                        if (match(frame)) return true;
                    }
                    int left = (int)(end - Environment.TickCount64);
                    var r = _dev!.Read(left);
                    if (left <= 0 || r == null || r.Length < 2) { frame = Array.Empty<byte>(); return false; }
                    if (_macronix)
                    {
                        if (r.Length >= 3 && r[0] == 0x01 && r[1] == 0x80 && r[2] + 3 <= r.Length)
                            _stream.AddRange(r[3..(3 + r[2])]);
                    }
                    else if (r[0] == 0x02 && r[1] + 2 <= r.Length)
                    {
                        _stream.AddRange(r[2..(2 + r[1])]);
                    }
                }
            }

            // 远程模式开/关。耳机确认（状态 0）时返回 true。
            public bool RemoteMode(bool on)
            {
                if (!Command(0x0E, 0x02, 0xE1, (byte)(on ? 1 : 0))) return false;
                if (on) _remoteSent = true;
                byte seq = _seq;
                return Await(r => r.Length >= 13 && r[10] == 0x0E && r[11] == (byte)(0x80 | seq), 800, out var f) && f[12] == 0;
            }

            // 客户数据 GET：首值字节，耳机不应答返回 -1。
            public int Get(byte cmd)
            {
                if (!Command(0x08, 0x03, cmd, 0x00, 0x00)) return -1;
                bool ok = Await(r => r.Length >= 13 && r[2] == 0x08 && r[10] == cmd && r[11] == 0x01, 1000, out var f);
                return (ok && f[12] >= 1 && f.Length >= 14) ? f[13] : -1;
            }

            // 远程模式开启已到达接收器，无论是否确认：必须再关掉。
            public bool RemoteSent() => _remoteSent;

            private static readonly byte[] kMagic = { 0x50, 0x49 };

            private int IndexOfMagic()
            {
                for (int i = 0; i + 1 < _stream.Count; i++)
                    if (_stream[i] == kMagic[0] && _stream[i + 1] == kMagic[1]) return i;
                return _stream.Count;
            }

            private HidDev? _dev;
            private readonly List<byte> _stream = new();
            private byte _seq;
            private bool _macronix, _remoteSent;
        }

        // 一轮查询。耳机不应答（关机、超范围、蓝牙模式）时返回 false。
        // 只要开远程模式的请求到达接收器，即使未确认也要再关掉：接收器留在转发给耳机的状态，
        // 正是“静音直到重新插拔”报告所指向的情况。
        private static bool QueryBarracudaX(HidCollection c, ushort pid, out DeviceStatus s)
        {
            var link = new BarracudaLink();
            if (!link.Open(c, pid == 0x0552)) { s = new DeviceStatus(); return false; }
            int level = -1, cable = -1;
            if (link.RemoteMode(true))
            {
                level = link.Get(0x21);
                if (level >= 0 && level <= 100) cable = link.Get(0x2A);
            }
            if (link.RemoteSent()) link.RemoteMode(false);
            if (level < 0 || level > 100) { s = new DeviceStatus(); return false; }

            s = new DeviceStatus
            {
                Key = "barracuda:" + BatteryUtil.Hex4(pid),
                Name = "Razer Barracuda X (2022)",
                Kind = DeviceKind.Headset,
                Via = "2.4 GHz receiver",
                Percent = level,
                Charging = cable == 1,
            };
            return true;
        }

        private sealed class Receiver
        {
            public Gate Gate = new();
            public DeviceStatus Last = new();
            public bool HaveLast;
        }

        // 接收器只要在场就 Claim，通用 HID 回退不再探测；只在 barracuda::Gate 允许时查询。
        // 轮次之间复用上一次读数；失败退避期间报为休眠，保留上次电量置灰。
        private static readonly Dictionary<string, Receiver> gReceivers = new();
        private static bool _polled;

        private static void PollBarracudaX(PollContext ctx)
        {
            bool appRunning = _polled;
            _polled = true;

            var paths = new List<string>();  // 本轮看到的每个接收器集合
            foreach (ushort pid in new[] { (ushort)0x054E, (ushort)0x0550, (ushort)0x0552 })
            {
                if (ctx.IsClaimed(kRazerVid, pid)) continue;
                bool present = false;
                foreach (var col in ctx.Colls) present |= col.Vid == kRazerVid && col.Pid == pid;
                if (!present) continue;
                ctx.Claim(kRazerVid, pid);
                ushort usage = pid == 0x0552 ? (ushort)0x0000 : (ushort)0x0001;
                var colls = ctx.Find(kRazerVid, pid, c =>
                    c.UsagePage == 0xFF00 && c.Usage == usage && c.OutLen >= 64 && c.InLen >= 64);
                if (colls.Count == 0) continue;

                var c = colls[0];
                paths.Add(c.Path);
                if (!gReceivers.TryGetValue(c.Path, out var rx)) { rx = new Receiver(); gReceivers[c.Path] = rx; }
                long now = Environment.TickCount64;
                rx.Gate.Seen(now, appRunning);

                void ReportLast(bool stale)
                {
                    if (!rx.HaveLast) return;
                    DeviceStatus s = rx.Last;
                    if (stale && s.Connected)
                    {
                        s.Asleep = true;
                        s.Percent = -1;
                    }
                    ctx.Add(s, kRazerVid, pid);
                }

                if (!rx.Gate.MayQuery(now))
                {
                    ReportLast(rx.Gate.BackingOff(now));
                    continue;
                }
                rx.Gate.Begin(now);
                if (QueryBarracudaX(c, pid, out var s))
                {
                    rx.Gate.Succeeded();
                    rx.Last = s;
                    rx.HaveLast = true;
                    ctx.Add(s, kRazerVid, pid);
                }
                else
                {
                    rx.Gate.Failed(now);
                    ReportLast(true);
                }
            }
            foreach (var key in gReceivers.Keys.ToList())
                if (!paths.Contains(key)) gReceivers.Remove(key);
        }

        // ---- BlackShark V3 X（1532:057D 接收器，057C 线缆）：接口 0 另一套协议 ---------------------
        // 64 字节特征报告 07: [07][status][txid][00 00 00][argc][class][cmd][args].. [62] = 3..60 异或。
        // 电量 = 类 07 命令 80 -> args[1] 为电量 %；命令 84 -> args[1] 为充电。
        // 状态 02 = 成功，01 = 忙；其余（如耳机关机）为失败。
        // 协议出处：公开资料 PR #2899，057D 接收器真机验证。
        private static byte _v3xTxid = 0x40;

        private static bool V3xGet(HidDev d, byte cmd, out byte value)
        {
            value = 0;
            for (int attempt = 0; attempt < 4; attempt++)
            {
                byte[] req = new byte[64];
                req[0] = 0x07;
                req[2] = ++_v3xTxid;
                req[6] = 0x02;
                req[7] = 0x07;
                req[8] = cmd;
                byte crc = 0;
                for (int i = 3; i <= 60; i++) crc ^= req[i];
                req[62] = crc;
                if (!d.SetFeature(req)) return false;
                Thread.Sleep(60);
                var r = d.GetFeature(0x07);
                if (r == null || r.Length < 63) continue;
                if (r[2] != _v3xTxid || r[7] != 0x07 || r[8] != cmd || r[6] < 2) continue;
                if (r[1] != 0x02 && r[1] != 0x01) return false;
                value = r[10];
                return true;
            }
            return false;
        }

        private static void PollBlackSharkV3X(PollContext ctx)
        {
            foreach (ushort pid in new[] { (ushort)0x057D, (ushort)0x057C })
            {
                if (ctx.IsClaimed(kRazerVid, pid)) continue;
                var colls = ctx.Find(kRazerVid, pid, c => c.Iface == 0 && c.FeatLen >= 64);
                if (colls.Count == 0) continue;
                gCache.TryGetValue(pid, out var cache);
                if (cache.Valid && Environment.TickCount64 - cache.At < kMinIntervalMs)
                {
                    ctx.Add(cache.Status, kRazerVid, pid);
                    continue;
                }
                using var d = HidDev.OpenFeatureOnly(colls[0]);
                if (d == null) continue;
                byte level = 0, charging = 0;
                if (!V3xGet(d, 0x80, out level) || level > 100) continue;
                V3xGet(d, 0x84, out charging);
                var s = new DeviceStatus
                {
                    Key = "blackshark:" + BatteryUtil.Hex4(pid),
                    Name = "Razer BlackShark V3 X",
                    Kind = DeviceKind.Headset,
                    Via = pid == 0x057D ? "2.4 GHz receiver" : "USB cable",
                    Percent = level,
                    Charging = charging == 1,
                };
                gCache[pid] = new Cached { At = Environment.TickCount64, Status = s, Valid = true };
                ctx.Add(s, kRazerVid, pid);
            }
        }

        private const ushort kRazerVid = 0x1532;

        public static void Poll(PollContext ctx)
        {
            PollBlackSharkV2HyperSpeed(ctx);
            PollBarracudaXChroma(ctx);
            PollBarracudaX(ctx);
            PollRazerAvneraHeadset(ctx, 0x0528, "Razer BlackShark V2 Pro (2020)", "blackshark:0528");
            PollRazerAvneraHeadset(ctx, 0x0536, "Razer Barracuda X (2021)", "barracuda:0536");
            // Razer Nari (051C)：接口 5 上同一状态请求，来自 Modzeleczek/RazerNariBatteryLevel 与
            // 公开资料 (Apache-2.0, RazerHeadsets.cs) 的 Synapse 抓取；电量为粗档位（100/80/50/30/10）。本机未验证。
            PollRazerAvneraHeadset(ctx, 0x051C, "Razer Nari", "razer:nari:051c", 5);
            PollBlackSharkV2Pro2023(ctx);
            PollBlackSharkV3X(ctx);

            foreach (ushort pid in new[]
            {
                (ushort)0x0576, (ushort)0x0577, (ushort)0x0579, (ushort)0x057A,
                (ushort)0x0A4E, (ushort)0x0A55
            })
            {
                if (ctx.IsClaimed(kRazerVid, pid)) continue;
                var colls = ctx.Find(kRazerVid, pid, c => c.Iface == 5 && c.OutLen >= 64 && c.InLen >= 15);
                if (colls.Count == 0) continue;
                gCache.TryGetValue(pid, out var cache);
                if (cache.Valid && Environment.TickCount64 - cache.At < kMinIntervalMs)
                {
                    ctx.Add(cache.Status, kRazerVid, pid);
                    continue;
                }
                using var d = HidDev.Open(colls[0]);
                if (d == null) continue;
                // 读取前耳机期望的握手（初始化、两条链路上的充电状态）。
                d.Write(Packet(0x00, 0x02));
                d.Write(Packet(0x00, 0x2A));
                d.Write(Packet(0x80, 0x2A));
                Thread.Sleep(250);
                d.Flush();
                byte[] r = Array.Empty<byte>();
                // 0xFF 表示接收器在，耳机关机或链路尚未起来。
                if (!Get(d, 0x21, ref r) || r.Length < 15 || r[13] > 100)
                {
                    var off = new DeviceStatus
                    {
                        Key = "blackshark:" + BatteryUtil.Hex4(pid),
                        Name = Name(pid),
                        Kind = DeviceKind.Headset,
                        Via = Cable(pid) ? "USB cable" : "2.4 GHz receiver",
                        Connected = false,
                    };
                    ctx.Add(off, kRazerVid, pid);
                    continue;
                }
                byte[] cableState = Array.Empty<byte>();
                bool cableCharging = Get(d, 0x2A, ref cableState) && cableState[13] == 1;
                var s = new DeviceStatus
                {
                    Key = "blackshark:" + BatteryUtil.Hex4(pid),
                    Name = Name(pid),
                    Kind = DeviceKind.Headset,
                    Via = Cable(pid) ? "USB cable" : "2.4 GHz receiver",
                    Percent = r[13],
                    Charging = r[14] != 0 || cableCharging,
                };
                gCache[pid] = new Cached { At = Environment.TickCount64, Status = s, Valid = true };
                ctx.Add(s, kRazerVid, pid);
            }
        }
    }
}
