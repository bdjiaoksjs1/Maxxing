namespace ClearLens.Services.Battery;

// Akko V9 Dash Pro（38EE:000C）与 Akko Dash V9 Ultra（38EE:000F，"Akko 8K Receiver"）2.4 GHz。
// 与 Evision / CHERRY / ATK 设备同用 FF1C:0092 的 64 字节厂商通道：
//   帧：[0]=报告号 4，[1..2]=校验和(LE)=字节[3..尾]之和 & 0xFFFF，[3]=类型，[4..]=载荷
//   查询：类型 0x1A，载荷 03 00 00 55（只读状态请求）
//   应答：[0]=4，[3]=0x1A，[8]=百分比（0..100），[9]=充电非零

/// <summary>Akko V9 Dash Pro / Dash V9 Ultra 接收器鼠标驱动。</summary>
public static class Driver_Akko
{
    private const ushort kVid = 0x38EE;
    private const ushort kPage = 0xFF1C;
    private const ushort kUsage = 0x0092;
    private const int kLen = 64;
    private const byte kReportId = 0x04;
    private const byte kStatusType = 0x1A;

    private readonly record struct Model(ushort Pid, string Name, string Key);

    private static readonly Model[] kModels =
    {
        new(0x000C, "Akko V9 Dash Pro", "akko:38ee:000c"),
        new(0x000F, "Akko Dash V9 Ultra", "akko:38ee:000f"),
    };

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
        r.Length >= 10 && r[0] == kReportId && r[3] == kStatusType && r[8] <= 100;

    private static bool Query(HidCollection c, out byte[] reply)
    {
        using var d = HidDev.Open(c);
        if (d == null) { reply = Array.Empty<byte>(); return false; }
        d.Flush();
        byte[] query = BuildQuery();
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

    public static void Poll(PollContext ctx)
    {
        foreach (var model in kModels)
        {
            if (ctx.IsClaimed(kVid, model.Pid)) continue;
            foreach (var c in ctx.Find(kVid, model.Pid, c => c.UsagePage == kPage && c.Usage == kUsage &&
                         c.InLen == kLen && c.OutLen == kLen))
            {
                if (!Query(c, out var reply)) continue;
                var s = new DeviceStatus
                {
                    Key = model.Key,
                    Name = model.Name,
                    Kind = DeviceKind.Mouse,
                    Via = "2.4 GHz receiver",
                    Percent = reply[8],
                    Charging = reply[9] != 0,
                    GraceSec = 1800,
                };
                ctx.Add(s, kVid, model.Pid);
                break;
            }
        }
    }
}
