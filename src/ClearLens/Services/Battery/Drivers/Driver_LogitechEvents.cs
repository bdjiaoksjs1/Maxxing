using System.Globalization;

namespace ClearLens.Services.Battery;

// 来源：BatteryHub logitech_events.cpp / hidpp_events.h（GPL-3.0）。
// Logitech 推送事件：Unifying / Bolt / LIGHTSPEED 接收器主动发来的设备连接通知（HID++ 1.0 sub id 0x41）：
//   [0x10][device index 1..6][0x41][protocol][flags][wpid lo][wpid hi]
//   flags bit 6 置位 = 链路未建立（设备关机/超出范围）。
// 接收器只在寄存器 0x00 的 bit 0x000100（wireless）置位时才发；本应用从不写该寄存器（只读）。
// 参考：Solaar（hidpp10 notifications）、openlogi-hidpp receiver.rs（NotificationFlags）。
// 本文件不是轮询驱动：供事件监听层（对应 BatteryHub 的 HidEventListener）按通道匹配并解码推送帧。

/// <summary>Logitech HID++ 推送事件解码器。来源：logitech_events.cpp / hidpp_events.h。</summary>
public static class Driver_LogitechEvents
{
    // EventChannel: vid 046D、usagePage FF00、usages 0001/0002（short/long HID++ 集合）、
    // reportIds 10/11（short/long HID++ 报告）、minInputLen 7。
    public const ushort ChannelVid = 0x046D;
    public const ushort ChannelUsagePage = 0xFF00;
    public const ushort ChannelMinInputLen = 7;
    public static readonly ushort[] ChannelUsages = { 0x0001, 0x0002 };
    public static readonly byte[] ChannelReportIds = { 0x10, 0x11 };
    public const uint WirelessNotifications = 0x000100;

    /// <summary>一条设备信号：Subject = 接收器槽位（"1".."6"），Present = 链路是否建立。</summary>
    public readonly record struct DeviceSignal(string Subject, bool Present, string What);

    public static bool Matches(HidCollection c)
    {
        if (c.Vid != ChannelVid || c.UsagePage != ChannelUsagePage || c.InLen < ChannelMinInputLen) return false;
        return c.Usage == ChannelUsages[0] || c.Usage == ChannelUsages[1];
    }

    public static bool Accepts(byte[] frame) => frame.Length > 0 && (frame[0] == 0x10 || frame[0] == 0x11);

    // 解出一帧推送事件；不是设备连接通知（普通回包/输入/噪声）返回 null。
    public static DeviceSignal? Decode(byte[] r)
    {
        // 0x41 不是寄存器访问 sub id（0x80..0x83），所以任何请求的回包都不可能是它：不会形成反馈回环。
        if (r.Length < 7 || (r[0] != 0x10 && r[0] != 0x11) || r[1] < 1 || r[1] > 6 || r[2] != 0x41) return null;
        int index = r[1];
        bool linkUp = (r[4] & 0x40) == 0;
        string subject = index.ToString(CultureInfo.InvariantCulture);
        return new DeviceSignal(subject, linkUp, "device " + subject + (linkUp ? " connected" : " disconnected"));
    }

    // 读取接收器（index 0xFF）寄存器 0x00 通知标志的请求帧：只读，绝不写。
    public static byte[] NotificationFlagsRequest() => new byte[] { 0x10, 0xFF, 0x81, 0x00, 0, 0, 0 };

    // 解析 NotificationFlagsRequest 的回包；其它帧返回 false。
    public static bool ParseNotificationFlags(byte[] r, out uint flags)
    {
        flags = 0;
        if (r.Length < 7 || (r[0] != 0x10 && r[0] != 0x11) || r[1] != 0xFF || r[2] != 0x81 || r[3] != 0x00) return false;
        flags = (uint)((r[4] << 16) | (r[5] << 8) | r[6]);
        return true;
    }
}