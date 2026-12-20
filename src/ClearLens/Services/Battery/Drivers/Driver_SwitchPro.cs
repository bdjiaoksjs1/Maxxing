namespace ClearLens.Services.Battery;

/// <summary>
/// Switch Pro 兼容手柄（057E:2009），包括 GameSir Tarantula Pro 在 Switch 模式下经 2.4G 接收器的接入。
/// SDL 的 SDL_hidapi_switch.c 记录：完整输入报告 0x30 的第 2 字节，bit7..5 为电量档位（0..4），bit4 表示充电。
/// 必须由 Steam Input 或其它主机启用完整报告；本驱动只监听，不写设备。
/// </summary>
public static class Driver_SwitchPro
{
    private const ushort kVid = 0x057E;
    private const ushort kPid = 0x2009;

    private static readonly string[] Levels = { "Empty", "Critical", "Low", "Medium", "Full" };

    public static void Poll(PollContext ctx)
    {
        foreach (var c in ctx.Find(kVid, kPid, c =>
                     c.UsagePage == 0x01 && (c.Usage == 0x04 || c.Usage == 0x05) && c.InLen >= 13))
        {
            using var d = HidDev.OpenReadOnly(c);
            if (d == null) continue;

            long deadline = Environment.TickCount64 + 350;
            for (long now = Environment.TickCount64; now < deadline; now = Environment.TickCount64)
            {
                var report = d.Read((int)(deadline - now));
                if (report == null) break;
                if (report.Length < 13 || report[0] != 0x30) continue;

                int level = (report[2] & 0xE0) >> 5;
                if (level > 4) continue;

                // 身份取 HID 路径，与 PlayStation 驱动一致。
                uint pathHash = 2166136261;
                foreach (char ch in c.Path) { pathHash ^= ch; pathHash *= 16777619; }

                var s = new DeviceStatus
                {
                    Key = "switchpro:" + pathHash,
                    Name = BatteryUtil.HidProduct(c),
                    Kind = DeviceKind.Gamepad,
                    Via = "Switch mode",
                    Percent = 25 * level,
                    LevelText = Levels[level],
                    Charging = (report[2] & 0x10) != 0 && level < 4,
                    GraceSec = 300
                };
                if (s.Name.Length == 0) s.Name = "Nintendo Switch Pro Controller";
                ctx.Add(s, kVid, kPid);
                break;
            }
        }
    }
}
