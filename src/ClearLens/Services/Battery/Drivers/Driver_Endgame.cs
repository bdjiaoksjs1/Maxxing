using ClearLens.Services.Battery;

namespace ClearLens.Services.Battery;

// Endgame Gear 4K 无线鼠标（OP1w 4k v1/v2、XM2w 4k v1/v2）共用 4K 接收器 3367:1970。
// 协议出处：github.com/johanneszab/vole（re/PROTOCOL.md，OP1w 4k v1/v2 接收器固件 1.01 实测）与
// github.com/Janlhin/Endgame_Gear_Web_Configurator（src/session.ts、transport.ts）：
//   配置通道 = 厂商集合 FF01:0002，特性报告 A1（64 字节，无校验）：
//     [A1][cmd][target][载荷长度][00 ...]，载荷从字节 16 起。
//   SET_FEATURE 发请求，等 ~150 ms，GET_FEATURE 报告 A1。应答字节 1 为状态：
//     01 ok，03 busy（再读），08/11 鼠标休眠或出范围。
//   B4(电量)：应答[16]=百分比。本系列不解析充电标志。
//   0E(鼠标信息)：应答[16..17]=67 33(VID)，[18..19]=鼠标 PID，小端。
//   0F(探测)：命令失败后接收器保持静默直到 0F 打通，故仅在失败时发送（每轮都发会阻止鼠标休眠）。
// 只用这些读命令；写/重置/重配对命令从不发送。
// 另含 WE 老系列（XM2we / OP1we，3367:1961），走不同的 17 字节协议，见文件后半部分。

public static class Driver_Endgame
{
    // ---- 4K 系列 ----

    private const ushort kVid = 0x3367;
    private const ushort kDongle4K = 0x1970;

    private static string? MouseName(ushort pid) => pid switch
    {
        0x1972 => "Endgame Gear OP1w 4k",
        0x1984 => "Endgame Gear OP1w 4k v2",
        0x1968 => "Endgame Gear XM2w 4k",
        0x1982 => "Endgame Gear XM2w 4k v2",
        _ => null,
    };

    // 发一条命令并返回应答（out[0]=A1）。返回状态字节；I/O 错误返回 -1。
    private static int Command(HidDev d, byte cmd, byte target, out byte[] r)
    {
        byte[] req = new byte[64];
        req[0] = 0xA1;
        req[1] = cmd;
        req[2] = target;
        if (!d.SetFeature(req)) { r = Array.Empty<byte>(); return -1; }
        for (int attempt = 0; attempt < 3; ++attempt)
        {
            Thread.Sleep(150 + attempt * 100);
            var rep = d.GetFeature(0xA1);
            if (rep == null || rep.Length < 20 || rep[0] != 0xA1) { r = Array.Empty<byte>(); return -1; }
            if (rep[1] != 0x03) { r = rep; return rep[1]; } // 03 = busy，再读
        }
        r = Array.Empty<byte>();
        return 0x03;
    }

    // 按接收器路径记录型号名：鼠标只在唤醒时自报身份。
    private static readonly Dictionary<string, string> lastName = new();

    private static void PollEndgame(PollContext ctx)
    {
        if (ctx.IsClaimed(kVid, kDongle4K)) return;
        foreach (var c in ctx.Find(kVid, kDongle4K, c =>
            c.UsagePage == 0xFF01 && c.Usage == 0x0002 && c.FeatLen >= 64))
        {
            using var d = HidDev.OpenFeatureOnly(c);
            if (d == null) continue;
            int st = Command(d, 0xB4, 0x00, out var r);
            if (st != 0x01)
            {
                if (Command(d, 0x0F, 0x0F, out var p) != 0x01) Command(d, 0x0F, 0x01, out p);
                st = Command(d, 0xB4, 0x00, out r);
            }
            bool awake = st == 0x01 && r.Length >= 17 && r[16] <= 100;
            bool asleep = st == 0x08 || st == 0x11;
            if (!awake && !asleep) continue;

            var s = new DeviceStatus
            {
                Key = "endgame:" + BatteryUtil.Hex4(kDongle4K),
                Kind = DeviceKind.Mouse,
                Via = "2.4 GHz receiver",
                Asleep = asleep, // 08/11：鼠标休眠或关机，置灰并保留上次已知值
            };
            if (awake)
            {
                s.Percent = r[16];
                if (Command(d, 0x0E, 0x00, out var info) == 0x01 && info.Length >= 20 &&
                    info[16] == 0x67 && info[17] == 0x33)
                {
                    string? detected = MouseName((ushort)(info[18] | info[19] << 8));
                    if (detected != null) lastName[c.Path] = detected;
                }
            }
            s.Name = lastName.TryGetValue(c.Path, out var n) ? n : "Endgame Gear 4k wireless mouse";
            ctx.Add(s, kVid, kDongle4K);
            break;
        }
    }

