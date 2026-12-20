namespace ClearLens.Services.Battery;

// VGN / VXE / Redragon-OEM 外设电量驱动，按设备协议实现：
//   Driver_Vgn.Poll 内部依次调用：
//     * VGN OMNISOUND (ZHOUTING) 耳机，2.4G 接收器 372E:10BB，
//                   控制集合 000C:0001，报告号 0x55，命令 0x65。
//     * VGN 鼠标与键盘，
//                   覆盖 VID 0x258A / 0x3151 / 0x3554 / 0x372E / 0x373B / 0x3837 /
//                   0x391D / 0x9981 / 0xA8A4 / 0xA8A5，协议族 Da/King/Kc2/LdMs/
//                   Yongjiaxin/Tjx/Weisheng/Beiying/Rongyuan。
// 协议帧布局来自 VGN 自家 VHUB 4.0.11 客户端（Electron 渲染层 JS，与网页端
// drive.vgnlab.com.cn 同包），只使用只读的 Get 命令，不改模式/固件/灯效。
// 查询帧由本文件局部读循环构造。

public static class Driver_Vgn
{
    private enum VgnFamily { Da, King, Kc2, LdMs, Yongjiaxin, Tjx, Weisheng, Beiying, Rongyuan }
    private enum VgnChannel { Output, Feature }

    private sealed class VgnEntry
    {
        public ushort Vid, Pid;
        public VgnFamily Family;
        public VgnChannel Channel;
        public ushort UsagePage;
        public int Usage;
        public byte ReportId;
        public bool Receiver;

        public VgnEntry(ushort vid, ushort pid, VgnFamily family, VgnChannel channel,
            ushort usagePage, int usage, byte reportId, bool receiver)
        {
            Vid = vid; Pid = pid; Family = family; Channel = channel;
            UsagePage = usagePage; Usage = usage; ReportId = reportId; Receiver = receiver;
        }
    }

    private sealed class Reading
    {
        public bool Answered;
        public int Percent = -1;
        public bool Charging;
        public int Millivolts;
        public bool Wired;
    }

    private const ushort kZhouVid = 0x372E;
    private const ushort kZhouPid = 0x10BB;
    private const byte kZhouReportId = 0x55;
    private const byte kZhouReadBattery = 0x65;

    private static readonly string[] kFamilyKeys =
        { "da", "king", "kc2", "ldms", "yongjiaxin", "tjx", "weisheng", "beiying", "rongyuan" };

