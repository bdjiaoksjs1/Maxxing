namespace ClearLens.Services.Battery;

// Rapoo VT 游戏鼠标。电量由设备周期性推送，无需命令或握手。按设备协议实现：
//  · Nordic 54L：FF00:0002 输入报告 07，字节 1 低 nibble=链路（0 接收器 / 1 蓝牙 / 2 有线），
//    字节 7=状态，字节 8=百分比，字节 13..14=鼠标 PID；长度 16 / 19 / 13（1417、1214）。
//  · Legacy VT3 Pro：7 字节 BB B0 报告，字节 5=状态，字节 6=百分比；旧固件充电时可能上报 7F。
//  · VT3SE（24AE:189F）为问答式：FF02:0001 特征 9 字节发 00 80 01 … 7E，FF01:0001 输入 06 56 PP。
// 句柄在轮询之间保留，让系统缓存 60 秒刷新间隔内到达的被动推送。

/// <summary>Rapoo VT 系列无线鼠标驱动。</summary>
public static class Driver_Rapoo
{
    private enum Connection { Unknown, Receiver, Bluetooth, Cable }
    private enum Profile { Nordic54L, LegacyVT3Pro }

    private sealed class Battery
    {
        public int Percent = -1;
        public bool Charging;
        public Connection Connection = Connection.Unknown;
        public ushort MousePid;
    }

    private readonly record struct Model(ushort Cable, ushort Receiver, string Name);

    private static readonly Model[] kModels =
    {
        new(0x4610, 0x1410, "Rapoo VT0"),
        new(0x4620, 0x1420, "Rapoo VT0 Max"),
        new(0x4615, 0x1415, "Rapoo VT1"),
        new(0x4644, 0x1444, "Rapoo VT1 Max"),
        new(0x4622, 0x1422, "Rapoo VT2"),
        new(0x4623, 0x1423, "Rapoo VT2 Max"),
        new(0x4612, 0x1412, "Rapoo VT3"),
        new(0x4617, 0x1417, "Rapoo VT3 Max (Gen 2)"),
        new(0x4B06, 0x1B06, "Rapoo VT3 Max V2"),
        new(0x4611, 0x1411, "Rapoo VT3S"),
        new(0x4621, 0x1421, "Rapoo VT3S Max"),
        new(0x4613, 0x1413, "Rapoo VT7"),
        new(0x4616, 0x1416, "Rapoo VT7 Max"),
        new(0x4614, 0x1414, "Rapoo VT9 (Gen 2)"),
        new(0x4618, 0x1418, "Rapoo VT9 Max"),
        new(0x4415, 0x1215, "Rapoo VT3 Pro"),
        new(0x4433, 0x1233, "Rapoo VT1 Pro Max"),
        // 没有已知有线 PID 的接收器：以接收器本身作为身份。
        new(0x185A, 0x185A, "Rapoo VT9 PRO"),
        new(0x1200, 0x1200, "Rapoo VT9 Air"),
    };

    private static Model? FindModel(ushort pid)
    {
        foreach (var m in kModels)
            if (pid == m.Cable || pid == m.Receiver) return m;
        return null;
    }

    // 确认发送 7 字节 BB B0 状态报告的鼠标。
    private static bool IsLegacyVT3Pro(ushort pid) =>
        pid == 0x1215 || pid == 0x4415 ||   // VT3 Pro
        pid == 0x1233 || pid == 0x4433 ||   // VT1 Pro Max（issue #136 抓包）
        pid == 0x1244 ||                    // VT3 Pro Max 接收器（issue #2258）
        pid == 0x185A || pid == 0x1200;     // VT9 PRO 旧 1K 接收器 / VT9 Air

