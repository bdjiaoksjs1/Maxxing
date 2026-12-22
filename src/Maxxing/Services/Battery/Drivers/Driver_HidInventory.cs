using Maxxing.Services.Battery;

namespace Maxxing.Services.Battery;

/// <summary>
/// 已连接外设兜底：所有没有被任何电量驱动认领的外部 HID 键鼠 / 手柄 / 耳机，
/// 至少要在列表里以“已连接、未读到电量”的形态出现，而不是因为拿不到百分比就整台消失。
/// 纯有线无电池设备（例如狼蛛 HERO 68 HE）和尚未适配私有协议的设备都会在这里露脸；
/// 内置触控板、HID 系统控制等非外设集合不收录，避免列表变噪音。
/// </summary>
public static class Driver_HidInventory
{
    private static readonly string[] kGenericNames =
    {
        "usb input device", "usb composite device", "usb 输入设备", "usb 复合设备", "复合设备",
        "hid-compliant mouse", "hid-compliant keyboard", "hid-compliant system controller",
        "hid-compliant consumer control device", "hid-compliant vendor-defined device",
        "hid-compliant wireless radio controls", "hid-compliant game controller",
        "符合 hid 标准的鼠标", "符合 hid 标准的键盘", "符合 hid 标准的系统控制器",
    };

    private static readonly string[] kInternalHints =
    {
        "touchpad", "elan", "synaptics", "precision touch", "i2c", "event filter", "gpio",
        "system controller", "wireless radio", "consumer control device", "vendor-defined device",
        "acpi", "thermal", "fan", "sensor", "camera", "webcam",
    };

    public static void Poll(PollContext ctx)
    {
        var groups = ctx.Colls
            .Where(c => c.Vid != 0 && c.Pid != 0 && !ctx.IsClaimed(c.Vid, c.Pid))
            .Where(IsExternalCandidate)
            .GroupBy(c => (c.Vid, c.Pid, Container: (c.ContainerId ?? "").ToLowerInvariant()))
            .ToList();

        foreach (var g in groups)
        {
            var list = g.ToList();
            string name = ResolveName(list);
            if (name.Length == 0) continue;
            string lower = name.ToLowerInvariant();
            if (kGenericNames.Any(x => lower == x || lower.Contains(x, StringComparison.Ordinal))) continue;
            if (kInternalHints.Any(x => lower.Contains(x, StringComparison.Ordinal))) continue;

            ushort vid = g.Key.Vid, pid = g.Key.Pid;
            var kind = BatteryUtil.KindFromCollections(ctx.Colls, vid, pid);
            if (kind == DeviceKind.Other) kind = BatteryUtil.GuessKind(name);
            if (kind == DeviceKind.Other)
            {
                // 消费类控制集合（多媒体键 / 音量）通常是耳机或带多媒体区的键盘的副集合，
                // 没有主体键鼠集合时按耳机类外设收纳；其余类别（遥控器、VR 追踪器等）不强行凑数。
                bool consumer = list.Any(c => c.UsagePage == 0x0C && (c.Usage == 0x01 || c.Usage == 0x04 || c.Usage == 0x05));
                if (!consumer) continue;
                kind = DeviceKind.Headset;
            }

            string key = ctx.StableKey($"hid:{vid:x4}:{pid:x4}");
            var s = new DeviceStatus
            {
                Key = key,
                Name = name,
                Kind = kind,
                Via = "USB 连接",
                Percent = -1,
                Connected = true,
                Asleep = false,
                Unsupported = true,
                GraceSec = 0,
                Detail = "有线设备，或使用尚未适配的私有协议",
            };
            ctx.Add(s, vid, pid);
        }
    }

    private static bool IsExternalCandidate(HidCollection c)
    {
        string path = (c.Path ?? "").ToLowerInvariant();
        if (!path.Contains("vid_", StringComparison.Ordinal)) return false;
        return true;
    }

    private static string ResolveName(List<HidCollection> cols)
    {
        foreach (var c in cols)
        {
            string p = (c.Product ?? "").Trim('\0', ' ', '\t', '\r', '\n');
            if (p.Length > 0) return CollapseSpaces(p);
        }
        return "";
    }

    private static string CollapseSpaces(string s)
    {
        var sb = new System.Text.StringBuilder(s.Length);
        bool lastSpace = false;
        foreach (char ch in s)
        {
            if (char.IsControl(ch)) continue;
            bool space = char.IsWhiteSpace(ch);
            if (space && lastSpace) continue;
            sb.Append(space ? ' ' : ch);
            lastSpace = space;
        }
        return sb.ToString().Trim();
    }
}