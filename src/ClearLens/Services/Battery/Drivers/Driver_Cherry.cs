namespace ClearLens.Services.Battery;

// CHERRY 键盘与 XTRFY 鼠标，按设备协议实现：
//  · MX 3.0S Wireless：接收器 046A:00EA / 有线 046A:00E3；MX-LP 2.1 Compact：接收器 046A:01B7 / 有线 046A:01B2。
//    两者都在 FF1C:0092 暴露 64 字节厂商通道。帧：[0]=报告号 4，[1..2]=校验和(LE)=字节[3..尾]之和 & 0xFFFF，
//    [3]=类型，[4..]=载荷；查询类型 0x1A、载荷 03 00 00 55；应答 [3]=0x1A，[8]=百分比，[9]=USB 供电非零。
//    帧格式与电量命令来自社区工具 B1Chat/BatteryWatch（MIT），在 CHERRY PIXIU 75 接收器 046A:01E4 上验证。
//  · XTRFY 1K 鼠标接收器 046A:0330：FF02:0002 17 字节 CompX 帧，报告号 08，校验和 = 0x55 - 前 16 字节之和；
//    命令 03=链路状态（[6]=连接），04=GetPower（[6]=百分比，[7]=充电，[8..9]=毫伏，大端）。

/// <summary>CHERRY 键盘与 Cherry XTRFY 无线鼠标驱动。</summary>
public static class Driver_Cherry
{
    private const ushort kVid = 0x046A;
    private const ushort kPage = 0xFF1C;
    private const ushort kUsage = 0x0092;
    private const int kLen = 64;
    private const byte kReportId = 0x04;
    private const byte kStatusType = 0x1A;

    private readonly record struct Model(string Key, string Name, ushort ReceiverPid, ushort CablePid);

    private static readonly Model[] kModels =
    {
        new("cherry:mx30s", "CHERRY MX 3.0S Wireless", 0x00EA, 0x00E3),
        new("cherry:mxlp21", "CHERRY MX-LP 2.1 Compact Wireless", 0x01B7, 0x01B2),
    };

    // 本驱动唯一发送的一帧。
    private static byte[] BuildQuery()
    {
        byte[] f = new byte[kLen];
        f[0] = kReportId;
        f[3] = kStatusType;
        f[4] = 0x03;
        f[7] = 0x55;
        int sum = 0;
        for (int i = 3; i < f.Length; i++) sum += f[i];
        f[1] = (byte)(sum & 0xFF);
        f[2] = (byte)((sum >> 8) & 0xFF);
        return f;
    }

    private static bool IsStatusReply(byte[] r) =>
        r.Length >= 10 && r[0] == kReportId && r[3] == kStatusType;

    // 在一个集合上发状态查询；无可用电应答时返回 false。
    private static bool Query(HidCollection c, out byte[] reply)
    {
        using var d = HidDev.Open(c);
        if (d == null) { reply = Array.Empty<byte>(); return false; }
        d.Flush();
        byte[] query = BuildQuery();
        // 接收器只在键盘唤醒时应答：两次尝试，全部远低于一秒。
        for (int attempt = 0; attempt < 2; attempt++)
        {
            if (!d.Write(query, 300)) { reply = Array.Empty<byte>(); return false; }
            long end = Environment.TickCount64 + 400;
            for (;;)
            {
                long left = end - Environment.TickCount64;
                if (left <= 0) break;
                var r = d.Read((int)left);
                if (r == null) break;
                if (IsStatusReply(r)) { reply = r; return true; }
            }
        }
        reply = Array.Empty<byte>();
        return false;
    }

    private static void PollCherryKeyboard(PollContext ctx, Model model)
    {
        // 有线优先，每个型号最多列一条。
        (ushort Pid, string Via)[] transports =
        {
            (model.CablePid, "USB cable"),
            (model.ReceiverPid, "2.4 GHz receiver"),
        };
        foreach (var transport in transports)
        {
            if (transport.Pid == 0 || ctx.IsClaimed(kVid, transport.Pid)) continue;
            foreach (var c in ctx.Find(kVid, transport.Pid, c => c.UsagePage == kPage && c.Usage == kUsage &&
                         c.InLen == kLen && c.OutLen == kLen))
            {
                if (!Query(c, out var reply)) continue; // 关机/休眠：不显示（上一次读数保留一阵）
                var s = new DeviceStatus
                {
                    Key = model.Key,
                    Name = model.Name,
                    Kind = DeviceKind.Keyboard,
                    Via = transport.Via,
                    GraceSec = 1800, // 键盘休眠时接收器停止应答。
                };
                if (reply[8] <= 100)
                {
                    s.Percent = reply[8];
                    s.Charging = reply[9] != 0; // USB 供电，即插线
                }
                else s.Asleep = true; // 有应答但无可用电位
                ctx.Add(s, kVid, transport.Pid);
                return;
            }
        }
    }

