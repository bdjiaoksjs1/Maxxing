using System;
using System.Collections.Generic;

namespace Maxxing.Services.Battery;

/// <summary>
/// 8BitDo 无线手柄与键盘（VID 2DC8）。
/// 1. D-input/蓝牙手柄输入报告（usage page 0001、usage 0005/0004，报告号 01/04，byte 14 低 7 位为电量、bit7 为充电）：
///    6012 / 202F / 202E / 301B / 301A / 310A / 6009 / 6003 / 6006 / 6001 / 6101 / 6000 / 6100 / 3106 等。
/// 2. 厂商配置/遥测通道（page FF7A/FFA0、usage 0001、64 字节，输出 81 / 输入 02）：310B、6012、6013、3012、3013、3109、6007 等。
/// 3. 键盘（Retro 87：接收器 202E、线材 2028），按键盘集合 0001:0006 识别，先于手柄轮询。
/// 协议出处：SDL SDL_hidapi_8bitdo.c；MiguelSanzBr/8bitdo-ultimate2-linux docs/PROTOCOL.md；docs/8bitdo_retro87.md。
/// </summary>
public static class Driver_EightBitDo
{
    private const ushort kVid = 0x2DC8;
    private const ushort kPidDongle = 0x6013;
    private const ushort kPidDongle24GIdle = 0x3109;
    private const int kReportLen = 34; // Ultimate 2 v1.02 固件发 12 字节无电量报告

    private sealed class Model
    {
        public ushort Pid;
        public string? Name; // null：使用 USB 产品名
        public bool NeedsFeature06;
    }

    private static readonly Model[] kModels =
    {
        new() { Pid = 0x310B, Name = "8BitDo Ultimate 2 Wireless", NeedsFeature06 = false },
        new() { Pid = 0x6012, Name = "8BitDo Ultimate 2 Wireless", NeedsFeature06 = false },
        new() { Pid = 0x6013, Name = "8BitDo Ultimate 2 Wireless", NeedsFeature06 = false },
        new() { Pid = 0x202F, Name = "8BitDo Ultimate 3-mode", NeedsFeature06 = false },
        new() { Pid = 0x202E, Name = "8BitDo Ultimate 3-mode", NeedsFeature06 = false },
        new() { Pid = 0x301B, Name = "8BitDo Ultimate 2C Wireless", NeedsFeature06 = false },
        new() { Pid = 0x301A, Name = "8BitDo Ultimate 2C Wireless", NeedsFeature06 = false },
        new() { Pid = 0x310A, Name = "8BitDo Ultimate 2C Wireless", NeedsFeature06 = false },
        new() { Pid = 0x3012, Name = "8BitDo Ultimate 2.4G", NeedsFeature06 = false },
        new() { Pid = 0x3013, Name = "8BitDo Ultimate 2.4G", NeedsFeature06 = false },
        new() { Pid = 0x3109, Name = "8BitDo Ultimate 2.4G", NeedsFeature06 = false },
        new() { Pid = 0x6007, Name = "8BitDo Ultimate Bluetooth", NeedsFeature06 = false },
        new() { Pid = 0x6009, Name = "8BitDo Pro 3", NeedsFeature06 = true },
        new() { Pid = 0x6003, Name = "8BitDo Pro 2", NeedsFeature06 = true },
        new() { Pid = 0x6006, Name = "8BitDo Pro 2", NeedsFeature06 = true },
        new() { Pid = 0x6001, Name = "8BitDo SN30 Pro", NeedsFeature06 = true },
        new() { Pid = 0x6101, Name = "8BitDo SN30 Pro", NeedsFeature06 = true },
        new() { Pid = 0x6000, Name = "8BitDo SF30 Pro", NeedsFeature06 = true },
        new() { Pid = 0x6100, Name = "8BitDo SF30 Pro", NeedsFeature06 = true },
        new() { Pid = 0x3106, Name = null, NeedsFeature06 = false },
    };

    private sealed class KeyboardModel
    {
        public ushort Pid;
        public string Name = "";
        public string Key = "";
        public bool Cable;
    }

