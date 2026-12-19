namespace ClearLens.Services.Battery;

// Scyrox V12M（395A:0006）2.4 GHz 接收器（issue #1380）。只处理这一个 id：
// 同 VID 的 V6S / V8S（接收器 000E，有线 000B / 000C）应答另一条状态命令（2E 00 03），
// 老款 V6 / V8 在 Compx 3554 上。
// 从 Scyrox S-Center 2.0 网页驱动只读配置档：接口 2 的厂商集合 FF00:0002（64 字节输入/输出报告）。
//   输出报告 08：[08][01][00..][校验和]，校验和 = 08 + 01 的低字节 09，放末字节。
//   接收器回一串 64 字节输入报告 08（每个配置档一个 08 01 帧，外加 23 / 25 轴帧，以 [3]=0 的
//   08 01 帧结束）。活动档帧：[1]=01、[3]!=0、[4]=活动档=[5]（本帧档号 0..3）、[7]=DPI 档数 1..5、
//   [62]=0（1=出错），百分比在 [20]（五个 16 位 DPI 值与轮询率之后）。
// 来源：BatteryHub scyrox.cpp（mousedock ReferenceBatteryProtocol.cs / ScyroxV12Dpi.cs，BrimDeck Scyrox.cs）。
// 协议没有来源确认的充电字段，因此不显示充电状态；命令 01 只读配置档，不改任何设置。

public static class Driver_Scyrox
{
    private const ushort kVid = 0x395A;
    private const ushort kV12mReceiver = 0x0006;

    // 从活动档帧取百分比；无有效应答时返回 -1。
    private static int ReadBattery(HidDev d)
    {
        byte[] req = new byte[64];
        req[0] = 0x08;
        req[1] = 0x01;   // 读配置档（当前配置）
        req[63] = 0x09;  // 08 + 01 的低字节
        d.Flush();
        if (!d.Write(req)) return -1;
        long end = Environment.TickCount64 + 1500;
        int pct = -1;
        for (;;)
        {
            long left = end - Environment.TickCount64;
            if (left <= 0) break;
            byte[]? r = d.Read((int)left);
            if (r == null) break;
            if (r.Length != 64 || r[0] != 0x08 || r[1] != 0x01) continue;  // 轴帧、其他应答
            if (r[3] == 0) break;  // 流结束（或我们自己的请求回显）
            if (r[62] == 1 || r[4] > 3 || r[4] != r[5] || r[7] < 1 || r[7] > 5) continue;  // 非活动档
            if (r[20] > 100) break;
            pct = r[20];
            break;
        }
        d.Flush();  // 丢掉配置档流的剩余部分
        return pct;
    }

    public static void Poll(PollContext ctx)
    {
        if (ctx.IsClaimed(kVid, kV12mReceiver)) return;
        foreach (var c in ctx.Find(kVid, kV12mReceiver, c =>
                     c.UsagePage == 0xFF00 && c.Usage == 0x0002 && c.OutLen == 64 && c.InLen == 64))
        {
            using var d = HidDev.Open(c);
            if (d == null) continue;
            int pct = ReadBattery(d);
            if (pct < 0) continue;  // 鼠标休眠/关机，或无有效应答
            var s = new DeviceStatus
            {
                Key = "scyrox:" + BatteryUtil.Hex4(kV12mReceiver),
                Name = "Scyrox V12M",
                Kind = DeviceKind.Mouse,
                Via = "2.4 GHz receiver",
                GraceSec = 1800,  // 鼠标休眠期间保留上次读数
                Percent = pct,
            };
            ctx.Add(s, kVid, kV12mReceiver);
            break;
        }
    }
}