    // 设备表，逐字来自 vgn_table.inc（VID:PID、族、通道、页/用法/报告号、是否接收器）。
    private static readonly VgnEntry[] kDevices =
    {
        new(0x258A, 0x010C, VgnFamily.Beiying,   VgnChannel.Feature, 0xFF00, 1,   6,  false), // VXE V87pro
        new(0x258A, 0x024E, VgnFamily.Beiying,   VgnChannel.Feature, 0xFF00, 1,   9,  false), // VGN V98pro V3
        new(0x258A, 0x024F, VgnFamily.Beiying,   VgnChannel.Output, 0xFF02, 2,   19, true ), // VGN V98pro V3
        new(0x258A, 0x026A, VgnFamily.Beiying,   VgnChannel.Feature, 0xFF00, 1,   9,  false), // VGN V87 V2
        new(0x258A, 0x027B, VgnFamily.Beiying,   VgnChannel.Output, 0xFF02, 2,   19, true ), // VGN V87 V2
        new(0x258A, 0x027E, VgnFamily.Beiying,   VgnChannel.Feature, 0xFF00, 1,   9,  false), // VGN V98pro V3
        new(0x258A, 0x027F, VgnFamily.Beiying,   VgnChannel.Output, 0xFF02, 2,   19, true ), // VGN V98pro V3
        new(0x3151, 0x502D, VgnFamily.Rongyuan,  VgnChannel.Feature, 0xFFFF, 2,   0,  false), // VGN Neon75 He
        new(0x3151, 0x502F, VgnFamily.Rongyuan,  VgnChannel.Feature, 0xFFFF, 2,   0,  false), // VGN Neon75
        new(0x3151, 0x5054, VgnFamily.Rongyuan,  VgnChannel.Feature, 0xFFFF, 2,   0,  false), // VGN Neon75 Extreme Tri-mode Keyboard
        new(0x3151, 0x5055, VgnFamily.Rongyuan,  VgnChannel.Feature, 0xFFFF, 2,   0,  true ), // VGN Neon75 Extreme 2.4G Dongle
        new(0x3554, 0xF502, VgnFamily.Da,        VgnChannel.Output, 0xFF02, 2,   8,  false),
        new(0x3554, 0xF503, VgnFamily.Da,        VgnChannel.Output, 0xFF02, 2,   8,  true ),
        new(0x3554, 0xF50A, VgnFamily.Da,        VgnChannel.Output, 0xFF02, 2,   8,  false),
        new(0x3554, 0xF50B, VgnFamily.Da,        VgnChannel.Output, 0xFF02, 2,   8,  true ),
        new(0x3554, 0xF511, VgnFamily.Da,        VgnChannel.Output, 0xFF02, 2,   8,  false), // VGN F1 SE
        new(0x3554, 0xFB3D, VgnFamily.Da,        VgnChannel.Output, 0xFF02, 2,   8,  false), // VGN Y2 Ultra
        new(0x3554, 0xFB3E, VgnFamily.Da,        VgnChannel.Output, 0xFF02, 2,   8,  true ), // VGN Y2 Ultra
        new(0x3554, 0xFB49, VgnFamily.Da,        VgnChannel.Output, 0xFF02, 2,   8,  true ), // VGN USB Receiver
        new(0x3554, 0xFB4A, VgnFamily.Da,        VgnChannel.Output, 0xFF02, 2,   8,  true ), // UFO Pro
        new(0x3554, 0xFB4B, VgnFamily.Da,        VgnChannel.Output, 0xFF02, 2,   8,  true ), // UFO Ultra
        new(0x3554, 0xFB50, VgnFamily.Da,        VgnChannel.Output, 0xFF02, 2,   8,  true ), // VGN F1 SE
        new(0x3554, 0xFB51, VgnFamily.Da,        VgnChannel.Output, 0xFF02, 2,   8,  false), // VGN F1 SE
        new(0x3554, 0xFB52, VgnFamily.Da,        VgnChannel.Output, 0xFF02, 2,   8,  true ), // VGN Y2 Master
        new(0x3554, 0xFB53, VgnFamily.Da,        VgnChannel.Output, 0xFF02, 2,   8,  false), // VGN Y2 Master
        new(0x3554, 0xFB54, VgnFamily.Da,        VgnChannel.Output, 0xFF02, 2,   8,  true ), // VGN Y2 Pro Max
        new(0x3554, 0xFB55, VgnFamily.Da,        VgnChannel.Output, 0xFF02, 2,   8,  false), // VGN Y2 Pro Max
        new(0x3554, 0xFB56, VgnFamily.Da,        VgnChannel.Output, 0xFF02, 2,   8,  true ), // VGN F2 Master
        new(0x3554, 0xFB57, VgnFamily.Da,        VgnChannel.Output, 0xFF02, 2,   8,  false), // VGN F2 Master
        new(0x3554, 0xFB58, VgnFamily.Da,        VgnChannel.Output, 0xFF02, 2,   8,  true ), // VGN USB Receiver
        new(0x3554, 0xFB59, VgnFamily.Da,        VgnChannel.Output, 0xFF02, 2,   8,  false), // Dragonfly 3 Master
        new(0x372E, 0x10AC, VgnFamily.King,     VgnChannel.Output, 0xFF10, 16,  32, false), // VGN Dragonfly King
        new(0x372E, 0x10AD, VgnFamily.King,     VgnChannel.Output, 0xFF10, 16,  32, true ), // VGN Dragonfly King
        new(0x373B, 0x1028, VgnFamily.Weisheng,  VgnChannel.Output, 0xFF1C, 146, 4,  false), // VGN S87
        new(0x373B, 0x1029, VgnFamily.Weisheng,  VgnChannel.Output, 0xFF1C, 146, 4,  true ), // VGN S87 Dongle
        new(0x3837, 0x4042, VgnFamily.Yongjiaxin, VgnChannel.Output, 0xFF01, 16, 0,  false), // VGN Dragonfly3 SE
        new(0x391D, 0x1001, VgnFamily.Yongjiaxin, VgnChannel.Output, 0xFF01, 16, 0,  false), // VGN Dragonfly3 SE
        new(0x391D, 0x1003, VgnFamily.Yongjiaxin, VgnChannel.Output, 0xFF01, 16, 0,  false), // VGN Dragonfly3 Pro
        new(0x391D, 0x1005, VgnFamily.Da,        VgnChannel.Output, 0xFF02, 2,   8,  false), // Dragonfly 3 Master
        new(0x391D, 0x100A, VgnFamily.Yongjiaxin, VgnChannel.Output, 0xFF01, 16, 0,  false), // Dragonfly Y2 V2 Pro
        new(0x391D, 0x100B, VgnFamily.Yongjiaxin, VgnChannel.Output, 0xFF01, 16, 0,  false), // Dragonfly Y2 V2 Plus
        new(0x391D, 0x1017, VgnFamily.Yongjiaxin, VgnChannel.Output, 0xFF01, 16, 0,  false), // Dragonfly F1 V2 Pro
        new(0x391D, 0x1019, VgnFamily.Yongjiaxin, VgnChannel.Output, 0xFF01, 16, 0,  false), // Dragonfly F1 V2 SE
        new(0x391D, 0x101B, VgnFamily.LdMs,      VgnChannel.Output, 0xFFA0, 2,   160,false), // Dragonfly F1 V2 Extreme
        new(0x391D, 0x101D, VgnFamily.Da,        VgnChannel.Output, 0xFF02, 2,   8,  false), // Dragonfly 3 MasterGT
        new(0x391D, 0x1023, VgnFamily.Kc2,       VgnChannel.Output, 0xFFC1, 1,   0,  false), // Dragonfly 3 Turbo
        new(0x391D, 0x1024, VgnFamily.Kc2,       VgnChannel.Output, 0xFFC1, 1,   0,  false), // Dragonfly 3 Turbo+
        new(0x391D, 0x1025, VgnFamily.Kc2,       VgnChannel.Output, 0xFFC1, 1,   0,  false), // Dragonfly F1 V5 Turbo
        new(0x391D, 0x1026, VgnFamily.Kc2,       VgnChannel.Output, 0xFFC1, 1,   0,  false), // Dragonfly F1 V5 Turbo+
        new(0x391D, 0x102D, VgnFamily.Da,        VgnChannel.Output, 0xFF02, 2,   8,  true ), // Dragonfly F2 MasterGT
        new(0x391D, 0x102E, VgnFamily.LdMs,      VgnChannel.Output, 0xFFA0, 2,   160,false), // Falcon3 Extreme
        new(0x391D, 0x1032, VgnFamily.Da,        VgnChannel.Output, 0xFF02, 2,   8,  false), // Dragonfly F2 MasterGT
        new(0x391D, 0x1034, VgnFamily.Da,        VgnChannel.Output, 0xFF02, 2,   8,  false), // Dragonfly Y2 V2 MasterGT
        new(0x391D, 0x1035, VgnFamily.Da,        VgnChannel.Output, 0xFF02, 2,   8,  false), // Dragonfly F2 Turbo
        new(0x391D, 0x1036, VgnFamily.Da,        VgnChannel.Output, 0xFF02, 2,   8,  false), // Dragonfly F2 Turbo+
        new(0x391D, 0x1037, VgnFamily.LdMs,      VgnChannel.Output, 0xFFA0, 2,   160,false), // Falcon3 Extreme+
        new(0x391D, 0x1038, VgnFamily.Da,        VgnChannel.Output, 0xFF02, 2,   8,  false), // Dragonfly F1 V2 SE+
        new(0x391D, 0x1039, VgnFamily.Da,        VgnChannel.Output, 0xFF02, 2,   8,  true ), // Dragonfly 3 MINI SE+
        new(0x391D, 0x103C, VgnFamily.Kc2,       VgnChannel.Output, 0xFFC1, 1,   0,  false), // Dragonfly 3 MINI Turbo
        new(0x391D, 0x103D, VgnFamily.Kc2,       VgnChannel.Output, 0xFFC1, 1,   0,  false), // Dragonfly 3 MINI Turbo+
        new(0x391D, 0x1042, VgnFamily.Kc2,       VgnChannel.Output, 0xFFC1, 1,   0,  false), // Dragonfly F1 V5 Air Turbo
        new(0x391D, 0x1043, VgnFamily.Kc2,       VgnChannel.Output, 0xFFC1, 1,   0,  false), // Dragonfly F1 V5 Air Turbo+
        new(0x391D, 0x1045, VgnFamily.Kc2,       VgnChannel.Output, 0xFFC1, 1,   0,  false), // Dragonfly 3 RT+
        new(0x391D, 0x1A01, VgnFamily.Yongjiaxin, VgnChannel.Output, 0xFF01, 16, 0,  true ), // VGN Dragonfly3 SE
        new(0x391D, 0x1A03, VgnFamily.Yongjiaxin, VgnChannel.Output, 0xFF01, 16, 0,  true ), // VGN Dragonfly3 Pro
        new(0x391D, 0x1A05, VgnFamily.Da,        VgnChannel.Output, 0xFF02, 2,   8,  true ), // VGN USB Receiver
        new(0x391D, 0x1A09, VgnFamily.Yongjiaxin, VgnChannel.Output, 0xFF01, 16, 0,  true ), // 2.4G Wireless Mouse
        new(0x391D, 0x1A0A, VgnFamily.Yongjiaxin, VgnChannel.Output, 0xFF01, 16, 0,  true ), // 2.4G Wireless Mouse
        new(0x391D, 0x1A14, VgnFamily.Yongjiaxin, VgnChannel.Output, 0xFF01, 16, 0,  true ), // 2.4G Wireless Mouse
        new(0x391D, 0x1A16, VgnFamily.Yongjiaxin, VgnChannel.Output, 0xFF01, 16, 0,  true ), // 2.4G Wireless Mouse
        new(0x391D, 0x1A18, VgnFamily.LdMs,      VgnChannel.Output, 0xFFA0, 2,   160,true ), // Dragonfly F1 V2 Extreme 2.4G
        new(0x391D, 0x1A1A, VgnFamily.Da,        VgnChannel.Output, 0xFF02, 2,   8,  true ), // Dragonfly 3 MasterGT
        new(0x391D, 0x1A20, VgnFamily.Kc2,       VgnChannel.Output, 0xFFC1, 1,   0,  true ), // Dragonfly 3 Turbo
        new(0x391D, 0x1A21, VgnFamily.Kc2,       VgnChannel.Output, 0xFFC1, 1,   0,  true ), // Dragonfly 3 Turbo+
        new(0x391D, 0x1A22, VgnFamily.Kc2,       VgnChannel.Output, 0xFFC1, 1,   0,  true ), // Dragonfly F1 V5 Turbo 2.4G
        new(0x391D, 0x1A23, VgnFamily.Kc2,       VgnChannel.Output, 0xFFC1, 1,   0,  true ), // Dragonfly F1 V5 Turbo+ 2.4G
        new(0x391D, 0x1A29, VgnFamily.LdMs,      VgnChannel.Output, 0xFFA0, 2,   160,true ), // Falcon3 Extreme+ 2.4G
        new(0x391D, 0x1A2A, VgnFamily.LdMs,      VgnChannel.Output, 0xFFA0, 2,   160,true ), // Falcon3 Extreme 2.4G
        new(0x391D, 0x1A2F, VgnFamily.Da,        VgnChannel.Output, 0xFF02, 2,   8,  true ), // Dragonfly Y2 V2 MasterGT
        new(0x391D, 0x1A30, VgnFamily.Da,        VgnChannel.Output, 0xFF02, 2,   8,  true ), // Dragonfly F2 Turbo
        new(0x391D, 0x1A31, VgnFamily.Da,        VgnChannel.Output, 0xFF02, 2,   8,  true ), // Dragonfly F2 Turbo+
        new(0x391D, 0x1A32, VgnFamily.Da,        VgnChannel.Output, 0xFF02, 2,   8,  true ), // Dragonfly F1 V2 SE+
        new(0x391D, 0x1A33, VgnFamily.Da,        VgnChannel.Output, 0xFF02, 2,   8,  false), // Dragonfly 3 MINI SE+
        new(0x391D, 0x1A35, VgnFamily.Kc2,       VgnChannel.Output, 0xFFC1, 1,   0,  true ), // Dragonfly 3 MINI Turbo
        new(0x391D, 0x1A36, VgnFamily.Kc2,       VgnChannel.Output, 0xFFC1, 1,   0,  true ), // Dragonfly 3 MINI Turbo+
        new(0x391D, 0x1A3B, VgnFamily.Kc2,       VgnChannel.Output, 0xFFC1, 1,   0,  true ), // Dragonfly F1 V5 Air Turbo 2.4G
        new(0x391D, 0x1A3C, VgnFamily.Kc2,       VgnChannel.Output, 0xFFC1, 1,   0,  true ), // Dragonfly F1 V5 Air Turbo+ 2.4G
        new(0x391D, 0x1A3E, VgnFamily.Kc2,       VgnChannel.Output, 0xFFC1, 1,   0,  true ), // Dragonfly 3 RT+
        new(0x391D, 0x2001, VgnFamily.Rongyuan,  VgnChannel.Feature, 0xFFFF, 2,   0,  false), // VGN Neon68 Extreme
        new(0x391D, 0x2003, VgnFamily.Beiying,   VgnChannel.Feature, 0xFF00, 1,   9,  false), // VGN N75 V2
        new(0x391D, 0x2004, VgnFamily.Beiying,   VgnChannel.Feature, 0xFF00, 1,   9,  false), // VGN N75 V2
        new(0x391D, 0x2005, VgnFamily.Beiying,   VgnChannel.Feature, 0xFF00, 1,   9,  false), // VGN V108
        new(0x391D, 0x2006, VgnFamily.Beiying,   VgnChannel.Feature, 0xFF00, 1,   9,  false), // VGN V108
        new(0x391D, 0x200D, VgnFamily.Rongyuan,  VgnChannel.Feature, 0xFFFF, 2,   0,  false), // VGN Neon75 Air
        new(0x391D, 0x200F, VgnFamily.Rongyuan,  VgnChannel.Feature, 0xFFFF, 2,   0,  false), // VGN Neon75 Air
        new(0x391D, 0x2016, VgnFamily.Rongyuan,  VgnChannel.Feature, 0xFFFF, 2,   0,  false), // VGN Neon75 Turbo
        new(0x391D, 0x2A01, VgnFamily.Beiying,   VgnChannel.Output, 0xFF02, 2,   19, true ), // VGN N75 V2
        new(0x391D, 0x2A02, VgnFamily.Beiying,   VgnChannel.Output, 0xFF02, 2,   19, true ), // VGN V108
        new(0x391D, 0x2A05, VgnFamily.Rongyuan,  VgnChannel.Feature, 0xFFFF, 2,   0,  true ), // VGN Neon75 Air 2.4G
        new(0x391D, 0x2A07, VgnFamily.Rongyuan,  VgnChannel.Feature, 0xFFFF, 2,   0,  true ), // VGN Neon75 Turbo2.4G
        new(0x9981, 0x6002, VgnFamily.King,     VgnChannel.Output, 0xFF10, 16,  32, false), // VGN Dragonfly King
        new(0x9981, 0x7002, VgnFamily.King,     VgnChannel.Output, 0xFF10, 16,  32, true ), // VGN Dragonfly King
        new(0xA8A4, 0x2355, VgnFamily.Tjx,      VgnChannel.Output, 0xFF01, 16,  240,false), // VGN N87
        new(0xA8A5, 0x2255, VgnFamily.Tjx,      VgnChannel.Output, 0xFF01, 16,  240,true ), // VGN N87
    };

