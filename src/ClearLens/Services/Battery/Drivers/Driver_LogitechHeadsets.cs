namespace ClearLens.Services.Battery;

// 本文件覆盖 Logitech 2.4 GHz 接收器耳机（非通用 HID++ 路径）：
//   Driver_LogitechG735     046D:0AD8  G735（FF03:0001 上 271 字节的 F2 报告，内嵌 Centurion 风格 HID++ 2.0）
//   Driver_LogitechCenturion 046D:0AF7 G PRO X 2 LIGHTSPEED、046D:0B18 G522 LIGHTSPEED、046D:0B35 ASTRO A20 X
//                           （FFA0:0001 上 64 字节报告 51 的 "Centurion" 传输，经接收器 bridge 0x11/0x10）
//   Driver_LogitechG321     046D:0B39  G321 LIGHTSPEED（接口 3 FF00:0212，特性报告 24 2B 00 -> 输入报告 27 2B 00 0B ... %）

/// <summary>Logitech G735（046D:0AD8，LIGHTSPEED 接收器 FF03:0001 报告 0xF2）。</summary>
public static class Driver_LogitechG735
{
    private const ushort kVid = 0x046D, kPid = 0x0AD8;
    private const byte kReport = 0xF2, kSwId = 0x0B;
    private const int kPayload = 16;  // HID++ 消息在报告里的偏移
    private const int kDeadlineMs = 1000;
    private static readonly byte[] kHeader = { 0xF2, 0x01, 0x05, 0x1E, 0xFA, 0x82, 0x40, 0xCE, 0x00, 0x00, 0x00, 0x20, 0x00, 0x00, 0x00, 0x00 };

    public static void Poll(PollContext ctx)
    {
        try { PollCore(ctx); } catch { }
    }

    // 1 = 收到回包（data = idx、fn|sw 之后的数据），0 = HID++ 错误，-1 = 截止前无应答。
    private static int Call(HidDev d, long end, byte idx, byte fn, byte[] prms, out byte[] data)
    {
        data = Array.Empty<byte>();
        byte fnsw = (byte)((fn << 4) | kSwId);
        byte[] req = new byte[kPayload + 2 + prms.Length];
        Array.Copy(kHeader, req, kPayload);
        req[kPayload] = idx;
        req[kPayload + 1] = fnsw;
        if (prms.Length > 0) Array.Copy(prms, 0, req, kPayload + 2, prms.Length);
        d.Flush();
        if (!d.Write(req, 250)) return -1;
        for (; ; )
        {
            int left = (int)(end - Environment.TickCount64);
            if (left <= 0) return -1;
            byte[]? r = d.Read(left);
            if (r == null) return -1;
            if (r.Length < kPayload + 4 || r[0] != kReport || r[1] != 0x00) continue;
            if (r[kPayload] == idx && r[kPayload + 1] == fnsw)
            {
                data = r[(kPayload + 2)..];
                return 1;
            }
            if (r[kPayload] == 0xFF && r[kPayload + 1] == idx && r[kPayload + 2] == fnsw) return 0;
        }
    }

    private static void PollCore(PollContext ctx)
    {
        if (ctx.IsClaimed(kVid, kPid)) return;
        var colls = ctx.Find(kVid, kPid, c => c.UsagePage == 0xFF03 && c.Usage == 0x0001 && c.InLen == 271 && c.OutLen == 271);
        if (colls.Count == 0) return;
        using var d = HidDev.Open(colls[0]);
        if (d == null) return;

        var s = new DeviceStatus
        {
            Key = "g735:" + BatteryUtil.Hex4(kPid),
            Name = "Logitech G735",
            Kind = DeviceKind.Headset,
            Via = "2.4 GHz receiver",
        };

        long end = Environment.TickCount64 + kDeadlineMs;
        // Root getFeature(0x0104)；耳机不在时接收器回错误或沉默。
        byte idx = (Call(d, end, 0x00, 0, new byte[] { 0x01, 0x04 }, out byte[] p) == 1 && p.Length > 0) ? p[0] : (byte)0;
        if (idx != 0 && Call(d, end, idx, 0, Array.Empty<byte>(), out p) == 1 && p.Length > 0 && p[0] <= 100)
        {
            s.Percent = p[0];
            s.Charging = p.Length >= 3 && (p[2] == 1 || p[2] == 2);
        }
        else
        {
            s.Connected = false;  // 耳机没开或超出范围
        }
        ctx.Add(s, kVid, kPid);
    }
}

/// <summary>Logitech Centurion 耳机（046D:0AF7 / 0B18 / 0B35，FFA0:0001 报告 51）。</summary>
public static class Driver_LogitechCenturion
{
    private const ushort kVid = 0x046D;
    private const int kWaitMs = 1500;

    private sealed class Model
    {
        public ushort Pid;
        public byte[] Prefix = Array.Empty<byte>();
        public string Name = "";
        public bool Legacy;  // PRO X 2 的固定电量请求回退
    }