    private const ushort kXtrfyPid = 0x0330;
    private const int kXtrfyLen = 17;
    private const byte kXtrfyReportId = 0x08;
    private const byte kXtrfyLink = 0x03;
    private const byte kXtrfyPower = 0x04;

    private static byte[] XtrfyQuery(byte cmd)
    {
        byte[] f = new byte[kXtrfyLen];
        f[0] = kXtrfyReportId;
        f[1] = cmd;
        int sum = 0;
        for (int i = 0; i + 1 < f.Length; i++) sum += f[i];
        f[kXtrfyLen - 1] = (byte)(0x55 - sum);
        return f;
    }

    private static bool XtrfyChecksumOk(byte[] r)
    {
        if (r.Length != kXtrfyLen) return false;
        int sum = 0;
        for (int i = 0; i + 1 < r.Length; i++) sum += r[i];
        return (byte)(0x55 - sum) == r[kXtrfyLen - 1];
    }

    // 在 FF02:0002 集合上完成一次命令/应答交换；收到正好应答该命令的完整帧时填入 r。
    private static bool XtrfyExchange(HidDev d, byte cmd, out byte[] r)
    {
        d.Flush();
        if (!d.Write(XtrfyQuery(cmd), 300)) { r = Array.Empty<byte>(); return false; }
        long end = Environment.TickCount64 + 500;
        for (;;)
        {
            long left = end - Environment.TickCount64;
            if (left <= 0) { r = Array.Empty<byte>(); return false; }
            var frame = d.Read((int)left);
            if (frame == null) { r = Array.Empty<byte>(); return false; }
            if (frame.Length == kXtrfyLen && frame[0] == kXtrfyReportId && frame[1] == cmd && XtrfyChecksumOk(frame))
            {
                r = frame;
                return true;
            }
        }
    }

    private static void PollCherryXtrfy(PollContext ctx)
    {
        if (ctx.IsClaimed(kVid, kXtrfyPid)) return;
        foreach (var c in ctx.Find(kVid, kXtrfyPid, c => c.UsagePage == 0xFF02 && c.Usage == 0x0002 &&
                     c.InLen == kXtrfyLen && c.OutLen == kXtrfyLen))
        {
            using var d = HidDev.Open(c);
            if (d == null) return;
            var s = new DeviceStatus();
            bool answered = false;
            byte[] r;
            // 先查鼠标是否开机并已链路，再问电量。
            if (XtrfyExchange(d, kXtrfyLink, out r))
            {
                answered = true;
                s.Connected = r[6] != 0;
            }
            if ((!answered || s.Connected) && XtrfyExchange(d, kXtrfyPower, out r))
            {
                answered = true;
                s.Connected = true;
                if (r[6] <= 100) s.Percent = r[6];
                s.Charging = r[7] != 0;
                s.Millivolts = (r[8] << 8) | r[9];
            }
            else if (answered && s.Connected) s.Asleep = true; // 已链路但无可用电位应答
            if (!answered) return; // 静默：鼠标关机或休眠，保留上一次读数
            if (!s.Connected) { ctx.Claim(kVid, kXtrfyPid); return; }
            s.Key = "cherry:xtrfy";
            s.Name = "Cherry XTRFY wireless mouse";
            s.Kind = DeviceKind.Mouse;
            s.Via = "2.4 GHz receiver";
            s.GraceSec = 1800; // 鼠标休眠时界面保留上一次读数并置灰。
            ctx.Add(s, kVid, kXtrfyPid);
            return;
        }
    }

    public static void Poll(PollContext ctx)
    {
        foreach (var model in kModels) PollCherryKeyboard(ctx, model);
        PollCherryXtrfy(ctx);
    }
}