    public static void Poll(PollContext ctx)
    {
        try { PollHeadset(ctx); PollClient(ctx); } catch { /* 安静失败：设备异常不抛出到轮询引擎 */ }
    }

    // -----------------------------------------------------------------------------------------
    // ZHOU 协议耳机
    // -----------------------------------------------------------------------------------------

    private static bool ParseZhouBattery(byte[] r, ref int percent)
    {
        if (r.Length >= 3 && r[0] == kZhouReportId && r[1] == kZhouReadBattery)
        {
            percent = r[2];
        }
        else if (r.Length >= 2 && r[0] == kZhouReadBattery)
        {
            percent = r[1];
        }
        else
        {
            return false;
        }
        return percent <= 100;
    }

    private static bool QueryZhou(HidCollection c, ref int percent)
    {
        using var d = HidDev.Open(c);
        if (d == null) return false;
        d.Flush();
        // 请求：报告号 0x55，随后 0x65 0x01；集合无中断 OUT 管道，走输出报告，应答是下一帧输入报告。
        byte[] cmd = { kZhouReportId, kZhouReadBattery, 0x01 };
        int n = d.SetOutputAndRead(cmd, out byte[] r, 500);
        if (n < 0) return false;
        if (ParseZhouBattery(r, ref percent)) return true;

        // 电量帧可能排在其它通知之后，继续短时间监听。
        long end = Environment.TickCount64 + 300;
        while (end - Environment.TickCount64 > 0)
        {
            int left = (int)(end - Environment.TickCount64);
            var r2 = d.Read(left);
            if (r2 == null) break;
            if (ParseZhouBattery(r2, ref percent)) return true;
        }
        return false;
    }