    private static readonly Model[] kModels =
    {
        new() { Pid = 0x0AF7, Prefix = new byte[] { 0x51 }, Name = "Logitech G PRO X 2 LIGHTSPEED", Legacy = true },
        new() { Pid = 0x0B18, Prefix = new byte[] { 0x50, 0x23 }, Name = "Logitech G522 LIGHTSPEED", Legacy = false },
        new() { Pid = 0x0B35, Prefix = new byte[] { 0x50, 0x23 }, Name = "Logitech ASTRO A20 X", Legacy = false },
    };

    // 每个集合路径的 (bridge index, battery feature index)，一直用着就不重查（0 = 待查）。
    private static readonly Dictionary<string, (byte Bridge, byte Feature)> s_indexes = new();

    private enum Err { None, Offline, NotSupported, Failed }

    public static void Poll(PollContext ctx)
    {
        try { PollCore(ctx); } catch { }
    }

    private static byte[] Frame(byte[] pre, byte[] payload)
    {
        byte[] f = new byte[64];
        int h = pre.Length;
        Array.Copy(pre, f, h);
        f[h] = (byte)(payload.Length + 1);
        int n = Math.Min(payload.Length, 62 - h);
        Array.Copy(payload, 0, f, h + 2, n);
        return f;
    }

    // 收到帧的 payload；不是本 prefix 的帧返回 false。
    private static bool Payload(byte[] pre, byte[] r, out byte[] p)
    {
        p = Array.Empty<byte>();
        int h = pre.Length;
        if (r.Length < h + 3) return false;
        for (int i = 0; i < h; i++) if (r[i] != pre[i]) return false;
        int len = r[h];
        if (len <= 1 || len + h >= r.Length) return false;
        p = r[(h + 2)..(h + 1 + len)];
        return true;
    }

    private static bool AskHid(HidDev d, byte[] req, int timeoutMs, Func<byte[], bool> accept)
    {
        d.Flush();
        if (!d.Write(req)) return false;
        long end = Environment.TickCount64 + timeoutMs;
        for (; ; )
        {
            int left = (int)(end - Environment.TickCount64);
            if (left <= 0) return false;
            byte[]? r = d.Read(left);
            if (r == null) return false;
            if (accept(r)) return true;
        }
    }

    private static Err AskDirect(HidDev d, byte[] pre, byte index, byte[] prms, out byte[] data)
    {
        data = Array.Empty<byte>();
        byte[] p = new byte[2 + prms.Length];
        p[0] = index;
        p[1] = 0x01;
        if (prms.Length > 0) Array.Copy(prms, 0, p, 2, prms.Length);
        byte[] local = data;
        bool ok = AskHid(d, Frame(pre, p), kWaitMs, r =>
        {
            if (!Payload(pre, r, out byte[] pl) || pl.Length < 2 || pl[0] != index) return false;
            local = pl[2..];
            return true;
        });
        data = local;
        return ok ? Err.None : Err.Failed;
    }

    private static Err AskBridged(HidDev d, byte[] pre, byte bridge, byte index, byte[] prms, out byte[] data)
    {
        data = Array.Empty<byte>();
        int size = 3 + prms.Length;
        byte[] p = new byte[7 + prms.Length];
        p[0] = bridge;
        p[1] = 0x11;
        p[2] = (byte)((size >> 8) & 0x0F);
        p[3] = (byte)size;
        p[4] = 0x00;
        p[5] = index;
        p[6] = 0x01;
        if (prms.Length > 0) Array.Copy(prms, 0, p, 7, prms.Length);
        bool acked = false;
        Err result = Err.Failed;
        byte[] local = data;
        AskHid(d, Frame(pre, p), kWaitMs, r =>
        {
            if (!Payload(pre, r, out byte[] pl)) return false;
            if (pl.Length >= 4 && pl[0] == 0xFF && pl[1] == bridge && pl[2] == 0x11) { result = Err.Offline; return true; }
            if (pl.Length < 2 || pl[0] != bridge) return false;
            if (pl[1] == 0x00)
            {
                if (pl.Length >= 4 && pl[3] == 0x00) { result = Err.Offline; return true; }
                return false;
            }
            if ((pl[1] >> 4) != 0x1) return false;
            if ((pl[1] & 0x0F) == 0x01) { acked = true; return false; }
            if ((pl[1] & 0x0F) != 0x00 || pl.Length < 7 || pl[4] != 0x00) return false;
            if (pl[5] == index)
            {
                local = pl[7..];
                result = Err.None;
                return true;
            }
            if (pl[5] == 0xFF && pl[6] == index) { result = Err.Offline; return true; }
            return false;
        });
        data = local;
        // 接收器已 ACK 但耳机始终没回：耳机没开或超出范围。
        if (result == Err.Failed && acked) result = Err.Offline;
        return result;
    }