    private static readonly KeyboardModel[] kKeyboards =
    {
        new() { Pid = 0x202E, Name = "8BitDo Retro 87 Keyboard", Key = "8bitdo:retro87", Cable = false },
        new() { Pid = 0x2028, Name = "8BitDo Retro 87 Keyboard", Key = "8bitdo:retro87", Cable = true },
    };

    private static int g_lastUltimate2Pct = -1;

    private static Model? FindModel(ushort pid)
    {
        foreach (var m in kModels)
            if (m.Pid == pid) return m;
        return null;
    }

    private static bool IsUltimate2(ushort pid) => pid == 0x310B || pid == 0x6012 || pid == 0x6013;

    private static string ModelName(HidCollection c)
    {
        var m = FindModel(c.Pid);
        if (m != null && m.Name != null) return m.Name;
        string prod = BatteryUtil.HidProduct(c);
        if (!string.IsNullOrEmpty(prod))
        {
            if (prod.StartsWith("8BitDo", StringComparison.Ordinal) || prod.StartsWith("8Bitdo", StringComparison.Ordinal))
                return prod;
            return "8BitDo " + prod;
        }
        return "8BitDo Wireless Controller";
    }

    private static bool QueryVendor(HidDev d, byte[] req, byte cmdLo, byte cmdHi, out byte[] r)
    {
        d.Flush();
        r = Array.Empty<byte>();
        if (!d.Write(req)) return false;
        long end = Environment.TickCount64 + 300;
        while (end - Environment.TickCount64 > 0)
        {
            int left = (int)(end - Environment.TickCount64);
            var rr = d.Read(left);
            if (rr == null || rr.Length < 19) break;
            r = rr;
            if (r[0] == 0x02 && r[1] == 0x04 && r[4] == cmdLo && r[5] == cmdHi) return true;
        }
        return false;
    }

    private static bool PollVendorCollection(HidCollection c, DeviceStatus s)
    {
        using var d = HidDev.Open(c);
        if (d == null) return false;

        bool ult2 = IsUltimate2(c.Pid);
        s.Key = ult2 ? "8bitdo:ultimate2" : "8bitdo:" + BatteryUtil.Hex4(c.Pid);
        s.Name = ModelName(c);
        s.Kind = DeviceKind.Gamepad;
        s.Via = "2.4 GHz dongle or USB";
        s.GraceSec = 1800;

        byte[] r;
        bool wired = false;
        bool isDongle = false;
        if (QueryVendor(d, new byte[] { 0x81, 0x04, 0x00, 0x01 }, 0x00, 0x01, out r) && r.Length >= 24)
        {
            ushort internalPid = (ushort)(r[22] | (r[23] << 8));
            isDongle = internalPid == kPidDongle || internalPid == kPidDongle24GIdle;
            wired = !isDongle;
        }

        if (wired)
        {
            s.Via = "USB cable";
            s.Connected = true;
            s.Charging = true;
            if (QueryVendor(d, new byte[] { 0x81, 0x04, 0x21, 0x01, 0x00, 0x00, 0x06 }, 0x21, 0x01, out r))
            {
                int pct = r[18] & 0x7F;
                if (pct > 0 && pct <= 100)
                {
                    s.Percent = pct;
                    if (ult2) g_lastUltimate2Pct = pct;
                    return true;
                }
            }
            if (ult2 && g_lastUltimate2Pct >= 0) s.Percent = g_lastUltimate2Pct;
            return true;
        }

        bool linkedKnown = false;
        bool linked = true;
        if (QueryVendor(d, new byte[] { 0x81, 0x04, 0x20, 0x01 }, 0x20, 0x01, out r))
        {
            linkedKnown = true;
            linked = r[18] != 0;
        }

        if ((!linkedKnown || linked) &&
            QueryVendor(d, new byte[] { 0x81, 0x04, 0x21, 0x01, 0x00, 0x00, 0x06 }, 0x21, 0x01, out r))
        {
            int pct = r[18] & 0x7F;
            if (pct > 0 && pct <= 100)
            {
                s.Via = "2.4 GHz dongle";
                s.Connected = true;
                s.Percent = pct;
                s.Charging = (r[18] & 0x80) != 0 && pct < 100;
                if (ult2) g_lastUltimate2Pct = pct;
                return true;
            }
        }

        if (isDongle || c.Pid == kPidDongle || c.Pid == kPidDongle24GIdle)
        {
            if (ult2 && g_lastUltimate2Pct >= 0)
            {
                s.Connected = true;
                s.Percent = -1;
                s.Asleep = true;
            }
            else
            {
                s.Connected = false;
            }
            return true;
        }
        return false;
    }