    private static void PollHeadset(PollContext ctx)
    {
        if (ctx.IsClaimed(kZhouVid, kZhouPid)) return;
        foreach (var c in ctx.Find(kZhouVid, kZhouPid,
            c => c.UsagePage == 0x000C && c.Usage == 0x0001 && c.OutLen >= 63 && c.InLen >= 3))
        {
            int pct = -1;
            if (!QueryZhou(c, ref pct)) continue;

            var s = new DeviceStatus
            {
                Key = "vgn:zhou",
                Name = BatteryUtil.HidProduct(c),
                Kind = DeviceKind.Headset,
                Via = "2.4 GHz receiver",
                Percent = BatteryUtil.Clamp100(pct),
                GraceSec = 1800, // 耳机唤醒时接收器才应答，否则保留上一次读数
            };
            if (string.IsNullOrEmpty(s.Name)) s.Name = "VGN OMNISOUND (ZHOUTING)";
            ctx.Add(s, kZhouVid, kZhouPid);
            break;
        }
    }

    // -----------------------------------------------------------------------------------------
    // 请求构造 / 应答解码
    // -----------------------------------------------------------------------------------------

    private static int FindEntry(ushort vid, ushort pid)
    {
        for (int i = 0; i < kDevices.Length; i++)
            if (kDevices[i].Vid == vid && kDevices[i].Pid == pid) return i;
        return -1;
    }

