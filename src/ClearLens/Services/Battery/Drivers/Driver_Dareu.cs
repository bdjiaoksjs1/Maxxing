namespace ClearLens.Services.Battery;

// DAREU（达尔优）全系，按设备协议实现：
//  · Togran 协议：接收器 260D:1131 / 0042，A980 Pro 有线 260D:1148，EK75 Pro 有线 260D:0046
//    （FF00:0001 页、65 字节特征报告 0A；slot 0 类 00/A0 列配对设备，slot n 类 07/80 给电量）
//  · A84 键盘 260D:0022（SONiX，01:0006 集合、65 字节特征；SetFeature 04 F6，读字节 15 非零、字节 5 百分比）
//  · A950 Wing：有线 260D:1196 / 8K 接收器 260D:1154（FF02:0002 17 字节 CompX 帧，校验和 0x55）
//  · Compx 帧：EM901X 有线 260D:1090 / 接收器 260D:1074，Sharkoon SGM50W 260D:1125，iRocks M31R 14A5:C009
//    （FF01:0000 输入 17、FF02:0002 特征 17；应答 [09][04][0]…[6]=百分比 [7]=充电）

/// <summary>DAREU / Sharkoon / iRocks 鼠标键盘驱动。</summary>
public static class Driver_Dareu
{
    private static bool TogranQuery(HidDev dev, byte slot, byte len, byte cls, byte cmd, out byte[] r)
    {
        byte[] req = new byte[65];
        req[0] = 0x0A;
        req[1] = (byte)(slot << 4);
        req[2] = len;
        req[3] = cls;
        req[4] = cmd;
        if (!dev.SetFeature(req)) { r = Array.Empty<byte>(); return false; }
        for (int tries = 0; tries < 15; tries++)
        {
            Thread.Sleep(30);
            r = dev.GetFeature(0x0A) ?? Array.Empty<byte>();
            if (r.Length < 11) return false;
            if ((r[1] & 0x0F) == 2 && r[3] == cls && r[4] == cmd) return true;
        }
        r = Array.Empty<byte>();
        return false;
    }

    private static void AddTogranBattery(PollContext ctx, HidDev dev, byte slot, ushort pid, ushort devicePid)
    {
        if (!TogranQuery(dev, slot, 4, 0x07, 0x80, out var b)) return;
        byte maxLevel = b[9] != 0 ? b[9] : (byte)100;
        if (b[8] > maxLevel) return;
        var s = new DeviceStatus();
        ushort stablePid = (devicePid == 0x0046 && pid == 0x0046) ? (ushort)0x0042 : pid;
        s.Key = "dareu:260D:" + BatteryUtil.Hex4(stablePid) +
                (stablePid == devicePid ? "" : ":" + BatteryUtil.Hex4(devicePid));
        s.Name = devicePid == 0x1148 ? "DAREU A980 Pro"
               : devicePid == 0x0046 ? "DAREU EK75 Pro"
               : "DAREU " + BatteryUtil.Hex4(devicePid);
        s.Kind = devicePid == 0x0046 ? DeviceKind.Keyboard : DeviceKind.Mouse;
        s.Via = slot != 0 ? "2.4 GHz receiver" : "USB cable";
        s.Percent = b[8] * 100 / maxLevel;
        s.Charging = b[7] == 1;
        ctx.Add(s, 0x260D, pid);
        if (devicePid == 0x0046 && pid == 0x0046) ctx.Claim(0x260D, 0x0042);
    }

    // 接收器 1131 / 0042 按 slot 列配对设备，有线在 slot 0 应答。
    private static void PollDareuTogran(PollContext ctx)
    {
        ushort[] pids = { 0x1131, 0x0046, 0x0042, 0x1148 };
        foreach (ushort pid in pids)
        {
            if (ctx.IsClaimed(0x260D, pid)) continue;
            var colls = ctx.Find(0x260D, pid, c => c.UsagePage == 0x000C && c.Usage == 1 && c.FeatLen == 65);
            if (colls.Count != 1) continue;
            using var dev = HidDev.OpenFeatureOnly(colls[0]);
            if (dev == null) continue;
            if (pid == 0x1148 || pid == 0x0046)
            {
                AddTogranBattery(ctx, dev, 0, pid, pid);
                continue;
            }
            if (!TogranQuery(dev, 0, 6, 0x00, 0xA0, out var r)) continue;
            int count = r[7];
            for (int slot = 1; slot <= count && slot <= 5; slot++)
            {
                int e = 8 + (slot - 1) * 3;
                if (r[e] != 0)
                    AddTogranBattery(ctx, dev, (byte)slot, pid, (ushort)((r[e + 1] << 8) | r[e + 2]));
            }
        }
    }

    private static void PollDareuA84(PollContext ctx)
    {
        const ushort vid = 0x260D, pid = 0x0022;
        if (ctx.IsClaimed(vid, pid)) return;
        var colls = ctx.Find(vid, pid, c => c.Iface == 0 && c.UsagePage == 0x01 && c.Usage == 0x06 && c.FeatLen == 65);
        if (colls.Count != 1) return;
        using var d = HidDev.OpenFeatureOnly(colls[0]);
        if (d == null) return;
        byte[] req = new byte[65];
        req[1] = 0x04;
        req[2] = 0xF6;
        if (!d.SetFeature(req)) return;
        Thread.Sleep(10);
        for (int i = 0; i < 3; i++) // 官方驱动丢弃这几次读取
        {
            d.GetFeature(0);
            Thread.Sleep(10);
        }
        for (int i = 0; i < 3; i++)
        {
            if (i > 0) Thread.Sleep(10);
            var r = d.GetFeature(0);
            if (r == null || r.Length < 16 || r[15] == 0) continue;
            if (r[5] > 100) return;
            var s = new DeviceStatus
            {
                Key = "dareu:" + BatteryUtil.Hex4(vid) + ":" + BatteryUtil.Hex4(pid),
                Name = "DAREU A84",
                Kind = DeviceKind.Keyboard,
                Via = "HID",
                Percent = r[5],
            };
            ctx.Add(s, vid, pid);
            return;
        }
    }

