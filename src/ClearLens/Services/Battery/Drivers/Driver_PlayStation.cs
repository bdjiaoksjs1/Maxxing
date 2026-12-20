using System.Runtime.InteropServices;

namespace ClearLens.Services.Battery;

/// <summary>
/// Sony DualShock 4 / DualSense / DualSense Edge（VID 054C），USB 或蓝牙。
/// 电量在常规输入报告里：
///   DualShock 4：USB 报告 01 第 30 字节，蓝牙报告 11 第 32 字节，低 4 位为档位，bit4 为接线；
///   DualSense：  USB 报告 01 第 53 字节，蓝牙报告 31 第 54 字节，低 4 位档位（0-10），高 4 位状态。
/// 蓝牙下手柄在被读取特性报告前只发精简报告（01，无电量）；这里绝不向手柄写数据，也不主动触发切换。
/// 布局参考 Linux 内核 hid-playstation 驱动。
/// 另含 PlayStation Link 适配器（054C:0ECC）上的 PULSE Explore 耳机。
/// </summary>
public static class Driver_PlayStation
{
    private const ushort kVid = 0x054C;

    private static bool IsDs4(ushort pid) => pid == 0x05C4 || pid == 0x09CC || pid == 0x0BA0;
    private static bool IsDualSense(ushort pid) => pid == 0x0CE6 || pid == 0x0DF2;

    /// <summary>FNV-1a 哈希设备路径，与 C++ 驱动生成的 key 一致。</summary>
    private static uint PathHash(string path)
    {
        uint h = 2166136261;
        foreach (char ch in path)
        {
            h ^= ch;
            h *= 16777619;
        }
        return h;
    }

    public static void Poll(PollContext ctx)
    {
        foreach (var c in ctx.Colls)
        {
            if (c.Vid != kVid || !(IsDs4(c.Pid) || IsDualSense(c.Pid))) continue;
            if (c.UsagePage != 0x01 || c.Usage != 0x05) continue;  // the gamepad collection

            using var d = HidDev.OpenReadOnly(c);
            if (d == null) continue;

            bool bt = c.InLen > 64;
            int pct = -1;
            bool charging = false, found = false;
            long end = Environment.TickCount64 + 500;
            while (!found && end - Environment.TickCount64 > 0)
            {
                var r = d.Read(100);
                if (r == null || r.Length < 10) continue;

                if (IsDs4(c.Pid))
                {
                    int at = r[0] == 0x01 ? 30 : r[0] == 0x11 ? 32 : 0;
                    if (at == 0 || r.Length <= at || (r[0] == 0x01 && bt)) continue;
                    int level = r[at] & 0x0F;
                    bool cable = (r[at] & 0x10) != 0;
                    if (c.Pid == 0x0BA0 && r[at] == 0) break;  // wireless adapter without a controller
                    pct = cable ? (level >= 11 ? 100 : BatteryUtil.Clamp100(level * 10))
                                : BatteryUtil.Clamp100(level * 10 + 5);
                    charging = cable && level < 11;
                    // USB 上的真 DS4 由接线供电，cable 位恒为 1；只用自家 2.4G 接收器模拟 DS4 的手柄
                    // （GameSir Cyclone 2 的 DS4 模式）整字节为 0，会被误读成恒定 5%，其档位未知。
                    if (!bt && c.Pid != 0x0BA0 && !cable) { pct = -1; charging = false; }
                    found = true;
                }
                else
                {
                    int at = r[0] == 0x01 ? 53 : r[0] == 0x31 ? 54 : 0;
                    if (at == 0 || r.Length <= at || (r[0] == 0x01 && bt)) continue;
                    int level = r[at] & 0x0F, state = r[at] >> 4;
                    pct = BatteryUtil.Clamp100(level * 10 + 5);
                    charging = state == 0x1;
                    if (state == 0x2) { pct = 100; charging = true; }
                    found = true;
                }
            }

            if (!found && !bt) continue;

            var s = new DeviceStatus
            {
                Key = "ps:" + BatteryUtil.Hex4(c.Pid) + ":" + PathHash(c.Path),
                Name = IsDs4(c.Pid) ? "DualShock 4" : c.Pid == 0x0DF2 ? "DualSense Edge" : "DualSense",
                Kind = DeviceKind.Gamepad,
                Via = bt ? "Bluetooth" : c.Pid == 0x0BA0 ? "Wireless adapter" : "USB cable",
                Percent = pct,
                Charging = charging
            };
            if (!found) s.Note = "Battery level appears while Steam or a game uses the controller";
            ctx.Out.Add(s);
            ctx.Claim(c.Vid, c.Pid);
        }
    }
}