    private static string FamilyKey(VgnFamily f)
    {
        int i = (int)f;
        return i < kFamilyKeys.Length ? kFamilyKeys[i] : "vgn";
    }

    private static byte WireReportId(VgnEntry e) => e.Family == VgnFamily.Kc2 ? (byte)179 : e.ReportId;

    private static (byte first, byte second) ReplyIds(VgnEntry e)
    {
        switch (e.Family)
        {
            case VgnFamily.Kc2: return ((byte)179, (byte)181);
            case VgnFamily.Beiying:
                return e.Channel == VgnChannel.Feature ? ((byte)6, (byte)9) : ((byte)19, (byte)0);
            default: return (WireReportId(e), (byte)0);
        }
    }

    private static byte DaChecksum(byte[] frame, byte reportId)
    {
        uint sum = 0;
        for (int i = 0; i < 15; i++) sum += frame[i];
        return (byte)(((85 - (sum & 0xFF)) - reportId) & 0xFF);
    }

    private static byte RongyuanChecksum(byte[] frame)
    {
        uint sum = 0;
        for (int i = 0; i < 7; i++) sum += frame[i];
        return (byte)((255 - (sum & 0xFF)) & 0xFF);
    }

    private static bool StartsWithReportId(byte[] reply, byte[] ids)
    {
        if (reply.Length < 2) return false;
        foreach (byte id in ids)
            if (id != 0 && reply[0] == id) return true;
        return false;
    }

    private static int SkipReportId(byte[] reply, byte reportId) =>
        StartsWithReportId(reply, new[] { reportId }) ? 1 : 0;

    private static bool Plausible(int level) => level >= 0 && level <= 100;

    // 各族请求构造：返回写入 body 的字节数；调用方在前补报告号，HidDev 按报告长度补零。
    private static int BuildRequest(VgnEntry e, byte[] body, int cap)
    {
        switch (e.Family)
        {
            case VgnFamily.Da: return BuildDa(body, cap, 4, WireReportId(e));
            case VgnFamily.King: return BuildKing(body, cap, 8);
            case VgnFamily.Kc2: return BuildKc2(body, cap, 6);
            case VgnFamily.LdMs: return BuildLdMs(body, cap, 2, 37);
            case VgnFamily.Yongjiaxin: return BuildYongjiaxin(body, cap, 0x30);
            case VgnFamily.Tjx: return BuildTjx(body, cap, 0x30);
            case VgnFamily.Weisheng: return BuildWeisheng(body, cap, 26);
            case VgnFamily.Beiying:
                return e.Channel == VgnChannel.Feature
                    ? BuildBeiyingFeature(body, cap, 135)
                    : BuildBeiyingOutput(body, cap, 0x4A, 0x01, WireReportId(e));
            case VgnFamily.Rongyuan: return BuildRongyuan(body, cap, 130);
        }
        return 0;
    }

    private static int BuildDa(byte[] outBuf, int cap, byte cmd, byte reportId)
    {
        if (cap < 16) return 0;
        Array.Clear(outBuf, 0, 16);
        outBuf[0] = cmd; // 3 = DeviceOnLine，4 = BatteryLevel
        outBuf[15] = DaChecksum(outBuf, reportId);
        return 16;
    }

    private static int BuildKing(byte[] outBuf, int cap, byte cmd)
    {
        if (cap < 8) return 0;
        Array.Clear(outBuf, 0, 8);
        outBuf[0] = 0x11;
        outBuf[2] = 0x01;
        outBuf[3] = 0x01;
        outBuf[5] = 0x01;
        outBuf[7] = cmd; // 8 = GetUserMouseConfig（同时携带电量）
        return 8;
    }

    private static int BuildKc2(byte[] outBuf, int cap, byte cmd)
    {
        if (cap < 32) return 0;
        Array.Clear(outBuf, 0, 32);
        outBuf[0] = cmd; // 6 = GetDeviceInfo
        return 32;
    }

    private static int BuildLdMs(byte[] outBuf, int cap, byte cmd, byte sub)
    {
        if (cap < 32) return 0;
        Array.Clear(outBuf, 0, 32);
        outBuf[0] = cmd; // 2 = GetDeviceInfo
        outBuf[1] = sub; // 37 = battery
        return 32;
    }