    private static Err AskLegacy(HidDev d, out int level, out bool charging)
    {
        level = -1;
        charging = false;
        int skips = 0;
        int lv = -1;
        bool chg = false;
        Err result = Err.Failed;
        AskHid(d, new byte[] { 0x51, 0x08, 0x00, 0x03, 0x1A, 0x00, 0x03, 0x00, 0x04, 0x0A }, kWaitMs, r =>
        {
            if (r.Length < 2 || r[0] != 0x51) return false;
            if (r[1] == 0x05 && r.Length >= 7 && r[6] == 0x00) { result = Err.Offline; return true; }
            if (r[1] == 0x03 || r[1] == 0x05) return ++skips >= 4;
            if (r[1] == 0x0B && r.Length >= 13 && r[8] == 0x04 && r[10] <= 100)
            {
                lv = r[10];
                chg = r[12] == 0x02;
                result = Err.None;
                return true;
            }
            return false;
        });
        level = lv;
        charging = chg;
        return result;
    }

    private static Err Read(HidCollection c, Model m, DeviceStatus s)
    {
        using var d = HidDev.Open(c);
        if (d == null) return Err.Failed;
        s_indexes.TryGetValue(c.Path, out var idx);
        if (idx.Bridge == 0)
        {
            if (AskDirect(d, m.Prefix, 0x00, new byte[] { 0x00, 0x03 }, out byte[] data) != Err.None || data.Length == 0 || data[0] == 0)
                return Err.Failed;
            idx.Bridge = data[0];
        }
        if (idx.Feature == 0)
        {
            Err e = AskBridged(d, m.Prefix, idx.Bridge, 0x00, new byte[] { 0x01, 0x04 }, out byte[] data);
            if (e == Err.None) e = (data.Length > 0 && data[0] != 0) ? Err.None : Err.NotSupported;
            if (e == Err.NotSupported && m.Legacy)
            {
                e = AskLegacy(d, out int level, out bool charging);
                if (e == Err.None) { s.Percent = level; s.Charging = charging; }
                s_indexes[c.Path] = idx;
                return e;
            }
            if (e != Err.None) { s_indexes[c.Path] = idx; return e; }
            idx.Feature = data[0];
        }
        s_indexes[c.Path] = idx;
        Err e2 = AskBridged(d, m.Prefix, idx.Bridge, idx.Feature, Array.Empty<byte>(), out byte[] d2);
        if (e2 != Err.None)
        {
            idx.Feature = 0;  // 下次重新查 feature
            s_indexes[c.Path] = idx;
            return e2;
        }
        if (d2.Length == 0 || d2[0] > 100) return Err.Failed;
        byte state = d2.Length > 2 ? d2[2] : (byte)0;
        s.Percent = d2[0];
        s.Charging = state == 1 || state == 2;
        s.Full = state == 3;
        return Err.None;
    }

    private static void PollCore(PollContext ctx)
    {
        foreach (var m in kModels)
        {
            if (ctx.IsClaimed(kVid, m.Pid)) continue;
            var colls = ctx.Find(kVid, m.Pid, c => c.UsagePage == 0xFFA0 && c.Usage == 0x0001 && c.InLen >= 64 && c.OutLen >= 64);
            if (colls.Count == 0) continue;
            var s = new DeviceStatus
            {
                Key = "logi-centurion:" + BatteryUtil.Hex4(m.Pid),
                Name = m.Name,
                Kind = DeviceKind.Headset,
                Via = "2.4 GHz receiver",
                GraceSec = 60,
            };
            bool read = false;
            foreach (var c in colls)
                if (Read(c, m, s) == Err.None) { read = true; break; }
            if (!read) { s.Connected = false; s.Percent = -1; }
            ctx.Add(s, kVid, m.Pid);
        }
    }
}

/// <summary>Logitech G321 LIGHTSPEED（046D:0B39，接口 3 FF00:0212 特性报告继电器）。</summary>
public static class Driver_LogitechG321
{
    private const ushort kVid = 0x046D, kPid = 0x0B39;

    public static void Poll(PollContext ctx)
    {
        try { PollCore(ctx); } catch { }
    }

    private static void PollCore(PollContext ctx)
    {
        if (ctx.IsClaimed(kVid, kPid)) return;
        var colls = ctx.Find(kVid, kPid, c => c.Iface == 3 && c.UsagePage == 0xFF00 && c.Usage == 0x0212 && c.FeatLen >= 3 && c.InLen > 14);
        if (colls.Count == 0) return;
        var s = new DeviceStatus
        {
            Key = "logi-g321:" + BatteryUtil.Hex4(kPid),
            Name = "Logitech G321 LIGHTSPEED",
            Kind = DeviceKind.Headset,
            Via = "2.4 GHz receiver",
            GraceSec = 60,
            Connected = false,
        };
        foreach (var c in colls)
        {
            using var d = HidDev.Open(c);
            if (d == null) continue;
            d.Flush();
            if (!d.SetFeature(new byte[] { 0x24, 0x2B, 0x00 })) continue;
            long end = Environment.TickCount64 + 800;
            for (; ; )
            {
                int left = (int)(end - Environment.TickCount64);
                if (left <= 0) break;
                byte[]? r = d.Read(left);
                if (r == null) break;
                if (r.Length > 14 && r[0] == 0x27 && r[1] == 0x2B && r[2] == 0x00 && r[3] == 0x0B && r[14] <= 100)
                {
                    s.Percent = r[14];
                    s.Connected = true;
                    break;
                }
            }
            if (s.Connected) break;
        }
        ctx.Add(s, kVid, kPid);
    }
}