    private static bool PollDInputGamepad(HidCollection c, DeviceStatus s)
    {
        var m = FindModel(c.Pid);
        HidDev? d = null;
        if (m != null && m.NeedsFeature06 && c.FeatLen > 0)
        {
            d = HidDev.Open(c);
            if (d != null) d.GetFeature(0x06);
        }
        if (d == null) d = HidDev.OpenReadOnly(c);
        if (d == null) return false;
        using var ddev = d;

        int minLen = c.Pid == 0x6012 ? kReportLen : 15;
        byte[] last = Array.Empty<byte>();
        bool found = false;
        long end = Environment.TickCount64 + 600;
        while (!found && end - Environment.TickCount64 > 0)
        {
            var rr = ddev.Read(100);
            if (rr != null && rr.Length >= minLen && (rr[0] == 0x01 || rr[0] == 0x04) && (rr[14] & 0x7F) <= 100)
            {
                found = true;
                last = rr;
            }
        }
        if (!found) return false;
        byte[] r = last;

        bool ult2 = IsUltimate2(c.Pid);
        s.Key = ult2 ? "8bitdo:ultimate2" : "8bitdo:" + BatteryUtil.Hex4(c.Pid);
        s.Name = ModelName(c);
        s.Kind = DeviceKind.Gamepad;
        s.Via = c.Path.Contains("00001124", StringComparison.Ordinal) || c.Path.Contains("00001812", StringComparison.Ordinal)
            ? "Bluetooth"
            : "2.4 GHz dongle or USB";
        s.Percent = r[14] & 0x7F;
        s.Charging = (r[14] & 0x80) != 0 && s.Percent < 100;
        s.GraceSec = 180;
        if (ult2 && s.Percent > 0) g_lastUltimate2Pct = s.Percent;
        return true;
    }

    private static KeyboardModel? FindKeyboard(ushort pid)
    {
        foreach (var m in kKeyboards)
            if (m.Pid == pid) return m;
        return null;
    }

    private static bool HasKeyboardCollection(PollContext ctx, ushort pid)
    {
        foreach (var c in ctx.Colls)
            if (c.Vid == kVid && c.Pid == pid && c.UsagePage == 0x01 && c.Usage == 0x06) return true;
        return false;
    }

    private static bool IsGamepad(PollContext ctx, ushort pid)
    {
        foreach (var c in ctx.Colls)
            if (c.Vid == kVid && c.Pid == pid && c.UsagePage == 0x01 && (c.Usage == 0x04 || c.Usage == 0x05)) return true;
        return false;
    }

    // 返回：0 = 应答了 cmd；1 = "不可用"（02 04 C0）；-1 = 无应答。
    private static int KeyboardQuery(HidDev d, byte cmd, out byte[] r)
    {
        d.Flush();
        r = Array.Empty<byte>();
        if (!d.Write(new byte[] { 0x81, 0x04, cmd })) return -1;
        long end = Environment.TickCount64 + 300;
        while (end - Environment.TickCount64 > 0)
        {
            int left = (int)(end - Environment.TickCount64);
            var rr = d.Read(left);
            if (rr == null || rr.Length < 3) break;
            r = rr;
            if (r[0] != 0x02 || r[1] != 0x04) continue;
            if (r[2] == 0xC0) return 1;
            if (r.Length >= 11 && r[2] == 0x03 && r[3] == cmd) return 0;
        }
        return -1;
    }