    private static void PollDareuA950Wing(PollContext ctx)
    {
        const ushort vid = 0x260D;
        const ushort kCablePid = 0x1196;
        const ushort kReceiverPid = 0x1154;
        // 有线优先；有应答的有线会把接收器一并 Claim，鼠标只列一条。
        foreach (ushort pid in new[] { kCablePid, kReceiverPid })
        {
            if (ctx.IsClaimed(vid, pid)) continue;
            var colls = ctx.Find(vid, pid, c => c.Iface == 1 && c.UsagePage == 0xFF02 && c.Usage == 2 &&
                         c.InLen == 17 && c.OutLen == 17);
            if (colls.Count != 1) continue;
            using var dev = HidDev.Open(colls[0]);
            if (dev == null) continue;
            byte[] req = new byte[17];
            req[0] = 0x08;
            req[1] = 0x04;
            req[16] = 0x49;
            dev.Flush();
            if (!dev.Write(req)) continue;
            long end = Environment.TickCount64 + 1000;
            for (int reports = 0; reports < 32; reports++)
            {
                int left = (int)(end - Environment.TickCount64);
                if (left <= 0) break;
                var r = dev.Read(left);
                if (r == null) break;
                if (r.Length != 17 || r[0] != 0x08 || r[1] != 0x04 || r[6] > 100) continue;
                byte sum = 0;
                foreach (byte b in r) sum += b;
                if (sum != 0x55) continue;
                var s = new DeviceStatus
                {
                    Key = "dareu:260D:" + BatteryUtil.Hex4(kReceiverPid),
                    Name = "DAREU A950 Wing",
                    Kind = DeviceKind.Mouse,
                    Via = pid == kCablePid ? "USB cable" : "2.4 GHz receiver",
                    Percent = r[6],
                    Charging = r[7] != 0,
                    Millivolts = (r[8] << 8) | r[9],
                    GraceSec = 1800,
                };
                ctx.Add(s, vid, pid);
                if (pid == kCablePid) ctx.Claim(vid, kReceiverPid);
                break;
            }
        }
    }

    private readonly record struct Compx(ushort Vid, ushort Pid, string Name, bool Cable, bool AnyInterface);

    private static readonly Compx[] kCompx =
    {
        new(0x260D, 0x1090, "DAREU EM901X", true, false),
        new(0x260D, 0x1074, "DAREU EM901X", false, false),
        new(0x260D, 0x1125, "Sharkoon Skiller SGM50W", false, false),
        new(0x14A5, 0xC009, "iRocks M31R", false, true),
    };

    public static void Poll(PollContext ctx)
    {
        PollDareuTogran(ctx);
        PollDareuA84(ctx);
        PollDareuA950Wing(ctx);

        // 优先采用有线有效读数，而不是接收器可能缓存的遥测。
        bool em901xRead = false;
        foreach (var m in kCompx)
        {
            ushort vid = m.Vid, pid = m.Pid;
            if (ctx.IsClaimed(vid, pid) || (em901xRead && pid == 0x1074)) continue;
            var inputs = ctx.Find(vid, pid, c => (m.AnyInterface || c.Iface == 1) &&
                         c.UsagePage == 0xFF01 && c.Usage == 0 && c.InLen == 17);
            var features = ctx.Find(vid, pid, c => (m.AnyInterface || c.Iface == 1) &&
                         c.UsagePage == 0xFF02 && c.Usage == 2 && c.FeatLen == 17);
            // 多个设备共用同一产品 ID 时不随意配对集合。
            if (inputs.Count != 1 || features.Count != 1) continue;

            using var input = HidDev.Open(inputs[0]);
            using var feature = HidDev.OpenFeatureOnly(features[0]);
            if (input == null || feature == null) continue;
            byte[] req = new byte[17];
            req[0] = 0x08;
            req[1] = 0x04;
            req[16] = 0x49; // 0x55 减去字节 0..15 之和
            input.Flush();
            if (!feature.SetFeature(req)) continue;
            long end = Environment.TickCount64 + 1000;
            for (int reports = 0; reports < 32; reports++)
            {
                int left = (int)(end - Environment.TickCount64);
                if (left <= 0) break;
                var r = input.Read(left);
                if (r == null) break;
                if (r.Length != 17 || r[0] != 0x09 || r[1] != 0x04 || r[2] != 0 || r[6] > 100) continue;
                var s = new DeviceStatus
                {
                    Key = "dareu:" + BatteryUtil.Hex4(vid) + ":" + BatteryUtil.Hex4(pid),
                    Name = m.Name,
                    Kind = DeviceKind.Mouse,
                    Via = m.Cable ? "USB cable" : "2.4 GHz receiver",
                    Percent = r[6],
                    Charging = r[7] != 0,
                };
                ctx.Add(s, vid, pid);
                em901xRead = vid == 0x260D && pid != 0x1125;
                break;
            }
        }
    }
}