    private static int BuildYongjiaxin(byte[] outBuf, int cap, byte cmd)
    {
        if (cap < 64) return 0;
        Array.Clear(outBuf, 0, 64);
        outBuf[0] = 0x55;
        outBuf[1] = cmd; // 0x30 = GetBattery
        return 64;
    }

    private static int BuildTjx(byte[] outBuf, int cap, byte cmd)
    {
        if (cap < 63) return 0;
        Array.Clear(outBuf, 0, 63);
        outBuf[0] = cmd;   // 0x30 = GetBattery
        outBuf[1] = 0x02; // 协议版本标记
        outBuf[3] = 2;    // 载荷长度；读请求校验和字节 2 留零
        return 63;
    }

    private static int BuildWeisheng(byte[] outBuf, int cap, byte cmd)
    {
        // 客户端这里只发 7 字节：[0][0][command][6][0][0][0]。
        if (cap < 7) return 0;
        outBuf[0] = 0;
        outBuf[1] = 0;
        outBuf[2] = cmd; // 26 = GetBatterLevel
        outBuf[3] = 6;
        outBuf[4] = 0;
        outBuf[5] = 0;
        outBuf[6] = 0;
        return 7;
    }

    private static int BuildBeiyingFeature(byte[] outBuf, int cap, byte cmd)
    {
        // 520 字节特征报告：[cmd][0][0][1][0][2][0] 后补零。
        if (cap < 520) return 0;
        Array.Clear(outBuf, 0, 520);
        outBuf[0] = cmd; // 135 = 有线 N75V2 / V87Pro 的 GetBattery
        outBuf[3] = 0x01;
        outBuf[5] = 0x02;
        return 520;
    }

    private static int BuildBeiyingOutput(byte[] outBuf, int cap, byte cmd, byte sub, byte reportId)
    {
        // 2.4G 接收器通道的 19 字节帧，末尾 (reportId + sum) & 0xFF。
        if (cap < 19) return 0;
        Array.Clear(outBuf, 0, 19);
        outBuf[0] = cmd; // 74 = battery
        outBuf[1] = sub;
        uint sum = reportId;
        for (int i = 0; i < 18; i++) sum += outBuf[i];
        outBuf[18] = (byte)(sum & 0xFF);
        return 19;
    }

    private static int BuildRongyuan(byte[] outBuf, int cap, byte cmd)
    {
        if (cap < 64) return 0;
        Array.Clear(outBuf, 0, 64);
        outBuf[0] = cmd; // 130 = GetBatterLevel
        outBuf[7] = RongyuanChecksum(outBuf);
        return 64;
    }

    // ---- 应答解码 -----------------------------------------------------------------------------

    private static Reading DecodeDa(byte[] reply, byte reportId)
    {
        var r = new Reading();
        int off = SkipReportId(reply, reportId);
        if (reply.Length < off + 9) return r;
        var d = reply[off..];
        if (d[0] != 4) return r; // 不是 BatteryLevel 应答
        int level = d[5];
        if (!Plausible(level)) return r;
        r.Answered = true;
        r.Percent = level;
        r.Charging = d[6] == 1;
        r.Millivolts = (d[7] << 8) | d[8];
        return r;
    }

    private static Reading DecodeKing(byte[] reply, byte reportId)
    {
        var r = new Reading();
        int off = SkipReportId(reply, reportId);
        // 客户端从字节 7 切片读配置块，电量在块内第 9 字节。
        if (reply.Length < off + 7 + 10) return r;
        var d = reply[(off + 7)..];
        if (d[0] != 8) return r; // GetUserMouseConfig
        int level = d[9];
        if (!Plausible(level)) return r;
        r.Answered = true;
        r.Percent = level;
        r.Wired = (d[8] & 0x02) == 0;
        r.Charging = r.Wired;
        return r;
    }

    private static Reading DecodeKc2(byte[] reply, byte reportId)
    {
        var r = new Reading();
        int off = SkipReportId(reply, reportId);
        if (reply.Length < off + 20) return r;
        var d = reply[off..];
        if (d[0] != 6) return r; // GetDeviceInfo
        int level = 127 & d[19];
        if (!Plausible(level)) return r;
        r.Answered = true;
        r.Percent = level;
        return r;
    }

    private static Reading DecodeLdMs(byte[] reply, byte reportId)
    {
        var r = new Reading();
        int off = SkipReportId(reply, reportId);
        if (reply.Length < off + 3) return r;
        var d = reply[off..];
        // 配对的 GetDeviceInfo 应答（code 2, sub 37）或未请求的 0x50 状态帧。
        if (d[0] == 2 && d[1] == 37)
        {
            int level = d[2];
            if (!Plausible(level)) return r;
            r.Answered = true;
            r.Percent = level;
            return r;
        }
        if (d[0] == 0x50 && reply.Length >= off + 8)
        {
            int level = d[7];
            if (!Plausible(level)) return r;
            r.Answered = true;
            r.Percent = level;
            r.Wired = d[1] == 0 && d[2] == 0;
            r.Charging = r.Wired;
        }
        return r;
    }

    private static Reading DecodeYongjiaxin(byte[] reply, byte reportId)
    {
        var r = new Reading();
        int off = SkipReportId(reply, reportId);
        if (reply.Length < off + 10) return r;
        var d = reply[off..];
        if (d[0] != 0x55 || d[1] != 0x30) return r;
        // 客户端跳到帧内字节 8：[0] 电量，[1] 有线链路置位。
        int level = d[8];
        if (!Plausible(level)) return r;
        r.Answered = true;
        r.Percent = level;
        r.Wired = d[9] == 1;
        r.Charging = r.Wired;
        return r;
    }