    private static bool DecodeBattery(byte[] data, Battery output, Profile profile)
    {
        if (data == null || data.Length == 0) return false;
        output.Percent = -1;
        output.Charging = false;
        output.Connection = Connection.Unknown;
        output.MousePid = 0;
        uint state = 0, percent = 0;
        if (profile == Profile.Nordic54L && data[0] == 0x07)
        {
            // Nordic 54L：模式、DPI 档位、X/Y DPI、电池状态、百分比。
            if (data.Length < 9 || (data[1] & 0x0F) > 2) return false;
            switch (data[1] & 0x0F)
            {
                case 0: output.Connection = Connection.Receiver; break;
                case 1: output.Connection = Connection.Bluetooth; break;
                case 2: output.Connection = Connection.Cable; break;
            }
            state = data[7];
            percent = data[8];
            if (data.Length >= 15) output.MousePid = (ushort)(data[13] | (data[14] << 8));
        }
        else if (profile == Profile.LegacyVT3Pro && data[0] == 0xBB)
        {
            // VT3 Pro 固件：BB B0 模式 DPI-lo DPI-hi 电池状态 百分比。
            if (data.Length < 7 || data[1] != 0xB0) return false;
            state = data[5];
            percent = data[6];
        }
        else return false;

        // 0 = 无效/切换中。部分旧固件充电时用 7F 代替档位。
        if (state != 1 && state != 2) return false;
        if (percent > 100 && !(profile == Profile.LegacyVT3Pro && state == 2 && percent == 0x7F)) return false;
        output.Charging = state == 2;
        if (percent <= 100) output.Percent = (int)percent;
        return true;
    }

    private static readonly Dictionary<string, HidDev> gRapoo = new();

    private static bool DrainQueued(HidDev d, Battery battery, Profile profile)
    {
        bool got = false;
        for (int i = 0; i < 64; i++)
        {
            var r = d.Read(30);
            if (r == null) break;
            if (DecodeBattery(r, battery, profile)) got = true;
        }
        return got;
    }

    private static bool WaitBattery(HidDev d, Battery battery, Profile profile, long end)
    {
        do
        {
            int left = (int)(end - Environment.TickCount64);
            if (left <= 0) return false;
            var r = d.Read(left);
            if (r == null) return false;
            if (DecodeBattery(r, battery, profile)) return true;
        } while (Environment.TickCount64 < end);
        return false;
    }

    private static bool ReadBattery(ref HidDev? slot, HidCollection c, Battery battery, Profile profile, bool fresh)
    {
        if (!fresh && DrainQueued(slot!, battery, profile)) return true;
        // 被动报告可能要数秒（VT1 Pro Max 约 4 秒；VT9 Gen 2 首开 5-10 秒），未缓存时等待最多 5 秒。
        long start = Environment.TickCount64;
        long end = start + 5000;
        if (WaitBattery(slot!, battery, profile, end)) return true;
        // 持久句柄若立即失败（如轮询间接收器复位），重开一次。
        if (!fresh && Environment.TickCount64 - start < 50)
        {
            slot!.Close();
            slot = HidDev.Open(c);
            if (slot != null) return WaitBattery(slot, battery, profile, end);
        }
        return false;
    }