    private static bool PollKeyboard(HidCollection c, DeviceStatus s)
    {
        using var d = HidDev.Open(c);
        if (d == null) return false;
        var km = FindKeyboard(c.Pid);
        bool cable = km != null && km.Cable;

        byte[] r;
        if (!cable)
        {
            int link = KeyboardQuery(d, 0x0B, out r);
            if (link == 1 || (link == 0 && r[10] == 0))
            {
                s.Connected = false; // 键盘关机或在线材上（由线材条目上报）
                return true;
            }
        }
        if (KeyboardQuery(d, 0x0A, out r) != 0) return false;
        int pct = r[10];
        if (pct > 100) return false;
        s.Percent = pct;
        if (cable)
        {
            s.Charging = pct < 100;
            s.Full = pct == 100;
        }
        return true;
    }

    private static void PollKeyboards(PollContext ctx)
    {
        foreach (var (vid, pid) in ctx.Products(kVid))
        {
            var m = FindKeyboard(pid);
            if (m == null || ctx.IsClaimed(vid, pid) || !HasKeyboardCollection(ctx, pid) || IsGamepad(ctx, pid)) continue;
            foreach (var c in ctx.Find(vid, pid, cc =>
                         cc.UsagePage == 0xFFA0 && cc.Usage == 0x0001 && cc.InLen >= 64 && cc.OutLen >= 64))
            {
                var s = new DeviceStatus
                {
                    Name = m.Name,
                    Key = m.Key,
                    Kind = DeviceKind.Keyboard,
                    Via = m.Cable ? "USB cable" : "2.4 GHz receiver",
                    GraceSec = 1800,
                };
                if (!PollKeyboard(c, s)) continue;
                if (!s.Connected)
                {
                    // 线材条目携带读数；接收器只 Claim 自身。
                    ctx.Claim(vid, pid);
                }
                else
                {
                    ctx.Add(s, vid, pid);
                }
                break;
            }
        }
    }

    public static void Poll(PollContext ctx)
    {
        try
        {
            // 键盘先轮询：Retro 87 接收器与 Ultimate 3-mode 共用 2DC8:202E。
            PollKeyboards(ctx);

            bool liveUltimate2 = false;
            var products = ctx.Products(kVid);

            // 先轮询在线/有线/蓝牙设备；空闲 2.4G 接收器（6013、3109）放最后，
            // 避免空闲接收器覆盖同一手柄的活动蓝牙或 USB 线材读数。
            for (int pass = 0; pass < 2; ++pass)
            {
                foreach (var (vid, pid) in products)
                {
                    bool idleDongle = pid == kPidDongle || pid == kPidDongle24GIdle;
                    if ((pass == 0) == idleDongle || ctx.IsClaimed(vid, pid)) continue;

                    foreach (var c in ctx.Find(vid, pid, cc =>
                                 (cc.UsagePage == 0xFF7A || cc.UsagePage == 0xFFA0) && cc.Usage == 0x0001 &&
                                 cc.InLen >= 64 && cc.OutLen >= 64))
                    {
                        var s = new DeviceStatus();
                        if (PollVendorCollection(c, s))
                        {
                            if (IsUltimate2(pid) && s.Connected && s.Percent >= 0) liveUltimate2 = true;
                            if (IsUltimate2(pid) && idleDongle && (!s.Connected || s.Percent < 0) && liveUltimate2)
                                ctx.Claim(vid, pid);
                            else
                                ctx.Add(s, vid, pid);
                            break;
                        }
                    }
                    if (!ctx.IsClaimed(vid, pid) && FindModel(pid) != null)
                    {
                        foreach (var c in ctx.Find(vid, pid, cc =>
                                     cc.UsagePage == 0x01 && (cc.Usage == 0x05 || cc.Usage == 0x04) && cc.InLen >= 15))
                        {
                            var s = new DeviceStatus();
                            if (PollDInputGamepad(c, s))
                            {
                                if (IsUltimate2(pid) && s.Connected && s.Percent >= 0) liveUltimate2 = true;
                                ctx.Add(s, vid, pid);
                                break;
                            }
                        }
                    }
                }
            }
        }
        catch
        {
            // 安静失败：设备不应答的命令可能超时，异常不外抛。
        }
    }
}