    // ---- WE 老系列 XM2we（3367:1961） ----

    private const ushort kWeVid = 0x3367;
    private const ushort kWePid = 0x1961;
    private const byte kWeBattery = 0x04, kWeLink = 0x03;

    // 请求：FF02:0002 上 17 字节特性报告 08：[08][op][00 x14][校验]，17 字节之和 = 0x55。
    private static byte[] Frame(byte op)
    {
        byte[] d = new byte[17];
        d[0] = 0x08;
        d[1] = op;
        uint sum = 0;
        for (int i = 0; i < 16; i++) sum += d[i];
        d[16] = (byte)(0x55 - sum);
        return d;
    }

    // 应答：同一接收器 FF01:0000 上 17 字节输入报告 09：[09][op][00 00 00][size][payload]。
    // op 04=电量：payload [百分比][充电 0/1]；op 03=链路：payload [1=鼠标已连]。
    private static bool Payload(byte[] r, int n, byte op, out byte[] outBuf)
    {
        outBuf = Array.Empty<byte>();
        if (n < 17 || r.Length < 17 || r[0] != 0x09 || r[1] != op ||
            r[2] != 0 || r[3] != 0 || r[4] != 0) return false;
        uint sum = 0;
        for (int i = 0; i < 17; i++) sum += r[i];
        if ((sum & 0xFF) != 0x55) return false;
        int size = r[5];
        if (size < 1 || size > 10) return false;
        outBuf = r[6..(6 + size)];
        return true;
    }

    private static bool QueryWe(HidDev feat, HidDev inDev, byte op, out byte[] outBuf)
    {
        outBuf = Array.Empty<byte>();
        inDev.Flush();
        if (!feat.SetFeature(Frame(op))) return false;
        long end = Environment.TickCount64 + 400;
        for (;;)
        {
            long left = end - Environment.TickCount64;
            if (left <= 0) return false;
            var r = inDev.Read((int)left);
            if (r == null) return false;
            if (Payload(r, r.Length, op, out outBuf)) return true;
        }
    }

    // 接收器部分的集合路径：同一接收器两个集合只差 "&colNN" 和实例部分末尾 "&NNNN"。
    private static string ReceiverKey(string path)
    {
        string p = path.ToLowerInvariant();
        int a = p.IndexOf('#', StringComparison.Ordinal);
        int b = a < 0 ? a : p.IndexOf('#', a + 1);
        int e = b < 0 ? b : p.IndexOf('#', b + 1);
        if (e < 0) return p;
        string hw = p.Substring(a + 1, b - a - 1);
        string inst = p.Substring(b + 1, e - b - 1);
        int col = hw.IndexOf("&col", StringComparison.Ordinal);
        if (col >= 0) hw = hw.Remove(col, 6);
        int amp = inst.LastIndexOf('&');
        if (amp >= 0) inst = inst.Remove(amp);
        return hw + "#" + inst;
    }

    private static void PollEndgameWe(PollContext ctx)
    {
        if (ctx.IsClaimed(kWeVid, kWePid)) return;
        var ins = ctx.Find(kWeVid, kWePid, c =>
            c.UsagePage == 0xFF01 && c.Usage == 0x0000 && c.InLen >= 17);
        foreach (var f in ctx.Find(kWeVid, kWePid, c =>
            c.UsagePage == 0xFF02 && c.Usage == 0x0002 && c.FeatLen >= 17))
        {
            HidCollection? inColl = null;
            foreach (var i in ins)
                if (ReceiverKey(i.Path) == ReceiverKey(f.Path)) inColl = i;
            if (inColl == null) continue; // 没有应答集合则不发送
            using var feat = HidDev.OpenFeatureOnly(f);
            using var inDev = HidDev.Open(inColl);
            if (feat == null || inDev == null) continue;

            bool gotBattery = QueryWe(feat, inDev, kWeBattery, out var battery); // 先问电量：插充电器时链路可能掉
            bool gotLink = QueryWe(feat, inDev, kWeLink, out var link);
            if (!gotBattery || battery[0] > 100) continue;

            var s = new DeviceStatus
            {
                Key = "endgame:1961",
                Name = "Endgame Gear XM2we",
                Kind = DeviceKind.Mouse,
                Via = "2.4 GHz receiver",
                GraceSec = 1800,
            };
            bool charging = battery.Length > 1 && battery[1] == 1;
            if (charging || (gotLink && link[0] == 1))
            {
                s.Percent = battery[0];
                s.Charging = charging;
            }
            else
            {
                s.Asleep = true; // 接收器有应答，鼠标未连：保留上次值
            }
            ctx.Add(s, kWeVid, kWePid);
            return;
        }
    }

    public static void Poll(PollContext ctx)
    {
        PollEndgame(ctx);
        PollEndgameWe(ctx);
    }
}