    public static void Poll(PollContext ctx)
    {
        var present = new HashSet<string>();
        foreach (var (vid, pid) in ctx.Products(0x24AE))
        {
            foreach (var c in ctx.Find(vid, pid, c =>
                         // 其余厂商集合用于配置/固件，不读电量。
                         c.UsagePage == 0xFF00 && c.Usage == 0x0002 &&
                         (c.InLen == 16 || c.InLen == 19 ||
                          (c.InLen == 13 && (pid == 0x1417 || pid == 0x1214)) ||
                          (c.InLen == 7 && IsLegacyVT3Pro(pid)))))
            {
                present.Add(c.Path);
                gRapoo.TryGetValue(c.Path, out var slot);
                bool fresh = slot == null;
                if (fresh)
                {
                    slot = HidDev.Open(c);
                    if (slot == null) { gRapoo.Remove(c.Path); continue; }
                    gRapoo[c.Path] = slot;
                }

                var battery = new Battery();
                var profile = c.InLen == 7 ? Profile.LegacyVT3Pro : Profile.Nordic54L;
                if (!ReadBattery(ref slot, c, battery, profile, fresh)) continue;
                gRapoo[c.Path] = slot!;

                var model = FindModel(battery.MousePid != 0 ? battery.MousePid : pid);
                ushort identity = model.HasValue
                    ? (model.Value.Cable != 0 ? model.Value.Cable : model.Value.Receiver)
                    : (battery.MousePid != 0 ? battery.MousePid : pid);
                var s = new DeviceStatus
                {
                    Key = "rapoo:" + BatteryUtil.Hex4(identity),
                    Kind = DeviceKind.Mouse,
                    Percent = battery.Percent,
                    Charging = battery.Charging,
                    GraceSec = 1800, // 鼠标休眠时界面保留上一次读数并置灰。
                };
                s.Name = model.HasValue ? model.Value.Name : BatteryUtil.HidProduct(c);
                // 1244 接收器没有确认过有线 PID：保留自身身份/key。
                if (pid == 0x1244) s.Name = "Rapoo VT3 Pro Max";
                if (s.Name.Length == 0 || s.Name == "Rapoo Gaming Device") s.Name = "Rapoo wireless mouse";

                if (battery.Connection == Connection.Cable ||
                    (battery.Connection == Connection.Unknown && model.HasValue && pid == model.Value.Cable))
                    s.Via = "USB cable";
                else if (battery.Connection == Connection.Bluetooth)
                    s.Via = "Bluetooth";
                else
                    s.Via = "2.4 GHz receiver";

                // 充电中的鼠标可能同时走有线和接收器上报；只保留一条，优先有线状态、尽量保留已有百分比。
                int existingIndex = ctx.Out.FindIndex(o => o.Key == s.Key);
                if (existingIndex < 0)
                {
                    ctx.Add(s, vid, pid);
                }
                else
                {
                    var existing = ctx.Out[existingIndex];
                    if (s.Via == "USB cable")
                    {
                        int receiverPercent = existing.Percent;
                        ctx.Out[existingIndex] = s;
                        if (s.Percent < 0) s.Percent = receiverPercent;
                    }
                    else if (existing.Percent < 0 && s.Percent >= 0)
                    {
                        existing.Percent = s.Percent;
                    }
                    ctx.Claim(vid, pid);
                }
                break;
            }
        }

        foreach (var key in gRapoo.Keys.Where(k => !present.Contains(k)).ToList())
        {
            gRapoo[key].Dispose();
            gRapoo.Remove(key);
        }

        // VT3SE（24AE:189F，"Rapoo Gaming Device"）为问答式：
        //   SetFeature 00 | 80 01 00 00 00 00 00 7E（interface 2，FF02:0001；7E = FF - (80+01)）
        //   Input      06 56 PP 00 00 00 00 00（interface 1，FF01:0001；PP = 0..100 %）
        // 只发这一次读取；无应答即休眠或关机。
        const ushort kVt3se = 0x189F;
        if (!ctx.IsClaimed(0x24AE, kVt3se))
        {
            var inputs = ctx.Find(0x24AE, kVt3se, c => c.UsagePage == 0xFF01 && c.Usage == 0x0001 && c.InLen >= 8);
            var triggers = ctx.Find(0x24AE, kVt3se, c => c.UsagePage == 0xFF02 && c.Usage == 0x0001 && c.FeatLen == 9);
            int percent = -1;
            foreach (var inC in inputs)
            {
                foreach (var tr in triggers)
                {
                    using var rx = HidDev.OpenReadOnly(inC) ?? HidDev.Open(inC);
                    using var tx = HidDev.OpenFeatureOnly(tr) ?? HidDev.Open(tr);
                    if (rx == null || tx == null) continue;
                    rx.Flush();
                    if (!tx.SetFeature(new byte[] { 0x00, 0x80, 0x01, 0x00, 0x00, 0x00, 0x00, 0x00, 0x7E })) continue;
                    long end = Environment.TickCount64 + 2000;
                    for (;;)
                    {
                        int left = (int)(end - Environment.TickCount64);
                        if (left <= 0) break;
                        var r = rx.Read(left);
                        if (r == null) break;
                        if (r.Length >= 3 && r[0] == 0x06 && r[1] == 0x56 && r[2] <= 100)
                        {
                            percent = r[2];
                            break;
                        }
                    }
                    if (percent >= 0) break;
                }
                if (percent >= 0) break;
            }
            if (percent >= 0)
            {
                var s = new DeviceStatus
                {
                    Key = "rapoo:vt3se",
                    Name = "Rapoo VT3SE",
                    Kind = DeviceKind.Mouse,
                    Via = "2.4 GHz receiver",
                    Percent = percent,
                    GraceSec = 1800,
                };
                ctx.Add(s, 0x24AE, kVt3se);
            }
        }
    }
}