    private static Reading DecodeTjx(byte[] reply, byte reportId)
    {
        var r = new Reading();
        int off = SkipReportId(reply, reportId);
        if (reply.Length < off + 9) return r;
        var d = reply[off..];
        if (d[0] != 0x30 || d[1] != 0x02) return r;
        if (d[3] < 2) return r; // 零载荷不是电量应答
        int level = d[7];
        if (!Plausible(level)) return r;
        r.Answered = true;
        r.Percent = level;
        r.Charging = d[8] == 1;
        return r;
    }

    private static Reading DecodeWeisheng(byte[] reply, byte reportId)
    {
        var r = new Reading();
        int off = SkipReportId(reply, reportId);
        if (reply.Length < off + 9) return r;
        var d = reply[off..];
        if (d[2] != 26) return r;    // 本族应答在 +2 回显命令
        if (d[3] == 0xFF) return r;   // 拒绝：板子休眠（或配置块无效）
        int level = d[7];
        if (!Plausible(level)) return r;
        r.Answered = true;
        r.Percent = level;
        return r;
    }

    private static Reading DecodeBeiyingFeature(byte[] reply)
    {
        var r = new Reading();
        byte[] ids = { 6, 9 };
        int off = StartsWithReportId(reply, ids) ? 1 : 0;
        if (reply.Length < off + 9) return r;
        // 特征报告 [0] 无命令回显：电量直接在 +8。
        int level = reply[off + 8];
        if (!Plausible(level)) return r;
        r.Answered = true;
        r.Percent = level;
        return r;
    }

    private static Reading DecodeBeiyingOutput(byte[] reply)
    {
        var r = new Reading();
        byte[] ids = { 19 };
        int off = StartsWithReportId(reply, ids) ? 1 : 0;
        if (reply.Length < off + 5) return r;
        var d = reply[off..];
        if (d[0] != 0x4A) return r; // 电量应答标记
        int level = d[4];
        if (!Plausible(level)) return r;
        r.Answered = true;
        r.Percent = level;
        return r;
    }

    private static Reading DecodeRongyuan(byte[] reply)
    {
        var r = new Reading();
        if (reply.Length <= 0) return r;
        var d = reply;
        // GetBatterLevel(130) 通常命令在前、电量在后；部分 SKU 直接给裸电量，
        // 该形状也接受，但仅限数值本身是百分比，避免把状态帧误判成 0x51=81%。
        if (reply.Length >= 2 && d[0] == 130 && Plausible(d[1]))
        {
            r.Answered = true;
            r.Percent = d[1];
            return r;
        }
        if (Plausible(d[0]) && d[0] != 130)
        {
            r.Answered = true;
            r.Percent = d[0];
        }
        return r;
    }

    private static Reading Decode(VgnEntry e, byte[] reply)
    {
        (byte first, byte second) = ReplyIds(e);
        Reading Pick(byte reportId)
        {
            switch (e.Family)
            {
                case VgnFamily.Da: return DecodeDa(reply, reportId);
                case VgnFamily.King: return DecodeKing(reply, reportId);
                case VgnFamily.Kc2: return DecodeKc2(reply, reportId);
                case VgnFamily.LdMs: return DecodeLdMs(reply, reportId);
                case VgnFamily.Yongjiaxin: return DecodeYongjiaxin(reply, reportId);
                case VgnFamily.Tjx: return DecodeTjx(reply, reportId);
                case VgnFamily.Weisheng: return DecodeWeisheng(reply, reportId);
                case VgnFamily.Beiying:
                    return e.Channel == VgnChannel.Feature ? DecodeBeiyingFeature(reply) : DecodeBeiyingOutput(reply);
                case VgnFamily.Rongyuan: return DecodeRongyuan(reply);
            }
            return new Reading();
        }

        var r = Pick(first);
        if (!r.Answered && second != 0) r = Pick(second);
        return r;
    }

    // ---- 收发流程 -----------------------------------------------------------------------------

    private static byte[] WithReportId(byte reportId, byte[] body, int len)
    {
        var w = new byte[len + 1];
        w[0] = reportId;
        Array.Copy(body, 0, w, 1, len);
        return w;
    }

    // 读到一帧能解码的应答，或超时；无关帧（鼠标移动、按键）直接跳过。
    private static bool ReadReading(HidDev d, VgnEntry e, ref Reading outReading, int timeoutMs)
    {
        long end = Environment.TickCount64 + timeoutMs;
        for (;;)
        {
            long left = end - Environment.TickCount64;
            if (left <= 0) return false;
            var r = d.Read((int)left);
            if (r == null) return false;
            var got = Decode(e, r);
            if (got.Answered)
            {
                outReading = got;
                return true;
            }
        }
    }

    private static bool QueryOutput(HidDev d, VgnEntry e, ref Reading outReading, int timeoutMs)
    {
        var body = new byte[560];
        int len = BuildRequest(e, body, body.Length);
        if (len == 0) return false;
        d.Flush();
        if (!d.Write(WithReportId(WireReportId(e), body, len))) return false;
        return ReadReading(d, e, ref outReading, timeoutMs);
    }