/// <summary>
/// PlayStation PULSE Explore 耳机，经 PlayStation Link USB 适配器（054C:0ECC）。
/// 只读：读取 PlayStation Link PC 应用轮询的同一组特性报告，厂商集合 usage page FF01、usage 0020
/// （64 字节特性报告，接口 3）：
///   82：链接状态，byte1 = 01 表示有设备连接，00 否则；
///   A0：已连接设备名，从 byte1 起 ASCII（"PULSE Explore"）；
///   B0：设备状态；无设备连接时失败。byte55 为左右耳档位，两个 0-15 的 nibble：低 nibble=左，高 nibble=右。
/// 由 PlayStation Link 应用（Windows 版，2026 年 11 月）的 USB 抓包解码，并在一副 PULSE Explore 上核对：
/// AE = 左 93% 右 67%，FF = 左右 100%，与应用一致。充电状态、充电盒电量、盒内读数未解码。
/// PULSE Elite 耳机共用同一适配器，但其状态布局未核实，故其它设备名一律不处理。
/// </summary>
public static class Driver_PlayStationLink
{
    private const ushort kVid = 0x054C, kPid = 0x0ECC;
    private const int kLevelsByte = 55;

    private static int NibbleToPercent(int n) => (n * 100 + 7) / 15;  // 四舍五入：14 -> 93，10 -> 67

    private static string AsciiName(byte[] r)
    {
        var s = new System.Text.StringBuilder();
        for (int i = 1; i < r.Length && r[i] >= 0x20 && r[i] < 0x7F; i++) s.Append((char)r[i]);
        return s.ToString();
    }

    public static void Poll(PollContext ctx)
    {
        if (ctx.IsClaimed(kVid, kPid)) return;

        foreach (var c in ctx.Find(kVid, kPid, c => c.UsagePage == 0xFF01 && c.Usage == 0x0020 && c.FeatLen >= 64))
        {
            using var d = HidDev.OpenFeatureOnly(c);
            if (d == null) continue;

            var s = new DeviceStatus
            {
                Key = "pslink:" + BatteryUtil.Hex4(kPid),
                Name = "PULSE Explore",
                Kind = DeviceKind.Headset,
                Via = "PlayStation Link adapter"
            };

            byte[]? link = d.GetFeature(0x82);
            if (link == null || link.Length < 2) continue;

            byte[]? name = null, status = null;
            if (link[1] == 0x00 || (name = d.GetFeature(0xA0)) == null ||
                (status = d.GetFeature(0xB0)) == null || status.Length <= kLevelsByte || status[0] != 0xB0)
            {
                s.Connected = false;  // adapter present, earbuds off or in the case: hidden
                ctx.Add(s, kVid, kPid);
                return;
            }

            if (AsciiName(name) != "PULSE Explore") return;  // another PlayStation Link device: layout unknown

            byte levels = status[kLevelsByte];
            int left = NibbleToPercent(levels & 0x0F);
            int right = NibbleToPercent(levels >> 4);
            s.Percent = Math.Min(left, right);
            s.Detail = "L " + left + "%, R " + right + "%";
            ctx.Add(s, kVid, kPid);
            return;
        }
    }
}