    private static bool QueryFeature(HidDev d, VgnEntry e, ref Reading outReading, int timeoutMs)
    {
        var body = new byte[560];
        int len = BuildRequest(e, body, body.Length);
        if (len == 0) return false;
        if (!d.SetFeature(WithReportId(WireReportId(e), body, len))) return false;
        // 键盘族在请求到达后才组装应答。
        Thread.Sleep(Math.Min(timeoutMs, 400) / 4);
        for (int attempt = 0; attempt < 3; attempt++)
        {
            var rep = d.GetFeature(WireReportId(e));
            if (rep == null) return false;
            var got = Decode(e, rep);
            if (got.Answered)
            {
                outReading = got;
                return true;
            }
            Thread.Sleep(60);
        }
        return false;
    }

    // Neon75 族把设备应答暂存在接收器里，需用 0xF7（读队列状态，字节 1 是接收器自己看到的电量）
    // 和 0xFC（取设备载荷）取回；两者只读，不发 2.4G 键盘就不应答。
    private static bool RongyuanFetch(HidDev d, ref Reading outReading)
    {
        var frame = new byte[64];
        frame[0] = 0xF7;
        frame[7] = (byte)((255 - frame[0]) & 0xFF);
        if (!d.SetFeature(WithReportId(0, frame, 64))) return false;
        Thread.Sleep(150);
        var r = d.GetFeature(0);
        if (r == null || r.Length < 2) return false;
        // GetFeature(0) 返回以自身 id 字节开头的报告，电量在 r[1]，r[5] 为 0 表示忙碌。
        int level = r.Length > 1 ? r[1] : -1;
        if (level >= 0 && level <= 100)
        {
            outReading.Answered = true;
            outReading.Percent = level;
        }
        // 把设备载荷排入队列，随后的 GetFeature(130) 才能解码。
        frame[0] = 0xFC;
        frame[7] = (byte)((255 - frame[0]) & 0xFF);
        d.SetFeature(WithReportId(0, frame, 64));
        Thread.Sleep(30);
        return outReading.Answered;
    }

    private static bool IsKeyboardFamily(VgnFamily f) =>
        f == VgnFamily.Tjx || f == VgnFamily.Weisheng || f == VgnFamily.Beiying || f == VgnFamily.Rongyuan;

    private static string KindName(VgnEntry e, string product)
    {
        if (IsKeyboardFamily(e.Family))
            return string.IsNullOrEmpty(product) ? "VGN wireless keyboard" : product;
        return string.IsNullOrEmpty(product) ? "VGN wireless mouse" : product;
    }

    private static DeviceKind KindOf(VgnEntry e) =>
        IsKeyboardFamily(e.Family) ? DeviceKind.Keyboard : DeviceKind.Mouse;

    private static void PollClient(PollContext ctx)
    {
        // 每个不同产品号只尝试一次；表里同时保留有线与接收器 id。
        var products = new List<(ushort Vid, ushort Pid)>();
        foreach (var c in ctx.Colls)
        {
            if (FindEntry(c.Vid, c.Pid) < 0) continue;
            if (!products.Contains((c.Vid, c.Pid))) products.Add((c.Vid, c.Pid));
        }

        foreach (var (vid, pid) in products)
        {
            int idx = FindEntry(vid, pid);
            if (idx < 0 || ctx.IsClaimed(vid, pid)) continue;
            var e = kDevices[idx];

            foreach (var c in ctx.Find(vid, pid, c =>
            {
                if (c.UsagePage != e.UsagePage || c.Usage != e.Usage) return false;
                if (e.Channel == VgnChannel.Feature) return c.FeatLen >= 9;
                return c.OutLen >= 8 && c.InLen >= 8;
            }))
            {
                using var d = e.Channel == VgnChannel.Feature ? HidDev.OpenFeatureOnly(c) : HidDev.Open(c);
                if (d == null) continue;

                var reading = new Reading();
                bool feature = e.Channel == VgnChannel.Feature;
                bool ok = feature
                    ? QueryFeature(d, e, ref reading, 1000)
                    : QueryOutput(d, e, ref reading, 1000);

                // Da 鼠标上电前要先探一次在线状态，休眠鼠标会忽略首条请求；重试一次即可。
                if (!ok)
                {
                    if (e.Family == VgnFamily.Da)
                    {
                        var probe = new byte[16];
                        if (BuildDa(probe, 16, 3, WireReportId(e)) > 0)
                            d.Write(WithReportId(WireReportId(e), probe, 16));
                        ReadReading(d, e, ref reading, 300);
                    }
                    else if (e.Family == VgnFamily.Rongyuan)
                    {
                        RongyuanFetch(d, ref reading);
                        ok = reading.Answered;
                    }
                    if (!ok && e.Family != VgnFamily.Rongyuan)
                        ok = feature
                            ? QueryFeature(d, e, ref reading, 900)
                            : QueryOutput(d, e, ref reading, 900);
                }
                if (!ok) continue;

                var s = new DeviceStatus
                {
                    Key = "vgn:" + BatteryUtil.Hex4(vid) + ":" + BatteryUtil.Hex4(pid) + ":" + FamilyKey(e.Family),
                    Name = KindName(e, BatteryUtil.HidProduct(c)),
                    Kind = KindOf(e),
                    Via = e.Receiver ? "2.4 GHz receiver" : (reading.Wired ? "USB cable" : "USB"),
                    Percent = reading.Percent,
                    Charging = reading.Charging,
                    Millivolts = reading.Millivolts,
                    GraceSec = 1800, // VGN 设备隔几秒才刷新一次电量，设备小憩时跨 60 s 轮询保留上一次读数
                };
                ctx.Add(s, vid, pid);
                break;
            }
        }
    }
}
